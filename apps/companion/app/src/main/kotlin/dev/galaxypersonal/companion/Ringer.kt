package dev.galaxypersonal.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.MediaPlayer
import android.media.RingtoneManager
import android.os.Handler
import android.os.Looper
import android.os.VibrationEffect
import android.os.VibratorManager
import org.json.JSONObject

/**
 * "Play Sound on Fold" from the PC: the alarm sound at full alarm volume (plays in silent mode), vibration, and a
 * notification to stop it. Stops by itself after 60 s. The alarm volume is put back afterwards.
 */
object Ringer {
    private const val CH_RING = "ring"
    private const val NOTE_ID = 2
    private const val MAX_MS = 60_000L
    private var player: MediaPlayer? = null
    private var savedVolume = -1
    private val main = Handler(Looper.getMainLooper())
    private val timeout = Runnable { appContext?.let { stop(it) } }
    private var appContext: Context? = null

    fun start(c: Context) { main.post { startNow(c) } }

    private fun startNow(c: Context) {
        if (player != null) return
        val ctx = c.applicationContext; appContext = ctx
        val am = ctx.getSystemService(AudioManager::class.java)
        runCatching {
            savedVolume = am.getStreamVolume(AudioManager.STREAM_ALARM)
            am.setStreamVolume(AudioManager.STREAM_ALARM, am.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0)
        }
        val uri = RingtoneManager.getActualDefaultRingtoneUri(ctx, RingtoneManager.TYPE_ALARM)
            ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
        player = runCatching {
            MediaPlayer().apply {
                setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build())
                setDataSource(ctx, uri)
                isLooping = true
                prepare(); start()
            }
        }.getOrNull()
        ctx.getSystemService(VibratorManager::class.java)?.defaultVibrator
            ?.vibrate(VibrationEffect.createWaveform(longArrayOf(0, 600, 400), 0))

        val nm = ctx.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_RING, "Play Sound from PC", NotificationManager.IMPORTANCE_HIGH))
        val stopIntent = PendingIntent.getBroadcast(ctx, 0, Intent(ctx, RingStopReceiver::class.java), PendingIntent.FLAG_IMMUTABLE)
        nm.notify(NOTE_ID, Notification.Builder(ctx, CH_RING)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Playing sound from your PC")
            .setContentText("Tap to stop")
            .setContentIntent(stopIntent)
            .setDeleteIntent(stopIntent)
            .addAction(Notification.Action.Builder(null, "Stop", stopIntent).build())
            .setCategory(Notification.CATEGORY_ALARM)
            .build())
        main.postDelayed(timeout, MAX_MS)
        LinkService.send(JSONObject().put("t", "ring.state").put("on", true))
    }

    fun stop(c: Context) { main.post { stopNow(c) } }

    private fun stopNow(c: Context) {
        val ctx = c.applicationContext
        main.removeCallbacks(timeout)
        val was = player != null
        player?.runCatching { stop(); release() }
        player = null
        ctx.getSystemService(VibratorManager::class.java)?.defaultVibrator?.cancel()
        if (savedVolume >= 0) {
            runCatching { ctx.getSystemService(AudioManager::class.java).setStreamVolume(AudioManager.STREAM_ALARM, savedVolume, 0) }
            savedVolume = -1
        }
        ctx.getSystemService(NotificationManager::class.java).cancel(NOTE_ID)
        if (was) LinkService.send(JSONObject().put("t", "ring.state").put("on", false))
    }
}

class RingStopReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) = Ringer.stop(c)
}
