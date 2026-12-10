package dev.galaxypersonal.companion

import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.annotation.SuppressLint
import android.app.AppOpsManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.AudioManager
import android.os.Build
import android.os.PowerManager
import android.os.Process
import android.telephony.TelephonyManager
import android.os.Handler
import android.os.Looper
import android.util.Log
import org.json.JSONObject

/**
 * camera.* (see [CameraProtocol]): the PC opens the camera for Take Photo or as a webcam. Messages arrive on the link
 * thread and are handed to [CameraSession] on the main thread. Also owns how the camera screen is brought up (see
 * [LaunchRules]): started directly from the service (the "Display over other apps" grant allows background starts);
 * for a photo session the screen turns itself on and shows over the lock screen without unlocking (CameraActivity).
 * During a call (ringing too), for a webcam on a dark/locked phone, without the overlay grant, or if the started
 * screen isn't shown within 2.5 s: a high-priority notification (photo: also wakes the screen) and needs_tap.
 */
object CameraFeature : Feature {
    private const val TAG = "CompanionCamera"
    private const val CH_CAMERA = "camera"
    private const val NOTE_ID = 3
    private const val LAUNCH_TIMEOUT_MS = 2_500L
    private const val WAKE_MS = 5_000L

    override val types = CameraProtocol.types
    private val main = Handler(Looper.getMainLooper())

    override fun onMessage(c: Context, m: JSONObject) {
        val cmd = CameraProtocol.parse(m)
        if (cmd == null) { Log.i(TAG, "ignored ${m.optString("t")}: bad fields"); return }
        val app = c.applicationContext
        main.post { CameraSession.handle(app, cmd) }
    }

    override fun onDisconnected(c: Context) {
        main.post { CameraSession.end(notifyPc = false) }
    }

    fun send(m: JSONObject): Boolean = LinkService.send(m)

    /** Header + its binary frame, never split by another message. Any thread. */
    fun sendWithBinary(header: JSONObject, data: ByteArray): Boolean = LinkService.sendWithBinary(header, data)

    /**
     * Brings up [CameraActivity] for session [sid] (see [LaunchRules]). Main thread. If the activity has not been
     * shown (resumed with the screen on) within 2.5 s, falls back to the notification.
     */
    fun launch(c: Context, sid: String, pc: String, facing: CameraProtocol.Facing, mode: CameraProtocol.Mode) {
        val plan = LaunchRules.plan(phone(c, mode))
        if (plan.action == LaunchRules.Action.Notify) { notifyTap(c, sid, pc, plan); return }
        try {
            c.startActivity(screenIntent(c, sid))
        } catch (e: Exception) {
            Log.w(TAG, "start camera screen: ${e.message}")
            notifyTap(c, sid, pc, LaunchRules.fallback(phone(c, mode))); return
        }
        Log.i(TAG, "camera screen started: ${phone(c, mode)}")
        send(CameraProtocol.state(sid, plan.state, facing, plan.why))
        main.postDelayed({
            if (CameraSession.waitingForActivity(sid)) notifyTap(c, sid, pc, LaunchRules.fallback(phone(c, mode)))
        }, LAUNCH_TIMEOUT_MS)
    }

    const val EXTRA_SID = "dev.galaxypersonal.companion.camera.SID"

    private fun screenIntent(c: Context, sid: String) =
        Intent(c, CameraActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra(EXTRA_SID, sid)

    private fun phone(c: Context, mode: CameraProtocol.Mode) = LaunchRules.Phone(
        inCall = inCall(c),
        overlay = android.provider.Settings.canDrawOverlays(c),
        photo = mode == CameraProtocol.Mode.Photo,
        locked = c.getSystemService(KeyguardManager::class.java).isKeyguardLocked,
        interactive = c.getSystemService(PowerManager::class.java).isInteractive,
        canWake = fullScreenAllowed(c) || turnScreenOnAllowed(c))

    /** Ringing or active call, cellular (any SIM) or VoIP; unreadable call state counts as a call. */
    @Suppress("DEPRECATION")   // getCallState: device-wide (all SIMs)
    @SuppressLint("MissingPermission")   // READ_PHONE_STATE is declared; SecurityException -> null -> in call
    internal fun inCall(c: Context): Boolean = LaunchRules.inCall(
        c.getSystemService(AudioManager::class.java).mode,
        runCatching { c.getSystemService(TelephonyManager::class.java).callState }
            .onFailure { Log.w(TAG, "call state unreadable (${it.javaClass.simpleName}): treated as in a call") }
            .getOrNull())

    private fun fullScreenAllowed(c: Context) =
        Build.VERSION.SDK_INT < 34 || c.getSystemService(NotificationManager::class.java).canUseFullScreenIntent()

    /** The Android 14+ TURN_SCREEN_ON app-op that ACQUIRE_CAUSES_WAKEUP wake locks need. Unknown op: allowed. */
    @Suppress("DEPRECATION")   // unsafeCheckOpNoThrow: deprecated on API 37, still the no-throw string-op check
    private fun turnScreenOnAllowed(c: Context): Boolean {
        if (Build.VERSION.SDK_INT < 34) return true
        val op = runCatching {
            c.getSystemService(AppOpsManager::class.java).unsafeCheckOpNoThrow("android:turn_screen_on", Process.myUid(), c.packageName)
        }.getOrElse { return true }
        val ok = when (op) {
            AppOpsManager.MODE_ALLOWED -> true
            AppOpsManager.MODE_DEFAULT -> c.checkSelfPermission("android.permission.TURN_SCREEN_ON") == PackageManager.PERMISSION_GRANTED
            else -> false
        }
        if (!ok) Log.w(TAG, "TURN_SCREEN_ON app-op denied (mode $op): the screen can't be woken by a wake lock")
        return ok
    }

    /**
     * The tap path: a high-priority notification whose tap opens the camera screen. On a locked phone the tap asks
     * for an unlock first (SystemUI skips it only for activities declared showWhenLocked in the manifest, which this
     * one deliberately isn't). With [LaunchRules.Plan.wake] the screen is turned on: by a full-screen intent if this
     * app may use one (Android 14+: canUseFullScreenIntent; it then opens the camera over the lock screen directly),
     * else by a 5 s screen wake lock (needs the TURN_SCREEN_ON app-op; without either the why is "no_wake").
     */
    private fun notifyTap(c: Context, sid: String, pc: String, plan: LaunchRules.Plan) {
        val nm = c.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_CAMERA, "Camera requests from PC", NotificationManager.IMPORTANCE_HIGH))
        val open = PendingIntent.getActivity(c, NOTE_ID, screenIntent(c, sid),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val fullScreen = plan.wake && fullScreenAllowed(c)
        val b = Notification.Builder(c, CH_CAMERA)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("$pc wants to use the camera")
            .setContentText("Tap to open the camera")
            .setContentIntent(open)
            .setAutoCancel(true)
            .setTimeoutAfter(120_000)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setPublicVersion(Notification.Builder(c, CH_CAMERA)
                .setSmallIcon(R.drawable.ic_stat_link)
                .setContentTitle("Your PC wants to use the camera")
                .setContentText("Unlock and tap to open the camera")
                .build())
        if (fullScreen) b.setFullScreenIntent(open, true)
        nm.notify(NOTE_ID, b.build())
        if (plan.wake && !fullScreen) wakeScreen(c)
        Log.i(TAG, "needs_tap ${plan.why}: wake=${plan.wake} fullScreenIntent=$fullScreen")
        val why = if (nm.areNotificationsEnabled() && nm.getNotificationChannel(CH_CAMERA)?.importance != NotificationManager.IMPORTANCE_NONE)
            plan.why else "notifications_off"
        send(CameraProtocol.state(sid, CameraProtocol.NEEDS_TAP, why = why))
    }

    /** Turns the screen on for a few seconds so the heads-up notification is seen (deprecated API, still honoured). */
    @Suppress("DEPRECATION")
    private fun wakeScreen(c: Context) {
        if (c.getSystemService(PowerManager::class.java).isInteractive) return
        runCatching {
            c.getSystemService(PowerManager::class.java)
                .newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK or PowerManager.ACQUIRE_CAUSES_WAKEUP, "Companion:camera-request")
                .acquire(WAKE_MS)
        }.onFailure { Log.w(TAG, "wake screen: ${it.message}") }
    }

    fun cancelTapNote(c: Context) = c.getSystemService(NotificationManager::class.java).cancel(NOTE_ID)
}

/** Stop on the "Camera in use by <PC>" notification (webcam): ends the session. */
class CameraStopReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) = CameraSession.end(notifyPc = true)
}
