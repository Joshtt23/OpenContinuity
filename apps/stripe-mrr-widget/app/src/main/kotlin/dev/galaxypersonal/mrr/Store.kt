package dev.galaxypersonal.mrr

import android.content.Context
import java.text.NumberFormat
import java.text.SimpleDateFormat
import java.util.Currency
import java.util.Date
import java.util.Locale

/**
 * App-private storage (device-encrypted, not readable by other apps, excluded from backups).
 * The Stripe key never leaves this app except in the HTTPS Authorization header to api.stripe.com.
 */
object Store {
  private const val P = "mrr"
  private fun prefs(c: Context) = c.getSharedPreferences(P, Context.MODE_PRIVATE)

  fun apiKey(c: Context): String? = prefs(c).getString("key", null)
  fun setApiKey(c: Context, key: String?) = prefs(c).edit().apply { if (key == null) remove("key") else putString("key", key.trim()) }.apply()

  fun saveResult(c: Context, r: MrrResult) = prefs(c).edit()
    .putString("display", format(r))
    .putInt("subs", r.subscriptionsCounted).putInt("skipped", r.skippedItems)
    .putLong("updated", System.currentTimeMillis()).remove("error").apply()

  fun saveError(c: Context, msg: String) = prefs(c).edit().putString("error", msg).putLong("errorAt", System.currentTimeMillis()).apply()

  fun display(c: Context): String = prefs(c).getString("display", null) ?: "—"
  fun subs(c: Context) = prefs(c).getInt("subs", 0)
  fun skipped(c: Context) = prefs(c).getInt("skipped", 0)
  fun error(c: Context): String? = prefs(c).getString("error", null)
  fun updatedLabel(c: Context): String {
    val t = prefs(c).getLong("updated", 0L)
    return if (t == 0L) "not updated yet" else SimpleDateFormat("h:mm a", Locale.getDefault()).format(Date(t))
  }

  /**
   * Chart series: reconstructed month-end MRR, overridden by real daily snapshots where we have them
   * (snapshot = last value recorded in that calendar month). Stored as "yyyy-MM=minor" pairs.
   */
  fun saveSeries(c: Context, reconstructed: List<Pair<String, Long>>, currency: String) {
    val snaps = snapshots(c)
    val merged = reconstructed.map { (m, v) -> m to (snaps[m] ?: v) }
    prefs(c).edit().putString("series", merged.joinToString(";") { "${it.first}=${it.second}" }).putString("currency", currency).apply()
  }

  fun recordSnapshot(c: Context, month: String, minor: Long) {
    val s = snapshots(c).toMutableMap(); s[month] = minor
    prefs(c).edit().putString("snaps", s.entries.sortedBy { it.key }.takeLast(36).joinToString(";") { "${it.key}=${it.value}" }).apply()
  }

  private fun snapshots(c: Context): Map<String, Long> = parse(prefs(c).getString("snaps", "") ?: "").toMap()
  fun series(c: Context): List<Pair<String, Long>> = parse(prefs(c).getString("series", "") ?: "")
  fun currency(c: Context): String = prefs(c).getString("currency", "usd") ?: "usd"
  private fun parse(s: String) = s.split(";").mapNotNull { e -> e.split("=").takeIf { it.size == 2 }?.let { it[0] to (it[1].toLongOrNull() ?: 0L) } }

  /** Compact money for chart labels: $1.7k, $12k, $1.2M */
  fun compact(minor: Long, currency: String): String {
    val major = minor / 100.0
    val sym = runCatching { Currency.getInstance(currency.uppercase()).getSymbol(Locale.US) }.getOrDefault("")
    return when {
      major >= 1_000_000 -> "%s%.1fM".format(sym, major / 1_000_000)
      major >= 10_000 -> "%s%.0fk".format(sym, major / 1_000)
      major >= 1_000 -> "%s%.1fk".format(sym, major / 1_000)
      else -> "%s%.0f".format(sym, major)
    }
  }

  /** Primary currency first (largest total); whole units, no cents. */
  fun format(r: MrrResult): String {
    if (r.minorUnitsByCurrency.isEmpty()) return "0"
    return r.minorUnitsByCurrency.entries.sortedByDescending { it.value }.joinToString(" + ") { (cur, minor) ->
      val currency = runCatching { Currency.getInstance(cur.uppercase()) }.getOrNull()
      val digits = currency?.defaultFractionDigits?.coerceAtLeast(0) ?: 2
      val major = minor / Math.pow(10.0, digits.toDouble())
      NumberFormat.getCurrencyInstance(Locale.US).apply {
        if (currency != null) this.currency = currency
        maximumFractionDigits = 0
      }.format(major)
    }
  }
}
