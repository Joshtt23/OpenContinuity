package dev.galaxypersonal.companion

import android.app.DownloadManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.os.storage.StorageManager
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.util.Log
import org.json.JSONObject
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.Condition
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * The shared file-transfer engine, phone side (items #15 Send to Fold and H Handoff). Same protocol as the PC
 * (desktop/foldlink/FoldLink/FileTransfer.cs, docs/protocol/foldlink.md "file.").
 *  * Receiving: MediaStore.Downloads row with IS_PENDING=1 (no storage permission), written on one worker thread in
 *    arrival order, verified (size + SHA-256), then IS_PENDING=0; the row is deleted on any failure, cancel or link
 *    loss. Notification "From <PC>: name" opens the file; a batch gets one summary notification opening Downloads.
 *  * Sending (Handoff files): one job at a time on its own thread, <= 8 MiB unacknowledged (OkHttp's queue fails at
 *    16 MiB), progress notification with Cancel.
 */
object FileTransfer {
    const val MAX_FILE_SIZE = 16L shl 30          // 16 GB
    const val CHUNK = TransferFrame.MAX_PAYLOAD
    const val WINDOW = 8L shl 20
    const val ACK_EVERY = 4L shl 20
    private const val MAX_INCOMING = 4
    private const val FREE_SPACE_MARGIN = 512L shl 20
    private const val REPLY_TIMEOUT_S = 30L
    private const val SAVED_TIMEOUT_S = 120L
    private const val STALL_MS = 60_000L
    private const val TAG = "CompanionFiles"

    val TYPES = setOf("file.offer", "file.accept", "file.reject", "file.ack", "file.done", "file.saved", "file.cancel")
    private val PURPOSES = setOf("send", "handoff")

    private const val CH_PROGRESS = "transfers"
    private const val CH_FILES = "files_from_pc"
    private const val NOTE_IN = 1501
    private const val NOTE_OUT = 1502
    private const val NOTE_SAVED_BASE = 1510       // 1510..1559 rotating per received file
    private const val NOTE_SUMMARY = 1560

    private val io = Executors.newSingleThreadExecutor { Thread(it, "file-in") }
    private val sender = Executors.newSingleThreadExecutor { Thread(it, "file-out") }
    private val incoming = ConcurrentHashMap<String, Incoming>()
    private val outgoing = ConcurrentHashMap<String, Outgoing>()
    private val batch = mutableListOf<Pair<Uri, String>>()        // io thread
    private var savedNote = 0
    private val cancelJobs = AtomicBoolean(false)

    private fun pcName(): String = (LinkService.state.value as? LinkService.State.Connected)?.pc ?: "PC"

    // ------------------------------------------------------------------------------------------------ receiving

    private class Incoming(
        val id: String, val name: String, val size: Long, val mime: String, val purpose: String, val index: Int, val count: Int,
    ) {
        var uri: Uri? = null
        var out: OutputStream? = null
        val hash: MessageDigest = MessageDigest.getInstance("SHA-256")
        var enqueued = 0L              // reader thread
        @Volatile var written = 0L     // io thread (read by the reader thread for the window check)
        var lastAck = 0L
        var lastNote = 0L
        @Volatile var lastActivity = System.currentTimeMillis()
        @Volatile var aborted = false
    }

    fun onMessage(c: Context, m: JSONObject) {
        val id = m.optString("id").lowercase()
        if (!TransferFrame.isValidId(id)) return
        when (m.optString("t")) {
            "file.offer" -> onOffer(c.applicationContext, id, m)
            "file.done" -> incoming[id]?.let { x -> val sha = m.optString("sha256"); io.execute { finish(c.applicationContext, x, sha) } }
            "file.cancel" -> {
                incoming[id]?.let { abort(c.applicationContext, it, "cancelled on the PC", tellPeer = false) }
                outgoing[id]?.fail("cancelled on the PC")
            }
            "file.accept" -> outgoing[id]?.accept?.complete(null)
            "file.reject" -> outgoing[id]?.accept?.complete(m.optString("why", "refused"))
            "file.ack" -> outgoing[id]?.let { o -> o.lock.withLock { o.window.onAck(m.optLong("received", -1)); o.room.signalAll() } }
            "file.saved" -> outgoing[id]?.saved?.complete(m.optBoolean("ok") to m.optString("why").ifEmpty { null })
        }
    }

    /** Claims CGF1 frames of a transfer it knows; false for anything else. */
    fun onBinary(c: Context, data: ByteArray): Boolean {
        val f = TransferFrame.decode(data) ?: return false
        val x = incoming[f.id] ?: return false
        if (x.aborted) return true
        if (f.offset != x.enqueued || f.length == 0 || x.enqueued + f.length > x.size) {
            abort(c.applicationContext, x, "bad chunk at ${f.offset}", tellPeer = true)
            return true
        }
        x.enqueued += f.length
        if (x.enqueued - x.written > WINDOW + CHUNK) {
            abort(c.applicationContext, x, "the PC ignored flow control", tellPeer = true)
            return true
        }
        x.lastActivity = System.currentTimeMillis()
        val ctx = c.applicationContext
        io.execute { write(ctx, x, data, f.start, f.length) }
        return true
    }

    private fun onOffer(c: Context, id: String, m: JSONObject) {
        val name = FileNames.sanitize(m.optString("name"))
        val size = m.optLong("size", -1)
        val purpose = m.optString("purpose", "send")
        val count = m.optInt("count", 1).coerceIn(1, 100_000)
        val index = m.optInt("index", 0).coerceIn(0, count - 1)
        val why = when {
            incoming.containsKey(id) || outgoing.containsKey(id) -> "duplicate id"
            incoming.size >= MAX_INCOMING -> "busy"
            purpose !in PURPOSES -> "unknown purpose"
            size < 0 || size > MAX_FILE_SIZE -> "too large (limit ${FileNames.size(MAX_FILE_SIZE)})"
            freeBytes(c) - incoming.values.sumOf { it.size - it.written } < size + FREE_SPACE_MARGIN -> "not enough space on the phone"
            else -> null
        }
        if (why != null) { reply("file.reject", id) { put("why", why) }; Log.i(TAG, "rejected $name: $why"); return }
        val x = Incoming(id, name, size, FileNames.safeMime(m.optString("mime")), purpose, index, count)
        incoming[id] = x
        startWatchdog(c)
        io.execute {
            if (x.aborted) return@execute
            try {
                val values = ContentValues().apply {
                    put(MediaStore.MediaColumns.DISPLAY_NAME, name)
                    put(MediaStore.MediaColumns.MIME_TYPE, x.mime)
                    put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/")
                    put(MediaStore.MediaColumns.IS_PENDING, 1)
                }
                val uri = c.contentResolver.insert(MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY), values)
                    ?: error("MediaStore refused the file")
                x.uri = uri
                x.out = c.contentResolver.openOutputStream(uri, "w") ?: error("cannot open the file")
                reply("file.accept", id)
                progressNote(c, x)
            } catch (e: Exception) {
                Log.w(TAG, "cannot receive $name: ${e.message}")
                cleanup(c, x)
                reply("file.reject", id) { put("why", "cannot save: ${e.message}") }
            }
        }
    }

    private fun write(c: Context, x: Incoming, data: ByteArray, start: Int, length: Int) {
        if (x.aborted) return
        try {
            x.out!!.write(data, start, length)
            x.hash.update(data, start, length)
            x.written += length
            if (x.written - x.lastAck >= ACK_EVERY) {
                x.lastAck = x.written
                reply("file.ack", x.id) { put("received", x.written) }
            }
            val now = System.currentTimeMillis()
            if (now - x.lastNote > 1000) { x.lastNote = now; progressNote(c, x) }
        } catch (e: Exception) {
            abortNow(c, x, "write failed: ${e.message}", tellPeer = true)
        }
    }

    private fun finish(c: Context, x: Incoming, sha: String) {
        if (x.aborted) return
        var committed: Uri? = null
        try {
            x.out?.close(); x.out = null
            val got = x.hash.digest().joinToString("") { "%02x".format(it.toInt() and 0xff) }
            val why = when {
                x.written != x.size -> "size mismatch (${x.written} of ${x.size})"
                !got.equals(sha, ignoreCase = true) -> "checksum mismatch"
                else -> null
            }
            if (why != null) {
                x.aborted = true
                cleanup(c, x)
                reply("file.saved", x.id) { put("ok", false); put("why", why) }
                runCatching { failedNote(c, x.name, why); flushBatch(c) }
                return
            }
            val uri = x.uri!!
            val published = c.contentResolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
            if (published != 1) error("MediaStore did not publish the file")
            committed = uri                       // from here on the file is the user's: never delete it
            incoming.remove(x.id)
            reply("file.saved", x.id) { put("ok", true) }
            Log.i(TAG, "saved ${x.name} (${x.size} bytes, ${x.purpose})")
        } catch (e: Exception) {
            if (committed == null) abortNow(c, x, "could not save: ${e.message}", tellPeer = true)
            else Log.w(TAG, "after saving ${x.name}: ${e.message}")
        }
        committed?.let { uri -> runCatching { savedNote(c, x, uri, displayName(c, uri) ?: x.name) }.onFailure { Log.w(TAG, "notification: ${it.message}") } }
    }

    private fun abort(c: Context, x: Incoming, why: String, tellPeer: Boolean) {
        if (x.aborted) return
        x.aborted = true
        io.execute { abortNow(c, x, why, tellPeer, already = true) }
    }

    private fun abortNow(c: Context, x: Incoming, why: String, tellPeer: Boolean, already: Boolean = false) {
        if (x.aborted && !already) return
        x.aborted = true
        cleanup(c, x)
        if (tellPeer) reply("file.cancel", x.id)
        runCatching { failedNote(c, x.name, why); flushBatch(c) }
        Log.i(TAG, "${x.name} not saved: $why")
    }

    /** io thread: close and delete the pending row. */
    private fun cleanup(c: Context, x: Incoming) {
        runCatching { x.out?.close() }; x.out = null
        x.uri?.let { u -> runCatching { c.contentResolver.delete(u, null, null) } }
        x.uri = null
        incoming.remove(x.id)
        if (incoming.isEmpty()) c.getSystemService(NotificationManager::class.java).cancel(NOTE_IN)
    }

    private fun freeBytes(c: Context): Long = runCatching {
        c.getSystemService(StorageManager::class.java).getAllocatableBytes(StorageManager.UUID_DEFAULT)
    }.getOrDefault(Long.MAX_VALUE / 2)

    private fun displayName(c: Context, uri: Uri): String? = runCatching {
        c.contentResolver.query(uri, arrayOf(MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null }
    }.getOrNull()

    // ------------------------------------------------------------------------------------------------ sending

    private class Outgoing(val id: String) {
        val lock = ReentrantLock()
        val room: Condition = lock.newCondition()
        val window = FlowWindow(WINDOW)
        val accept = CompletableFuture<String?>()                       // null = accepted, else why
        val saved = CompletableFuture<Pair<Boolean, String?>>()
        @Volatile var failure: String? = null
        fun fail(why: String) {
            if (failure == null) failure = why
            accept.complete(why); saved.complete(false to why)
            lock.withLock { room.signalAll() }
        }
    }

    private class Failed(why: String) : Exception(why)

    /** Queue content URIs to send to the PC (the caller must hold read grants until [done] runs). */
    fun send(c: Context, uris: List<Uri>, purpose: String, done: (sent: Int, why: String?) -> Unit) {
        val ctx = c.applicationContext
        sender.execute {
            var sent = 0; var why: String? = null
            for ((i, uri) in uris.withIndex()) {
                why = runCatching { sendOne(ctx, uri, purpose, i, uris.size) }.getOrElse { it.message ?: "failed" }
                if (why != null) break
                sent++
            }
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.cancel(NOTE_OUT)
            if (why != null && why != "cancelled") notifyResult(ctx, "Couldn't send to ${pcName()}", why)
            else if (why == null) notifyResult(ctx, "Sent to ${pcName()}", if (uris.size == 1) "1 file" else "${uris.size} files")
            cancelJobs.set(false)   // a Cancel pressed during this job also stopped the rest of it
            done(sent, why)
        }
    }

    /** "Cancel" on the sending notification. */
    fun cancelSending() {
        cancelJobs.set(true)
        outgoing.values.forEach { reply("file.cancel", it.id); it.fail("cancelled") }
    }

    /** "Cancel" on the receiving notification. */
    fun cancelReceiving(c: Context) =
        incoming.values.toList().forEach { abort(c.applicationContext, it, "cancelled on the phone", tellPeer = true) }

    /** null = sent and saved, else why not. Runs on the sender thread. */
    private fun sendOne(c: Context, uri: Uri, purpose: String, index: Int, count: Int): String? {
        if (cancelJobs.get()) return "cancelled"
        if (uri.scheme != "content") return "only content:// files can be sent"
        val cr = c.contentResolver
        var name = "file"; var size = -1L
        cr.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cur ->
            if (cur.moveToFirst()) {
                cur.getString(0)?.let { name = FileNames.sanitize(it) }
                if (!cur.isNull(1)) size = cur.getLong(1)
            }
        }
        var temp: File? = null
        try {
            if (size < 0) {   // unknown size: copy to the cache first (the protocol announces the size)
                temp = File.createTempFile("handoff", ".bin", c.cacheDir)
                size = copyCounting(c, cr.openInputStream(uri) ?: return "cannot read $name", temp, name) ?: return "cancelled"
            }
            if (size > MAX_FILE_SIZE) return "$name is larger than ${FileNames.size(MAX_FILE_SIZE)}"
            val input: InputStream = (if (temp != null) temp.inputStream() else cr.openInputStream(uri)) ?: return "cannot read $name"
            input.use { return stream(c, it, name, size, cr.getType(uri), purpose, index, count) }
        } finally {
            temp?.delete()
        }
    }

    /** Copies with a byte count; stops above MAX_FILE_SIZE, when space runs low, or on Cancel. null = cancelled. */
    private fun copyCounting(c: Context, input: InputStream, to: File, name: String): Long? {
        val buf = ByteArray(1 shl 16)
        var total = 0L
        var lastCheck = 0L
        input.use { inp ->
            to.outputStream().use { out ->
                while (true) {
                    if (cancelJobs.get()) return null
                    val n = inp.read(buf)
                    if (n < 0) break
                    total += n
                    if (total > MAX_FILE_SIZE) throw Failed("$name is larger than ${FileNames.size(MAX_FILE_SIZE)}")
                    if (total - lastCheck >= (64L shl 20)) {
                        lastCheck = total
                        if (freeBytes(c) < FREE_SPACE_MARGIN) throw Failed("not enough space on the phone to prepare $name")
                    }
                    out.write(buf, 0, n)
                }
            }
        }
        return total
    }

    private fun stream(c: Context, input: InputStream, name: String, size: Long, mime: String?, purpose: String, index: Int, count: Int): String? {
        val o = Outgoing(TransferFrame.newId())
        outgoing[o.id] = o
        try {
            val offer = JSONObject().put("t", "file.offer").put("id", o.id).put("name", name).put("size", size)
                .put("mime", FileNames.safeMime(mime)).put("purpose", purpose).put("count", count).put("index", index)
            if (!LinkService.send(offer)) return "PC not connected"
            val refused = try { o.accept.get(REPLY_TIMEOUT_S, TimeUnit.SECONDS) } catch (e: TimeoutException) { "the PC did not answer" }
            if (refused != null) return refused
            val hash = MessageDigest.getInstance("SHA-256")
            var offset = 0L
            var lastNote = 0L
            while (offset < size) {
                val want = minOf(CHUNK.toLong(), size - offset).toInt()
                o.lock.withLock {
                    val deadline = System.currentTimeMillis() + STALL_MS
                    while (o.failure == null && !o.window.canSend(want)) {
                        val left = deadline - System.currentTimeMillis()
                        if (left <= 0) throw Failed("the PC stopped responding")
                        o.room.await(left, TimeUnit.MILLISECONDS)
                    }
                    o.failure?.let { throw Failed(it) }
                }
                val frame = TransferFrame.allocate(o.id, offset, want)
                var got = 0
                while (got < want) {
                    val n = input.read(frame, TransferFrame.HEADER + got, want - got)
                    if (n < 0) throw Failed("$name changed while it was being sent")
                    got += n
                }
                hash.update(frame, TransferFrame.HEADER, want)
                o.lock.withLock { o.window.onSent(want) }
                if (!LinkService.sendBinary(frame)) throw Failed("PC disconnected")
                offset += want
                val now = System.currentTimeMillis()
                if (now - lastNote > 1000) { lastNote = now; sendingNote(c, name, index, count, offset, size) }
            }
            if (input.read() != -1) throw Failed("$name changed while it was being sent")   // grew: not a truncated copy
            val sha = hash.digest().joinToString("") { "%02x".format(it.toInt() and 0xff) }
            if (!LinkService.send(JSONObject().put("t", "file.done").put("id", o.id).put("sha256", sha))) return "PC disconnected"
            val (ok, why) = try { o.saved.get(SAVED_TIMEOUT_S, TimeUnit.SECONDS) } catch (e: TimeoutException) { false to "the PC did not confirm" }
            return if (ok) null else why ?: "not saved"
        } catch (e: Failed) {
            if (o.failure == null) reply("file.cancel", o.id)
            return e.message
        } catch (e: Exception) {
            reply("file.cancel", o.id)
            return "$name: ${e.message}"
        } finally {
            outgoing.remove(o.id)
        }
    }

    // ------------------------------------------------------------------------------------------------ link loss

    fun linkLost(c: Context) {
        outgoing.values.forEach { it.fail("PC disconnected") }
        incoming.values.toList().forEach { abort(c.applicationContext, it, "PC disconnected", tellPeer = false) }
    }

    private val timer = Executors.newSingleThreadScheduledExecutor { Thread(it, "file-watchdog") }
    private val watching = AtomicBoolean(false)

    /** Aborts incoming transfers that stopped without a word (checked every 30 s while any exist). */
    private fun startWatchdog(c: Context) {
        if (!watching.compareAndSet(false, true)) return
        timer.scheduleWithFixedDelay({
            val now = System.currentTimeMillis()
            incoming.values.filter { now - it.lastActivity > STALL_MS * 2 }.forEach { abort(c, it, "stalled", tellPeer = true) }
        }, 30, 30, TimeUnit.SECONDS)
    }

    private inline fun reply(t: String, id: String, fill: JSONObject.() -> Unit = {}) {
        LinkService.send(JSONObject().put("t", t).put("id", id).apply(fill))
    }

    // ------------------------------------------------------------------------------------------------ notifications

    private fun channels(c: Context) {
        val nm = c.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_PROGRESS, "File transfers", NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) })
        nm.createNotificationChannel(NotificationChannel(CH_FILES, "Files from PC", NotificationManager.IMPORTANCE_DEFAULT))
    }

    private fun cancelIntent(c: Context, sending: Boolean) =
        PendingIntent.getBroadcast(c, if (sending) 1 else 0,
            Intent(c, TransferCancelReceiver::class.java).putExtra(TransferCancelReceiver.EXTRA_SENDING, sending), PendingIntent.FLAG_IMMUTABLE)

    private fun progressNote(c: Context, x: Incoming) {
        channels(c)
        val pct = if (x.size > 0) (x.written * 100 / x.size).toInt() else 0
        c.getSystemService(NotificationManager::class.java).notify(NOTE_IN, Notification.Builder(c, CH_PROGRESS)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Receiving from ${pcName()}")
            .setContentText("${x.name}: ${FileNames.size(x.written)} of ${FileNames.size(x.size)}")
            .setProgress(100, pct, false)
            .setOngoing(true).setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, "Cancel", cancelIntent(c, sending = false)).build())
            .build())
    }

    private fun sendingNote(c: Context, name: String, index: Int, count: Int, done: Long, size: Long) {
        channels(c)
        val pct = if (size > 0) (done * 100 / size).toInt() else 0
        c.getSystemService(NotificationManager::class.java).notify(NOTE_OUT, Notification.Builder(c, CH_PROGRESS)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(if (count > 1) "Sending ${index + 1} of $count to ${pcName()}" else "Sending to ${pcName()}")
            .setContentText("$name: ${FileNames.size(done)} of ${FileNames.size(size)}")
            .setProgress(100, pct, false)
            .setOngoing(true).setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, "Cancel", cancelIntent(c, sending = true)).build())
            .build())
    }

    /** io thread. A single file -> "From <PC>: name" (opens it); a batch -> one summary at the end (opens Downloads). */
    private fun savedNote(c: Context, x: Incoming, uri: Uri, shownName: String) {
        channels(c)
        val nm = c.getSystemService(NotificationManager::class.java)
        if (incoming.isEmpty()) nm.cancel(NOTE_IN)
        if (x.count > 1) {
            if (x.index == 0) batch.clear()
            batch += uri to shownName
            if (x.index + 1 >= x.count) flushBatch(c)
            return
        }
        val view = Intent(Intent.ACTION_VIEW).setDataAndType(uri, x.mime).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        // a chooser: the system shows "no app can open this" instead of failing silently; it carries the read grant
        val open = Intent.createChooser(view, "Open ${shownName}").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val noteId = NOTE_SAVED_BASE + (savedNote++ % 50)
        nm.notify(noteId, Notification.Builder(c, CH_FILES)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("From ${pcName()}: $shownName")
            .setContentText("${FileNames.size(x.size)}, saved in Downloads")
            .setContentIntent(PendingIntent.getActivity(c, noteId, open, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            .addAction(Notification.Action.Builder(null, "Downloads", downloadsIntent(c)).build())
            .setAutoCancel(true)
            .build())
    }

    private fun downloadsIntent(c: Context) = PendingIntent.getActivity(c, NOTE_SUMMARY,
        Intent(DownloadManager.ACTION_VIEW_DOWNLOADS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    /** io thread: one summary for the files of the current batch that arrived (also when the batch ends early). */
    private fun flushBatch(c: Context) {
        if (batch.isEmpty()) return
        val n = batch.size; batch.clear()
        channels(c)
        c.getSystemService(NotificationManager::class.java).notify(NOTE_SUMMARY, Notification.Builder(c, CH_FILES)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(if (n == 1) "From ${pcName()}: 1 file" else "From ${pcName()}: $n files")
            .setContentText("Saved in Downloads")
            .setContentIntent(downloadsIntent(c)).setAutoCancel(true)
            .build())
    }

    private fun failedNote(c: Context, name: String, why: String) = notifyResult(c, "Not saved: $name", why)

    private fun notifyResult(c: Context, title: String, text: String) {
        channels(c)
        c.getSystemService(NotificationManager::class.java).notify(NOTE_SUMMARY + 1, Notification.Builder(c, CH_FILES)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(title).setContentText(text).setAutoCancel(true)
            .build())
    }
}

/** "Cancel" on a transfer notification. */
class TransferCancelReceiver : BroadcastReceiver() {
    companion object { const val EXTRA_SENDING = "sending" }
    override fun onReceive(c: Context, i: Intent) {
        if (i.getBooleanExtra(EXTRA_SENDING, false)) FileTransfer.cancelSending() else FileTransfer.cancelReceiving(c)
    }
}
