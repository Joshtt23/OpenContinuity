package dev.galaxypersonal.companion

import java.net.URI
import java.nio.ByteBuffer
import java.security.SecureRandom

/*
 * Pure logic of the file-transfer engine and Handoff (no Android APIs, so JVM unit tests cover it):
 * the CGF1 binary frame, the sender's flow-control window, file-name and MIME sanitising, and the classification of
 * shared text into a link or plain text. Protocol: docs/protocol/foldlink.md ("file.", "handoff.").
 */

/** "CGF1" (4) + transfer id (16 raw bytes) + offset (int64 big-endian) + payload (<= 1 MiB). */
object TransferFrame {
    val MAGIC = byteArrayOf('C'.code.toByte(), 'G'.code.toByte(), 'F'.code.toByte(), '1'.code.toByte())
    const val HEADER = 4 + 16 + 8
    const val MAX_PAYLOAD = 1 shl 20
    private val random = SecureRandom()

    fun newId(): String = ByteArray(16).also { random.nextBytes(it) }.toHex()

    fun isValidId(id: String?): Boolean = id != null && id.length == 32 && id.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }

    /** A frame with room for [payloadLength] bytes at [HEADER]. */
    fun allocate(id: String, offset: Long, payloadLength: Int): ByteArray {
        require(isValidId(id)) { "bad id" }
        require(payloadLength in 0..MAX_PAYLOAD) { "payload too large" }
        val f = ByteArray(HEADER + payloadLength)
        val b = ByteBuffer.wrap(f)
        b.put(MAGIC)
        b.put(id.hexToBytes())
        b.putLong(offset)          // ByteBuffer is big-endian
        return f
    }

    fun encode(id: String, offset: Long, payload: ByteArray): ByteArray =
        allocate(id, offset, payload.size).also { payload.copyInto(it, HEADER) }

    data class Decoded(val id: String, val offset: Long, val start: Int, val length: Int)

    /** null for anything that isn't a well-formed CGF1 frame (other features' binary frames). */
    fun decode(data: ByteArray): Decoded? {
        if (data.size < HEADER) return null
        for (i in 0 until 4) if (data[i] != MAGIC[i]) return null
        val length = data.size - HEADER
        if (length > MAX_PAYLOAD) return null
        val offset = ByteBuffer.wrap(data, 20, 8).long
        if (offset < 0) return null
        return Decoded(data.copyOfRange(4, 20).toHex(), offset, HEADER, length)
    }

    private fun ByteArray.toHex() = joinToString("") { "%02x".format(it.toInt() and 0xff) }
    private fun String.hexToBytes() = ByteArray(length / 2) { substring(it * 2, it * 2 + 2).toInt(16).toByte() }
}

/** Sender-side flow control: at most [limit] bytes sent but not yet acknowledged. Not thread-safe by itself. */
class FlowWindow(val limit: Long) {
    var sent = 0L; private set
    var acked = 0L; private set
    val inFlight get() = sent - acked
    fun canSend(n: Int) = inFlight + n <= limit
    fun onSent(n: Int) { check(canSend(n)) { "window exceeded" }; sent += n }
    /** Acks carry the receiver's running total; stale or impossible values are ignored (false). */
    fun onAck(received: Long): Boolean {
        if (received < acked || received > sent) return false
        acked = received
        return true
    }
}

object FileNames {
    private const val MAX_LENGTH = 180
    private val MIME = Regex("^[a-zA-Z0-9][a-zA-Z0-9!#$&^_.+-]{0,63}/[a-zA-Z0-9][a-zA-Z0-9!#$&^_.+-]{0,126}$")

    /** A name from the link -> a safe display name (no path, no characters FAT/exFAT/Windows reject). */
    fun sanitize(name: String?): String {
        var s = name ?: ""
        val cut = maxOf(s.lastIndexOf('/'), s.lastIndexOf('\\'))
        if (cut >= 0) s = s.substring(cut + 1)
        s = buildString { for (c in s) append(if (c.code < 32 || c.code == 127 || c in "<>:\"|?*") '_' else c) }
        s = s.trim().trimEnd('.', ' ')
        if (s.trim('.', '_', ' ').isEmpty()) s = "file"
        if (s.length > MAX_LENGTH) {
            val dot = s.lastIndexOf('.')
            val ext = if (dot > 0 && s.length - dot <= 20) s.substring(dot) else ""
            s = s.substring(0, MAX_LENGTH - ext.length).trimEnd('.', ' ') + ext
        }
        return s
    }

    fun safeMime(mime: String?): String = mime?.trim()?.lowercase()?.takeIf { MIME.matches(it) } ?: "application/octet-stream"

    fun size(b: Long): String = when {
        b < 1000 -> "$b bytes"
        b < 1_000_000 -> "%.1f KB".format(b / 1e3)
        b < 1_000_000_000 -> "%.1f MB".format(b / 1e6)
        else -> "%.2f GB".format(b / 1e9)
    }
}

/** What "Continue on PC" does with shared text. */
object ShareText {
    const val MAX_TEXT_BYTES = 512 * 1024
    const val MAX_URL = 8192
    /** Serialized JSON message limit (the PC drops text frames over 1 MB, which ends the link). */
    const val MAX_MESSAGE_BYTES = 900_000
    private const val MAX_TITLE_AROUND_URL = 300
    private val URL = Regex("""https?://[^\s<>"]+""", RegexOption.IGNORE_CASE)

    sealed interface Shared
    data class Link(val url: String, val title: String?) : Shared
    data class Text(val text: String) : Shared

    /**
     * A link if the text is an http(s) URL, or one URL with only a short title around it ("Title https://...",
     * what most apps share); otherwise text. null for blank text.
     */
    fun classify(text: String?, subject: String? = null): Shared? {
        val t = text?.trim().orEmpty()
        if (t.isEmpty()) return null
        val raw = URL.findAll(t).map { it.value }.toList()
        val urls = raw.map { it.trimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'', '"') }.distinct()
        if (urls.size == 1) {
            val url = httpUrl(urls[0])
            // drop the URL with any punctuation glued to it; what is left is the title
            val rest = raw.fold(t) { acc, r -> acc.replace(r, " ") }.trim().trim('-', '|', ':', '·', '—', ' ', '\n').trim()
            if (url != null && rest.length <= MAX_TITLE_AROUND_URL) {
                val title = subject?.trim()?.takeIf { it.isNotEmpty() } ?: rest.takeIf { it.isNotEmpty() }
                return Link(url, title?.replace(Regex("\\s+"), " ")?.take(200))
            }
        }
        return Text(t)
    }

    fun fitsInMessage(json: String): Boolean = json.toByteArray(Charsets.UTF_8).size <= MAX_MESSAGE_BYTES

    /** An absolute http/https URL with a host and no user-info, or null. */
    fun httpUrl(s: String?): String? {
        val t = s?.trim() ?: return null
        if (t.isEmpty() || t.length > MAX_URL || t.any { it.isWhitespace() || it.isISOControl() }) return null
        val u = runCatching { URI(t) }.getOrNull() ?: return null
        val scheme = u.scheme?.lowercase() ?: return null
        if (scheme != "http" && scheme != "https") return null
        if (u.host.isNullOrEmpty() || u.rawUserInfo != null) return null
        return t
    }
}
