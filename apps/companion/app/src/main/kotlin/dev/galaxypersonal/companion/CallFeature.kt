package dev.galaxypersonal.companion

import android.Manifest
import android.annotation.SuppressLint
import android.app.Notification
import android.app.PendingIntent
import android.app.Person
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.ContactsContract
import android.service.notification.StatusBarNotification
import android.telecom.TelecomManager
import android.telephony.TelephonyCallback
import android.telephony.TelephonyManager
import android.util.Log
import androidx.core.os.BundleCompat
import org.json.JSONObject
import java.util.UUID

/**
 * "Phone in WacOS" item #1: incoming calls on the PC (WacOS island), Answer / Decline from the PC, missed-call notice.
 *
 * Phone -> PC  call.incoming, call.active, call.ended, call.result   PC -> phone  call.answer {id}, call.decline {id}
 *
 * Sources: the telephony call state (TelephonyCallback, needs READ_PHONE_STATE; registered while the link is up) fused
 * with the dialer's incoming-call notification (CallStyle: caller Person, answer/decline intents, verification text).
 * Answer = TelecomManager.acceptRingingCall, Decline = TelecomManager.endCall (both need ANSWER_PHONE_CALLS); fallback =
 * the notification's own answer/decline PendingIntent, only when it is not an activity (no background activity starts).
 * The call audio stays on the phone. Logic lives in [CallTracker]; everything here runs on [PhoneWorker].
 */
object CallFeature : Feature {
    private const val TAG = "CallFeature"
    override val types = setOf("call.answer", "call.decline")

    private val DIALERS = setOf("com.samsung.android.incallui", "com.samsung.android.dialer", "com.google.android.dialer")
    private const val PHOTO_PX = 128
    private const val PHOTO_MAX = 48 * 1024

    @Volatile private var app: Context? = null
    private val tracker = CallTracker(
        clock = System::currentTimeMillis,
        newId = { UUID.randomUUID().toString().substring(0, 13) },
        isEmergency = { n -> app?.let { c -> runCatching { c.getSystemService(TelephonyManager::class.java).isEmergencyNumber(n) }.getOrDefault(false) } ?: false },
        telecomOk = { app?.let { granted(it, Manifest.permission.ANSWER_PHONE_CALLS) } ?: false },
    )
    private var callback: TelephonyCallback? = null
    private var answerPi: PendingIntent? = null
    private var declinePi: PendingIntent? = null
    private var ringTimeout: Runnable? = null
    private var photoFor: String? = null

    // ---- link lifecycle --------------------------------------------------------------------------------------------

    override fun onConnected(c: Context) { app = c.applicationContext; PhoneWorker.post { register(c.applicationContext) } }

    override fun onDisconnected(c: Context) { PhoneWorker.post { unregister(c.applicationContext) } }

    /** After the owner granted READ_PHONE_STATE in the app: start listening if the link is up. */
    fun refresh(c: Context) { if (LinkService.connected) onConnected(c) }

    private fun register(c: Context) {
        if (callback != null || !granted(c, Manifest.permission.READ_PHONE_STATE)) return
        val cb = object : TelephonyCallback(), TelephonyCallback.CallStateListener {
            override fun onCallStateChanged(state: Int) = onState(c, state)
        }
        runCatching { c.getSystemService(TelephonyManager::class.java).registerTelephonyCallback(PhoneWorker.executor, cb) }
            .onSuccess { callback = cb; Log.i(TAG, "call state listener registered") }
            .onFailure { Log.w(TAG, "register: ${it.javaClass.simpleName}") }
    }

    private fun unregister(c: Context) {
        callback?.let { cb -> runCatching { c.getSystemService(TelephonyManager::class.java).unregisterTelephonyCallback(cb) } }
        callback = null
        ringTimeout?.let { PhoneWorker.cancel(it) }; ringTimeout = null
        tracker.reset(); answerPi = null; declinePi = null; photoFor = null
    }

    private fun onState(c: Context, state: Int) {
        val s = when (state) {
            TelephonyManager.CALL_STATE_RINGING -> CallTracker.Phone.RINGING
            TelephonyManager.CALL_STATE_OFFHOOK -> CallTracker.Phone.OFFHOOK
            else -> CallTracker.Phone.IDLE
        }
        send(tracker.onCallState(s))
        val r = tracker.ringing
        if (s == CallTracker.Phone.RINGING && r != null && !r.announced) {
            ringTimeout?.let { PhoneWorker.cancel(it) }
            val id = r.id
            ringTimeout = Runnable { send(tracker.ringTimeout(id)) }.also { PhoneWorker.postDelayed(CallTracker.RING_WAIT_MS, it) }
        }
        if (tracker.ringing == null) { answerPi = null; declinePi = null }
        loadPhoto(c)
    }

    // ---- notifications (from PhoneListener, on PhoneWorker) --------------------------------------------------------

    fun onPosted(c: Context, sbn: StatusBarNotification) {
        if (sbn.packageName !in DIALERS) return
        val n = sbn.notification
        when (n.category) {
            Notification.CATEGORY_CALL -> {
                PhoneUtil.logShape(c, "call", sbn)
                if (callback == null) return
                val type = n.extras.getInt(Notification.EXTRA_CALL_TYPE, 0)
                if (!isIncoming(n)) {
                    // e.g. the waiting call's notification became the ongoing-call notification: it was answered
                    send(tracker.onWaitingNoteNotIncoming(sbn.key, type == Notification.CallStyle.CALL_TYPE_ONGOING))
                    if (tracker.ringing == null) { answerPi = null; declinePi = null }
                    return
                }
                val a = PhoneUtil.pendingExtra(n, Notification.EXTRA_ANSWER_INTENT)
                val d = PhoneUtil.pendingExtra(n, Notification.EXTRA_DECLINE_INTENT)
                answerPi = a; declinePi = d
                send(tracker.onIncomingNote(note(n).copy(answerPi = PhoneUtil.usable(a), declinePi = PhoneUtil.usable(d),
                    key = sbn.key, explicitIncoming = type == Notification.CallStyle.CALL_TYPE_INCOMING)))
                loadPhoto(c, n)
            }
            Notification.CATEGORY_MISSED_CALL -> {
                PhoneUtil.logShape(c, "missed", sbn)
                if (callback != null) send(tracker.onMissedNote(note(n)))
            }
        }
    }

    fun onRemoved(c: Context, sbn: StatusBarNotification) {
        if (sbn.packageName !in DIALERS || sbn.notification.category != Notification.CATEGORY_CALL) return
        if (!isIncoming(sbn.notification)) return
        send(tracker.onIncomingNoteRemoved(sbn.key))
        if (tracker.ringing == null) { answerPi = null; declinePi = null }
        tracker.waitingEnding?.let { w ->
            val id = w.id   // missed or not: decided by a missed-call notification within the wait, else not missed
            PhoneWorker.postDelayed(CallTracker.WAITING_MISSED_WAIT_MS, Runnable { send(tracker.waitingTimeout(id)) })
        }
    }

    /** CallStyle incoming; without CallStyle (older dialers): a full-screen call notification with no running timer. */
    private fun isIncoming(n: Notification): Boolean {
        val type = n.extras.getInt(Notification.EXTRA_CALL_TYPE, 0)
        if (type != 0) return type == Notification.CallStyle.CALL_TYPE_INCOMING
        return n.fullScreenIntent != null && !n.extras.getBoolean(Notification.EXTRA_SHOW_CHRONOMETER)
    }

    private fun note(n: Notification): CallTracker.CallNote {
        val e = n.extras
        val person = BundleCompat.getParcelable(e, Notification.EXTRA_CALL_PERSON, Person::class.java)
        var name = PhoneUtil.str(person?.name) ?: PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TITLE))
        var number = person?.uri?.let { Uri.parse(it) }?.takeIf { it.scheme == "tel" }?.schemeSpecificPart?.let { PhoneUtil.str(it) }
        if (name != null && CallTracker.looksLikeNumber(name)) { if (number == null) number = name; name = null }
        if (number == null) PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TEXT))?.takeIf { CallTracker.looksLikeNumber(it) }?.let { number = it }
        val label = PhoneUtil.str(e.getCharSequence(Notification.EXTRA_VERIFICATION_TEXT))
        return CallTracker.CallNote(name = name, number = number, label = label)
    }

    /** Caller photo: the CallStyle Person icon, else the contact's thumbnail (READ_CONTACTS). Once per call. */
    private fun loadPhoto(c: Context, n: Notification? = null) {
        val call = tracker.ringing ?: return
        if (photoFor == call.id) return
        val icon = n?.extras?.let { BundleCompat.getParcelable(it, Notification.EXTRA_CALL_PERSON, Person::class.java) }?.icon
        var bmp = PhoneUtil.iconBitmap(c, icon, PHOTO_PX)
        if (bmp == null) {
            val number = call.number ?: return   // try again when the notification brings the number
            if (!granted(c, Manifest.permission.READ_CONTACTS)) { photoFor = call.id; return }
            bmp = runCatching { contactPhoto(c, number) }.getOrNull()?.let { PhoneUtil.scale(it, PHOTO_PX) }
        }
        photoFor = call.id
        val b64 = bmp?.let { PhoneUtil.jpeg64(it, PHOTO_MAX) } ?: return
        send(tracker.onPhoto(call.id, b64))
    }

    private fun contactPhoto(c: Context, number: String): android.graphics.Bitmap? {
        val uri = Uri.withAppendedPath(ContactsContract.PhoneLookup.CONTENT_FILTER_URI, Uri.encode(number))
        val thumb = c.contentResolver.query(uri, arrayOf(ContactsContract.PhoneLookup.PHOTO_THUMBNAIL_URI), null, null, null)?.use {
            if (it.moveToFirst()) it.getString(0) else null
        } ?: return null
        return c.contentResolver.openInputStream(Uri.parse(thumb))?.use { BitmapFactory.decodeStream(it) }
    }

    // ---- PC -> phone ----------------------------------------------------------------------------------------------

    override fun onMessage(c: Context, m: JSONObject) {
        val ctx = c.applicationContext
        val t = m.optString("t")
        val id = m.optString("id")
        PhoneWorker.post { if (t == "call.answer") answer(ctx, id) else decline(ctx, id) }
    }

    // acceptRingingCall/endCall: deprecated for InCallService apps, still the API for this. ANSWER_PHONE_CALLS is checked
    // (Decision.telecom) and a SecurityException is caught.
    @Suppress("DEPRECATION")
    @SuppressLint("MissingPermission")
    private fun answer(c: Context, id: String) {
        when (val d = tracker.answer(id, deviceState(c))) {
            is CallTracker.Decision.Refuse -> result(id, "answer", false, null, d.reason)
            is CallTracker.Decision.Answer -> {
                var how: String? = null
                if (d.telecom) runCatching { c.getSystemService(TelecomManager::class.java).acceptRingingCall(); how = "telecom" }
                    .onFailure { Log.w(TAG, "acceptRingingCall: ${it.javaClass.simpleName}") }
                if (how == null && d.pi && sendPi(answerPi)) how = "notification"
                tracker.acted(id, "answer", how != null)
                result(id, "answer", how != null, how, if (how == null) "failed" else null)
            }
            is CallTracker.Decision.Decline -> Unit
        }
    }

    @Suppress("DEPRECATION")
    @SuppressLint("MissingPermission")
    private fun decline(c: Context, id: String) {
        when (val d = tracker.decline(id, deviceState(c))) {
            is CallTracker.Decision.Refuse -> result(id, "decline", false, null, d.reason)
            is CallTracker.Decision.Decline -> {
                // mark first: the IDLE that endCall causes may arrive before we get here again
                tracker.acted(id, "decline", true)
                var how: String? = null
                if (d.telecom) runCatching { if (c.getSystemService(TelecomManager::class.java).endCall()) how = "telecom" }
                    .onFailure { Log.w(TAG, "endCall: ${it.javaClass.simpleName}") }
                if (how == null && d.pi && sendPi(declinePi)) how = "notification"
                if (how == null) tracker.acted(id, "decline", false)
                result(id, "decline", how != null, how, if (how == null) "failed" else null)
            }
            is CallTracker.Decision.Answer -> Unit
        }
    }

    /**
     * The device-wide call state, read right before acting: the call-state callback can lag, and a queued PC Decline must
     * never hang up a call that was just answered on the phone. (TelecomManager.isRinging is not public SDK.)
     * Unknown (no permission / error) counts as IDLE, i.e. refuse.
     */
    @Suppress("DEPRECATION")   // getCallState: device-wide (all SIMs); getCallStateForSubscription is per SIM
    @SuppressLint("MissingPermission")   // READ_PHONE_STATE: the feature only runs with it; SecurityException caught
    private fun deviceState(c: Context): CallTracker.Phone =
        when (runCatching { c.getSystemService(TelephonyManager::class.java).callState }.getOrDefault(TelephonyManager.CALL_STATE_IDLE)) {
            TelephonyManager.CALL_STATE_RINGING -> CallTracker.Phone.RINGING
            TelephonyManager.CALL_STATE_OFFHOOK -> CallTracker.Phone.OFFHOOK
            else -> CallTracker.Phone.IDLE
        }

    private fun sendPi(pi: PendingIntent?): Boolean {
        if (!PhoneUtil.usable(pi)) return false   // never an activity PendingIntent
        return runCatching { pi!!.send(); true }.getOrDefault(false)
    }

    private fun result(id: String, action: String, ok: Boolean, how: String?, reason: String?) {
        val m = JSONObject().put("t", "call.result").put("id", id).put("action", action).put("ok", ok)
        how?.let { m.put("how", it) }
        reason?.let { m.put("reason", it) }
        LinkService.send(m)
    }

    private fun send(msgs: List<JSONObject>) = msgs.forEach { LinkService.send(it) }

    private fun granted(c: Context, p: String) = c.checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED
}
