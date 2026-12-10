package dev.galaxypersonal.companion

import org.json.JSONObject

/**
 * Pure parts of [ActivityFeature] (no Android classes: JVM-unit-tested). Single-threaded (PhoneWorker).
 */

/** What a phone live activity (promoted / ongoing notification) shows, read from the notification. */
data class ActivitySnap(
    val pkg: String,
    val app: String,
    val title: String,
    val text: String? = null,
    val short: String? = null,
    val category: String? = null,
    val progress: Int? = null,
    val max: Int? = null,
    val indeterminate: Boolean = false,
    val chronoBase: Long? = null,
    val countDown: Boolean = false,
    val ongoing: Boolean = true,
    val promoted: Boolean = false,
)

/**
 * activity.update / activity.end for phone -> PC: opaque keys (the notification key never leaves the phone), at most one
 * update per second per key, unchanged payloads dropped, the icon only in the first update and when it changes.
 */
class ActivityTracker(private val clock: () -> Long, private val newId: () -> String) {

    sealed interface Offer {
        data class Send(val msg: JSONObject) : Offer
        /** Throttled: call [flush] for this key after [delayMs]. */
        data class Later(val delayMs: Long) : Offer
        /** Unchanged, or already waiting for a flush. */
        data object Drop : Offer
    }

    private class Entry(val id: String) {
        var lastBody: String? = null
        var iconHash: Int? = null
        var lastSentAt = Long.MIN_VALUE / 2
        var pending: Pair<ActivitySnap, String?>? = null
        var scheduled = false
    }

    private val entries = HashMap<String, Entry>()

    fun offer(nkey: String, snap: ActivitySnap, icon: String?): Offer {
        val e = entries.getOrPut(nkey) { Entry(newId()) }
        val body = body(e.id, snap).toString()
        val iconNew = icon != null && icon.hashCode() != e.iconHash
        if (body == e.lastBody && !iconNew) { e.pending = null; return Offer.Drop }
        val since = clock() - e.lastSentAt
        if (since < MIN_GAP_MS) {
            e.pending = snap to icon
            if (e.scheduled) return Offer.Drop
            e.scheduled = true
            return Offer.Later(MIN_GAP_MS - since)
        }
        return Offer.Send(commit(e, snap, icon, body))
    }

    /** The throttle delay for [nkey] passed: the latest pending update, if any is still different. */
    fun flush(nkey: String): JSONObject? {
        val e = entries[nkey] ?: return null
        e.scheduled = false
        val (snap, icon) = e.pending ?: return null
        e.pending = null
        val body = body(e.id, snap).toString()
        val iconNew = icon != null && icon.hashCode() != e.iconHash
        if (body == e.lastBody && !iconNew) return null
        return commit(e, snap, icon, body)
    }

    /** The notification was removed: activity.end if the PC knows it. */
    fun end(nkey: String): JSONObject? {
        val e = entries.remove(nkey) ?: return null
        return if (e.lastBody != null) JSONObject().put("t", "activity.end").put("key", e.id) else null
    }

    fun known(nkey: String) = entries.containsKey(nkey)

    /** Link dropped: forget everything (FoldLink itself ends the PC's copies on disconnect). */
    fun reset() = entries.clear()

    /** Resync while connected: activity.end for everything the PC knows, then forget it (all is sent again, with icons). */
    fun endAll(): List<JSONObject> {
        val out = entries.values.filter { it.lastBody != null }.map { JSONObject().put("t", "activity.end").put("key", it.id) }
        entries.clear()
        return out
    }

    private fun commit(e: Entry, snap: ActivitySnap, icon: String?, body: String): JSONObject {
        val m = JSONObject(body)
        if (icon != null && icon.hashCode() != e.iconHash) { m.put("icon", icon); e.iconHash = icon.hashCode() }
        e.lastBody = body
        e.lastSentAt = clock()
        return m.put("now", clock())
    }

    companion object {
        const val MIN_GAP_MS = 1_000L

        fun body(key: String, s: ActivitySnap): JSONObject {
            val m = JSONObject().put("t", "activity.update").put("key", key).put("pkg", s.pkg).put("app", s.app).put("title", s.title)
            s.text?.let { m.put("text", it) }
            s.short?.let { m.put("short", it) }
            s.category?.let { m.put("category", it) }
            if (s.indeterminate) m.put("indeterminate", true)
            else if (s.max != null && s.max > 0 && s.progress != null) m.put("progress", s.progress.coerceIn(0, s.max)).put("max", s.max)
            s.chronoBase?.let { m.put("chrono", JSONObject().put("base", it).put("countDown", s.countDown)) }
            return m.put("ongoing", s.ongoing).put("promoted", s.promoted)
        }
    }
}

/** PC -> phone: what Live Update to post for an activity.pc.update. */
data class PcLiveSpec(
    val key: String,
    val kind: String,
    val title: String,
    val text: String?,
    /** setShortCriticalText (status chip / Now Bar). */
    val short: String?,
    /** setWhen + setUsesChronometer + setChronometerCountDown when non-null. */
    val countDownTo: Long?,
    val progress: Int?,
    val indeterminate: Boolean,
)

object PcLive {
    /** null = malformed (no key / unknown kind). [now] = phone clock; endsAt is the PC's clock (assumed close). */
    fun map(m: JSONObject, now: Long): PcLiveSpec? {
        val key = m.optString("key").takeIf { it.isNotEmpty() } ?: return null
        val text = m.optString("text").takeIf { it.isNotEmpty() }
        return when (m.optString("kind")) {
            "timer" -> {
                val title = m.optString("title").ifEmpty { "Timer" }
                val paused = m.optBoolean("paused", false) || !m.has("endsAt")
                if (paused) {
                    val left = m.optLong("remainingMs", 0L).coerceAtLeast(0L)
                    PcLiveSpec(key, "timer", title, "Paused · ${clock(left)} left", clock(left), null, null, false)
                } else {
                    val end = m.optLong("endsAt")
                    // no short critical text: a fixed string would freeze the chip while the chronometer counts
                    PcLiveSpec(key, "timer", title, text, null, end, null, false)
                }
            }
            "progress" -> {
                val title = m.optString("title").ifEmpty { "Progress" }
                val ind = m.optBoolean("indeterminate", false) || !m.has("progress")
                val p = if (ind) null else m.optInt("progress").coerceIn(0, 100)
                PcLiveSpec(key, "progress", title, text, p?.let { "$it%" }, null, p, ind)
            }
            else -> null
        }
    }

    /** 0:42, 4:05, 1:02:03 (rounded up to the second, like a countdown shows). */
    fun clock(ms: Long): String {
        val s = (ms + 999) / 1000
        val h = s / 3600; val m = (s % 3600) / 60; val sec = s % 60
        return if (h > 0) String.format(java.util.Locale.ROOT, "%d:%02d:%02d", h, m, sec) else String.format(java.util.Locale.ROOT, "%d:%02d", m, sec)
    }
}
