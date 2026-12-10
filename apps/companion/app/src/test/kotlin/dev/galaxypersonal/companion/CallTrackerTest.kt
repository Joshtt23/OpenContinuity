package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.CallTracker.Decision
import dev.galaxypersonal.companion.CallTracker.Phone
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CallTrackerTest {
    private var now = 1_000_000L
    private var n = 0
    private var telecom = true
    private val t = CallTracker({ now }, { "c${++n}" }, { it == "911" || it == "112" }, { telecom })

    private fun ringAndAnnounce(note: CallTracker.CallNote = CallTracker.CallNote(name = "Ada", number = "5550100")): String {
        assertTrue(t.onCallState(Phone.RINGING).isEmpty())
        val out = t.onIncomingNote(note)
        assertEquals("call.incoming", out.single().getString("t"))
        return out.single().getString("id")
    }

    @Test fun ringingThenIdleIsMissed() {
        val id = ringAndAnnounce()
        val out = t.onCallState(Phone.IDLE)
        val e = out.single()
        assertEquals("call.ended", e.getString("t"))
        assertEquals(id, e.getString("id"))
        assertTrue(e.getBoolean("missed"))
        assertEquals("Ada", e.getString("name"))
        assertEquals("5550100", e.getString("number"))
    }

    @Test fun declinedByUsIsNotMissed() {
        val id = ringAndAnnounce()
        val d = t.decline(id, Phone.RINGING)
        assertEquals(Decision.Decline(telecom = true, pi = false), d)
        t.acted(id, "decline", true)
        assertFalse(t.onCallState(Phone.IDLE).single().getBoolean("missed"))
    }

    @Test fun failedDeclineStillCountsAsMissed() {
        val id = ringAndAnnounce()
        t.acted(id, "decline", true)
        t.acted(id, "decline", false)
        assertTrue(t.onCallState(Phone.IDLE).single().getBoolean("missed"))
    }

    @Test fun answeredBecomesActiveThenEndsNotMissed() {
        val id = ringAndAnnounce()
        assertTrue(t.answer(id, Phone.RINGING) is Decision.Answer)
        val a = t.onCallState(Phone.OFFHOOK).single()
        assertEquals("call.active", a.getString("t")); assertEquals(id, a.getString("id"))
        val e = t.onCallState(Phone.IDLE).single()
        assertEquals("call.ended", e.getString("t")); assertFalse(e.getBoolean("missed"))
    }

    @Test fun staleIdIgnored() {
        val id = ringAndAnnounce()
        assertEquals(Decision.Refuse("not-ringing"), t.answer("other", Phone.RINGING))
        assertEquals(Decision.Refuse("not-ringing"), t.decline("other", Phone.RINGING))
        t.onCallState(Phone.IDLE)
        assertEquals(Decision.Refuse("not-ringing"), t.answer(id, Phone.RINGING))   // the call is over
    }

    @Test fun emergencyRefusesDecline() {
        val id = ringAndAnnounce(CallTracker.CallNote(number = "911"))
        val inc = t.ringing!!
        assertTrue(inc.announced)
        assertEquals(Decision.Refuse("emergency"), t.decline(id, Phone.RINGING))
        assertTrue(t.answer(id, Phone.RINGING) is Decision.Answer)
    }

    @Test fun emergencyFlagsInIncoming() {
        t.onCallState(Phone.RINGING)
        val m = t.onIncomingNote(CallTracker.CallNote(number = "112")).single()
        assertTrue(m.getBoolean("emergency"))
        assertFalse(m.getBoolean("canDecline"))
        assertTrue(m.getBoolean("canAnswer"))
    }

    @Test fun outgoingCallEmitsNothing() {
        assertTrue(t.onCallState(Phone.OFFHOOK).isEmpty())
        assertTrue(t.onCallState(Phone.IDLE).isEmpty())
    }

    @Test fun ringTimeoutAnnouncesWithoutNotification() {
        t.onCallState(Phone.RINGING)
        val id = t.ringing!!.id
        assertTrue(t.ringTimeout("wrong").isEmpty())
        val m = t.ringTimeout(id).single()
        assertEquals("call.incoming", m.getString("t"))
        assertFalse(m.has("name"))
        assertTrue(t.ringTimeout(id).isEmpty())   // only once
    }

    @Test fun earlyNotificationMergedOnRinging() {
        assertTrue(t.onIncomingNote(CallTracker.CallNote(name = "Bob")).isEmpty())
        now += 200
        val m = t.onCallState(Phone.RINGING).single()
        assertEquals("Bob", m.getString("name"))
    }

    @Test fun updateResentOnlyWhenChanged() {
        val id = ringAndAnnounce()
        assertTrue(t.onIncomingNote(CallTracker.CallNote(name = "Ada", number = "5550100")).isEmpty())
        val upd = t.onPhoto(id, "AAAA").single()
        assertEquals(id, upd.getString("id")); assertEquals("AAAA", upd.getString("photo"))
    }

    @Test fun callWaitingDeclineOnlyThroughNotification() {
        ringAndAnnounce()
        t.onCallState(Phone.OFFHOOK)
        // second call while the first is active: no RINGING, only the notification
        val w = t.onIncomingNote(CallTracker.CallNote(name = "Cy", declinePi = false)).single()
        assertTrue(w.getBoolean("waiting"))
        assertFalse(w.getBoolean("canDecline"))
        val wid = w.getString("id")
        assertEquals(Decision.Refuse("no-decline-action"), t.decline(wid, Phone.OFFHOOK))
        t.onIncomingNote(CallTracker.CallNote(name = "Cy", declinePi = true))
        assertEquals(Decision.Decline(telecom = false, pi = true), t.decline(wid, Phone.OFFHOOK))
        t.acted(wid, "decline", true)
        val end = t.onIncomingNoteRemoved(null).single()
        assertEquals("call.ended", end.getString("t")); assertEquals(wid, end.getString("id"))
    }

    @Test fun notRingingAnyMoreRefusesBeforeActing() {
        // the call was answered on the phone but the OFFHOOK callback hasn't arrived yet: a queued Decline must not act
        val id = ringAndAnnounce()
        assertEquals(Decision.Refuse("not-ringing"), t.decline(id, Phone.IDLE))
        assertEquals(Decision.Refuse("not-ringing"), t.answer(id, Phone.IDLE))
        assertEquals(Decision.Refuse("not-ringing"), t.decline(id, Phone.OFFHOOK))   // answered on the phone, callback late
    }

    @Test fun waitingCallNeedsActiveCall() {
        val wid = startWaiting()
        assertEquals(Decision.Refuse("not-ringing"), t.decline(wid, Phone.IDLE))
        assertEquals(Decision.Decline(telecom = false, pi = true), t.decline(wid, Phone.OFFHOOK))
    }

    private fun startWaiting(key: String = "k2"): String {
        ringAndAnnounce()
        t.onCallState(Phone.OFFHOOK)
        return t.onIncomingNote(CallTracker.CallNote(name = "Cy", declinePi = true, key = key)).single().getString("id")
    }

    @Test fun waitingNoteTurnedOngoingIsActiveAndNotDeclinable() {
        val wid = startWaiting()
        assertTrue(t.onWaitingNoteNotIncoming("other", ongoing = true).isEmpty())   // another call's note
        val a = t.onWaitingNoteNotIncoming("k2", ongoing = true).single()
        assertEquals("call.active", a.getString("t")); assertEquals(wid, a.getString("id"))
        assertEquals(Decision.Refuse("not-ringing"), t.decline(wid, Phone.OFFHOOK))   // the stale decline intent is never used
        // both calls end together
        assertEquals(2, t.onCallState(Phone.IDLE).count { it.getString("t") == "call.ended" })
    }

    @Test fun activeEndsWhileWaitingRingsKeepsSameId() {
        val first = ringAndAnnounce()
        t.onCallState(Phone.OFFHOOK)
        val wid = t.onIncomingNote(CallTracker.CallNote(name = "Cy", key = "k2")).single().getString("id")
        val out = t.onCallState(Phone.RINGING)
        val ended = out.single { it.getString("t") == "call.ended" }
        assertEquals(first, ended.getString("id")); assertFalse(ended.getBoolean("missed"))
        val inc = out.single { it.getString("t") == "call.incoming" }
        assertEquals(wid, inc.getString("id")); assertFalse(inc.getBoolean("waiting")); assertTrue(inc.getBoolean("canDecline"))
        assertEquals(Decision.Decline(telecom = true, pi = false), t.decline(wid, Phone.RINGING))   // endCall is safe now
        assertTrue(t.onCallState(Phone.IDLE).single().getBoolean("missed"))
    }

    @Test fun outgoingOrOngoingNoteNeverBecomesWaitingCall() {
        t.onCallState(Phone.OFFHOOK)   // outgoing call
        assertTrue(t.onIncomingNote(CallTracker.CallNote(name = "Me", explicitIncoming = false)).isEmpty())
        assertNull(t.ringing)
    }

    @Test fun waitingCallRangOutIsMissed() {
        val wid = startWaiting()
        assertTrue(t.onIncomingNoteRemoved("other").isEmpty())   // not this call's notification
        assertTrue(t.onIncomingNoteRemoved("k2").isEmpty())      // undecided: wait for a missed-call notification
        val e = t.onMissedNote(CallTracker.CallNote(number = "5550123")).single()
        assertEquals(wid, e.getString("id")); assertTrue(e.getBoolean("missed")); assertEquals("Cy", e.getString("name"))
        assertTrue(t.waitingTimeout(wid).isEmpty())
    }

    @Test fun waitingCallEndedWithoutMissedNoteIsNotMissed() {
        val wid = startWaiting()
        t.onIncomingNoteRemoved("k2")
        val e = t.waitingTimeout(wid).single()
        assertEquals(wid, e.getString("id")); assertFalse(e.getBoolean("missed"))
    }

    @Test fun noPermissionNoPiRefused() {
        telecom = false
        val id = ringAndAnnounce()
        assertEquals(Decision.Refuse("no-permission"), t.answer(id, Phone.RINGING))
        assertEquals(Decision.Refuse("no-permission"), t.decline(id, Phone.RINGING))
    }

    @Test fun missedNoteEnrichesUnknownCaller() {
        t.onCallState(Phone.RINGING)
        val id = t.ringing!!.id
        t.ringTimeout(id)
        assertTrue(t.onCallState(Phone.IDLE).single().getBoolean("missed"))
        now += 2_000
        val e = t.onMissedNote(CallTracker.CallNote(number = "5550199")).single()
        assertEquals(id, e.getString("id")); assertEquals("5550199", e.getString("number"))
    }

    @Test fun looksLikeNumber() {
        assertTrue(CallTracker.looksLikeNumber("+1 (555) 010-0000"))
        assertFalse(CallTracker.looksLikeNumber("Ada Lovelace"))
        assertFalse(CallTracker.looksLikeNumber("12"))
    }
}
