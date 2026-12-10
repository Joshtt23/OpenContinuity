package dev.galaxypersonal.companion

import org.json.JSONObject

/**
 * Pure call-state fusion for [CallFeature] (no Android classes: JVM-unit-tested). Single-threaded: the caller confines
 * every call to one thread (PhoneWorker).
 *
 * Inputs: the telephony call state (IDLE / RINGING / OFFHOOK, from TelephonyCallback), the dialer's CallStyle
 * notification ([CallNote]), a missed-call notification, and the PC's call.answer / call.decline.
 * Outputs: the protocol messages to send (call.incoming / call.active / call.ended).
 *
 * Safety rules (spec): nothing is ever emitted for outgoing calls (IDLE -> OFFHOOK without RINGING); answer/decline only
 * act on the id of the call currently ringing; an emergency number can't be declined from the PC.
 */
class CallTracker(
    private val clock: () -> Long,
    private val newId: () -> String,
    /** TelephonyManager.isEmergencyNumber, injected. */
    private val isEmergency: (String) -> Boolean,
    /** ANSWER_PHONE_CALLS granted (TelecomManager.acceptRingingCall / endCall usable). */
    private val telecomOk: () -> Boolean,
) {
    enum class Phone { IDLE, RINGING, OFFHOOK }

    /** What the dialer notification tells us. Strings are already trimmed/blank -> null. */
    data class CallNote(
        val name: String? = null,
        val number: String? = null,
        val label: String? = null,
        /** Answer / decline PendingIntents exist and are not activities (usable from the background). */
        val answerPi: Boolean = false,
        val declinePi: Boolean = false,
        /** The notification key (stays on the phone): ties later updates/removals to this call. */
        val key: String? = null,
        /** EXTRA_CALL_TYPE == CALL_TYPE_INCOMING (not just the full-screen-intent heuristic). */
        val explicitIncoming: Boolean = true,
    )

    class Call(val id: String, var waiting: Boolean) {
        var key: String? = null
        var name: String? = null
        var number: String? = null
        var label: String? = null
        var photo: String? = null
        var answerPi = false
        var declinePi = false
        var announced = false
        var declinedByUs = false
        var answeredByUs = false
        var lastSent: String? = null
    }

    sealed interface Decision {
        data class Refuse(val reason: String) : Decision
        /** Answer: try TelecomManager first (if [telecom]), else the notification PI. */
        data class Answer(val telecom: Boolean, val pi: Boolean) : Decision
        /** Decline: waiting calls only through the notification PI (endCall would hang up the active call). */
        data class Decline(val telecom: Boolean, val pi: Boolean) : Decision
    }

    var phone = Phone.IDLE; private set
    /** The call ringing now (first incoming call, or a waiting call during an active one). */
    var ringing: Call? = null; private set
    /** Ids of calls reported as active (answered incoming calls), so call.ended can follow. */
    private val activeIds = mutableListOf<String>()
    private var earlyNote: CallNote? = null
    private var earlyAt = 0L
    /** Last missed call, enriched by a missed-call notification that may come a moment later. */
    private var lastMissed: Pair<Call, Long>? = null
    /** A waiting call whose notification went away without us acting: missed or not, decided by [waitingTimeout]. */
    var waitingEnding: Call? = null; private set

    /** TelephonyCallback.CallStateListener. Returns the messages to send. */
    fun onCallState(state: Phone): List<JSONObject> {
        val prev = phone
        phone = state
        val out = mutableListOf<JSONObject>()
        when (state) {
            Phone.RINGING -> if (prev != Phone.RINGING) {
                if (prev == Phone.OFFHOOK) {
                    // the active call ended while a second call was still ringing
                    activeIds.forEach { out += msg("call.ended").put("id", it).put("missed", false) }
                    activeIds.clear()
                    val w = ringing?.takeIf { it.waiting }
                    if (w != null) {   // same call (same id), now a plain ringing call: endCall is fine for it now
                        w.waiting = false
                        if (w.announced) announce(w, out)
                        return out
                    }
                }
                val c = Call(newId(), waiting = false)
                ringing = c
                val early = earlyNote?.takeIf { clock() - earlyAt < EARLY_MS }
                earlyNote = null
                if (early != null) { merge(c, early); announce(c, out) }
                // otherwise the caller waits up to RING_WAIT_MS for the notification, then calls ringTimeout
            }
            Phone.OFFHOOK -> {
                val c = ringing
                if (prev == Phone.RINGING && c != null && !c.waiting) {
                    // the ringing call was answered (on the phone or by us)
                    ringing = null
                    if (c.announced) { activeIds += c.id; out += msg("call.active").put("id", c.id) }
                }
                // IDLE -> OFFHOOK is an outgoing call: never reported
            }
            Phone.IDLE -> {
                ringing?.let { c ->
                    ringing = null
                    val missed = prev == Phone.RINGING && !c.waiting && !c.declinedByUs && !c.answeredByUs
                    if (c.announced || missed) out += ended(c, missed)
                    if (missed) lastMissed = c to clock()
                }
                activeIds.forEach { out += msg("call.ended").put("id", it).put("missed", false) }
                activeIds.clear()
            }
        }
        return out
    }

    /** RING_WAIT_MS after RINGING: announce with what we have, if not announced yet. */
    fun ringTimeout(id: String): List<JSONObject> {
        val c = ringing ?: return emptyList()
        if (c.id != id || c.announced || phone != Phone.RINGING) return emptyList()
        return mutableListOf<JSONObject>().also { announce(c, it) }
    }

    /** An incoming-call notification from the dialer was posted or updated. */
    fun onIncomingNote(n: CallNote): List<JSONObject> {
        val out = mutableListOf<JSONObject>()
        when (phone) {
            Phone.IDLE -> { earlyNote = n; earlyAt = clock() }   // notification before the RINGING callback
            Phone.RINGING -> ringing?.let { c -> merge(c, n); announce(c, out) }
            Phone.OFFHOOK -> {
                // call waiting: a second call rings during an active one (call state stays OFFHOOK). Only an explicit
                // CallStyle incoming notification counts, so an outgoing/ongoing call note never becomes a waiting call.
                if (!n.explicitIncoming) return out
                val c = ringing ?: Call(newId(), waiting = true).also { ringing = it }
                merge(c, n); announce(c, out)
            }
        }
        return out
    }

    /**
     * The incoming-call notification went away. Only matters for a waiting call (the call state doesn't change).
     * Answered/declined by us: reported now. Otherwise (answered or declined on the phone, or rang out) we wait
     * [WAITING_MISSED_WAIT_MS] for a missed-call notification; the caller then calls [waitingTimeout].
     */
    fun onIncomingNoteRemoved(key: String?): List<JSONObject> {
        val c = waitingFor(key) ?: return emptyList()
        ringing = null
        if (!c.announced) return emptyList()
        if (c.answeredByUs) { activeIds += c.id; return listOf(msg("call.active").put("id", c.id)) }
        if (c.declinedByUs) return listOf(ended(c, missed = false))
        waitingEnding = c
        return emptyList()
    }

    /**
     * The waiting call's notification (same key) changed to a non-incoming CallStyle: answered ([ongoing]) or no longer
     * ringing. WacOS must stop offering Answer/Decline (and the old decline intent must never be used).
     */
    fun onWaitingNoteNotIncoming(key: String, ongoing: Boolean): List<JSONObject> {
        val c = waitingFor(key) ?: return emptyList()
        if (c.key == null) return emptyList()   // can't tie it to this call
        ringing = null
        if (!c.announced) return emptyList()
        if (ongoing) { activeIds += c.id; return listOf(msg("call.active").put("id", c.id)) }
        return listOf(ended(c, missed = false))
    }

    /** No missed-call notification came for the ended waiting call: answered or declined on the phone (can't tell). */
    fun waitingTimeout(id: String): List<JSONObject> {
        val c = waitingEnding?.takeIf { it.id == id } ?: return emptyList()
        waitingEnding = null
        return listOf(ended(c, missed = false))
    }

    private fun waitingFor(key: String?): Call? {
        val c = ringing ?: return null
        if (!c.waiting) return null
        if (key != null && c.key != null && c.key != key) return null
        return c
    }

    /** A missed-call notification: re-send call.ended with the caller's name/number if we lacked them. */
    fun onMissedNote(n: CallNote): List<JSONObject> {
        waitingEnding?.let { c ->   // the ended waiting call was missed
            waitingEnding = null
            if (c.name == null) c.name = n.name
            if (c.number == null) c.number = n.number
            return listOf(ended(c, missed = true))
        }
        val (c, at) = lastMissed ?: return emptyList()
        if (clock() - at > MISSED_ENRICH_MS) { lastMissed = null; return emptyList() }
        lastMissed = null
        if (c.name != null || c.number != null) return emptyList()
        c.name = n.name; c.number = n.number
        if (c.name == null && c.number == null) return emptyList()
        return listOf(ended(c, missed = true))
    }

    /** A photo for the ringing call arrived (encoded off the main thread). */
    fun onPhoto(id: String, photo: String): List<JSONObject> {
        val c = ringing?.takeIf { it.id == id } ?: return emptyList()
        if (c.photo == photo) return emptyList()
        c.photo = photo
        return if (c.announced) mutableListOf<JSONObject>().also { announce(c, it) } else emptyList()
    }

    /**
     * [deviceNow] = the device call state read right before acting (the call-state callback can lag): a plain ringing
     * call must still be RINGING (so a queued Decline never hangs up a call just answered on the phone); a waiting call
     * needs OFFHOOK (its own notification still being incoming is tracked by key, see [onWaitingNoteNotIncoming]).
     */
    fun answer(id: String, deviceNow: Phone): Decision {
        val c = ringing
        if (c == null || c.id != id || !stillRinging(c, deviceNow)) return Decision.Refuse("not-ringing")
        val telecom = telecomOk()
        if (!telecom && !c.answerPi) return Decision.Refuse("no-permission")
        return Decision.Answer(telecom, c.answerPi)
    }

    fun decline(id: String, deviceNow: Phone): Decision {
        val c = ringing
        if (c == null || c.id != id || !stillRinging(c, deviceNow)) return Decision.Refuse("not-ringing")
        if (emergency(c)) return Decision.Refuse("emergency")
        if (c.waiting) return if (c.declinePi) Decision.Decline(false, true) else Decision.Refuse("no-decline-action")
        val telecom = telecomOk()
        if (!telecom && !c.declinePi) return Decision.Refuse("no-permission")
        return Decision.Decline(telecom, c.declinePi)
    }

    /** Record the outcome of an answer/decline we performed (so the IDLE that follows is not a missed call). */
    fun acted(id: String, action: String, ok: Boolean) {
        val c = ringing?.takeIf { it.id == id } ?: return
        if (action == "answer") c.answeredByUs = ok else c.declinedByUs = ok
    }

    /** Link dropped / listener unregistered: forget everything (missed calls while disconnected are not reported). */
    fun reset() {
        phone = Phone.IDLE; ringing = null; activeIds.clear(); earlyNote = null; lastMissed = null; waitingEnding = null
    }

    private fun stillRinging(c: Call, deviceNow: Phone) =
        if (c.waiting) deviceNow == Phone.OFFHOOK else deviceNow == Phone.RINGING

    private fun emergency(c: Call) = c.number?.let { isEmergency(it) } == true

    private fun merge(c: Call, n: CallNote) {
        n.name?.let { c.name = it }
        n.number?.let { c.number = it }
        n.label?.let { c.label = it }
        n.key?.let { c.key = it }
        c.answerPi = n.answerPi
        c.declinePi = n.declinePi
    }

    /** call.incoming, sent again with the same id when something changed. */
    private fun announce(c: Call, out: MutableList<JSONObject>) {
        val em = emergency(c)
        val telecom = telecomOk()
        val m = JSONObject().put("t", "call.incoming").put("id", c.id)
        c.name?.let { m.put("name", it) }
        c.number?.let { m.put("number", it) }
        c.label?.let { m.put("label", it) }
        c.photo?.let { m.put("photo", it) }
        m.put("emergency", em).put("waiting", c.waiting)
            .put("canAnswer", telecom || c.answerPi)
            .put("canDecline", !em && (if (c.waiting) c.declinePi else telecom || c.declinePi))
        val key = m.toString()
        c.announced = true
        if (key == c.lastSent) return
        c.lastSent = key
        out += m.put("now", clock())
    }

    private fun ended(c: Call, missed: Boolean): JSONObject {
        val m = msg("call.ended").put("id", c.id).put("missed", missed)
        c.name?.let { m.put("name", it) }
        c.number?.let { m.put("number", it) }
        return m
    }

    private fun msg(t: String) = JSONObject().put("t", t).put("now", clock())

    companion object {
        const val RING_WAIT_MS = 1_500L
        const val WAITING_MISSED_WAIT_MS = 2_000L

        /** "+1 (555) 010-0000", "5550100", "*86": digits with phone punctuation, at least 3 digits. */
        fun looksLikeNumber(s: String): Boolean =
            s.count { it.isDigit() } >= 3 && s.all { it.isDigit() || it in "+-() .*#/" }

        private const val EARLY_MS = 5_000L
        private const val MISSED_ENRICH_MS = 15_000L
    }
}
