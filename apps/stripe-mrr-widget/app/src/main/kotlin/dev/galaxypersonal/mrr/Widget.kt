package dev.galaxypersonal.mrr

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.util.Log
import android.util.SizeF
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.TimeZone
import android.widget.RemoteViews
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.util.concurrent.TimeUnit

const val TAG = "StripeMrr"

/**
 * Home + lock screen widget. Declares the standard keyguard category plus Samsung's widget attributes
 * (targetHost / widgetSize / widgetStyle / monotone layouts) copied from Samsung's own 2x1 lock widgets,
 * to test whether One UI offers it in the lock-screen widget picker.
 */
/** Home-screen copy of the same widget (Samsung turns the lock-screen one into lock-only, category 8192). */
class MrrHomeWidgetProvider : AppWidgetProvider() {
  override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
    MrrWidgetProvider.render(context)
    Refresh.schedule(context)
  }

  override fun onReceive(context: Context, intent: Intent) {
    super.onReceive(context, intent)
    if (intent.action == MrrWidgetProvider.ACTION_REFRESH) Refresh.now(context)
  }
}

open class MrrWidgetProvider : AppWidgetProvider() {
  override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
    render(context)
    Refresh.schedule(context)
  }

  override fun onReceive(context: Context, intent: Intent) {
    super.onReceive(context, intent)
    if (intent.action == ACTION_REFRESH) Refresh.now(context)
  }

  companion object {
    const val ACTION_REFRESH = "dev.galaxypersonal.mrr.REFRESH"

    fun render(context: Context) {
      val manager = AppWidgetManager.getInstance(context)
      val ids = manager.getAppWidgetIds(ComponentName(context, MrrWidgetProvider::class.java)) +
        manager.getAppWidgetIds(ComponentName(context, MrrHomeWidgetProvider::class.java))
      if (ids.isEmpty()) return
      val refresh = PendingIntent.getBroadcast(
        context, 0, Intent(context, MrrWidgetProvider::class.java).setAction(ACTION_REFRESH),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
      )
      val sub = Store.error(context)?.let { "⚠ tap to retry" } ?: "updated ${Store.updatedLabel(context)}"
      fun base(layout: Int) = RemoteViews(context.packageName, layout).apply {
        setTextViewText(R.id.mrr_value, Store.display(context))
        setTextViewText(R.id.mrr_sub, sub)
        setOnClickPendingIntent(R.id.mrr_root, refresh)
      }
      val wide = base(R.layout.widget_mrr)
      val chart = base(R.layout.widget_mrr_chart).apply {
        setImageViewBitmap(R.id.mrr_chart, Chart.render(Store.series(context), Store.currency(context)))
      }
      // Responsive RemoteViews: the host picks the largest layout that fits the cell (2x1 -> text, 2x2 -> chart)
      val views = RemoteViews(mapOf(SizeF(110f, 40f) to wide, SizeF(110f, 110f) to chart))
      manager.updateAppWidget(ids, views)
    }
  }
}

object Refresh {
  private val net = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()

  fun schedule(context: Context) {
    WorkManager.getInstance(context).enqueueUniquePeriodicWork(
      "mrr-periodic", ExistingPeriodicWorkPolicy.KEEP,
      PeriodicWorkRequestBuilder<MrrWorker>(30, TimeUnit.MINUTES).setConstraints(net).build()
    )
  }

  fun now(context: Context) {
    WorkManager.getInstance(context).enqueueUniqueWork(
      "mrr-now", ExistingWorkPolicy.REPLACE,
      OneTimeWorkRequestBuilder<MrrWorker>().setConstraints(net).build()
    )
  }
}

class MrrWorker(ctx: Context, params: WorkerParameters) : CoroutineWorker(ctx, params) {
  override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
    val key = Store.apiKey(applicationContext)
    if (key.isNullOrBlank()) { Store.saveError(applicationContext, "No Stripe key set"); MrrWidgetProvider.render(applicationContext); return@withContext Result.success() }
    try {
      // one listing of every subscription serves both the current figure and the 12-month history
      val all = StripeClient(key).listAllSubscriptions()
      val r = MrrCalculator.compute(all, { reason -> Log.w(TAG, "skipped item: $reason") })
      Store.saveResult(applicationContext, r)
      val currency = r.minorUnitsByCurrency.maxByOrNull { it.value }?.key ?: "usd"
      val nowSec = System.currentTimeMillis() / 1000
      val ends = MrrCalculator.monthEnds(nowSec, 12)
      val fmt = SimpleDateFormat("yyyy-MM", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }
      val months = ends.map { fmt.format(java.util.Date(it * 1000)) }
      Store.recordSnapshot(applicationContext, months.last(), r.minorUnitsByCurrency[currency] ?: 0L)
      Store.saveSeries(applicationContext, months.zip(MrrCalculator.history(all, ends, currency)), currency)
      Log.i(TAG, "MRR updated: ${Store.display(applicationContext)} from ${r.subscriptionsCounted} subs, skipped ${r.skippedItems}")
      Result.success()
    } catch (e: Exception) {
      Log.w(TAG, "refresh failed: ${e.message}")
      Store.saveError(applicationContext, e.message ?: e.javaClass.simpleName)
      Result.retry()
    } finally {
      MrrWidgetProvider.render(applicationContext)
      LiveUpdate.post(applicationContext)
    }
  }
}
