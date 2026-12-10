package dev.galaxypersonal.companion

/**
 * Desk mode decision logic (item #6), pure Kotlin so it runs in JVM unit tests. [DeskFeature] feeds it events and
 * carries out the actions it returns. Rules:
 *  - Quiet while enabled && connected && the PC reports present; undo it on present=false, disconnect, toggle off,
 *    mode change, a missed heartbeat (watchdog) or a restart while not connected.
 *  - One "session" per stretch at the desk: quiet is applied once when the session starts and never re-applied by
 *    heartbeats, so a change the owner makes meanwhile is respected.
 *  - Vibrate: only NORMAL -> VIBRATE (never makes the phone louder, never touches SILENT). On exit the saved mode is
 *    put back only if the ringer is still the mode we set; otherwise the owner changed it and we leave it alone.
 *    While a Vibrate session is applied, any ringer change by the owner (even one changed back later) ends our claim
 *    on the ringer: we then leave it alone on exit.
 *  - Presence is only trusted while the link is connected and the last heartbeat is recent, for every event.
 *  - Never *enter* during a call (retried on the next heartbeat). Exiting is always allowed, so the phone is never
 *    left quiet because of a call.
 */
enum class QuietMode {
    DND, VIBRATE;

    companion object {
        fun parse(s: String?): QuietMode = entries.firstOrNull { it.name == s } ?: DND
    }
}

/** Persisted (prefs) so a restart can still undo what was applied. */
data class DeskState(
    /** In a desk session (quiet applied, or deliberately nothing to apply because the phone was already quiet). */
    val active: Boolean = false,
    /** The mode this session was started with. */
    val sessionMode: QuietMode? = null,
    /** True if we actually changed something that needs undoing. */
    val applied: Boolean = false,
    /** VIBRATE: the ringer mode before we switched, and the one we set (-1 = none). */
    val savedRinger: Int = -1,
    val setRinger: Int = -1,
    /** The last desk.state from the PC (false once disconnected or timed out). */
    val present: Boolean = false,
    /** SystemClock.elapsedRealtime() of the last desk.state. */
    val lastBeatMs: Long = 0,
)

data class DeskConfig(val enabled: Boolean, val mode: QuietMode)

/** A snapshot of the phone at the time of the event. */
data class DeskEnv(val nowMs: Long, val ringer: Int, val inCall: Boolean, val policyAccess: Boolean, val connected: Boolean)

sealed interface DeskEvent {
    /** desk.state from the PC (also the heartbeat). */
    data class Presence(val present: Boolean) : DeskEvent
    data object Disconnected : DeskEvent
    /** Toggle, mode or permission changed (or the app UI asks to reconcile). */
    data object ConfigChanged : DeskEvent
    /** The watchdog alarm fired. */
    data object Watchdog : DeskEvent
    /** A fresh process (LinkService created), boot, app update, or the app opened. */
    data class Restart(val connected: Boolean) : DeskEvent
}

sealed interface DeskAction {
    data object DndOn : DeskAction
    data object DndOff : DeskAction
    data class SetRinger(val mode: Int) : DeskAction
    /** (Re)arm the watchdog to fire at this elapsedRealtime. */
    data class ArmWatchdog(val atMs: Long) : DeskAction
    data object CancelWatchdog : DeskAction
}

object DeskLogic {
    // AudioManager.RINGER_MODE_* (checked against the API 37 android.jar; mirrored so this file stays pure)
    const val RINGER_SILENT = 0
    const val RINGER_VIBRATE = 1
    const val RINGER_NORMAL = 2

    /** The PC sends a heartbeat every 60 s; three missed ones end the session. */
    const val HEARTBEAT_TIMEOUT_MS = 180_000L

    fun step(s: DeskState, cfg: DeskConfig, env: DeskEnv, ev: DeskEvent): Pair<DeskState, List<DeskAction>> {
        var st = when (ev) {
            is DeskEvent.Presence -> if (env.connected) s.copy(present = ev.present, lastBeatMs = env.nowMs) else s
            DeskEvent.Disconnected -> s.copy(present = false)
            DeskEvent.ConfigChanged, DeskEvent.Watchdog -> s
            is DeskEvent.Restart -> if (ev.connected) s else s.copy(present = false)
        }
        // for every event: no link, or no recent heartbeat, means not present. A lastBeat "in the future" is from
        // before a reboot (elapsedRealtime restarted) and is not trusted either.
        val age = env.nowMs - st.lastBeatMs
        if (st.present && (!env.connected || age < 0 || age >= HEARTBEAT_TIMEOUT_MS)) st = st.copy(present = false)

        // the owner changed the ringer during our Vibrate session: it's theirs now, never restore over it
        if (st.active && st.applied && st.sessionMode == QuietMode.VIBRATE && env.ringer != st.setRinger)
            st = st.copy(applied = false, savedRinger = -1, setRinger = -1)
        val want = cfg.enabled && st.present
        val actions = mutableListOf<DeskAction>()

        // leave the session (also when the owner picked another mode: leave the old one, then enter the new one)
        if (st.active && (!want || st.sessionMode != cfg.mode)) {
            if (st.applied) when (st.sessionMode) {
                QuietMode.DND -> actions += DeskAction.DndOff
                QuietMode.VIBRATE ->
                    // only if the ringer is still what we set: otherwise the owner changed it, leave it alone
                    if (st.setRinger >= 0 && st.savedRinger >= 0 && env.ringer == st.setRinger) actions += DeskAction.SetRinger(st.savedRinger)
                null -> {}
            }
            st = st.copy(active = false, sessionMode = null, applied = false, savedRinger = -1, setRinger = -1)
        }

        // start a session
        if (want && !st.active && !env.inCall) {
            when (cfg.mode) {
                QuietMode.DND -> if (env.policyAccess) {
                    actions += DeskAction.DndOn
                    st = st.copy(active = true, sessionMode = QuietMode.DND, applied = true)
                } // no access: stay out; the card asks for it and ConfigChanged retries
                QuietMode.VIBRATE -> st = if (env.ringer == RINGER_NORMAL) {
                    actions += DeskAction.SetRinger(RINGER_VIBRATE)
                    st.copy(active = true, sessionMode = QuietMode.VIBRATE, applied = true,
                        savedRinger = RINGER_NORMAL, setRinger = RINGER_VIBRATE)
                } else {
                    // already vibrate or silent: nothing to change, nothing to undo
                    st.copy(active = true, sessionMode = QuietMode.VIBRATE, applied = false)
                }
            }
        }

        actions += if (st.active) DeskAction.ArmWatchdog(st.lastBeatMs + HEARTBEAT_TIMEOUT_MS) else DeskAction.CancelWatchdog
        return st to actions
    }
}
