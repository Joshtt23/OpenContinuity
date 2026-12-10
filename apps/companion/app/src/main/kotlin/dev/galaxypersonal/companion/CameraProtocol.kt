package dev.galaxypersonal.companion

import org.json.JSONObject
import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer
import java.time.LocalDateTime

/**
 * The camera.* link messages (one session at a time; sid chosen by the PC):
 *   PC -> phone  camera.open{sid, mode:"photo"|"webcam", facing:"back"|"front", w?, h?}, camera.shoot{sid},
 *                camera.flip{sid}, camera.close{sid}
 *   phone -> PC  camera.state{sid, state, facing?, why?}, camera.frame{sid, seq, rot, mirror, w, h, bytes} + 1 binary
 *                (JPEG), camera.photo{sid, bytes, name, parts} + `parts` binaries (<= 4 MiB each; concatenated = the
 *                original JPEG with EXIF), camera.shot{sid, ok:false, why}
 * Pure Kotlin + org.json (no Android classes) so it is unit-tested on the JVM.
 */
object CameraProtocol {
    const val OPEN = "camera.open"
    const val SHOOT = "camera.shoot"
    const val FLIP = "camera.flip"
    const val CLOSE = "camera.close"
    const val STATE = "camera.state"
    const val FRAME = "camera.frame"
    const val PHOTO = "camera.photo"
    const val SHOT = "camera.shot"
    val types = setOf(OPEN, SHOOT, FLIP, CLOSE)

    // camera.state values
    const val OPENING = "opening"
    const val READY = "ready"
    const val NEEDS_TAP = "needs_tap"
    const val DENIED = "denied"
    const val ERROR = "error"
    /** Photo mode: the camera screen went to the background (why "hidden"); ready again when it comes back. */
    const val PAUSED = "paused"
    const val CLOSED = "closed"

    enum class Mode(val wire: String) { Photo("photo"), Webcam("webcam") }

    enum class Facing(val wire: String) {
        Back("back"), Front("front");
        fun other() = if (this == Back) Front else Back
    }

    sealed interface Command {
        val sid: String
        /** [width] x [height]: the wanted analysis (stream) size, even numbers. */
        data class Open(override val sid: String, val mode: Mode, val facing: Facing, val width: Int, val height: Int) : Command
        data class Shoot(override val sid: String) : Command
        data class Flip(override val sid: String) : Command
        data class Close(override val sid: String) : Command
    }

    const val WEBCAM_W = 1920
    const val WEBCAM_H = 1080
    const val PHOTO_PREVIEW_W = 1280
    const val PHOTO_PREVIEW_H = 960
    private const val MIN_SIDE = 160
    private const val MAX_SIDE = 3840
    private val SID = Regex("^[A-Za-z0-9_-]{1,64}$")

    /** A valid PC -> phone camera command, or null (unknown type, bad sid or bad fields: ignore it). */
    fun parse(m: JSONObject): Command? {
        val sid = m.opt("sid") as? String ?: return null
        if (!SID.matches(sid)) return null
        return when (m.optString("t")) {
            OPEN -> {
                val mode = when (m.opt("mode") ?: "photo") { "photo" -> Mode.Photo; "webcam" -> Mode.Webcam; else -> return null }
                val facing = when (m.opt("facing") ?: "back") { "back" -> Facing.Back; "front" -> Facing.Front; else -> return null }
                if (mode == Mode.Photo) return Command.Open(sid, mode, facing, PHOTO_PREVIEW_W, PHOTO_PREVIEW_H)
                val w = side(m, "w", WEBCAM_W) ?: return null
                val h = side(m, "h", WEBCAM_H) ?: return null
                Command.Open(sid, mode, facing, w, h)
            }
            SHOOT -> Command.Shoot(sid)
            FLIP -> Command.Flip(sid)
            CLOSE -> Command.Close(sid)
            else -> null
        }
    }

    /** Absent -> [default]; present it must be a whole number in [MIN_SIDE, MAX_SIDE] (rounded down to even). */
    private fun side(m: JSONObject, key: String, default: Int): Int? {
        if (!m.has(key) || m.isNull(key)) return default
        val n = m.opt(key) as? Number ?: return null
        val d = n.toDouble()
        if (d != Math.floor(d) || d < MIN_SIDE || d > MAX_SIDE) return null
        return d.toInt() and 1.inv()
    }

    /** [photo]: the bound full-resolution capture size "WxH" (on ready, photo mode). */
    fun state(sid: String, state: String, facing: Facing? = null, why: String? = null, photo: String? = null): JSONObject =
        JSONObject().put("t", STATE).put("sid", sid).put("state", state).apply {
            if (facing != null) put("facing", facing.wire)
            if (why != null) put("why", why)
            if (photo != null) put("photo", photo)
        }

    fun frame(sid: String, seq: Long, rot: Int, mirror: Boolean, w: Int, h: Int, bytes: Int): JSONObject =
        JSONObject().put("t", FRAME).put("sid", sid).put("seq", seq).put("rot", ((rot % 360) + 360) % 360)
            .put("mirror", mirror).put("w", w).put("h", h).put("bytes", bytes)

    fun photo(sid: String, bytes: Int, name: String, parts: Int): JSONObject =
        JSONObject().put("t", PHOTO).put("sid", sid).put("bytes", bytes).put("name", name).put("parts", parts)

    fun shotFailed(sid: String, why: String): JSONObject =
        JSONObject().put("t", SHOT).put("sid", sid).put("ok", false).put("why", why)

    /** IMG_20261203_141502.jpg */
    fun photoName(t: LocalDateTime): String =
        "IMG_%04d%02d%02d_%02d%02d%02d.jpg".format(t.year, t.monthValue, t.dayOfMonth, t.hour, t.minute, t.second)

    /** JPEG quality and pacing of the preview / webcam stream. */
    data class StreamProfile(val jpegQuality: Int, val minIntervalMs: Long)

    fun profile(mode: Mode): StreamProfile =
        if (mode == Mode.Photo) StreamProfile(jpegQuality = 70, minIntervalMs = 66)   // ~15 fps
        else StreamProfile(jpegQuality = 85, minIntervalMs = 33)                         // up to 30 fps
}

/**
 * Decides which preview/webcam frames are worth encoding: at most one per [minIntervalMs] (with a little slack for
 * camera timing jitter), none while the link's outgoing queue holds more than [maxQueuedBytes], none while [paused]
 * (a full-resolution photo is being sent). Thread-safe enough for one analyzer thread + one photo thread.
 */
class FrameGate(private val minIntervalMs: Long, private val maxQueuedBytes: Long = MAX_QUEUED) {
    companion object {
        const val MAX_QUEUED = 1_500_000L
        const val SLACK_MS = 5L
    }

    @Volatile var paused = false
    private var last = -1L

    fun admit(nowMs: Long, queuedBytes: Long): Boolean {
        if (paused || queuedBytes > maxQueuedBytes) return false
        if (last >= 0 && nowMs - last < minIntervalMs - SLACK_MS) return false
        last = nowMs
        return true
    }
}

/**
 * A photo goes as camera.photo{.., parts} + that many binary frames of at most [PART_MAX] bytes (OkHttp's WebSocket
 * closes the link if its outgoing queue would pass 16 MiB, so one big frame can't carry a full-sensor JPEG).
 */
object PhotoParts {
    const val PART_MAX = 4 * 1024 * 1024
    const val PHOTO_MAX = 256 * 1024 * 1024

    /** (offset, length) of each part, in order; empty if [size] is 0 or over [PHOTO_MAX] (too large). */
    fun split(size: Int, part: Int = PART_MAX): List<Pair<Int, Int>> {
        require(part > 0)
        if (size <= 0 || size > PHOTO_MAX) return emptyList()
        return (0 until size step part).map { off -> off to minOf(part, size - off) }
    }
}

/**
 * Sends one photo: the header, then the JPEG read from [input] in parts of `buf.size` bytes through the one reused
 * [buf]. [room] is asked before the header and before each part (waits for queue space; reports a stall, the session
 * ending or the link going away). The [Outcome]'s `why` is what camera.shot reports; null = nothing to send.
 */
object PhotoSender {
    enum class Room { Go, Busy, Closed, Gone }

    enum class Outcome(val why: String?) {
        Sent(null), Busy("link_busy"), Closed("closed"), ReadFailed("read_failed"), TooLarge("too_large"),
        /** The link itself is gone: nothing can be sent. */
        Gone(null),
    }

    fun send(
        input: InputStream, size: Long, buf: ByteArray,
        room: () -> Room, header: (parts: Int) -> Boolean, part: (ByteArray, Int) -> Boolean,
    ): Outcome {
        if (size <= 0 || size > PhotoParts.PHOTO_MAX) return Outcome.TooLarge
        val parts = PhotoParts.split(size.toInt(), buf.size)
        when (room()) { Room.Go -> {}; Room.Busy -> return Outcome.Busy; Room.Closed -> return Outcome.Closed; Room.Gone -> return Outcome.Gone }
        if (!header(parts.size)) return Outcome.Gone
        for ((_, len) in parts) {
            when (room()) { Room.Go -> {}; Room.Busy -> return Outcome.Busy; Room.Closed -> return Outcome.Closed; Room.Gone -> return Outcome.Gone }
            if (!readFully(input, buf, len)) return Outcome.ReadFailed
            if (!part(buf, len)) return Outcome.Gone
        }
        return Outcome.Sent
    }

    private fun readFully(input: InputStream, buf: ByteArray, len: Int): Boolean = try {
        var got = 0
        while (got < len) {
            val n = input.read(buf, got, len - got)
            if (n < 0) break
            got += n
        }
        got == len
    } catch (_: IOException) { false }
}

/**
 * How the camera screen is brought up for a camera.open from the PC (like Continuity Camera: a dark or locked phone
 * wakes straight into the viewfinder, shown over the lock screen without unlocking it). Photo sessions only; a webcam
 * session never wakes the phone or shows over the lock screen.
 *
 * | situation                                   | action        | wake (if dark) | camera.state                  |
 * |---------------------------------------------|---------------|----------------|-------------------------------|
 * | a call ringing or active (any SIM / VoIP)   | notification  | no             | needs_tap in_call             |
 * | webcam and screen off or locked             | notification  | no             | needs_tap screen_off / locked |
 * | no "Display over other apps"                | notification  | yes            | needs_tap no_overlay          |
 * | otherwise (photo: screen off/locked too)    | start screen  | by the screen  | opening look_at_fold          |
 * | started screen not shown (resumed + lit) 2.5 s | notification | photo only    | needs_tap background          |
 *
 * A wake that the phone won't allow (no full-screen intent and the TURN_SCREEN_ON app-op denied) turns the reason
 * into "no_wake". On a locked phone ",locked" is appended to the needs_tap why: tapping the notification then needs
 * an unlock (SystemUI only skips the unlock for activities declared showWhenLocked in the manifest).
 */
object LaunchRules {
    enum class Action { Launch, Notify }

    /** [wake]: turn the screen on with the notification (full-screen intent or a short wake lock). */
    data class Plan(val action: Action, val wake: Boolean, val state: String, val why: String)

    data class Phone(
        val inCall: Boolean, val overlay: Boolean, val photo: Boolean,
        val locked: Boolean, val interactive: Boolean, val canWake: Boolean,
    )

    fun plan(p: Phone): Plan = when {
        p.inCall -> notify(p, "in_call", wantWake = false)
        !p.photo && p.locked -> notify(p, "locked", wantWake = false)
        !p.photo && !p.interactive -> notify(p, "screen_off", wantWake = false)
        !p.overlay -> notify(p, "no_overlay", wantWake = true)
        else -> Plan(Action.Launch, wake = false, CameraProtocol.OPENING, "look_at_fold")
    }

    /** The started screen was not shown (resumed with the screen on) in time: background start blocked. */
    fun fallback(p: Phone): Plan =
        if (p.inCall) notify(p, "in_call", wantWake = false) else notify(p, "background", wantWake = p.photo)

    private fun notify(p: Phone, reason: String, wantWake: Boolean): Plan {
        val needWake = wantWake && !p.interactive
        val base = if (needWake && !p.canWake) "no_wake" else reason
        val why = if (p.locked && base != "locked") "$base,locked" else base
        return Plan(Action.Notify, wake = needWake && p.canWake, CameraProtocol.NEEDS_TAP, why)
    }

    /**
     * A call is ringing or active: AudioManager mode RINGTONE(1), IN_CALL(2), IN_COMMUNICATION(3), CALL_SCREENING(4),
     * CALL_REDIRECT(5), COMMUNICATION_REDIRECT(6); or TelephonyManager call state RINGING(1)/OFFHOOK(2). A call state
     * that can't be read ([callState] null) counts as a call.
     */
    fun inCall(audioMode: Int, callState: Int?): Boolean = audioMode in 1..6 || callState == null || callState != 0
}

/** Photo mode over the lock screen: end the session after [limitMs] locked without a shot (the screen isn't kept on). */
class LockIdle(private val limitMs: Long = 60_000) {
    private var lockedSince = -1L

    /** [lastShotMs]: elapsed-realtime of the last shot, or -1. */
    fun expired(nowMs: Long, locked: Boolean, lastShotMs: Long): Boolean {
        if (!locked) { lockedSince = -1; return false }
        if (lockedSince < 0) lockedSince = nowMs
        return nowMs - maxOf(lockedSince, lastShotMs) >= limitMs
    }
}

/**
 * Paces the photo send: go while the link's outgoing queue is under [maxQueued]; give up once it has stayed full
 * for [stallMs] in a row.
 */
class SendPacer(private val maxQueued: Long = 8L * 1024 * 1024, private val stallMs: Long = 20_000) {
    enum class Step { Go, Wait, GiveUp }

    private var waitingSince = -1L

    fun step(nowMs: Long, queuedBytes: Long): Step {
        if (queuedBytes < maxQueued) { waitingSince = -1; return Step.Go }
        if (waitingSince < 0) waitingSince = nowMs
        return if (nowMs - waitingSince >= stallMs) Step.GiveUp else Step.Wait
    }
}

/** Rotation and pixel helpers for the camera (no Android classes). */
object CameraMath {
    /** Surface.ROTATION_0..3 as plain ints. */
    private const val HYSTERESIS = 10

    /**
     * Surface rotation (0..3) for an OrientationEventListener angle (clockwise degrees from natural, -1 = unknown),
     * as in the CameraX docs (45..134 -> 3, 135..224 -> 2, 225..314 -> 1, else 0), but staying on [current] until
     * the angle is more than 10 degrees past the 45-degree boundary, so it does not flicker.
     */
    fun rotationFor(degrees: Int, current: Int): Int {
        if (degrees < 0) return current
        val d = degrees % 360
        val centre = (360 - current * 90) % 360
        var diff = Math.abs(d - centre)
        if (diff > 180) diff = 360 - diff
        if (diff <= 45 + HYSTERESIS) return current
        return when (d) {
            in 45..134 -> 3
            in 135..224 -> 2
            in 225..314 -> 1
            else -> 0
        }
    }

    /**
     * Copies a YUV_420_888 image (any row/pixel strides) into [out] as NV21: the Y plane (width*height), then V,U
     * interleaved at half resolution. [width] and [height] must be even. Buffers are read with absolute indexes from
     * their current position; their positions are not changed.
     */
    fun yuv420ToNv21(
        width: Int, height: Int,
        y: ByteBuffer, yRowStride: Int, yPixelStride: Int,
        u: ByteBuffer, uRowStride: Int, uPixelStride: Int,
        v: ByteBuffer, vRowStride: Int, vPixelStride: Int,
        out: ByteArray,
    ) {
        require(width > 0 && height > 0 && width % 2 == 0 && height % 2 == 0) { "bad size ${width}x$height" }
        require(out.size >= width * height * 3 / 2) { "output too small" }
        val y0 = y.position()
        if (yPixelStride == 1) {
            val yd = y.duplicate()
            for (row in 0 until height) {
                yd.position(y0 + row * yRowStride)
                yd.get(out, row * width, width)
            }
        } else {
            var o = 0
            for (row in 0 until height) {
                val base = y0 + row * yRowStride
                for (col in 0 until width) out[o++] = y.get(base + col * yPixelStride)
            }
        }
        val u0 = u.position()
        val v0 = v.position()
        var o = width * height
        if (uPixelStride == 2 && vPixelStride == 2 && uRowStride == vRowStride && looksInterleaved(width, height, u, v, uRowStride)) {
            // V,U already interleaved (V buffer = U buffer - 1 byte, the usual Android layout): copy whole rows
            val vd = v.duplicate()
            for (row in 0 until height / 2) {
                vd.position(v0 + row * vRowStride)
                vd.get(out, o, width - 1)
                out[o + width - 1] = u.get(u0 + row * uRowStride + width - 2)   // the last U is past the V buffer's end
                o += width
            }
            return
        }
        for (row in 0 until height / 2) {
            val ub = u0 + row * uRowStride
            val vb = v0 + row * vRowStride
            for (col in 0 until width / 2) {
                out[o++] = v.get(vb + col * vPixelStride)
                out[o++] = u.get(ub + col * uPixelStride)
            }
        }
    }

    /**
     * Whether V[k+1] == U[k] over the chroma area, probed at a few rows and columns. When it holds, the bulk row copy
     * gives the same bytes as the per-byte loop; with pixel stride 2 it means the planes share memory as V,U,V,U...
     */
    private fun looksInterleaved(width: Int, height: Int, u: ByteBuffer, v: ByteBuffer, rowStride: Int): Boolean {
        val u0 = u.position()
        val v0 = v.position()
        val rows = height / 2
        val lastPair = width - 2   // offset of the last U/V sample in a row
        if (v.limit() - v0 < (rows - 1) * rowStride + lastPair + 1) return false
        if (u.limit() - u0 < (rows - 1) * rowStride + lastPair + 1) return false
        for (row in intArrayOf(0, rows / 2, rows - 1)) {
            for (col in intArrayOf(0, (width / 4) * 2, lastPair)) {
                val k = row * rowStride + col
                if (row == rows - 1 && col == lastPair) continue   // V[k+1] is past the V buffer there
                if (v.get(v0 + k + 1) != u.get(u0 + k)) return false
            }
        }
        return true
    }
}
