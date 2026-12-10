package dev.galaxypersonal.companion

import android.app.Notification
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.service.notification.StatusBarNotification
import androidx.core.app.NotificationCompat
import org.json.JSONObject
import java.util.UUID

/**
 * "Phone in WacOS" item #2: texts from Samsung Messages / Google Messages on the PC, with reply and mark-as-read.
 *
 * Phone -> PC  sms.message, sms.cleared, sms.result   PC -> phone  sms.reply {thread, text, ref}, sms.read {thread}
 *
 * Read from the messaging app's own notification (MessagingStyle). Reply ONLY through that notification's own
 * RemoteInput reply action (as a watch or Android Auto does), mark-as-read only through its own
 * SEMANTIC_ACTION_MARK_AS_READ action. Never SmsManager, never another app. The actions and notification keys stay in
 * memory on the phone. Dedup/self-filter logic lives in [SmsThreads]; everything here runs on [PhoneWorker].
 */
object SmsFeature : Feature {
    override val types = setOf("sms.reply", "sms.read")

    private val APPS = setOf("com.samsung.android.messaging", "com.google.android.apps.messaging")

    private class Actions(val reply: Notification.Action?, val read: Notification.Action?)

    private val threads = SmsThreads(System::currentTimeMillis, { UUID.randomUUID().toString().substring(0, 13) })
    /** thread id -> the notification's own actions (memory only). */
    private val actions = HashMap<String, Actions>()

    fun onPosted(c: Context, sbn: StatusBarNotification) {
        if (sbn.packageName !in APPS) return
        val n = sbn.notification
        if ((n.flags and Notification.FLAG_ONGOING_EVENT) != 0) return
        val style = NotificationCompat.MessagingStyle.extractMessagingStyleFromNotification(n)
        if (style == null && n.category != Notification.CATEGORY_MESSAGE) return
        PhoneUtil.logShape(c, "sms", sbn)

        val reply = n.actions?.firstOrNull { a -> a.semanticAction == Notification.Action.SEMANTIC_ACTION_REPLY && freeForm(a) }
            ?: n.actions?.firstOrNull { freeForm(it) }
        val read = n.actions?.firstOrNull { it.semanticAction == Notification.Action.SEMANTIC_ACTION_MARK_AS_READ }

        val e = n.extras
        val msgs: List<SmsThreads.Msg>
        val title: String
        val group: Boolean
        if (style != null) {
            val me = style.user
            msgs = style.messages.map { m ->
                val p = m.person
                val self = p == null || (p.key != null && p.key == me.key) || (p.key == null && p.name != null && p.name == me.name)
                SmsThreads.Msg(PhoneUtil.str(p?.name), SmsThreads.textOf(m.text?.toString(), m.dataMimeType), m.timestamp, self)
            }
            group = style.isGroupConversation
            title = PhoneUtil.str(style.conversationTitle) ?: PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TITLE))
                ?: msgs.lastOrNull { !it.fromSelf }?.sender ?: "Message"
        } else {
            title = PhoneUtil.str(e.getCharSequence(Notification.EXTRA_TITLE)) ?: "Message"
            msgs = listOf(SmsThreads.Msg(title, SmsThreads.textOf(e.getCharSequence(Notification.EXTRA_TEXT)?.toString(), null), n.`when`, false))
            group = false
        }
        val convo = SmsThreads.Convo(sbn.key, sbn.packageName, PhoneUtil.appLabel(c, sbn.packageName, n), title, group, msgs,
            canReply = reply != null && !reply.actionIntent.isActivity,
            canMarkRead = read != null && !read.actionIntent.isActivity)
        val out = threads.onPosted(convo)
        threads.threadId(sbn.key)?.let { actions[it] = Actions(reply, read) }
        out.forEach { LinkService.send(it) }
    }

    fun onRemoved(c: Context, sbn: StatusBarNotification) {
        if (sbn.packageName !in APPS) return
        val m = threads.onRemoved(sbn.key) ?: return
        actions.remove(m.getString("thread"))
        LinkService.send(m)
    }

    private fun freeForm(a: Notification.Action) = a.remoteInputs?.any { it.allowFreeFormInput } == true

    override fun onMessage(c: Context, m: JSONObject) {
        val ctx = c.applicationContext
        val thread = m.optString("thread")
        val ref = m.optString("ref")
        if (m.optString("t") == "sms.reply") {
            val text = m.optString("text").take(SmsThreads.MAX_REPLY)
            PhoneWorker.post { reply(ctx, thread, ref, text) }
        } else PhoneWorker.post { markRead(ctx, thread, ref) }
    }

    private fun reply(c: Context, thread: String, ref: String, text: String) {
        val a = actions[thread]?.reply ?: return result(thread, ref, "reply", "no-reply-action")
        if (text.isBlank()) return result(thread, ref, "reply", "empty")
        if (a.actionIntent.isActivity) return result(thread, ref, "reply", "needs-phone")
        val inputs = a.remoteInputs.filter { it.allowFreeFormInput }.take(1).toTypedArray()
        val fill = Intent()
        RemoteInput.addResultsToIntent(inputs, fill, Bundle().apply { putCharSequence(inputs[0].resultKey, text) })
        RemoteInput.setResultsSource(fill, RemoteInput.SOURCE_FREE_FORM_INPUT)
        val ok = runCatching { a.actionIntent.send(c, 0, fill) }.isSuccess
        result(thread, ref, "reply", if (ok) null else "failed")
    }

    private fun markRead(c: Context, thread: String, ref: String) {
        val a = actions[thread]?.read ?: return result(thread, ref, "read", "no-read-action")
        if (a.actionIntent.isActivity) return result(thread, ref, "read", "needs-phone")
        val ok = runCatching { a.actionIntent.send(c, 0, null) }.isSuccess
        result(thread, ref, "read", if (ok) null else "failed")
    }

    private fun result(thread: String, ref: String, action: String, reason: String?) {
        val m = JSONObject().put("t", "sms.result").put("thread", thread).put("ref", ref).put("action", action).put("ok", reason == null)
        reason?.let { m.put("reason", it) }
        LinkService.send(m)
    }
}
