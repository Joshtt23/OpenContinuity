package dev.galaxypersonal.companion

import android.app.Activity
import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.util.Log
import android.widget.Toast
import org.json.JSONObject

/**
 * "Fold Display" (see [DisplayProtocol]): the PC's control panel toggle asks the phone to open Artemis straight into
 * the Apollo "Desktop" stream, so the inner screen becomes a PC monitor. The PC ends the stream itself (Apollo's
 * local API); the phone only starts it.
 *
 * Launch: an explicit intent to Artemis's exported ShortcutTrampoline (the same entry its pinned shortcuts use),
 * started from the service; "Display over other apps" is what lets a background start through (Experimental on
 * Android 16: a blocked start is silent, see the research note). During a call nothing happens; on a dark or locked
 * phone, or without the overlay grant, a notification asks for a tap. The tap opens [DisplayTapActivity] (ours, not
 * exported), which needs the unlock (Artemis is never shown over the lock screen) and checks for a call again before
 * starting Artemis.
 */
object DisplayFeature : Feature {
    private const val TAG = "CompanionDisplay"
    private const val CH_DISPLAY = "display"
    private const val NOTE_ID = 3700
    private const val NOTE_TIMEOUT_MS = 85_000L   // under the PC's 90 s start timeout

    override val types = DisplayProtocol.types

    /** The start a pending tap notification is for (memory only; null after cancel or process death). */
    @Volatile var pending: DisplayProtocol.Start? = null
        private set

    override fun onMessage(c: Context, m: JSONObject) {
        when (val cmd = DisplayProtocol.parse(m)) {
            null -> {
                Log.i(TAG, "ignored ${m.optString("t")}: bad fields")
                if (m.optString("t") == "display.start") LinkService.send(DisplayProtocol.state(DisplayProtocol.FAILED, "bad_request"))
            }
            DisplayProtocol.Cancel -> cancelNote(c)
            is DisplayProtocol.Start -> start(c, cmd)
        }
    }

    private fun start(c: Context, s: DisplayProtocol.Start) {
        val intent = artemis(s)
        val plan = DisplayProtocol.plan(phone(c, intent))
        Log.i(TAG, "display.start: ${plan.action} ${plan.why}")
        when (plan.action) {
            DisplayProtocol.Action.Fail -> LinkService.send(DisplayProtocol.state(plan.state, plan.why))
            DisplayProtocol.Action.Notify -> notifyTap(c, s, plan.why)
            DisplayProtocol.Action.Launch -> {
                try {
                    c.startActivity(intent)
                    cancelNote(c)
                    LinkService.send(DisplayProtocol.state(plan.state, plan.why))
                } catch (e: Exception) {
                    Log.w(TAG, "start Artemis: ${e.javaClass.simpleName}")
                    notifyTap(c, s, "background")
                }
            }
        }
    }

    fun artemis(s: DisplayProtocol.Start): Intent = DisplayProtocol.launch(s).let { l ->
        Intent(Intent.ACTION_MAIN)
            .setComponent(ComponentName(l.pkg, l.cls))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            .apply { l.extras.forEach { (k, v) -> putExtra(k, v) } }
    }

    private fun phone(c: Context, intent: Intent) = DisplayProtocol.Phone(
        installed = installed(c, intent),
        inCall = CameraFeature.inCall(c),
        locked = c.getSystemService(KeyguardManager::class.java).isKeyguardLocked,
        interactive = c.getSystemService(PowerManager::class.java).isInteractive,
        overlay = android.provider.Settings.canDrawOverlays(c))

    /** Artemis present (package visibility: <queries> in the manifest) and its trampoline still exported. */
    private fun installed(c: Context, intent: Intent): Boolean = runCatching {
        val info = if (Build.VERSION.SDK_INT >= 33) c.packageManager.resolveActivity(intent, PackageManager.ResolveInfoFlags.of(0))
                   else @Suppress("DEPRECATION") c.packageManager.resolveActivity(intent, 0)
        info?.activityInfo?.exported == true
    }.getOrDefault(false)

    private fun notifyTap(c: Context, s: DisplayProtocol.Start, why: String) {
        pending = s
        val nm = c.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_DISPLAY, "Fold Display requests from PC", NotificationManager.IMPORTANCE_HIGH)
            .apply { description = "The PC asks to use the inner screen as a monitor" })
        val pc = HandoffFeature.pcName() ?: "Your PC"
        val tap = Intent(c, DisplayTapActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        nm.notify(NOTE_ID, Notification.Builder(c, CH_DISPLAY)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("$pc wants to use the Fold as a display")
            .setContentText("Unlock and tap to start the stream in Artemis")
            .setContentIntent(PendingIntent.getActivity(c, NOTE_ID, tap, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            .setAutoCancel(true)
            .setTimeoutAfter(NOTE_TIMEOUT_MS)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .build())
        val sent = if (nm.areNotificationsEnabled() && nm.getNotificationChannel(CH_DISPLAY)?.importance != NotificationManager.IMPORTANCE_NONE)
            why else "notifications_off"
        LinkService.send(DisplayProtocol.state(DisplayProtocol.NEEDS_TAP, sent))
    }

    /** The tap: take the pending start once (null if cancelled or expired). */
    fun takePending(): DisplayProtocol.Start? = pending.also { pending = null }

    private fun cancelNote(c: Context) {
        pending = null
        c.getSystemService(NotificationManager::class.java).cancel(NOTE_ID)
    }
}

/**
 * The tap on the Fold Display notification (not exported, no UI). Runs after the unlock, in the foreground, so it may
 * start Artemis; refuses during a call (the call may have started after the notification was posted).
 */
class DisplayTapActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val s = DisplayFeature.takePending()
        when {
            s == null -> Toast.makeText(this, "That display request has expired", Toast.LENGTH_SHORT).show()
            CameraFeature.inCall(this) -> {
                Toast.makeText(this, "Not during a call", Toast.LENGTH_SHORT).show()
                LinkService.send(DisplayProtocol.state(DisplayProtocol.FAILED, "in_call"))
            }
            else -> try {
                startActivity(DisplayFeature.artemis(s))
                LinkService.send(DisplayProtocol.state(DisplayProtocol.STARTING, "tapped"))
            } catch (e: Exception) {
                Log.w("CompanionDisplay", "start Artemis after tap: ${e.javaClass.simpleName}")
                LinkService.send(DisplayProtocol.state(DisplayProtocol.FAILED, "not_installed"))
            }
        }
        finish()
    }
}
