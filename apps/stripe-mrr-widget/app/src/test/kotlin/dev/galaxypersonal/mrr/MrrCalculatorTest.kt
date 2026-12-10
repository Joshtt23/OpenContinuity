package dev.galaxypersonal.mrr

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class MrrCalculatorTest {
  private fun sub(status: String, vararg items: String, discount: String? = null, currency: String = "usd") = JSONObject(
    """{"status":"$status","currency":"$currency","items":{"data":[${items.joinToString(",")}]}${discount?.let { ",\"discounts\":[{\"coupon\":$it}]" } ?: ""}}"""
  )
  private fun item(amount: Long?, interval: String, count: Int = 1, qty: Int = 1) =
    """{"quantity":$qty,"price":{"unit_amount":${amount ?: "null"},"recurring":{"interval":"$interval","interval_count":$count}}}"""

  @Test fun monthly_and_yearly_are_normalised() {
    val r = MrrCalculator.compute(listOf(
      sub("active", item(5000, "month")),            // $50/mo
      sub("active", item(120000, "year")),            // $1200/yr -> $100/mo
      sub("past_due", item(1000, "month", qty = 3)),  // 3 x $10
    ))
    assertEquals(18000L, r.minorUnitsByCurrency["usd"])
    assertEquals(3, r.subscriptionsCounted)
  }

  @Test fun trialing_and_canceled_are_excluded() {
    val r = MrrCalculator.compute(listOf(sub("trialing", item(5000, "month")), sub("canceled", item(5000, "month"))))
    assertEquals(0, r.subscriptionsCounted)
    assertEquals(null, r.minorUnitsByCurrency["usd"])
  }

  @Test fun quarterly_weekly_and_percent_coupon() {
    val r = MrrCalculator.compute(listOf(
      sub("active", item(30000, "month", count = 3)),                         // $300/quarter -> $100
      sub("active", item(1200, "week")),                                      // $12/wk -> $52
      sub("active", item(10000, "month"), discount = """{"percent_off":25}"""), // $75
    ))
    assertEquals(22700L, r.minorUnitsByCurrency["usd"])
  }

  @Test fun per_unit_without_amount_is_skipped_not_guessed() {
    val r = MrrCalculator.compute(listOf(sub("active", item(null, "month"), item(2000, "month"))))
    assertEquals(2000L, r.minorUnitsByCurrency["usd"])
    assertEquals(1, r.skippedItems)
  }

  // Enterprise shape seen in production: graduated, tier 1 = flat minimum covering N units, then per-unit overage.
  private fun minimumPrice(includedUpTo: Int, flat: Long, overage: Long, qty: Int, usage: String = "licensed") =
    """{"quantity":$qty,"price":{"billing_scheme":"tiered","tiers_mode":"graduated",
       "recurring":{"interval":"month","interval_count":1,"usage_type":"$usage"},
       "tiers":[{"up_to":$includedUpTo,"flat_amount":$flat,"unit_amount":0},{"up_to":null,"flat_amount":null,"unit_amount":$overage}]}}"""

  @Test fun enterprise_minimum_within_included_units() {
    // $500 minimum covers up to 333 units; qty 10 -> $500
    val r = MrrCalculator.compute(listOf(sub("active", minimumPrice(333, 50000, 150, qty = 10))))
    assertEquals(50000L, r.minorUnitsByCurrency["usd"])
  }

  @Test fun enterprise_minimum_plus_overage() {
    // $250 covers 1 unit, then $1.50/unit; qty 3 -> 250 + 2 x 1.50 = $253
    val r = MrrCalculator.compute(listOf(sub("active", minimumPrice(1, 25000, 150, qty = 3))))
    assertEquals(25300L, r.minorUnitsByCurrency["usd"])
  }

  @Test fun metered_enterprise_counts_committed_minimum_only() {
    val r = MrrCalculator.compute(listOf(sub("active", minimumPrice(100, 20000, 200, qty = 0, usage = "metered"))))
    assertEquals(20000L, r.minorUnitsByCurrency["usd"])
  }

  @Test fun tiered_without_tiers_is_skipped() {
    val r = MrrCalculator.compute(listOf(sub("active",
      """{"quantity":2,"price":{"billing_scheme":"tiered","tiers_mode":"graduated","recurring":{"interval":"month","interval_count":1,"usage_type":"licensed"}}}""")))
    assertEquals(1, r.skippedItems)
  }

  @Test fun history_follows_start_end_and_trial_dates() {
    fun dated(start: Long, ended: Long?, trialEnd: Long? = null, status: String = "active") = JSONObject(
      """{"status":"$status","currency":"usd","start_date":$start,"ended_at":${ended ?: "null"},
         "trial_start":${if (trialEnd != null) start else "null"},"trial_end":${trialEnd ?: "null"},
         "items":{"data":[${item(1000, "month")}]}}""")
    val subs = listOf(
      dated(100, null),                      // paying since t=100
      dated(100, 250, status = "canceled"),  // churned at 250
      dated(300, null, trialEnd = 400),      // trial 300-400, then paying
    )
    assertEquals(listOf(0L, 2000L, 1000L, 1000L, 2000L),
      MrrCalculator.history(subs, listOf(50L, 200L, 260L, 350L, 450L), "usd"))
  }

  @Test fun month_ends_are_twelve_with_now_last() {
    val now = 1796083200L // 2026-12-01T00:00:00Z
    val ends = MrrCalculator.monthEnds(now, 12)
    assertEquals(12, ends.size)
    assertEquals(now, ends.last())
    assertEquals(now - 1, ends[10]) // Nov 30 23:59:59
  }

  @Test fun format_whole_dollars() {
    assertEquals("$12,346", Store.format(MrrResult(mapOf("usd" to 1234567L), 1, 0)))
  }
}
