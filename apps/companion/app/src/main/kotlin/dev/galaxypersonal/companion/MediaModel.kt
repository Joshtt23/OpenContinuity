package dev.galaxypersonal.companion

import org.json.JSONObject
import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * Item #11 Universal remote: the pure part (no Android types), unit-tested in MediaModelTest.
 * Session choice, volume mapping, state diffing and the JSON of the media.* messages (docs/protocol/foldlink.md).
 */
object MediaModel {
    // android.media.session.PlaybackState.STATE_* (checked against android.jar API 37)
    private const val STATE_PLAYING = 3
    private const val STATE_FAST_FORWARDING = 4
    private const val STATE_REWINDING = 5
    private const val STATE_BUFFERING = 6
    private const val STATE_SKIPPING_TO_PREVIOUS = 9
    private const val STATE_SKIPPING_TO_NEXT = 10
    private const val STATE_SKIPPING_TO_QUEUE_ITEM = 11

    const val MAX_TEXT = 200                 // characters kept per text field from the PC
    const val MAX_ART_CHARS = 96 * 1024      // base64 characters accepted for art (a 160 px JPEG is ~10 KB)
    const val SEEK_SLACK_MS = 2_500L         // a position jump larger than this (vs. extrapolated) counts as a change

    /** "Playing" for the user: a PLAYING session, or one in transit (buffering, skipping, seeking). */
    fun isPlaying(state: Int?): Boolean = when (state) {
        STATE_PLAYING, STATE_FAST_FORWARDING, STATE_REWINDING, STATE_BUFFERING,
        STATE_SKIPPING_TO_PREVIOUS, STATE_SKIPPING_TO_NEXT, STATE_SKIPPING_TO_QUEUE_ITEM -> true
        else -> false
    }

    /**
     * The session to show/control: the first playing one, else the first one. MediaSessionManager.getActiveSessions
     * returns controllers "in priority order with the most important controller at index 0" (documented), which is
     * the most recently active one.
     */
    fun <T> pick(sessions: List<T>, playing: (T) -> Boolean): T? = sessions.firstOrNull(playing) ?: sessions.firstOrNull()

    enum class Action(val wire: String) {
        TOGGLE("toggle"), PLAY("play"), PAUSE("pause"), NEXT("next"), PREV("prev");
        companion object { fun of(s: String?): Action? = entries.firstOrNull { it.wire == s } }
    }

    fun parseAction(m: JSONObject): Action? = Action.of(m.optString("action").takeIf { m.has("action") })

    /** 0-100 <-> stream index (min..max). */
    fun levelToIndex(level: Int, min: Int, max: Int): Int =
        if (max <= min) min else (min + (max - min) * level.coerceIn(0, 100) / 100.0).roundToInt().coerceIn(min, max)

    fun indexToLevel(index: Int, min: Int, max: Int): Int =
        if (max <= min) 0 else ((index - min) * 100.0 / (max - min)).roundToInt().coerceIn(0, 100)

    /**
     * Target stream index for media.fold.vol{level | delta} (both in 0-100 units), or null if the message has
     * neither. A non-zero delta always moves at least one step, so "Vol+" works on streams with few steps.
     */
    fun volumeTarget(m: JSONObject, current: Int, min: Int, max: Int): Int? {
        if (m.has("level")) {
            val level = m.optDouble("level", Double.NaN)
            if (level.isNaN()) return null
            return levelToIndex(level.roundToInt(), min, max)
        }
        if (m.has("delta")) {
            val delta = m.optDouble("delta", Double.NaN)
            if (delta.isNaN() || delta == 0.0) return null
            val d = delta.roundToInt().coerceIn(-100, 100)
            var target = levelToIndex(indexToLevel(current, min, max) + d, min, max)
            if (target == current) target = (current + if (d > 0) 1 else -1).coerceIn(min, max)
            return target
        }
        return null
    }

    /** What the phone reports in media.fold.state. art is carried separately (see [foldStateJson]). */
    data class FoldState(
        val access: Boolean,
        val active: Boolean,
        val app: String = "",
        val title: String = "",
        val artist: String = "",
        val album: String = "",
        val playing: Boolean = false,
        val positionMs: Long = 0,
        val durationMs: Long = 0,
        val vol: Int = 0,
    )

    /**
     * Whether [next] differs enough from the last sent [prev] to send again. Position alone is not a change while it
     * moves as expected (it advances by [elapsedMs] while playing); a seek (> [SEEK_SLACK_MS] off) is.
     */
    fun significant(prev: FoldState?, next: FoldState, elapsedMs: Long): Boolean {
        if (prev == null) return true
        if (prev.copy(positionMs = 0) != next.copy(positionMs = 0)) return true
        if (!next.active) return false
        val expected = prev.positionMs + if (prev.playing) elapsedMs else 0
        return abs(next.positionMs - expected) > SEEK_SLACK_MS
    }

    /** media.fold.state. [art]: null = leave out (unchanged), "" = no art, else base64 JPEG. */
    fun foldStateJson(s: FoldState, art: String?): JSONObject = JSONObject()
        .put("t", "media.fold.state")
        .put("access", s.access)
        .put("active", s.active)
        .put("app", s.app).put("title", s.title).put("artist", s.artist).put("album", s.album)
        .put("playing", s.playing)
        .put("position_ms", s.positionMs).put("duration_ms", s.durationMs)
        .put("vol", s.vol.coerceIn(0, 100))
        .apply { if (art != null) put("art", art) }

    /** What the PC reports in media.pc.state, validated. */
    data class PcState(
        val active: Boolean = false,
        val app: String = "",
        val title: String = "",
        val artist: String = "",
        val album: String = "",
        val playing: Boolean = false,
        val vol: Int = 0,
        val muted: Boolean = false,
        /** base64 JPEG or "" (none). */
        val art: String = "",
    ) {
        /** Identifies the track, e.g. to keep a dismissed notification dismissed until the next one. */
        val trackKey: String get() = "$app\u0000$title\u0000$artist"
    }

    private val base64 = Regex("^[A-Za-z0-9+/]*={0,2}$")

    /** media.pc.state -> [PcState]. Missing "art" keeps [prev]'s art; bad art is dropped. */
    fun parsePcState(m: JSONObject, prev: PcState?): PcState {
        fun text(k: String) = m.optString(k, "").let { if (it.length > MAX_TEXT) it.take(MAX_TEXT) + "…" else it }
            .filter { it >= ' ' || it == '\t' }
        val art = if (!m.has("art")) prev?.art ?: "" else {
            val a = m.optString("art", "")
            if (a.length <= MAX_ART_CHARS && base64.matches(a)) a else ""
        }
        return PcState(
            active = m.optBoolean("active", false),
            app = text("app"), title = text("title"), artist = text("artist"), album = text("album"),
            playing = m.optBoolean("playing", false),
            vol = m.optInt("vol", 0).coerceIn(0, 100),
            muted = m.optBoolean("muted", false),
            art = art,
        )
    }

    fun pcCmd(a: Action): JSONObject = JSONObject().put("t", "media.pc.cmd").put("action", a.wire)
    fun pcVolLevel(level: Int): JSONObject = JSONObject().put("t", "media.pc.vol").put("level", level.coerceIn(0, 100))
    fun pcVolDelta(delta: Int): JSONObject = JSONObject().put("t", "media.pc.vol").put("delta", delta.coerceIn(-100, 100))
    fun pcMute(mute: Boolean): JSONObject = JSONObject().put("t", "media.pc.vol").put("mute", mute)
    fun pcGet(): JSONObject = JSONObject().put("t", "media.pc.get")
}
