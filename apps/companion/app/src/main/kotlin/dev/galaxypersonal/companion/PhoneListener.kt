package dev.galaxypersonal.companion

import android.app.Notification
import android.app.PendingIntent
import android.content.ComponentName
import android.content.Context
import android.content.pm.ApplicationInfo
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.Icon
import android.os.Handler
import android.os.HandlerThread
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import android.util.Log
import androidx.core.os.BundleCompat
import java.io.ByteArrayOutputStream
import java.util.concurrent.Executor

/**
 * "Phone in WacOS": the one NotificationListenerService of the app (the owner grants Notification access in Settings).
 * Routes posted/removed notifications to [CallFeature], [SmsFeature] and [ActivityFeature]. Listener callbacks come on
 * the main thread; everything is handed to [PhoneWorker] so bitmap encoding and feature state stay off the main thread
 * and on a single thread (no locks in the features).
 */
class PhoneListener : NotificationListenerService() {

    companion object {
        private const val TAG = "PhoneListener"
        @Volatile var instance: PhoneListener? = null; private set

        fun component(c: Context) = ComponentName(c, PhoneListener::class.java)

        /** Current notifications if the listener is connected (call on PhoneWorker). */
        fun active(): Array<StatusBarNotification> =
            instance?.runCatching { activeNotifications }?.getOrNull() ?: emptyArray()
    }

    override fun onListenerConnected() {
        instance = this
        Log.i(TAG, "listener connected")
        PhoneWorker.post { ActivityFeature.resync(applicationContext) }
    }

    override fun onListenerDisconnected() {
        instance = null
        Log.i(TAG, "listener disconnected")
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (!wanted(sbn)) return
        val ctx = applicationContext
        PhoneWorker.post {
            runCatching {
                CallFeature.onPosted(ctx, sbn)
                SmsFeature.onPosted(ctx, sbn)
                ActivityFeature.onPosted(ctx, sbn)
            }.onFailure { Log.w(TAG, "posted: ${it.javaClass.simpleName}") }
        }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        if (!wanted(sbn)) return
        val ctx = applicationContext
        PhoneWorker.post {
            runCatching {
                CallFeature.onRemoved(ctx, sbn)
                SmsFeature.onRemoved(ctx, sbn)
                ActivityFeature.onRemoved(ctx, sbn)
            }.onFailure { Log.w(TAG, "removed: ${it.javaClass.simpleName}") }
        }
    }

    /** Never our own notifications (Live Updates from the PC, the link note); never group summaries. */
    private fun wanted(sbn: StatusBarNotification) =
        sbn.packageName != packageName && (sbn.notification.flags and Notification.FLAG_GROUP_SUMMARY) == 0
}

/** The single background thread the phone features run on. */
object PhoneWorker {
    private val thread = HandlerThread("phone-in-wacos").apply { start() }
    val handler = Handler(thread.looper)
    val executor = Executor { handler.post(it) }
    fun post(r: () -> Unit) { handler.post(r) }
    fun postDelayed(ms: Long, r: Runnable) { handler.postDelayed(r, ms) }
    fun cancel(r: Runnable) = handler.removeCallbacks(r)
}

/** Helpers shared by the phone features (Android side only). */
object PhoneUtil {
    private const val TAG = "PhoneInWacOS"

    fun debuggable(c: Context) = (c.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0

    fun str(cs: CharSequence?): String? = cs?.toString()?.trim()?.takeIf { it.isNotEmpty() }

    /** Background-safe = can be sent without starting an activity from the background. */
    fun usable(pi: PendingIntent?) = pi != null && !pi.isActivity

    fun piKind(pi: PendingIntent?) = when {
        pi == null -> "none"
        pi.isActivity -> "activity"
        pi.isBroadcast -> "broadcast"
        pi.isService || pi.isForegroundService -> "service"
        else -> "other"
    }

    /**
     * Debug builds only: the notification's structure for the hardware test. Extras KEYS, category, template and each
     * action's semantic/remote-input count/PendingIntent kind. Never values (no numbers, names or texts).
     */
    fun logShape(c: Context, what: String, sbn: StatusBarNotification) {
        if (!debuggable(c)) return
        val n = sbn.notification
        val keys = n.extras.keySet().sorted().joinToString(",")
        Log.i(TAG, "$what pkg=${sbn.packageName} cat=${n.category} flags=0x${Integer.toHexString(n.flags)} " +
            "template=${n.extras.getString(Notification.EXTRA_TEMPLATE)} keys=[$keys]")
        n.actions?.forEachIndexed { i, a ->
            Log.i(TAG, "$what action[$i] semantic=${a.semanticAction} inputs=${a.remoteInputs?.size ?: 0} " +
                "pi=${piKind(a.actionIntent)}")
        }
        if (what == "call") {
            Log.i(TAG, "call answerPi=${piKind(pendingExtra(n, Notification.EXTRA_ANSWER_INTENT))} " +
                "declinePi=${piKind(pendingExtra(n, Notification.EXTRA_DECLINE_INTENT))} " +
                "hangUpPi=${piKind(pendingExtra(n, Notification.EXTRA_HANG_UP_INTENT))}")
        }
    }

    fun pendingExtra(n: Notification, key: String): PendingIntent? =
        BundleCompat.getParcelable(n.extras, key, PendingIntent::class.java)

    /** The posting app's ApplicationInfo that Notification.Builder stores in the extras ("android.appInfo"). */
    fun appInfo(n: Notification): ApplicationInfo? =
        runCatching { BundleCompat.getParcelable(n.extras, "android.appInfo", ApplicationInfo::class.java) }.getOrNull()

    /** Label from the notification's ApplicationInfo (no package visibility needed), else the package manager. */
    fun appLabel(c: Context, pkg: String, n: Notification? = null): String {
        val pm = c.packageManager
        n?.let { appInfo(it) }?.let { ai -> runCatching { pm.getApplicationLabel(ai).toString() }.getOrNull()?.let { return it } }
        return runCatching { pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString() }.getOrNull()
            ?: pkg.substringAfterLast('.').replaceFirstChar { it.uppercase() }
    }

    /** A resource icon of another app through its ApplicationInfo (outside <queries>), else Icon.loadDrawable. */
    fun appIconBitmap(c: Context, icon: Icon?, ai: ApplicationInfo?, px: Int): Bitmap? {
        if (icon != null && ai != null && icon.type == Icon.TYPE_RESOURCE && icon.resPackage == ai.packageName) {
            runCatching { c.packageManager.getResourcesForApplication(ai).getDrawable(icon.resId, null) }.getOrNull()
                ?.let { d -> runCatching { bitmap(d, px) }.getOrNull()?.let { return it } }
        }
        return iconBitmap(c, icon, px)
    }

    /** Square-ish bitmap of [px] max side. */
    fun bitmap(d: Drawable, px: Int): Bitmap {
        if (d is BitmapDrawable && d.bitmap != null) return scale(d.bitmap, px)
        val w = d.intrinsicWidth.takeIf { it > 0 } ?: px
        val h = d.intrinsicHeight.takeIf { it > 0 } ?: px
        val f = minOf(1f, px.toFloat() / maxOf(w, h))
        val b = Bitmap.createBitmap(maxOf(1, (w * f).toInt()), maxOf(1, (h * f).toInt()), Bitmap.Config.ARGB_8888)
        val cv = Canvas(b)
        d.setBounds(0, 0, cv.width, cv.height)
        d.draw(cv)
        return b
    }

    fun scale(b: Bitmap, px: Int): Bitmap {
        val f = px.toFloat() / maxOf(b.width, b.height)
        if (f >= 1f) return b
        return Bitmap.createScaledBitmap(b, maxOf(1, (b.width * f).toInt()), maxOf(1, (b.height * f).toInt()), true)
    }

    /** JPEG base64 (no wraps), quality lowered until <= [maxBytes]. */
    fun jpeg64(b: Bitmap, maxBytes: Int): String? {
        // JPEG has no alpha: draw on white first
        val opaque = Bitmap.createBitmap(b.width, b.height, Bitmap.Config.ARGB_8888)
        Canvas(opaque).apply { drawColor(android.graphics.Color.WHITE); drawBitmap(b, 0f, 0f, null) }
        for (q in intArrayOf(85, 70, 55, 40)) {
            val out = ByteArrayOutputStream()
            opaque.compress(Bitmap.CompressFormat.JPEG, q, out)
            if (out.size() <= maxBytes) return Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
        }
        return null
    }

    fun png64(b: Bitmap): String {
        val out = ByteArrayOutputStream()
        b.compress(Bitmap.CompressFormat.PNG, 100, out)
        return Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    }

    fun iconBitmap(c: Context, icon: Icon?, px: Int): Bitmap? =
        icon?.runCatching { loadDrawable(c) }?.getOrNull()?.let { runCatching { bitmap(it, px) }.getOrNull() }
}
