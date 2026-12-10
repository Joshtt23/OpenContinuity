package dev.galaxypersonal.companion

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.IBinder
import android.util.Log
import android.widget.Toast
import androidx.core.content.IntentCompat
import org.json.JSONObject

/**
 * Item H "DIY Handoff".
 *  PC -> phone  handoff.url{url, title?} (http/https only): always a heads-up notification "Continue from <PC>" that
 *               opens the link (it times out after a minute). With "Display over other apps" granted the app also
 *               tries to open it at once (Experimental: Android drops a blocked background start silently, so the
 *               notification stays as the fallback).
 *  phone -> PC  share sheet "Continue on PC" ([ContinueOnPcActivity]): a link -> handoff.url, other text ->
 *               handoff.text (<= 512 KB), files -> the transfer engine (purpose "handoff") via [HandoffService].
 */
object HandoffFeature : Feature {
    private const val TAG = "CompanionHandoff"
    private const val CH_HANDOFF = "handoff"
    private const val NOTE_ID = 1600

    override val types = setOf("handoff.url")

    override fun onMessage(c: Context, m: JSONObject) {
        val url = ShareText.httpUrl(m.optString("url")) ?: run { Log.w(TAG, "refused a non-http(s) link"); return }
        val title = m.optString("title").replace(Regex("\\s+"), " ").trim().take(200)
        val view = Intent(Intent.ACTION_VIEW, Uri.parse(url)).addCategory(Intent.CATEGORY_BROWSABLE).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        notifyLink(c, view, url, title)
        if (android.provider.Settings.canDrawOverlays(c)) {
            // Experimental: background activity start, a documented exception while SYSTEM_ALERT_WINDOW is granted.
            // A blocked start is silent, so the notification above is kept (success can't be detected reliably).
            runCatching { c.startActivity(view) }.onFailure { Log.w(TAG, "open failed: ${it.message}") }
        }
    }

    private fun notifyLink(c: Context, view: Intent, url: String, title: String) {
        val nm = c.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_HANDOFF, "Handoff", NotificationManager.IMPORTANCE_HIGH)
            .apply { description = "Links sent from the PC with Continue on Fold" })
        val pc = (LinkService.state.value as? LinkService.State.Connected)?.pc ?: "PC"
        val host = Uri.parse(url).host ?: url
        nm.notify(NOTE_ID, Notification.Builder(c, CH_HANDOFF)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Continue from $pc: ${title.ifEmpty { host }}")
            .setContentText(url.take(200))
            .setCategory(Notification.CATEGORY_RECOMMENDATION)
            .setContentIntent(PendingIntent.getActivity(c, NOTE_ID, view, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            .setAutoCancel(true)
            .setTimeoutAfter(60_000)
            .build())
    }

    fun pcName(): String? = (LinkService.state.value as? LinkService.State.Connected)?.pc
}

/** Share-sheet target "Continue on PC" (translucent; does its work and finishes). */
class ContinueOnPcActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Toast.makeText(this, handle(intent), Toast.LENGTH_SHORT).show()
        finish()
    }

    private fun handle(i: Intent): String {
        val pc = HandoffFeature.pcName()
        if (pc == null || !LinkService.connected) return "PC not connected"
        val uris = when (i.action) {
            Intent.ACTION_SEND -> listOfNotNull(IntentCompat.getParcelableExtra(i, Intent.EXTRA_STREAM, Uri::class.java))
            Intent.ACTION_SEND_MULTIPLE -> IntentCompat.getParcelableArrayListExtra(i, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
            else -> return "Nothing to send"
        }.filter { it.scheme == "content" }.take(500)
        if (uris.isNotEmpty()) {
            // hand the read grants to our own service so they outlive this activity
            val svc = Intent(this, HandoffService::class.java)
                .putParcelableArrayListExtra(HandoffService.EXTRA_URIS, ArrayList(uris))
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            svc.clipData = ClipData.newRawUri("files", uris[0]).apply { uris.drop(1).forEach { addItem(ClipData.Item(it)) } }
            startService(svc)
            return if (uris.size == 1) "Sending to $pc" else "Sending ${uris.size} files to $pc"
        }
        val text = i.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
        val subject = i.getStringExtra(Intent.EXTRA_SUBJECT) ?: i.getStringExtra(Intent.EXTRA_TITLE)
        val msg = when (val s = ShareText.classify(text, subject)) {
            null -> return "Nothing to send"
            is ShareText.Link -> JSONObject().put("t", "handoff.url").put("url", s.url).apply { s.title?.let { put("title", it) } }
            is ShareText.Text -> {
                if (s.text.toByteArray().size > ShareText.MAX_TEXT_BYTES) return "Too much text to send (512 KB at most)"
                JSONObject().put("t", "handoff.text").put("text", s.text)
            }
        }
        // JSON escaping can grow the text past the PC's 1 MB text-frame limit (which would drop the link)
        val json = msg.toString()
        if (!ShareText.fitsInMessage(json)) return "Too much text to send"
        return if (LinkService.send(msg)) "Sent to $pc" else "PC not connected"
    }
}

/** Holds the share sheet's read grants (ClipData + FLAG_GRANT_READ_URI_PERMISSION) while the files are sent. */
class HandoffService : Service() {
    companion object { const val EXTRA_URIS = "uris" }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val uris = intent?.let { IntentCompat.getParcelableArrayListExtra(it, EXTRA_URIS, Uri::class.java) }.orEmpty()
        if (uris.isEmpty()) { stopSelf(startId); return START_NOT_STICKY }
        FileTransfer.send(this, uris, "handoff") { sent, why ->
            Log.i("CompanionHandoff", "sent $sent of ${uris.size}${why?.let { ": $it" } ?: ""}")
            stopSelf(startId)
        }
        return START_NOT_STICKY
    }
}
