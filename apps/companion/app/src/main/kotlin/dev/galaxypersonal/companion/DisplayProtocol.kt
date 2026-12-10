package dev.galaxypersonal.companion

import org.json.JSONObject

/**
 * display.* ("Fold Display": the inner screen as a PC monitor through Apollo + Artemis). Pure logic, JVM-tested.
 *  PC -> phone  display.start{hostUuid, hostName?, appUuid?, appName?}: open Artemis straight into that host app.
 *               display.cancel{}: drop a pending "tap to start" notification (the PC turned the toggle off).
 *  phone -> PC  display.state{state: starting|needs_tap|failed, why}
 *
 * The launch target is fixed here ([ARTEMIS_PACKAGE]/[TRAMPOLINE]); the PC only supplies values, which are checked
 * (UUIDs must be UUIDs, names are short plain text) and passed as string extras. Extra names and meaning are
 * Artemis v20.2.6's ShortcutTrampoline (Source-code verified, see research/continuity/fold-display-toggle-2026-12-03.md):
 * "UUID" host uniqueid, "Name" host name (used only without UUID), "AppUUID" (wins), "AppName".
 */
object DisplayProtocol {
    const val ARTEMIS_PACKAGE = "com.limelight.noir"
    const val TRAMPOLINE = "com.limelight.ShortcutTrampoline"

    const val STARTING = "starting"
    const val NEEDS_TAP = "needs_tap"
    const val FAILED = "failed"

    val types = setOf("display.start", "display.cancel")

    sealed interface Command
    data class Start(val hostUuid: String, val hostName: String?, val appUuid: String?, val appName: String?) : Command
    data object Cancel : Command

    private val uuid = Regex("^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$")
    private const val MAX_NAME = 100

    /** null = malformed (ignored). */
    fun parse(m: JSONObject): Command? = when (m.optString("t")) {
        "display.cancel" -> Cancel
        "display.start" -> {
            val host = str(m, "hostUuid")?.takeIf { uuid.matches(it) }
            val hostName = name(m, "hostName")
            val appUuid = str(m, "appUuid")
            val appName = name(m, "appName")
            when {
                host == null -> null
                hostName == INVALID || appName == INVALID -> null
                appUuid != null && !uuid.matches(appUuid) -> null
                appUuid == null && appName == null -> null   // without an app Artemis would only open the app list
                else -> Start(host, hostName, appUuid, appName)   // case kept: Artemis compares the host UUID with equals()
            }
        }
        else -> null
    }

    private const val INVALID = "\u0000invalid"

    private fun str(m: JSONObject, k: String): String? = (m.opt(k) as? String)?.takeIf { it.isNotEmpty() }

    /** Absent -> null; present but too long or with control characters -> [INVALID]. */
    private fun name(m: JSONObject, k: String): String? {
        val v = m.opt(k) ?: return null
        if (v == JSONObject.NULL) return null
        val s = (v as? String) ?: return INVALID
        if (s.isEmpty()) return null
        return if (s.length > MAX_NAME || s.any { it.isISOControl() }) INVALID else s
    }

    /** The explicit launch: component + string extras (Artemis reads AppId etc. with getStringExtra). */
    data class Launch(val pkg: String, val cls: String, val extras: List<Pair<String, String>>)

    fun launch(s: Start): Launch = Launch(ARTEMIS_PACKAGE, TRAMPOLINE, buildList {
        add("UUID" to s.hostUuid)
        s.hostName?.let { add("Name" to it) }
        s.appUuid?.let { add("AppUUID" to it) }
        s.appName?.let { add("AppName" to it) }
    })

    // ---- when to launch ----

    enum class Action { Launch, Notify, Fail }
    data class Plan(val action: Action, val state: String, val why: String)

    data class Phone(val installed: Boolean, val inCall: Boolean, val locked: Boolean, val interactive: Boolean, val overlay: Boolean)

    /**
     * Never during a call (ringing too: no notification either, the PC just hears "in_call"). Never over the lock
     * screen: a dark or locked phone gets a notification that asks for the unlock. Without "Display over other apps"
     * a background start would be blocked: notification too.
     */
    fun plan(p: Phone): Plan = when {
        !p.installed -> Plan(Action.Fail, FAILED, "not_installed")
        p.inCall -> Plan(Action.Fail, FAILED, "in_call")
        p.locked || !p.interactive -> Plan(Action.Notify, NEEDS_TAP, if (p.locked) "locked" else "screen_off")
        !p.overlay -> Plan(Action.Notify, NEEDS_TAP, "no_overlay")
        else -> Plan(Action.Launch, STARTING, "launched")
    }

    fun state(state: String, why: String): JSONObject = JSONObject().put("t", "display.state").put("state", state).put("why", why)
}
