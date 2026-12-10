package dev.galaxypersonal.companion

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.hardware.display.DisplayManager
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import android.util.Size
import android.view.Display
import android.view.OrientationEventListener
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.CameraState
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageCapture
import androidx.camera.core.ImageCaptureException
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.UseCase
import androidx.camera.core.resolutionselector.AspectRatioStrategy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import dev.galaxypersonal.companion.CameraProtocol.Command
import dev.galaxypersonal.companion.CameraProtocol.Facing
import dev.galaxypersonal.companion.CameraProtocol.Mode
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileInputStream
import java.time.LocalDateTime
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong

/**
 * The one camera session (sid chosen by the PC). Everything here runs on the main thread except the frame analyzer
 * and photo delivery, which run on their own threads.
 *
 * The camera is bound to a LifecycleOwner owned by the session, not by [CameraActivity]:
 * - photo mode: bound while the camera screen is visible (Preview + ImageCapture + ImageAnalysis);
 * - webcam mode: bound while the screen is visible, and afterwards too once LinkService holds the camera foreground
 *   type (taken while the screen is resumed), so the stream keeps going in the background or with the screen off.
 */
object CameraSession {
    private const val TAG = "CompanionCamera"

    /** What the camera screen shows; null = no session (the screen closes). */
    data class Info(
        val sid: String, val mode: Mode, val facing: Facing, val pc: String,
        val ready: Boolean, val busy: Boolean, val message: String?,
    )

    private val _info = kotlinx.coroutines.flow.MutableStateFlow<Info?>(null)
    val info: kotlinx.coroutines.flow.StateFlow<Info?> = _info

    private val main = Handler(Looper.getMainLooper())
    private val analysisThread = Executors.newSingleThreadExecutor { Thread(it, "camera-frames") }
    private val photoThread = Executors.newSingleThreadExecutor { Thread(it, "camera-photo") }

    private var app: Context? = null
    private var open: Command.Open? = null
    @Volatile private var sid: String? = null
    private var facing = Facing.Back
    private var pc = "your PC"
    private var owner: SessionOwner? = null
    /** The camera screen has become visible for this session (onStart), so no notification fallback is needed. */
    private var activityShown = false
    private var resumedNow = false
    /** Elapsed-realtime of the last shot (lock-screen idle timeout). */
    @Volatile var lastShotMs = -1L
        private set
    private var unlockAsked = false
    private var visible: Any? = null
    private var surfaceProvider: Preview.SurfaceProvider? = null
    private var cameraFg = false
    private var provider: ProcessCameraProvider? = null
    private var providerRequested = false
    private var bound: Want? = null
    private var camera: Camera? = null
    private var preview: Preview? = null
    private var capture: ImageCapture? = null
    private var analysis: ImageAnalysis? = null
    private var readyFacing: Facing? = null
    private var shooting = false
    private var message: String? = null
    @Volatile private var gate = FrameGate(66)
    private val seq = AtomicLong()
    private var lastPhotoName = ""   // photo thread only
    private var sameSecond = 0
    private var partBuf: ByteArray? = null   // photo thread only: the one 4 MiB read buffer
    private val shotCounter = AtomicLong()
    private var rotation = 0
    private var orientation: OrientationEventListener? = null
    private var wakeLock: PowerManager.WakeLock? = null

    private data class Want(val facing: Facing, val preview: Boolean, val capture: Boolean)
    private data class Attempt(val highRes: Boolean, val analysis: Size?)

    private const val WAKE_MS = 4 * 60 * 60 * 1000L
    private const val SHOT_PREFIX = "shot-"

    /** Renews the webcam wake lock well before its timeout while the session lives. */
    private val renewWake = object : Runnable {
        override fun run() {
            val w = wakeLock ?: return
            runCatching { w.acquire(WAKE_MS) }
            main.postDelayed(this, WAKE_MS / 4)
        }
    }

    // ---- from the link (main thread) ----

    fun handle(c: Context, cmd: Command) {
        app = c
        if (cmd is Command.Open) { start(c, cmd); return }
        if (cmd.sid != sid) return   // unknown sid: ignore
        when (cmd) {
            is Command.Shoot -> shoot()
            is Command.Flip -> flip()
            is Command.Close -> end(notifyPc = true)
            is Command.Open -> Unit
        }
    }

    private fun start(c: Context, cmd: Command.Open) {
        // one session at a time: the newer one wins (without publishing "no session", so an open screen stays)
        if (open != null) end(notifyPc = true, publishNull = false)
        cleanShots(c)
        open = cmd; sid = cmd.sid; facing = cmd.facing
        pc = (LinkService.state.value as? LinkService.State.Connected)?.pc ?: "your PC"
        owner = SessionOwner()
        activityShown = visible != null && resumedNow && interactive(c)   // already up and stays (singleTask)
        lastShotMs = -1L; unlockAsked = false
        readyFacing = null; shooting = false; message = null; bound = null
        seq.set(0)
        gate = FrameGate(CameraProtocol.profile(cmd.mode).minIntervalMs)
        rotation = c.getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY)?.rotation ?: 0
        orientation = object : OrientationEventListener(c) {
            override fun onOrientationChanged(degrees: Int) = applyRotation(CameraMath.rotationFor(degrees, rotation))
        }.also { if (it.canDetectOrientation()) it.enable() }
        if (cmd.mode == Mode.Webcam) {
            wakeLock = c.getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "Companion:webcam")
                .apply { setReferenceCounted(false); acquire(WAKE_MS) }
            main.postDelayed(renewWake, WAKE_MS / 4)
        }
        publish()
        // a new webcam session while the camera screen is already up: take the camera foreground type now
        if (cmd.mode == Mode.Webcam && visible != null && hasPermission() && !takeCameraForeground()) return
        requestProvider(c)
        CameraFeature.launch(c, cmd.sid, pc, facing, cmd.mode)
    }

    /**
     * Ends the session (camera off, screen closes). [notifyPc]: send camera.state closed. [publishNull] false: a new
     * session follows at once (the screen stays up).
     */
    fun end(notifyPc: Boolean, publishNull: Boolean = true) {
        val s = sid ?: return
        if (notifyPc) CameraFeature.send(CameraProtocol.state(s, CameraProtocol.CLOSED))
        sid = null; open = null
        provider?.let { unbind(it) }
        owner?.destroy(); owner = null
        orientation?.disable(); orientation = null
        main.removeCallbacks(renewWake)
        wakeLock?.runCatching { if (isHeld) release() }; wakeLock = null
        if (cameraFg) { LinkService.setCameraForeground(false); cameraFg = false }
        app?.let { CameraFeature.cancelTapNote(it); cleanShots(it) }
        shooting = false; message = null
        if (publishNull) _info.value = null
    }

    /** The webcam's camera foreground type was refused (LinkService restart or upgrade): end with error fg_denied. */
    fun foregroundDenied() {
        val s = sid ?: return
        cameraFg = false
        CameraFeature.send(CameraProtocol.state(s, CameraProtocol.ERROR, facing, "fg_denied"))
        end(notifyPc = false)
    }

    private fun takeCameraForeground(): Boolean {
        if (LinkService.setCameraForeground(true, pc)) { cameraFg = true; return true }
        foregroundDenied()
        return false
    }

    /** True while session [s] is waiting for the camera screen to become visible. */
    fun waitingForActivity(s: String): Boolean {
        if (s != sid) return false
        if (!activityShown && resumedNow && app?.let { interactive(it) } == true) markShown()
        return !activityShown
    }

    private fun interactive(c: Context) = c.getSystemService(PowerManager::class.java).isInteractive

    /** The camera screen is really in front of the user (resumed with the screen on): no fallback needed. */
    private fun markShown() {
        activityShown = true
        app?.let { CameraFeature.cancelTapNote(it) }
    }

    // ---- from CameraActivity (main thread) ----

    fun activityCreated() {
        if (sid == null) return
        app?.let { CameraFeature.cancelTapNote(it) }
    }

    fun activityStarted(a: Any, sp: Preview.SurfaceProvider) {
        visible = a
        surfaceProvider = sp
        preview?.setSurfaceProvider(sp)
        refresh()
    }

    fun activityResumed(c: Context) {
        app = app ?: c.applicationContext
        resumedNow = true
        val o = open ?: return
        if (interactive(c)) markShown()
        if (o.mode == Mode.Webcam && !cameraFg && hasPermission() && !takeCameraForeground()) return
        refresh()
    }

    /** [finishing]: the screen is closing for good (the session ends with it, no "paused"). */
    fun activityStopped(a: Any, finishing: Boolean) {
        if (visible !== a) return
        visible = null
        surfaceProvider = null
        val s = sid
        if (s != null && !finishing && open?.mode == Mode.Photo) {
            // the camera is released while hidden (e.g. folded to the cover screen); ready is sent again on return
            CameraFeature.send(CameraProtocol.state(s, CameraProtocol.PAUSED, facing, "hidden"))
            readyFacing = null
        }
        refresh()
    }

    /** The display rotation of the camera screen (on config changes: rotate, fold/unfold). */
    fun displayRotation(r: Int) {
        preview?.targetRotation = r
        if (orientation?.canDetectOrientation() != true) applyRotation(r)
    }

    fun permissionGranted() = refresh()

    fun activityPaused() { resumedNow = false }

    /** CAMERA not granted and the phone is locked: no permission prompt over the lock screen (sent once). */
    fun permissionNeedsUnlock(s: String?) {
        if (s == null || s != sid || unlockAsked) return
        unlockAsked = true
        CameraFeature.send(CameraProtocol.state(s, CameraProtocol.DENIED, why = "locked"))
    }

    /** Photo mode left over the lock screen without a shot for a minute: end it. */
    fun endLockedIdle(s: String?) {
        if (s == null || s != sid) return
        CameraFeature.send(CameraProtocol.state(s, CameraProtocol.CLOSED, why = "locked_idle"))
        end(notifyPc = false)
    }

    fun permissionDenied(s: String?) {
        if (s == null || s != sid) return
        CameraFeature.send(CameraProtocol.state(s, CameraProtocol.DENIED, why = "camera_permission"))
        end(notifyPc = false)
    }

    /** The user closed the camera screen (X, Stop, Back). */
    fun closeFromPhone(s: String?) {
        if (s != null && s == sid) end(notifyPc = true)
    }

    fun shootFromPhone() = shoot()
    fun flipFromPhone() = flip()

    // ---- camera ----

    private fun hasPermission() =
        app?.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    private fun want(): Want? {
        val o = open ?: return null
        if (!hasPermission()) return null
        val shown = visible != null
        if (!shown && !(o.mode == Mode.Webcam && cameraFg)) return null
        return Want(facing, preview = shown && surfaceProvider != null, capture = o.mode == Mode.Photo)
    }

    private fun requestProvider(c: Context) {
        if (provider != null || providerRequested) return
        providerRequested = true
        val f = ProcessCameraProvider.getInstance(c)
        f.addListener({
            providerRequested = false
            provider = runCatching { f.get() }.onFailure { Log.w(TAG, "camera provider: ${it.message}") }.getOrNull()
            if (provider == null) fail("camera_unavailable", "The camera isn't available.") else refresh()
        }, ContextCompat.getMainExecutor(c))
    }

    private fun refresh() {
        val w = want()
        if (w == bound) { publish(); return }
        val p = provider
        if (p == null) { app?.let { requestProvider(it) }; return }
        unbind(p)
        if (w != null) bind(p, w)
        publish()
    }

    private fun unbind(p: ProcessCameraProvider) {
        owner?.let { o -> camera?.cameraInfo?.cameraState?.removeObservers(o) }
        p.unbindAll()
        camera = null; preview = null; capture = null; analysis = null; bound = null
    }

    private fun selector(f: Facing) = if (f == Facing.Front) CameraSelector.DEFAULT_FRONT_CAMERA else CameraSelector.DEFAULT_BACK_CAMERA

    private fun bind(p: ProcessCameraProvider, w: Want) {
        val o = open ?: return
        val lo = owner ?: return
        val aspect = if (o.width * 3 == o.height * 4) AspectRatioStrategy.RATIO_4_3_FALLBACK_AUTO_STRATEGY
            else AspectRatioStrategy.RATIO_16_9_FALLBACK_AUTO_STRATEGY
        val profile = CameraProtocol.profile(o.mode)
        // Fallbacks if the device can't run all use cases: full-sensor (high-resolution mode) capture first, then the
        // regular highest capture size, then a smaller analysis stream, then none. Webcam mode has no capture.
        val full = Size(o.width, o.height)
        val attempts = if (w.capture) listOf(Attempt(true, full), Attempt(false, full), Attempt(false, Size(640, 480)), Attempt(false, null))
            else listOf(Attempt(false, full), Attempt(false, Size(640, 480)))
        for (attempt in attempts) {
            val size = attempt.analysis
            val cases = mutableListOf<UseCase>()
            val pv = if (w.preview) Preview.Builder()
                .setResolutionSelector(ResolutionSelector.Builder().setAspectRatioStrategy(aspect).build())
                .build().also { it.setSurfaceProvider(surfaceProvider); cases += it } else null
            val ic = if (w.capture) ImageCapture.Builder()
                .setCaptureMode(ImageCapture.CAPTURE_MODE_MAXIMIZE_QUALITY)
                .setJpegQuality(100)
                .setResolutionSelector(ResolutionSelector.Builder()
                    .setAspectRatioStrategy(AspectRatioStrategy.RATIO_4_3_FALLBACK_AUTO_STRATEGY)
                    .setResolutionStrategy(ResolutionStrategy.HIGHEST_AVAILABLE_STRATEGY)
                    .apply { if (attempt.highRes) setAllowedResolutionMode(ResolutionSelector.PREFER_HIGHER_RESOLUTION_OVER_CAPTURE_RATE) }
                    .build())
                .setTargetRotation(rotation)
                .build().also { cases += it } else null
            val ia = size?.let { sz ->
                ImageAnalysis.Builder()
                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                    .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_YUV_420_888)
                    .setResolutionSelector(ResolutionSelector.Builder().setAspectRatioStrategy(aspect)
                        .setResolutionStrategy(ResolutionStrategy(sz, ResolutionStrategy.FALLBACK_RULE_CLOSEST_LOWER_THEN_HIGHER)).build())
                    .setTargetRotation(rotation)
                    .build().also { a ->
                        val stream = Stream(o.sid, w.facing == Facing.Front, profile.jpegQuality, gate)
                        a.setAnalyzer(analysisThread) { img -> analyze(img, stream) }
                        cases += a
                    }
            }
            if (cases.isEmpty()) break
            try {
                camera = p.bindToLifecycle(lo, selector(w.facing), *cases.toTypedArray())
                preview = pv; capture = ic; analysis = ia; bound = w
                Log.i(TAG, "bound ${w.facing}: capture=${ic?.resolutionInfo?.resolution ?: "none"} " +
                    "(${if (attempt.highRes) "high-resolution mode" else "regular"}), analysis=${size ?: "off"}" +
                    if (attempt != attempts[0]) " (fallback)" else "")
                break
            } catch (e: Exception) {
                Log.w(TAG, "bind ${w.facing} $attempt: ${e.message}")
                p.unbindAll()
            }
        }
        val cam = camera
        if (cam == null) { fail("bind_failed", "The camera couldn't be started."); return }
        cam.cameraInfo.cameraState.observe(lo) { st -> onCameraState(st) }
        message = null
        if (readyFacing != w.facing) {
            readyFacing = w.facing
            val res = capture?.resolutionInfo?.resolution?.let { "${it.width}x${it.height}" }
            CameraFeature.send(CameraProtocol.state(o.sid, CameraProtocol.READY, w.facing, photo = res))
        }
    }

    private fun onCameraState(st: CameraState) {
        val s = sid ?: return
        val err = st.error
        if (err == null) {
            if (st.type == CameraState.Type.OPEN && message != null) { message = null; publish() }
            return
        }
        message = when (err.code) {
            CameraState.ERROR_CAMERA_IN_USE, CameraState.ERROR_MAX_CAMERAS_IN_USE -> "The camera is in use by another app."
            CameraState.ERROR_CAMERA_DISABLED -> "The camera is turned off by a policy or a privacy setting."
            CameraState.ERROR_DO_NOT_DISTURB_MODE_ENABLED -> "Do Not Disturb is blocking the camera."
            else -> "Camera error ${err.code}."
        }
        publish()
        Log.w(TAG, "camera state error ${err.code} (${err.type})")
        if (err.type == CameraState.ErrorType.CRITICAL)
            CameraFeature.send(CameraProtocol.state(s, CameraProtocol.ERROR, facing, "camera_${err.code}"))
    }

    private fun fail(why: String, text: String) {
        val s = sid ?: return
        message = text
        CameraFeature.send(CameraProtocol.state(s, CameraProtocol.ERROR, facing, why))
        publish()
    }

    private fun applyRotation(r: Int) {
        if (r == rotation) return
        rotation = r
        capture?.targetRotation = r
        analysis?.targetRotation = r
    }

    private fun flip() {
        val s = sid ?: return
        if (shooting) { CameraFeature.send(CameraProtocol.state(s, CameraProtocol.READY, facing, "busy")); return }
        val next = facing.other()
        val p = provider
        if (p != null && !runCatching { p.hasCamera(selector(next)) }.getOrDefault(false)) {
            CameraFeature.send(CameraProtocol.state(s, CameraProtocol.READY, facing, "no_other_camera")); return
        }
        facing = next
        refresh()
    }

    // ---- preview / webcam frames (analysis thread) ----

    private class Stream(val sid: String, val mirror: Boolean, val quality: Int, val gate: FrameGate) {
        var nv21 = ByteArray(0)
        val jpeg = ByteArrayOutputStream(256 * 1024)
    }

    private fun analyze(img: ImageProxy, st: Stream): Unit = img.use { image ->
        if (sid != st.sid) return
        val queued = LinkService.queueSize() ?: return
        if (!st.gate.admit(SystemClock.elapsedRealtime(), queued)) return
        if (image.format != ImageFormat.YUV_420_888 || image.planes.size < 3) return
        val iw = image.width and 1.inv()
        val ih = image.height and 1.inv()
        if (iw <= 0 || ih <= 0) return
        val need = iw * ih * 3 / 2
        if (st.nv21.size < need) st.nv21 = ByteArray(need)
        val (yp, up, vp) = image.planes
        try {
            CameraMath.yuv420ToNv21(iw, ih,
                yp.buffer, yp.rowStride, yp.pixelStride,
                up.buffer, up.rowStride, up.pixelStride,
                vp.buffer, vp.rowStride, vp.pixelStride, st.nv21)
        } catch (e: Exception) { Log.w(TAG, "frame copy: ${e.message}"); return }
        val c = image.cropRect
        val rect = Rect((c.left and 1.inv()).coerceIn(0, iw), (c.top and 1.inv()).coerceIn(0, ih),
            (c.right and 1.inv()).coerceIn(0, iw), (c.bottom and 1.inv()).coerceIn(0, ih))
        if (rect.width() <= 0 || rect.height() <= 0) rect.set(0, 0, iw, ih)
        st.jpeg.reset()
        if (!YuvImage(st.nv21, ImageFormat.NV21, iw, ih, null).compressToJpeg(rect, st.quality, st.jpeg)) return
        val bytes = st.jpeg.toByteArray()
        CameraFeature.sendWithBinary(CameraProtocol.frame(st.sid, seq.getAndIncrement(), image.imageInfo.rotationDegrees,
            st.mirror, rect.width(), rect.height(), bytes.size), bytes)
    }

    // ---- photos ----

    private fun shoot() {
        val s = sid ?: return
        val c = app ?: return
        val cap = capture
        if (cap == null) { CameraFeature.send(CameraProtocol.shotFailed(s, "not_ready")); return }
        if (shooting) { CameraFeature.send(CameraProtocol.shotFailed(s, "busy")); return }
        shooting = true
        lastShotMs = SystemClock.elapsedRealtime()
        publish()
        // to a file, not memory: a full-sensor JPEG can be 100+ MB (EXIF is kept as CameraX writes it)
        val file = File(c.cacheDir, SHOT_PREFIX + shotCounter.incrementAndGet() + ".jpg")
        val g = gate
        cap.takePicture(ImageCapture.OutputFileOptions.Builder(file).build(), photoThread,
            object : ImageCapture.OnImageSavedCallback {
                override fun onImageSaved(outputFileResults: ImageCapture.OutputFileResults) {
                    try { deliver(s, file, g) } finally { file.delete(); main.post { shotDone(s) } }
                }

                override fun onError(exception: ImageCaptureException) {
                    Log.w(TAG, "capture: ${exception.imageCaptureError} ${exception.message}")
                    file.delete()
                    CameraFeature.send(CameraProtocol.shotFailed(s, "capture_${exception.imageCaptureError}"))
                    main.post { shotDone(s) }
                }
            })
    }

    /** Deletes photo files left in the cache (crash, session end). A file still being sent stays readable. */
    private fun cleanShots(c: Context) {
        c.cacheDir.listFiles { f -> f.name.startsWith(SHOT_PREFIX) && f.name.endsWith(".jpg") }?.forEach { it.delete() }
    }

    private fun shotDone(s: String) {
        if (s != sid) return
        shooting = false
        publish()
    }

    /**
     * Photo thread: camera.photo{.., parts} + the file in parts of at most 4 MiB (one reused buffer), holding the
     * link's binary lock with preview frames paused. Before the header and each part it waits until the outgoing
     * queue is under 8 MiB. Any stop other than the link going away is reported with camera.shot{ok:false, why}
     * (link_busy, closed, read_failed, too_large), so the PC drops a partial photo.
     */
    private fun deliver(s: String, file: File, g: FrameGate) {
        val size = file.length()
        val base = CameraProtocol.photoName(LocalDateTime.now())
        sameSecond = if (base == lastPhotoName) sameSecond + 1 else 0
        lastPhotoName = base
        val name = if (sameSecond == 0) base else base.removeSuffix(".jpg") + "_$sameSecond.jpg"
        val buf = partBuf ?: ByteArray(PhotoParts.PART_MAX).also { partBuf = it }
        g.paused = true
        val outcome = try {
            FileInputStream(file).use { input ->
                LinkService.exclusiveBinary {
                    val pacer = SendPacer()
                    PhotoSender.send(input, size, buf,
                        room = { waitForRoom(s, pacer) },
                        header = { parts -> CameraFeature.send(CameraProtocol.photo(s, size.toInt(), name, parts)) },
                        part = { b, len -> LinkService.sendBinary(b, 0, len) })
                }
            }
        } catch (e: java.io.IOException) {
            Log.w(TAG, "photo file: ${e.message}")
            PhotoSender.Outcome.ReadFailed
        } finally {
            g.paused = false
        }
        Log.i(TAG, "photo $name ($size bytes): $outcome")
        outcome.why?.let { CameraFeature.send(CameraProtocol.shotFailed(s, it)) }
    }

    private fun waitForRoom(s: String, pacer: SendPacer): PhotoSender.Room {
        while (true) {
            if (sid != s) return PhotoSender.Room.Closed
            val queued = LinkService.queueSize() ?: return PhotoSender.Room.Gone
            when (pacer.step(SystemClock.elapsedRealtime(), queued)) {
                SendPacer.Step.Go -> return PhotoSender.Room.Go
                SendPacer.Step.GiveUp -> return PhotoSender.Room.Busy
                SendPacer.Step.Wait -> Thread.sleep(40)
            }
        }
    }

    private fun publish() {
        val o = open
        _info.value = if (o == null || sid == null) null else
            Info(o.sid, o.mode, facing, pc, ready = bound != null && camera != null, busy = shooting, message = message)
    }

    /** The session's own lifecycle: the camera stays bound to it, independent of the activity. Main thread. */
    private class SessionOwner : LifecycleOwner {
        private val registry = LifecycleRegistry(this)
        override val lifecycle: Lifecycle get() = registry
        init { registry.currentState = Lifecycle.State.RESUMED }
        fun destroy() { registry.currentState = Lifecycle.State.DESTROYED }
    }
}
