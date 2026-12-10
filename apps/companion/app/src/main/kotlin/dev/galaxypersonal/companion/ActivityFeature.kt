package dev.galaxypersonal.companion

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.os.Build
import android.service.notification.StatusBarNotification
import android.util.Log
import org.json.JSONObject
import java.util.UUID

/**
 * "Phone in WacOS" item #8: live activities both ways.
 *
 * Phone -> PC  activity.update, activity.end, activity.pc.action    PC -> phone  activity.pc.update, activity.pc.end
 *
 * Phone -> PC: promoted ongoing notifications (Android 16 Live Updates), ongoing notifications of category
 * navigation/progress/stopwatch/transport, ongoing notifications of a few known apps (Stripe MRR widget, Samsung Clock,
 * Google Maps) and playing media. Calls (CallFeature), texts (SmsFeature) and our own notifications are excluded.
 * Throttle/dedup in [ActivityTracker]. Runs on [PhoneWorker].
 *
 * PC -> phone: the WacOS island's timer / file-copy progress as our own Live Update (like apps/stripe-mrr-widget
 * LiveUpdate.kt): channel "pc_live" IMPORTANCE_DEFAULT silent, ongoing, setRequestPromotedOngoing(true) on SDK >= 36,
 * short critical text, countdown chronometer, ProgressStyle. Cancel button and swipe-away go back to the PC.
 */
object ActivityFeature : Feature {
    private const val TAG = "ActivityFeature"
    override val types = setOf("activity.pc.update", "activity.pc.end")

    private val CATEGORIES = setOf(Notification.CATEGORY_NAVIGATION, Notification.CATEGORY_PROGRESS,
        Notification.CATEGORY_STOPWATCH, Notification.CATEGORY_TRANSPORT)
    private val EXCLUDED_CATEGORIES = setOf(Notification.CATEGORY_CALL, Notification.CATEGORY_MISSED_CALL, Notification.CATEGORY_MESSAGE)
    private val KNOWN = setOf("dev.galaxypersonal.mrr", "com.sec.android.app.clockpackage", "com.google.android.apps.maps")
    private val EXCLUDED_PKGS = setOf("com.samsung.android.incallui", "com.samsung.android.dialer", "com.google.android.dialer",
        "com.samsung.android.messaging", "com.google.android.apps.messaging")
    private const val MESSAGING = "android.app.Notification\$MessagingStyle"
    private val MEDIA = setOf("android.app.Notification\$MediaStyle", "android.app.Notification\$DecoratedMediaCustomViewStyle")
    private const val ICON_PX = 64

    private val tracker = ActivityTracker(System::currentTimeMillis) { UUID.randomUUID().toString().substring(0, 13) }
    private val iconCache = HashMap<String, String?>()

    // ---- phone -> PC ------------------------------------------------------------------------------------------------

    override fun onConnected(c: Context) { val ctx = c.applicationContext; PhoneWorker.post { resync(ctx) } }

    /** (Re)connected or listener (re)bound: send every current live activity again (with icons). */
    fun resync(c: Context) {
        if (!LinkService.connected) { tracker.reset(); return }
        tracker.endAll().forEach { LinkService.send(it) }
        PhoneListener.active().filter { it.packageName != c.packageName && (it.notification.flags and Notification.FLAG_GROUP_SUMMARY) == 0 }
            .forEach { onPosted(c, it) }
    }

    fun onPosted(c: Context, sbn: StatusBarNotification) {
        if (!eligible(sbn)) {
            // it stopped being a live activity (e.g. media paused -> not ongoing): end it on the PC
            if (tracker.known(sbn.key)) tracker.end(sbn.key)?.let { LinkService.send(it) }
            return
        }
        if (!LinkService.connected) return
        val key = sbn.key
        if (!tracker.known(key)) PhoneUtil.logShape(c, "activity", sbn)   // once per activity, not per update
        when (val o = tracker.offer(key, snap(c, sbn), icon(c, sbn))) {
            is ActivityTracker.Offer.Send -> LinkService.send(o.msg)
            is ActivityTracker.Offer.Later -> PhoneWorker.postDelayed(o.delayMs, Runnable { tracker.flush(key)?.let { LinkService.send(it) } })
            ActivityTracker.Offer.Drop -> Unit
        }
    }

    fun onRemoved(c: Context, sbn: StatusBarNotification) {
        tracker.end(sbn.key)?.let { LinkService.send(it) }
    }

    private fun eligible(sbn: StatusBarNotification): Boolean {
        val n = sbn.notification
        if (sbn.packageName in EXCLUDED_PKGS || n.category in EXCLUDED_CATEGORIES) return false
        val template = n.extras.getString(Notification.EXTRA_TEMPLATE)
        if (template == MESSAGING) return false
        if (promoted(n)) return true
        if ((n.flags and Notification.FLAG_ONGOING_EVENT) == 0) return false
        return n.category in CATEGORIES || sbn.packageName in KNOWN || template in MEDIA ||
            n.extras.containsKey(Notification.EXTRA_MEDIA_SESSION)
    }

    private fun promoted(n: Notification) = Build.VERSION.SDK_INT >= 36 && (n.flags and Notification.FLAG_PROMOTED_ONGOING) != 0

    private fun snap(c: Context, sbn: StatusBarNotification): ActivitySnap {
        val n = sbn.notification
        val e = n.extras
        val app = PhoneUtil.appLabel(c, sbn.packageName, n)
        val short = (if (Build.VERSION.SDK_INT >= 36) runCatching { n.shortCriticalText }.getOrNull() else null)
            ?: e.getCharSequence("android.shortCriticalText")?.toString()
        val max = e.getInt(Notification.EXTRA_PROGRESS_MAX, 0)
        val ind = e.getBoolean(Notification.EXTRA_PROGRESS_INDETERMINATE, false)
        val chrono = e.getBoolean(Notification.EXTRA_SHOW_CHRONOMETER, false)
        return ActivitySnap(
            pkg = sbn.packageName,
            app = app,
            title = PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TITLE)) ?: PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TITLE_BIG)) ?: app,
            text = PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TEXT)),
            short = PhoneUtil.str(short),
            category = n.category,
            progress = if (max > 0) e.getInt(Notification.EXTRA_PROGRESS, 0) else null,
            max = max.takeIf { it > 0 },
            indeterminate = ind,
            chronoBase = if (chrono) n.`when` else null,
            countDown = chrono && e.getBoolean(Notification.EXTRA_CHRONOMETER_COUNT_DOWN, false),
            ongoing = (n.flags and Notification.FLAG_ONGOING_EVENT) != 0,
            promoted = promoted(n),
        )
    }

    /** Small icon as 64 px PNG base64; resource icons cached per package+id. */
    private fun icon(c: Context, sbn: StatusBarNotification): String? {
        val ic = sbn.notification.smallIcon ?: return null
        val cacheKey = if (ic.type == Icon.TYPE_RESOURCE) "${sbn.packageName}:${ic.resId}" else null
        if (cacheKey != null && iconCache.containsKey(cacheKey)) return iconCache[cacheKey]
        val b64 = PhoneUtil.appIconBitmap(c, ic, PhoneUtil.appInfo(sbn.notification), ICON_PX)?.let { PhoneUtil.png64(it) }
        if (cacheKey != null) { if (iconCache.size > 64) iconCache.clear(); iconCache[cacheKey] = b64 }
        return b64
    }

    // ---- PC -> phone Live Updates -------------------------------------------------------------------------------------

    private const val CH_PC = "pc_live"
    private const val FIRST_ID = 3000
    const val ACTION_CANCEL = "dev.galaxypersonal.companion.PC_LIVE_CANCEL"
    const val ACTION_DISMISSED = "dev.galaxypersonal.companion.PC_LIVE_DISMISSED"
    const val EXTRA_KEY = "key"
    /** PC activity key -> our notification id. */
    private val pcIds = HashMap<String, Int>()
    private var nextId = FIRST_ID

    override fun onMessage(c: Context, m: JSONObject) {
        val ctx = c.applicationContext
        if (m.optString("t") == "activity.pc.end") {
            val key = m.optString("key")
            PhoneWorker.post { endPc(ctx, key) }
        } else {
            val spec = PcLive.map(m, System.currentTimeMillis()) ?: return
            PhoneWorker.post { postPc(ctx, spec) }
        }
    }

    override fun onDisconnected(c: Context) {
        val ctx = c.applicationContext
        PhoneWorker.post {
            tracker.reset()
            pcIds.keys.toList().forEach { endPc(ctx, it) }
        }
    }

    private fun postPc(c: Context, s: PcLiveSpec) {
        val nm = c.getSystemService(NotificationManager::class.java) ?: return
        nm.createNotificationChannel(NotificationChannel(CH_PC, "Live activities from the PC", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Timers and progress from WacOS on the PC"
            setSound(null, null)
            enableVibration(false)
            setShowBadge(false)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        })
        val id = pcIds.getOrPut(s.key) { nextId++ }
        val b = Notification.Builder(c, CH_PC)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(s.title)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(if (s.kind == "timer") Notification.CATEGORY_STOPWATCH else Notification.CATEGORY_PROGRESS)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setContentIntent(PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE))
            .setDeleteIntent(pcIntent(c, ACTION_DISMISSED, s.key, id * 2))
            .addAction(Notification.Action.Builder(null as Icon?, "Cancel", pcIntent(c, ACTION_CANCEL, s.key, id * 2 + 1)).build())
        s.text?.let { b.setContentText(it) }
        if (s.countDownTo != null) {
            b.setWhen(s.countDownTo).setShowWhen(true).setUsesChronometer(true).setChronometerCountDown(true)
        } else b.setShowWhen(false)
        if (Build.VERSION.SDK_INT >= 36) {
            // setRequestPromotedOngoing is API 36.1 (QPR); Android 17 / One UI 9 has it
            if (Build.VERSION.SDK_INT_FULL >= Build.VERSION_CODES_FULL.BAKLAVA_1) b.setRequestPromotedOngoing(true)
            s.short?.let { b.setShortCriticalText(it) }
            if (s.kind == "progress") b.setStyle(Notification.ProgressStyle()
                .setProgressSegments(listOf(Notification.ProgressStyle.Segment(100)))
                .setProgress(s.progress ?: 0)
                .setProgressIndeterminate(s.indeterminate))
        } else if (s.kind == "progress") b.setProgress(100, s.progress ?: 0, s.indeterminate)
        runCatching { nm.notify(id, b.build()) }.onFailure { Log.w(TAG, "notify: ${it.javaClass.simpleName}") }
        if (PhoneUtil.debuggable(c) && Build.VERSION.SDK_INT >= 36) Log.i(TAG, "pc live posted kind=${s.kind} canPostPromoted=${nm.canPostPromotedNotifications()}")
    }

    private fun endPc(c: Context, key: String) {
        val id = pcIds.remove(key) ?: return   // removed first: a delete intent from our own cancel is then ignored
        c.getSystemService(NotificationManager::class.java)?.cancel(id)
    }

    private fun pcIntent(c: Context, action: String, key: String, code: Int): PendingIntent =
        PendingIntent.getBroadcast(c, code, Intent(c, PcLiveReceiver::class.java).setAction(action).putExtra(EXTRA_KEY, key),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    /** From [PcLiveReceiver]: Cancel tapped or the Live Update swiped away. */
    fun onPcAction(c: Context, action: String?, key: String?) {
        key ?: return
        val ctx = c.applicationContext
        PhoneWorker.post {
            if (!pcIds.containsKey(key)) return@post
            if (action == ACTION_CANCEL) endPc(ctx, key) else pcIds.remove(key)
            LinkService.send(JSONObject().put("t", "activity.pc.action").put("key", key)
                .put("action", if (action == ACTION_CANCEL) "cancel" else "dismissed"))
        }
    }
}

/** Cancel button / delete intent of the PC Live Updates (not exported: only our own PendingIntents reach it). */
class PcLiveReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) = ActivityFeature.onPcAction(c, i.action, i.getStringExtra(ActivityFeature.EXTRA_KEY))
}
