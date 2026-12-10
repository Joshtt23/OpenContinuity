package dev.galaxypersonal.companion

import android.Manifest
import android.app.KeyguardManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.KeyEvent
import android.view.ViewGroup
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.view.PreviewView
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import dev.galaxypersonal.companion.CameraProtocol.Mode
import kotlinx.coroutines.launch

/**
 * The camera screen the PC opens (Take Photo or webcam). Black, live preview, big white shutter, flip, close; no
 * effects or rotate controls. Not recreated on fold/unfold or rotation (configChanges), works on both screens.
 * Closing it (X, Stop, Back) ends the session; the session ending elsewhere (PC closed, link lost) closes it.
 *
 * Lock screen (Continuity Camera style): this screen exists only for a session the paired PC opened over the
 * authenticated link (camera.open); without one (or for another sid) it finishes at once. For a PHOTO session it turns
 * the screen on and shows over the keyguard WITHOUT dismissing it (runtime setShowWhenLocked, never in the manifest;
 * no requestDismissKeyguard). Over the keyguard it offers only the viewfinder, shutter, flip and close; nothing here
 * starts another screen or app, no permission prompt is shown there, the screen is never kept on, and a minute
 * without a shot ends the session (closed, why locked_idle). Closing it returns to the lock screen. The photo goes only
 * to the PC that asked for it. Webcam sessions never show over the keyguard.
 */
class CameraActivity : ComponentActivity() {

    private lateinit var previewView: PreviewView
    private var shownSid: String? = null
    private var endedElsewhere = false
    private var asking = false
    private var mode = Mode.Photo
    private var lockedNow by mutableStateOf(false)
    private var grantedNow by mutableStateOf(false)
    private val idle = LockIdle()
    private val ticker = Handler(Looper.getMainLooper())
    private val tick = object : Runnable {
        override fun run() {
            refreshLock()
            if (mode == Mode.Photo && idle.expired(SystemClock.elapsedRealtime(), lockedNow, CameraSession.lastShotMs)) {
                CameraSession.endLockedIdle(shownSid); return
            }
            ticker.postDelayed(this, 5_000)
        }
    }
    /** Screen off/on and unlock: re-evaluate keep-screen-on and the permission prompt (the keyguard-state listener
     *  API needs a signature permission). */
    private val screen = object : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) { refreshLock(); if (i.action == Intent.ACTION_USER_PRESENT) checkPermission() }
    }

    private val askCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
        asking = false
        grantedNow = ok
        if (ok) CameraSession.permissionGranted() else { CameraSession.permissionDenied(shownSid); endedElsewhere = true; finish() }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val first = CameraSession.info.value
        val wanted = intent?.getStringExtra(CameraFeature.EXTRA_SID)
        // no session, or a stale notification/start for another session: nothing to show
        if (first == null || (wanted != null && wanted != first.sid)) { endedElsewhere = true; finish(); return }
        shownSid = first.sid
        applyMode(first.mode)
        grantedNow = checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
        enableEdgeToEdge()
        previewView = PreviewView(this).apply {
            implementationMode = PreviewView.ImplementationMode.COMPATIBLE   // TextureView: smooth across fold/unfold
            scaleType = PreviewView.ScaleType.FIT_CENTER
        }
        CameraSession.activityCreated()
        lifecycleScope.launch {
            CameraSession.info.collect { i ->
                if (i == null) { if (!isFinishing) { endedElsewhere = true; finish() } }
                else { shownSid = i.sid; applyMode(i.mode); refreshLock() }
            }
        }
        setContent {
            MaterialTheme(colorScheme = darkColorScheme()) {
                val info by CameraSession.info.collectAsStateWithLifecycle()
                info?.let { CameraScreen(it) }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        val wanted = intent.getStringExtra(CameraFeature.EXTRA_SID)
        if (wanted == null || wanted == CameraSession.info.value?.sid) CameraSession.activityCreated()
    }

    override fun onStart() {
        super.onStart()
        if (!::previewView.isInitialized) return
        display?.let { CameraSession.displayRotation(it.rotation) }
        CameraSession.activityStarted(this, previewView.surfaceProvider)
        registerReceiver(screen, IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_OFF); addAction(Intent.ACTION_SCREEN_ON); addAction(Intent.ACTION_USER_PRESENT)
        })
        refreshLock()
        ticker.post(tick)
    }

    override fun onResume() {
        super.onResume()
        if (!::previewView.isInitialized) return
        refreshLock()
        checkPermission()
        CameraSession.activityResumed(this)
    }

    override fun onPause() {
        if (::previewView.isInitialized) CameraSession.activityPaused()
        super.onPause()
    }

    override fun onStop() {
        if (::previewView.isInitialized) {
            ticker.removeCallbacks(tick)
            runCatching { unregisterReceiver(screen) }
            CameraSession.activityStopped(this, isFinishing)
        }
        super.onStop()
    }

    /** Wake + show over the keyguard for photo sessions only (a webcam never shows over the lock screen). */
    private fun applyMode(m: Mode) {
        mode = m
        setShowWhenLocked(m == Mode.Photo)
        setTurnScreenOn(m == Mode.Photo)
    }

    /** Never keep the screen on while locked (photo mode keeps it on only when unlocked). */
    private fun refreshLock() {
        lockedNow = getSystemService(KeyguardManager::class.java).isKeyguardLocked
        keepScreenOn(mode == Mode.Photo && !lockedNow)
    }

    /** The CAMERA prompt only when unlocked; locked -> camera.state denied why=locked and "Unlock to allow...". */
    private fun checkPermission() {
        grantedNow = checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
        if (grantedNow) { CameraSession.permissionGranted(); return }
        if (lockedNow) { CameraSession.permissionNeedsUnlock(shownSid); return }
        if (!asking) { asking = true; askCamera.launch(Manifest.permission.CAMERA) }
    }

    override fun onDestroy() {
        if (isFinishing && !endedElsewhere) CameraSession.closeFromPhone(shownSid)
        super.onDestroy()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        display?.let { CameraSession.displayRotation(it.rotation) }
    }

    /** Volume keys take a photo, as in the iPhone Camera app. */
    override fun onKeyDown(keyCode: Int, event: KeyEvent): Boolean {
        val photo = CameraSession.info.value?.mode == Mode.Photo
        if (photo && (keyCode == KeyEvent.KEYCODE_VOLUME_UP || keyCode == KeyEvent.KEYCODE_VOLUME_DOWN)) {
            if (event.repeatCount == 0) CameraSession.shootFromPhone()
            return true
        }
        return super.onKeyDown(keyCode, event)
    }

    private fun keepScreenOn(on: Boolean) =
        if (on) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

    private fun close() {
        CameraSession.closeFromPhone(shownSid)
        endedElsewhere = true
        finish()
    }

    @Composable
    private fun CameraScreen(info: CameraSession.Info) {
        val status = when {
            !grantedNow && lockedNow -> "Unlock to allow camera access."
            !grantedNow -> "Allow camera access to continue."
            info.message != null -> info.message
            !info.ready -> "Starting camera…"
            else -> null
        }
        Box(Modifier.fillMaxSize().background(Color.Black)) {
            if (info.mode == Mode.Photo) PhotoScreen(info, status) else WebcamScreen(info, status)
        }
    }

    @Composable
    private fun CameraPreview(modifier: Modifier) {
        AndroidView(factory = { (previewView.parent as? ViewGroup)?.removeView(previewView); previewView }, modifier = modifier)
    }

    @Composable
    private fun PhotoScreen(info: CameraSession.Info, status: String?) {
        var shots by remember { mutableIntStateOf(0) }
        val flash = remember { Animatable(0f) }
        LaunchedEffect(shots) {
            if (shots > 0) { flash.snapTo(1f); flash.animateTo(0f, tween(180)) }
        }
        val shoot = { if (info.ready && !info.busy) { shots++; CameraSession.shootFromPhone() } }
        BoxWithConstraints(Modifier.fillMaxSize()) {
            val landscape = maxWidth > maxHeight
            CameraPreview(Modifier.fillMaxSize())
            Box(Modifier.fillMaxSize().alpha(flash.value).background(Color.Black))
            Box(Modifier.fillMaxSize().safeDrawingPadding()) {
                RoundIcon(Modifier.align(Alignment.TopStart).padding(12.dp), "Close", onClick = { close() }) { CloseGlyph() }
                if (status != null) StatusPill(status, Modifier.align(Alignment.TopCenter).padding(top = 18.dp))
                if (landscape) {
                    Column(Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(120.dp),
                        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.SpaceEvenly) {
                        Spacer(Modifier.size(52.dp))
                        Shutter(enabled = info.ready && !info.busy, onClick = shoot)
                        RoundIcon(Modifier, "Switch camera", onClick = { CameraSession.flipFromPhone() }) { FlipGlyph() }
                    }
                } else {
                    Row(Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(140.dp),
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.SpaceEvenly) {
                        Spacer(Modifier.size(52.dp))
                        Shutter(enabled = info.ready && !info.busy, onClick = shoot)
                        RoundIcon(Modifier, "Switch camera", onClick = { CameraSession.flipFromPhone() }) { FlipGlyph() }
                    }
                }
            }
        }
    }

    @Composable
    private fun WebcamScreen(info: CameraSession.Info, status: String?) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(16.dp)) {
            Box(Modifier.weight(1f).fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(Color(0xFF111111))) {
                CameraPreview(Modifier.fillMaxSize())
                if (status != null) StatusPill(status, Modifier.align(Alignment.TopCenter).padding(top = 12.dp))
            }
            Text("Fold is being used as a webcam on ${info.pc}", color = Color.White,
                style = MaterialTheme.typography.titleLarge, textAlign = TextAlign.Center)
            Text("You can leave this screen or turn the screen off; the camera stays on until you stop it.",
                color = Color(0xFFAAAAAA), style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
            Row(Modifier.widthIn(max = 420.dp).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedButton(onClick = { CameraSession.flipFromPhone() }, modifier = Modifier.weight(1f)) { Text("Flip", color = Color.White) }
                Button(onClick = { close() }, modifier = Modifier.weight(1f),
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFFF453A), contentColor = Color.White)) { Text("Stop") }
            }
        }
    }

    @Composable
    private fun StatusPill(text: String, modifier: Modifier) {
        Text(text, color = Color.White, style = MaterialTheme.typography.bodyMedium,
            modifier = modifier.clip(RoundedCornerShape(50)).background(Color(0x99000000)).padding(horizontal = 14.dp, vertical = 6.dp))
    }

    @Composable
    private fun Shutter(enabled: Boolean, onClick: () -> Unit) {
        Box(Modifier.size(78.dp).semantics { contentDescription = "Take photo" }
            .border(4.dp, Color.White, CircleShape).padding(8.dp)
            .clip(CircleShape).background(if (enabled) Color.White else Color(0x80FFFFFF))
            .clickable(enabled = enabled, onClick = onClick))
    }

    @Composable
    private fun RoundIcon(modifier: Modifier, label: String, onClick: () -> Unit, glyph: @Composable () -> Unit) {
        Box(modifier.size(52.dp).clip(CircleShape).background(Color(0x40FFFFFF))
            .semantics { contentDescription = label }.clickable(onClick = onClick), contentAlignment = Alignment.Center) { glyph() }
    }

    @Composable
    private fun CloseGlyph() {
        Canvas(Modifier.size(18.dp)) {
            val w = 2.5.dp.toPx()
            drawLine(Color.White, Offset(0f, 0f), Offset(size.width, size.height), w, StrokeCap.Round)
            drawLine(Color.White, Offset(size.width, 0f), Offset(0f, size.height), w, StrokeCap.Round)
        }
    }

    /** Two curved arrows, like the iPhone's switch-camera button. */
    @Composable
    private fun FlipGlyph() {
        Canvas(Modifier.size(24.dp)) {
            val w = 2.2.dp.toPx()
            val r = size.minDimension / 2 - w
            val tl = Offset(center.x - r, center.y - r)
            val sz = Size(r * 2, r * 2)
            drawArc(Color.White, 200f, 140f, false, tl, sz, style = Stroke(w, cap = StrokeCap.Round))
            drawArc(Color.White, 20f, 140f, false, tl, sz, style = Stroke(w, cap = StrokeCap.Round))
            val head = 5.dp.toPx()
            // arrow heads at the end of each arc (angles 340 and 160 degrees)
            for (deg in listOf(340.0, 160.0)) {
                val a = Math.toRadians(deg)
                val p = Offset(center.x + r * Math.cos(a).toFloat(), center.y + r * Math.sin(a).toFloat())
                val t = a + Math.PI / 2   // tangent direction (clockwise)
                val back1 = Offset(p.x - head * Math.cos(t - 0.5).toFloat(), p.y - head * Math.sin(t - 0.5).toFloat())
                val back2 = Offset(p.x - head * Math.cos(t + 0.5).toFloat(), p.y - head * Math.sin(t + 0.5).toFloat())
                drawLine(Color.White, p, back1, w, StrokeCap.Round)
                drawLine(Color.White, p, back2, w, StrokeCap.Round)
            }
        }
    }
}
