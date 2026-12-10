package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.SmsThreads.Convo
import dev.galaxypersonal.companion.SmsThreads.Msg
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SmsThreadsTest {
    private var now = 10_000_000L
    private var n = 0
    private val s = SmsThreads({ now }, { "t${++n}" })

    private fun convo(vararg m: Msg, key: String = "0|com.google.android.apps.messaging|1|null|10123") =
        Convo(key, "com.google.android.apps.messaging", "Messages", "Ada", false, m.toList(), canReply = true, canMarkRead = true)

    @Test fun newIncomingEmittedOnce() {
        val m1 = Msg("Ada", "hi", now + 1)
        val out = s.onPosted(convo(m1))
        val j = out.single()
        assertEquals("sms.message", j.getString("t"))
        assertEquals("hi", j.getString("text"))
        assertEquals("Ada", j.getString("from"))
        assertTrue(j.getBoolean("canReply"))
        // same notification re-posted (e.g. updated): nothing new
        assertTrue(s.onPosted(convo(m1)).isEmpty())
        // a second message in the thread: only that one
        val m2 = Msg("Ada", "there?", now + 5)
        assertEquals("there?", s.onPosted(convo(m1, m2)).single().getString("text"))
    }

    @Test fun ownMessagesNeverEchoed() {
        val mine = Msg(null, "my reply", now + 2)
        assertTrue(s.onPosted(convo(Msg("Ada", "hi", now + 1), mine)).size == 1)
        val selfNamed = Msg("Me", "also mine", now + 3, fromSelf = true)
        assertTrue(s.onPosted(convo(selfNamed)).isEmpty())
    }

    @Test fun historyBeforeStartIgnored() {
        val old = Msg("Ada", "yesterday", now - 86_400_000)
        val fresh = Msg("Ada", "now", now + 1)
        assertEquals(listOf("now"), s.onPosted(convo(old, fresh)).map { it.getString("text") })
    }

    @Test fun olderThanLastIgnoredEvenIfUnseen() {
        s.onPosted(convo(Msg("Ada", "b", now + 10)))
        assertTrue(s.onPosted(convo(Msg("Ada", "a", now + 5))).isEmpty())
    }

    @Test fun threadIdOpaqueStableAndCleared() {
        val key = "0|pkg|7|null|1"
        val a = s.onPosted(convo(Msg("Ada", "x", now + 1), key = key)).single().getString("thread")
        assertNotEquals(key, a)
        val b = s.onPosted(convo(Msg("Ada", "y", now + 2), key = key)).single().getString("thread")
        assertEquals(a, b)
        assertEquals(key, s.keyOf(a))
        val cleared = s.onRemoved(key)!!
        assertEquals("sms.cleared", cleared.getString("t")); assertEquals(a, cleared.getString("thread"))
        assertNull(s.onRemoved(key))
        assertNull(s.threadId(key))
    }

    @Test fun removedThenRepostedDoesNotResendOldMessages() {
        val key = "0|pkg|9|null|1"
        val m1 = Msg("Ada", "hi", now + 1)
        val first = s.onPosted(convo(m1, key = key)).single().getString("thread")
        s.onRemoved(key)
        now += 60_000
        assertTrue(s.onPosted(convo(m1, key = key)).isEmpty())   // same history reposted
        val again = s.onPosted(convo(m1, Msg("Ada", "new", now), key = key)).single()
        assertEquals("new", again.getString("text"))
        assertNotEquals(first, again.getString("thread"))   // the PC cleared the old thread: fresh opaque id
    }

    @Test fun attachmentsAsText() {
        assertEquals("[Photo]", SmsThreads.textOf(null, "image/jpeg"))
        assertEquals("hello", SmsThreads.textOf(" hello ", "image/jpeg"))
        assertEquals("", SmsThreads.textOf(null, null))
    }
}
