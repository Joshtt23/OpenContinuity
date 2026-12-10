package dev.galaxypersonal.mrr

import org.json.JSONArray
import org.json.JSONObject

/**
 * Approximate Monthly Recurring Revenue from Stripe subscription objects.
 *
 * Rules (close to Stripe Billing's own MRR, but not identical - shown as "≈" in the UI):
 *  - counts subscriptions with status active or past_due (trialing / canceled / incomplete excluded)
 *  - each item: unit_amount x quantity, normalised to a month by recurring interval and interval_count
 *    (day x 365/12, week x 52/12, month / count, year / (12 x count))
 *  - subscription-level coupons: percent_off applied; amount_off subtracted (normalised as monthly)
 *  - tiered prices (tiers expanded): licensed -> exact cost at the item quantity; metered -> committed minimum
 *    (cost at zero usage, i.e. the first tier's flat fee). Metered per-unit prices contribute 0.
 *  - anything that still can't be priced is skipped and counted in [skippedItems]
 *  - amounts in minor units (cents); one total per currency
 */
data class MrrResult(
  val minorUnitsByCurrency: Map<String, Long>,
  val subscriptionsCounted: Int,
  val skippedItems: Int,
)

object MrrCalculator {
  private val counted = setOf("active", "past_due")

  fun monthlyFactor(interval: String, count: Int): Double {
    val c = if (count <= 0) 1 else count
    return when (interval) {
      "day" -> 365.0 / 12.0 / c
      "week" -> 52.0 / 12.0 / c
      "month" -> 1.0 / c
      "year" -> 1.0 / (12.0 * c)
      else -> 0.0
    }
  }

  /** Amount from a JSON field that may be an integer (`unit_amount`) or a decimal string (`*_decimal`). */
  private fun amount(o: JSONObject, intKey: String): Double? = when {
    o.has(intKey) && !o.isNull(intKey) -> o.getDouble(intKey)
    o.has("${intKey}_decimal") && !o.isNull("${intKey}_decimal") -> o.getString("${intKey}_decimal").toDouble()
    else -> null
  }

  /**
   * Cost of [qty] units under Stripe tiers (minor units). `up_to` null = infinity.
   * graduated: each tier bills the units that fall in it, plus its flat_amount if reached (the first tier's flat
   *   amount is always billed - that is how a "minimum fee" is modelled).
   * volume: the single tier containing qty bills qty x unit + flat_amount.
   */
  fun tieredCost(tiers: JSONArray, mode: String, qty: Long): Double {
    if (tiers.length() == 0) return 0.0
    if (mode == "volume") {
      for (i in 0 until tiers.length()) {
        val t = tiers.getJSONObject(i)
        val upTo = if (t.isNull("up_to")) Long.MAX_VALUE else t.getLong("up_to")
        if (qty <= upTo) return qty * (amount(t, "unit_amount") ?: 0.0) + (amount(t, "flat_amount") ?: 0.0)
      }
      return 0.0
    }
    var cost = 0.0
    var prev = 0L
    for (i in 0 until tiers.length()) {
      val t = tiers.getJSONObject(i)
      val upTo = if (t.isNull("up_to")) Long.MAX_VALUE else t.getLong("up_to")
      val units = (minOf(qty, upTo) - prev).coerceAtLeast(0)
      if (units > 0 || i == 0) cost += units * (amount(t, "unit_amount") ?: 0.0) + (amount(t, "flat_amount") ?: 0.0)
      if (qty <= upTo) break
      prev = upTo
    }
    return cost
  }

  /** [subscriptions] are Stripe subscription JSON objects (items, price tiers and discounts expanded). */
  fun compute(
    subscriptions: List<JSONObject>,
    onSkip: (String) -> Unit = {},
    include: (JSONObject) -> Boolean = { it.optString("status") in counted },
  ): MrrResult {
    val totals = HashMap<String, Double>()
    var subs = 0
    var skipped = 0
    for (sub in subscriptions) {
      if (!include(sub)) continue
      val currency = sub.optString("currency").lowercase()
      var subMonthly = 0.0
      val items = sub.optJSONObject("items")?.optJSONArray("data") ?: continue
      for (i in 0 until items.length()) {
        val item = items.getJSONObject(i)
        val price = item.optJSONObject("price") ?: item.optJSONObject("plan")
        if (price == null) { skipped++; onSkip("item without price"); continue }
        val recurring = price.optJSONObject("recurring")
        val interval = recurring?.optString("interval") ?: price.optString("interval")
        val count = recurring?.optInt("interval_count", 1) ?: price.optInt("interval_count", 1)
        val metered = (recurring?.optString("usage_type") ?: price.optString("usage_type")) == "metered"
        val scheme = price.optString("billing_scheme", "per_unit")
        // metered usage is unknown until invoicing -> count the committed minimum (usage = 0)
        val qty: Long = if (metered) 0 else if (item.isNull("quantity")) 1 else item.optLong("quantity", 1)
        val periodAmount: Double = if (scheme == "tiered") {
          val tiers = price.optJSONArray("tiers")
          if (tiers == null) { skipped++; onSkip("tiered price without expanded tiers (metered=$metered)"); continue }
          tieredCost(tiers, price.optString("tiers_mode", "graduated"), qty)
        } else {
          val unit = amount(price, "unit_amount") ?: amount(price, "amount") // legacy plans use 'amount'
          if (unit == null) { skipped++; onSkip("per_unit price without amount (metered=$metered)"); continue }
          unit * qty // metered per-unit -> 0 (no committed minimum)
        }
        subMonthly += periodAmount * monthlyFactor(interval, count)
      }
      subMonthly = applyDiscounts(sub, subMonthly)
      totals[currency] = (totals[currency] ?: 0.0) + subMonthly
      subs++
    }
    return MrrResult(totals.mapValues { Math.round(it.value) }, subs, skipped)
  }

  /**
   * Was [sub] paying at epoch-second [t]? Started on/before t, not yet ended, not in a trial, never an incomplete signup.
   * Uses the subscription's *current* items/prices (Stripe keeps no item history), so past months reflect
   * customers joining/leaving accurately but not past price or quantity changes.
   */
  fun payingAt(sub: JSONObject, t: Long): Boolean {
    if (sub.optString("status") in setOf("incomplete", "incomplete_expired")) return false
    val start = sub.optLong("start_date", sub.optLong("created", Long.MAX_VALUE))
    if (start > t) return false
    val ended = if (sub.isNull("ended_at")) null else sub.optLong("ended_at")
    if (ended != null && ended <= t) return false
    val ts = if (sub.isNull("trial_start")) null else sub.optLong("trial_start")
    val te = if (sub.isNull("trial_end")) null else sub.optLong("trial_end")
    if (ts != null && te != null && t >= ts && t < te) return false
    return true
  }

  /** MRR (primary-currency minor units) at each instant in [instants], oldest first. */
  fun history(subscriptions: List<JSONObject>, instants: List<Long>, currency: String): List<Long> =
    instants.map { t -> compute(subscriptions, include = { payingAt(it, t) }).minorUnitsByCurrency[currency] ?: 0L }

  /** End of each of the last [months] calendar months (UTC seconds); the final entry is [nowSec]. */
  fun monthEnds(nowSec: Long, months: Int): List<Long> {
    val cal = java.util.Calendar.getInstance(java.util.TimeZone.getTimeZone("UTC"))
    cal.timeInMillis = nowSec * 1000
    cal.set(java.util.Calendar.DAY_OF_MONTH, 1); cal.set(java.util.Calendar.HOUR_OF_DAY, 0)
    cal.set(java.util.Calendar.MINUTE, 0); cal.set(java.util.Calendar.SECOND, 0); cal.set(java.util.Calendar.MILLISECOND, 0)
    val out = ArrayList<Long>()
    for (k in months - 1 downTo 1) {
      val c = cal.clone() as java.util.Calendar
      c.add(java.util.Calendar.MONTH, -k + 1)
      out += c.timeInMillis / 1000 - 1 // last second of the earlier month
    }
    out += nowSec
    return out
  }

  private fun applyDiscounts(sub: JSONObject, monthly: Double): Double {
    val coupons = mutableListOf<JSONObject>()
    sub.optJSONArray("discounts")?.let { arr ->
      for (i in 0 until arr.length()) arr.optJSONObject(i)?.optJSONObject("coupon")?.let(coupons::add)
    }
    if (coupons.isEmpty()) sub.optJSONObject("discount")?.optJSONObject("coupon")?.let(coupons::add)
    var m = monthly
    for (c in coupons) {
      if (!c.isNull("percent_off") && c.has("percent_off")) m *= (1.0 - c.getDouble("percent_off") / 100.0)
      else if (!c.isNull("amount_off") && c.has("amount_off")) m -= c.getLong("amount_off").toDouble()
    }
    return if (m < 0) 0.0 else m
  }
}
