package dev.galaxypersonal.companion

import org.json.JSONObject

/**
 * Pure part of [SmsFeature] (no Android classes: JVM-unit-tested). Single-threaded (PhoneWorker).
 *
 * Maps a messaging notification (by its notification key, which never leaves the phone) to an opaque thread id, and
 * picks out the messages that are new and incoming: newer than the last one seen in that thread, not seen before (hash),
 * not from the phone's own user, and not older than when the listener started (no flood of old conversations).
 */
class SmsThreads(
    private val clock: () -> Long,
    private val newId: () -> String,
    /** Messages older than this at first sight are history, not news. */
    private val startedAt: Long = clock(),
) {
    data class Msg(
        /** Sender display name; null = the phone's user (MessagingStyle convention). */
        val sender: String?,
        val text: String,
        val ts: Long,
        /** true if the sender is the MessagingStyle user (our own message, e.g. a reply we just sent). */
        val fromSelf: Boolean = sender == null,
    )

    data class Convo(
        val key: String,
        val pkg: String,
        val app: String,
        val title: String,
        val group: Boolean,
        val msgs: List<Msg>,
        val canReply: Boolean,
        val canMarkRead: Boolean,
    )

    private class Thread(val id: String) {
        var lastTs = 0L
        val seen = LinkedHashSet<Int>()
    }

    private val byKey = HashMap<String, Thread>()
    /** Removed notification key -> (its last thread state, removed at): a repost within [TOMBSTONE_MS] keeps lastTs/seen. */
    private val tombstones = HashMap<String, Pair<Thread, Long>>()

    fun threadId(key: String): String? = byKey[key]?.id
    fun keyOf(thread: String): String? = byKey.entries.firstOrNull { it.value.id == thread }?.key

    /** A messaging notification was posted/updated: the sms.message lines to send (maybe none). */
    fun onPosted(c: Convo): List<JSONObject> {
        val th = byKey.getOrPut(c.key) { revive(c.key) }
        val floor = maxOf(th.lastTs, startedAt - GRACE_MS)
        val out = mutableListOf<JSONObject>()
        for (m in c.msgs.sortedBy { it.ts }) {
            val h = hash(m)
            if (h in th.seen) continue
            remember(th, h)
            if (m.ts > th.lastTs) th.lastTs = m.ts
            if (m.fromSelf || m.ts < floor && m.ts != 0L) continue
            if (m.text.isEmpty()) continue
            out += JSONObject().put("t", "sms.message").put("thread", th.id).put("app", c.app).put("pkg", c.pkg)
                .put("title", c.title).put("group", c.group).put("from", m.sender ?: c.title).put("text", m.text)
                .put("ts", if (m.ts != 0L) m.ts else clock())
                .put("canReply", c.canReply).put("canMarkRead", c.canMarkRead)
        }
        return out
    }

    /** The notification is gone (read on the phone, dismissed): sms.cleared, and the mapping is dropped. */
    fun onRemoved(key: String): JSONObject? {
        val th = byKey.remove(key) ?: return null
        prune()
        tombstones[key] = th to clock()
        return JSONObject().put("t", "sms.cleared").put("thread", th.id)
    }

    /** New opaque id (the PC already cleared the old thread), but the old dedup state if the key was seen recently. */
    private fun revive(key: String): Thread {
        prune()
        val old = tombstones.remove(key)?.first ?: return Thread(newId())
        return Thread(newId()).also { it.lastTs = old.lastTs; it.seen.addAll(old.seen) }
    }

    private fun prune() {
        val cut = clock() - TOMBSTONE_MS
        tombstones.entries.removeAll { it.value.second < cut }
    }

    private fun remember(th: Thread, h: Int) {
        th.seen += h
        if (th.seen.size > MAX_SEEN) th.seen.remove(th.seen.first())
    }

    private fun hash(m: Msg) = (m.ts.hashCode() * 31 + (m.sender ?: "").hashCode()) * 31 + m.text.hashCode()

    companion object {
        private const val GRACE_MS = 5_000L
        private const val MAX_SEEN = 100
        private const val TOMBSTONE_MS = 60 * 60_000L
        const val MAX_REPLY = 2000

        /** Image/attachment messages carry a data URI and maybe no text. */
        fun textOf(text: String?, mime: String?): String = when {
            !text.isNullOrBlank() -> text.trim()
            mime?.startsWith("image/") == true -> "[Photo]"
            mime?.startsWith("video/") == true -> "[Video]"
            mime?.startsWith("audio/") == true -> "[Audio]"
            mime != null -> "[Attachment]"
            else -> ""
        }
    }
}
