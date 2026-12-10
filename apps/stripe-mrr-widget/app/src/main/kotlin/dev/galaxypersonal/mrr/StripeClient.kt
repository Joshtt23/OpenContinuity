package dev.galaxypersonal.mrr

import android.util.Base64
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

/** Minimal read-only Stripe client: only lists subscriptions. No SDK, no other endpoints. */
class StripeClient(private val apiKey: String) {
  init {
    require(apiKey.startsWith("rk_")) { "Use a restricted key (rk_...) with read-only Subscriptions access" }
  }

  /** Current paying subscriptions (active + past_due). */
  fun listSubscriptions(): List<JSONObject> = list(listOf("active", "past_due"))

  /** Every subscription incl. canceled - needed to rebuild past months. */
  fun listAllSubscriptions(): List<JSONObject> = list(listOf("all"))

  private fun list(statuses: List<String>): List<JSONObject> {
    val out = ArrayList<JSONObject>()
    for (status in statuses) {
      var startingAfter: String? = null
      do {
        val params = buildList {
          add("status" to status); add("limit" to "100")
          add("expand[]" to "data.discounts")
          startingAfter?.let { add("starting_after" to it) }
        }.joinToString("&") { (k, v) -> URLEncoder.encode(k, "UTF-8") + "=" + URLEncoder.encode(v, "UTF-8") }
        val page = get("https://api.stripe.com/v1/subscriptions?$params")
        val data = page.getJSONArray("data")
        for (i in 0 until data.length()) out += data.getJSONObject(i)
        startingAfter = if (page.optBoolean("has_more") && data.length() > 0) data.getJSONObject(data.length() - 1).getString("id") else null
      } while (startingAfter != null)
    }
    attachTiers(out)
    return out
  }

  /**
   * Stripe won't expand data.items.data.price.tiers in a subscription list (max 4 expansion levels), so tiered
   * prices come back without tiers. Fetch each distinct tiered price once (GET /v1/prices/{id}?expand[]=tiers)
   * and graft the tiers in. Needs read access to Prices (part of the Products permission).
   */
  private fun attachTiers(subs: List<JSONObject>) {
    val cache = HashMap<String, org.json.JSONArray>()
    for (sub in subs) {
      val items = sub.optJSONObject("items")?.optJSONArray("data") ?: continue
      for (i in 0 until items.length()) {
        val price = items.getJSONObject(i).optJSONObject("price") ?: continue
        if (price.optString("billing_scheme") != "tiered" || price.has("tiers")) continue
        val id = price.getString("id")
        val tiers = cache.getOrPut(id) { get("https://api.stripe.com/v1/prices/${URLEncoder.encode(id, "UTF-8")}?expand%5B%5D=tiers").getJSONArray("tiers") }
        price.put("tiers", tiers)
      }
    }
  }

  private fun get(url: String): JSONObject {
    val conn = (URL(url).openConnection() as HttpURLConnection).apply {
      requestMethod = "GET"
      connectTimeout = 15_000; readTimeout = 20_000
      setRequestProperty("Authorization", "Basic " + Base64.encodeToString("$apiKey:".toByteArray(), Base64.NO_WRAP))
    }
    try {
      val code = conn.responseCode
      val body = (if (code in 200..299) conn.inputStream else conn.errorStream)?.bufferedReader()?.use { it.readText() } ?: ""
      if (code !in 200..299) {
        val msg = runCatching { JSONObject(body).getJSONObject("error").getString("message") }.getOrDefault("HTTP $code")
        throw IllegalStateException("Stripe: $msg")
      }
      return JSONObject(body)
    } finally { conn.disconnect() }
  }
}
