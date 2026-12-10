package dev.galaxypersonal.companion

import android.content.Context
import android.net.Uri

/**
 * What the PC's pairing QR code carries (FoldLink, ADR-0006):
 *   cgfold://pair?h=192.168.1.20,10.0.0.5&p=47821&fp=<sha-256 of the PC certificate, hex>&t=<one-time token>&n=<PC name>
 */
data class PairLink(val hosts: List<String>, val port: Int, val fingerprint: String, val token: String, val pcName: String) {
    companion object {
        fun parse(text: String): PairLink? {
            val u = runCatching { Uri.parse(text.trim()) }.getOrNull() ?: return null
            if (u.scheme != "cgfold" || u.host != "pair") return null
            val hosts = u.getQueryParameter("h")?.split(',')?.map { it.trim() }?.filter { it.isNotEmpty() }.orEmpty()
            val port = u.getQueryParameter("p")?.toIntOrNull() ?: return null
            val fp = u.getQueryParameter("fp")?.lowercase()?.takeIf { it.matches(Regex("[0-9a-f]{64}")) } ?: return null
            val token = u.getQueryParameter("t") ?: return null
            if (hosts.isEmpty()) return null
            return PairLink(hosts, port, fp, token, u.getQueryParameter("n") ?: "PC")
        }
    }
}

/** The paired PC. App-private storage, excluded from backup (allowBackup=false). */
data class PairedPc(val hosts: List<String>, val port: Int, val fingerprint: String, val pcName: String, val key: String?, val token: String?)

object PairStore {
    private fun prefs(c: Context) = c.getSharedPreferences("pair", Context.MODE_PRIVATE)

    fun load(c: Context): PairedPc? {
        val p = prefs(c)
        val fp = p.getString("fp", null) ?: return null
        return PairedPc(
            hosts = p.getString("hosts", "")!!.split(',').filter { it.isNotEmpty() },
            port = p.getInt("port", 0),
            fingerprint = fp,
            pcName = p.getString("pc", "PC")!!,
            key = p.getString("key", null),
            token = p.getString("token", null),
        )
    }

    /** From a scanned QR code: pairing completes when the PC accepts the token (LinkService). */
    fun startPairing(c: Context, l: PairLink) {
        prefs(c).edit().clear()
            .putString("hosts", l.hosts.joinToString(",")).putInt("port", l.port).putString("fp", l.fingerprint)
            .putString("pc", l.pcName).putString("token", l.token).apply()
    }

    fun paired(c: Context, key: String, pcName: String) {
        prefs(c).edit().putString("key", key).remove("token").putString("pc", pcName).apply()
    }

    /** The host that worked goes first next time. */
    fun preferHost(c: Context, host: String) {
        val pc = load(c) ?: return
        prefs(c).edit().putString("hosts", (listOf(host) + pc.hosts.filter { it != host }).joinToString(",")).apply()
    }

    fun forget(c: Context) = prefs(c).edit().clear().apply()
}
