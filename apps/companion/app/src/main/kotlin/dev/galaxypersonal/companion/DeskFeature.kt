package dev.galaxypersonal.companion

import android.app.Activity
import android.app.AlarmManager
import android.app.AutomaticZenRule
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.provider.Settings as AndroidSettings
import android.service.notification.Condition
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONObject

/**
 * Item #6 Desk mode: while the owner is at the PC (FoldLink reports desk.state{present:true}), the Fold goes quiet
 * (Do Not Disturb through an app-owned AutomaticZenRule "At the desk", or Vibrate), and goes back when they leave,
 * lock the PC, the link drops, heartbeats stop, or the toggle is turned off. Decisions: [DeskLogic].
 *
 * Emergency calls are never blocked: Do Not Disturb and the ringer mode only filter *incoming* interruptions
 * (sounds/vibration/visual alerts of notifications and incoming calls). Placing a call, including an emergency call,
 * goes through Telecom and is not affected by zen or ringer mode. The rule carries no ZenPolicy of its own; which
 * exceptions apply while it is on is shown (and changeable) in Settings > Modes > "At the desk" (Experimental: on
 * API 35+ the system may give the rule its own default policy instead of the global DND one).
 *
 * Restore paths: present=false, onDisconnected, toggle off / mode change, the watchdog alarm (no heartbeat for
 * 3 min), and DeskEvent.Restart whenever a process starts LinkService (crash / force-stop recovery), on boot or app
 * update ([DeskRestartReceiver]), and when the app UI opens ([reconcile]).
 *
 * Messages: PC -> phone desk.state{present, why}; phone -> PC desk.phone{enabled, quiet, mode}.
 */
object DeskFeature : Feature {
    private const val TAG = "CompanionDesk"
    private const val PREFS = "desk"
    const val RULE_NAME = "At the desk"
    override val types = setOf("desk.state")

    data class Status(
        val enabled: Boolean = false,
        val mode: QuietMode = QuietMode.DND,
        val quiet: Boolean = false,
        val present: Boolean = false,
        val why: String = "",
        val error: String? = null,
    )

    private val _status = MutableStateFlow(Status())
    val status: StateFlow<Status> = _status
    private val lock = Any()
    @Volatile private var lastWhy = ""
    @Volatile private var lastError: String? = null

    // ---- link ----

    override fun onMessage(c: Context, m: JSONObject) {
        if (m.optString("t") != "desk.state") return
        // a late frame processed on OkHttp's reader thread after the link was dropped: ignore (ws is nulled first)
        if (!LinkService.connected) return
        lastWhy = m.optString("why").take(40)
        handle(c, DeskEvent.Presence(m.optBoolean("present", false)))
    }

    override fun onConnected(c: Context) = report(c)   // the PC sends desk.state on connect
    override fun onDisconnected(c: Context) = handle(c, DeskEvent.Disconnected)

    // ---- owner settings (DeskCard) ----

    fun config(c: Context): DeskConfig {
        val p = prefs(c)
        return DeskConfig(p.getBoolean("enabled", false), QuietMode.parse(p.getString("mode", null)))
    }

    fun setEnabled(c: Context, on: Boolean) { prefs(c).edit().putBoolean("enabled", on).commit(); handle(c, DeskEvent.ConfigChanged) }
    fun setMode(c: Context, mode: QuietMode) { prefs(c).edit().putString("mode", mode.name).commit(); handle(c, DeskEvent.ConfigChanged) }
    /** The app UI opened / resumed (e.g. after granting access, or after a force-stop): re-check everything. */
    fun reconcile(c: Context) = handle(c, DeskEvent.Restart(LinkService.connected))

    /** Settings > Modes > "At the desk" (API 35+, if the system lets users manage rules), else the DND settings. */
    fun modeSettingsIntent(c: Context): Intent {
        val ctx = c.applicationContext
        if (Build.VERSION.SDK_INT >= 35) {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            val id = synchronized(lock) { runCatching { ruleId(ctx, create = true) }.getOrNull() }
            if (id != null && nm.areAutomaticZenRulesUserManaged()) {
                val i = Intent(AndroidSettings.ACTION_AUTOMATIC_ZEN_RULE_SETTINGS).putExtra(AndroidSettings.EXTRA_AUTOMATIC_ZEN_RULE_ID, id)
                if (i.resolveActivity(ctx.packageManager) != null) return i
            }
        }
        val dnd = Intent(AndroidSettings.ACTION_ZEN_MODE_PRIORITY_SETTINGS)
        return if (dnd.resolveActivity(ctx.packageManager) != null) dnd else Intent(AndroidSettings.ACTION_SETTINGS)
    }

    fun policyAccess(c: Context) = c.getSystemService(NotificationManager::class.java).isNotificationPolicyAccessGranted

    // ---- the state machine driver ----

    fun handle(c: Context, ev: DeskEvent) {
        val ctx = c.applicationContext
        watchRinger(ctx)
        synchronized(lock) {
            val cfg = config(ctx)
            val (next, actions) = DeskLogic.step(load(ctx), cfg, env(ctx), ev)
            // persist first: if we die half-way, the next restart still knows what may need undoing
            save(ctx, next)
            lastError = null
            for (a in actions) runCatching { exec(ctx, a) }.onFailure {
                Log.w(TAG, "$a failed", it); lastError = "${a.javaClass.simpleName}: ${it.message}"
            }
            _status.value = Status(cfg.enabled, cfg.mode, next.active && next.applied, next.present, lastWhy, lastError)
        }
        report(ctx)
    }

    @Volatile private var ringerWatch = false

    /**
     * While a Vibrate session is applied, any ringer change re-runs the logic at once, so an owner's change (even
     * Vibrate -> Normal -> Vibrate between two heartbeats) is noticed and never restored over. Process-lifetime receiver.
     */
    private fun watchRinger(ctx: Context) {
        if (ringerWatch) return
        synchronized(this) {
            if (ringerWatch) return
            ringerWatch = true
            val r = object : BroadcastReceiver() {
                override fun onReceive(c: Context, i: Intent) {
                    val s = load(c)
                    if (s.active && s.applied && s.sessionMode == QuietMode.VIBRATE) handle(c, DeskEvent.ConfigChanged)
                }
            }
            val f = IntentFilter(AudioManager.RINGER_MODE_CHANGED_ACTION)
            runCatching {
                if (Build.VERSION.SDK_INT >= 33) ctx.registerReceiver(r, f, Context.RECEIVER_NOT_EXPORTED) else ctx.registerReceiver(r, f)
            }.onFailure { Log.w(TAG, "ringer watch", it); ringerWatch = false }
        }
    }

    private fun report(c: Context) {
        val s = _status.value
        val cfg = config(c)
        LinkService.send(JSONObject().put("t", "desk.phone").put("enabled", cfg.enabled)
            .put("quiet", s.quiet).put("mode", if (cfg.mode == QuietMode.DND) "dnd" else "vibrate"))
    }

    private fun env(c: Context): DeskEnv {
        val am = c.getSystemService(AudioManager::class.java)
        return DeskEnv(
            nowMs = SystemClock.elapsedRealtime(),
            ringer = am.ringerMode,
            inCall = am.mode != AudioManager.MODE_NORMAL,   // ringing, in a call or in a VoIP call
            policyAccess = policyAccess(c),
            connected = LinkService.connected,
        )
    }

    private fun exec(c: Context, a: DeskAction) {
        when (a) {
            DeskAction.DndOn -> {
                val id = ruleId(c, create = true) ?: error("could not create the zen rule")
                c.getSystemService(NotificationManager::class.java).setAutomaticZenRuleState(id, condition(c, Condition.STATE_TRUE))
            }
            DeskAction.DndOff -> {
                // never creates a rule; if access was revoked the system already removed our rules (and their effect)
                val id = ruleId(c, create = false) ?: return
                c.getSystemService(NotificationManager::class.java).setAutomaticZenRuleState(id, condition(c, Condition.STATE_FALSE))
            }
            // NORMAL <-> VIBRATE does not toggle DND, so no policy access is needed (AudioManager.setRingerMode docs)
            is DeskAction.SetRinger -> c.getSystemService(AudioManager::class.java).ringerMode = a.mode
            is DeskAction.ArmWatchdog -> c.getSystemService(AlarmManager::class.java)
                // inexact, no exact-alarm permission; allowed in Doze (may be deferred there)
                .setAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP, a.atMs, watchdogIntent(c))
            DeskAction.CancelWatchdog -> c.getSystemService(AlarmManager::class.java).cancel(watchdogIntent(c))
        }
    }

    // ---- the AutomaticZenRule ----

    private fun conditionId(c: Context): Uri = Condition.newId(c).appendPath("desk").build()

    private fun condition(c: Context, state: Int): Condition =
        if (Build.VERSION.SDK_INT >= 35) Condition(conditionId(c), RULE_NAME, state, Condition.SOURCE_CONTEXT)
        else Condition(conditionId(c), RULE_NAME, state)

    /** Our rule's id; recreated if the owner deleted it in Settings > Modes (only when [create]). Needs policy access. */
    private fun ruleId(c: Context, create: Boolean): String? {
        val nm = c.getSystemService(NotificationManager::class.java)
        if (!nm.isNotificationPolicyAccessGranted) return null
        val p = prefs(c)
        p.getString("rule", null)?.let { if (nm.getAutomaticZenRule(it) != null) return it }
        val uri = conditionId(c)
        // adopt our own rule if the saved id was lost
        nm.automaticZenRules.entries.firstOrNull { it.value.conditionId == uri }?.key?.let {
            p.edit().putString("rule", it).commit(); return it
        }
        if (!create) return null
        val activity = ComponentName(c, DeskRuleActivity::class.java)
        // no ZenPolicy: the owner's own DND settings (exceptions for calls, alarms, ...) apply
        val rule = if (Build.VERSION.SDK_INT >= 35)
            AutomaticZenRule.Builder(RULE_NAME, uri)
                .setType(AutomaticZenRule.TYPE_OTHER)
                .setConfigurationActivity(activity)
                .setInterruptionFilter(NotificationManager.INTERRUPTION_FILTER_PRIORITY)
                .setTriggerDescription("While you're at your PC (FoldLink)")
                .setIconResId(R.drawable.ic_stat_link)
                .build()
        else AutomaticZenRule(RULE_NAME, null, activity, uri, null, NotificationManager.INTERRUPTION_FILTER_PRIORITY, true)
        return nm.addAutomaticZenRule(rule)?.also { p.edit().putString("rule", it).commit() }
    }

    // ---- persistence ----

    private fun prefs(c: Context) = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun load(c: Context): DeskState {
        val p = prefs(c)
        return DeskState(
            active = p.getBoolean("active", false),
            sessionMode = p.getString("session_mode", null)?.let { QuietMode.parse(it) },
            applied = p.getBoolean("applied", false),
            savedRinger = p.getInt("saved_ringer", -1),
            setRinger = p.getInt("set_ringer", -1),
            present = p.getBoolean("present", false),
            lastBeatMs = p.getLong("last_beat", 0),
        )
    }

    private fun save(c: Context, s: DeskState) {
        prefs(c).edit()
            .putBoolean("active", s.active)
            .putString("session_mode", s.sessionMode?.name)
            .putBoolean("applied", s.applied)
            .putInt("saved_ringer", s.savedRinger)
            .putInt("set_ringer", s.setRinger)
            .putBoolean("present", s.present)
            .putLong("last_beat", s.lastBeatMs)
            .commit()   // synchronous: this is what restores the phone after a crash or reboot
    }

    private fun watchdogIntent(c: Context): PendingIntent =
        PendingIntent.getBroadcast(c, 0, Intent(c, DeskWatchdogReceiver::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
}

/** No heartbeat from the PC for 3 minutes: leave desk mode. */
class DeskWatchdogReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) = DeskFeature.handle(c, DeskEvent.Watchdog)
}

/** After a reboot or an app update: undo desk mode if the link isn't up (it reconnects and re-enters if still at the desk). */
class DeskRestartReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        if (i.action == Intent.ACTION_BOOT_COMPLETED || i.action == Intent.ACTION_MY_PACKAGE_REPLACED)
            DeskFeature.handle(c, DeskEvent.Restart(LinkService.connected))
    }
}

/** The rule's configuration activity (Settings > Modes > At the desk): opens the app, where the Desk mode card is. */
class DeskRuleActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        startActivity(Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        finish()
    }
}
