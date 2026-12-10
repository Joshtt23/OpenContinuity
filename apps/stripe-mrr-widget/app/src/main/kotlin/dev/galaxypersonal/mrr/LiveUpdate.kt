package dev.galaxypersonal.mrr

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.Build
import android.util.Log

/**
 * MRR as an Android 16 "Live Update" (promoted ongoing notification).
 * One UI 9 blocks third-party lock-screen widgets (see research/samsung-one-ui/lockscreen-widget-allowlist-2026-12-02.md),
 * so this is the experiment: does One UI show a promoted third-party notification in the Now Bar / status chip?
 * Silent, ongoing, public visibility (readable even with "hide notification content" on).
 */
object LiveUpdate {
  private const val CHANNEL = "mrr_live"
  private const val ID = 1001

  fun post(context: Context) {
    val nm = context.getSystemService(NotificationManager::class.java) ?: return
    if (!nm.areNotificationsEnabled()) { Log.i(TAG, "live update: notifications disabled"); return }
    nm.createNotificationChannel(
      NotificationChannel(CHANNEL, "MRR live update", NotificationManager.IMPORTANCE_DEFAULT).apply {
        description = "Monthly recurring revenue on the lock screen and Now Bar"
        setSound(null, null)
        enableVibration(false)
        setShowBadge(false)
        lockscreenVisibility = Notification.VISIBILITY_PUBLIC
      }
    )
    val open = PendingIntent.getActivity(
      context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
    )
    val value = Store.display(context)
    val sub = Store.error(context)?.let { "refresh failed, tap to open" } ?: "updated ${Store.updatedLabel(context)}"
    val b = Notification.Builder(context, CHANNEL)
      .setSmallIcon(R.drawable.ic_stat_mrr)
      .setContentTitle("MRR $value")
      .setContentText(sub)
      .setStyle(Notification.BigTextStyle().bigText(sub))
      .setOngoing(true)
      .setOnlyAlertOnce(true)
      .setShowWhen(false)
      .setCategory(Notification.CATEGORY_STATUS)
      .setVisibility(Notification.VISIBILITY_PUBLIC)
      .setContentIntent(open)
    if (Build.VERSION.SDK_INT >= 36) {
      b.setRequestPromotedOngoing(true)
      b.setShortCriticalText(value)
    }
    nm.notify(ID, b.build())
    val canPromote = if (Build.VERSION.SDK_INT >= 36) nm.canPostPromotedNotifications() else false
    Log.i(TAG, "live update posted: $value canPostPromoted=$canPromote")
  }

  fun cancel(context: Context) {
    context.getSystemService(NotificationManager::class.java)?.cancel(ID)
  }
}
