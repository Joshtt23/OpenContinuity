package dev.galaxypersonal.companion.deck

import org.json.JSONArray
import org.json.JSONObject
import java.net.URI
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sqrt

/*
 * Control Deck model: pure Kotlin (plus org.json), no Android APIs, so all of it is JVM unit-tested.
 * Protocol: docs/protocol/foldlink.md, prefix "deck.".
 */

/** WacOS actions the phone may ask for (fixed enum, checked again on the PC). */
enum class WacosAction(val wire: String, val label: String) {
    MISSION("mission", "Mission Control"),
    LAUNCHPAD("launchpad", "Launchpad"),
    SPOTLIGHT("spotlight", "Spotlight"),
    STAGE("stage", "Stage Manager"),
    DESKTOP("desktop", "Show Desktop"),
    SHOT_FULL("shot.full", "Screenshot"),
    SHOT_REGION("shot.region", "Screenshot Area"),
    SHOT_TOOLBAR("shot.toolbar", "Screenshot Tools"),
    CONTROL("control", "Control Center"),
    NOTIFICATIONS("notifications", "Notification Center");

    companion object {
        fun of(wire: String): WacosAction? = entries.firstOrNull { it.wire == wire }
    }
}

enum class TileType(val wire: String) {
    MEDIA("media"), VOLUME("volume"), WACOS("wacos"), PC("pc"), KEYS("keys"), URL("url");

    companion object {
        fun of(wire: String): TileType? = entries.firstOrNull { it.wire == wire }
    }
}

/** small = 1x1 cell, wide = 2x1, large = 2x2. */
enum class TileSize(val wire: String, val w: Int, val h: Int) {
    SMALL("small", 1, 1), WIDE("wide", 2, 1), LARGE("large", 2, 2);

    fun next(): TileSize = entries[(ordinal + 1) % entries.size]

    companion object {
        fun of(wire: String): TileSize? = entries.firstOrNull { it.wire == wire }
    }
}

/**
 * One tile. [ref] is the WacOS action, the PC catalogue id, the key combo or the URL ("" for media/volume).
 * [label] is the owner's label ("" = default name).
 */
data class DeckTile(val type: TileType, val ref: String = "", val label: String = "", val size: TileSize = TileSize.SMALL) {
    /** Identity in the layout: one tile per (type, ref). */
    val key: String get() = "${type.wire}:$ref"
}

data class DeckLayout(val tiles: List<DeckTile>, val seeded: Boolean = false)

/** A PC catalogue item as sent in deck.config (no command lines or paths ever reach the phone). */
data class CatalogueItem(val id: String, val name: String, val kind: String, val icon: String? = null)

data class Monitor(val index: Int, val name: String, val primary: Boolean, val w: Int, val h: Int)

data class DeckConfig(
    val items: List<CatalogueItem> = emptyList(),
    val allowInput: Boolean = true,
    val monitors: List<Monitor> = emptyList(),
    val wacos: Boolean = true,
)

object DeckLayouts {
    const val VERSION = 1
    private val ID = Regex("[a-z0-9._-]{1,40}")

    fun isCatalogueId(id: String) = ID.matches(id)

    /** First run: Now Playing (large), Volume (wide), the WacOS actions, then the PC catalogue items. */
    fun default(catalogue: List<CatalogueItem>? = null): DeckLayout {
        val tiles = mutableListOf(DeckTile(TileType.MEDIA, size = TileSize.LARGE), DeckTile(TileType.VOLUME, size = TileSize.WIDE))
        WacosAction.entries.forEach { tiles += DeckTile(TileType.WACOS, it.wire) }
        val base = DeckLayout(tiles, seeded = false)
        return if (catalogue == null) base else seedCatalogue(base, catalogue)
    }

    /**
     * The first deck.config after a default layout appends the PC catalogue once; later catalogue changes never
     * re-add tiles the owner removed (new PC items are offered in the add sheet instead).
     */
    fun seedCatalogue(layout: DeckLayout, catalogue: List<CatalogueItem>): DeckLayout {
        if (layout.seeded) return layout
        var l = layout
        catalogue.filter { isCatalogueId(it.id) }.forEach { l = add(l, DeckTile(TileType.PC, it.id)) }
        return l.copy(seeded = true)
    }

    /** Validates and normalises a tile; null = not allowed. */
    fun normalize(t: DeckTile): DeckTile? = when (t.type) {
        TileType.MEDIA, TileType.VOLUME -> t.copy(ref = "")
        TileType.WACOS -> WacosAction.of(t.ref)?.let { t }
        TileType.PC -> if (isCatalogueId(t.ref)) t else null
        TileType.KEYS -> KeyCombo.parse(t.ref)?.let { t.copy(ref = it) }
        TileType.URL -> DeckUrl.parse(t.ref)?.let { t.copy(ref = it) }
    }?.let { it.copy(label = it.label.trim().take(40)) }

    /** Appends a tile; returns the layout unchanged if it is invalid or already there. */
    fun add(layout: DeckLayout, tile: DeckTile): DeckLayout {
        val t = normalize(tile) ?: return layout
        if (layout.tiles.any { it.key == t.key }) return layout
        return layout.copy(tiles = layout.tiles + t)
    }

    fun remove(layout: DeckLayout, key: String) = layout.copy(tiles = layout.tiles.filterNot { it.key == key })

    fun move(layout: DeckLayout, from: Int, to: Int): DeckLayout {
        if (from !in layout.tiles.indices || to !in layout.tiles.indices || from == to) return layout
        val l = layout.tiles.toMutableList()
        l.add(to, l.removeAt(from))
        return layout.copy(tiles = l)
    }

    /** Applies an order of tile keys (from a drag); tiles not named keep their relative order at the end. */
    fun reorder(layout: DeckLayout, keys: List<String>): DeckLayout {
        val byKey = layout.tiles.associateBy { it.key }
        val first = keys.distinct().mapNotNull { byKey[it] }
        return layout.copy(tiles = first + layout.tiles.filterNot { it in first })
    }

    fun resize(layout: DeckLayout, key: String) =
        layout.copy(tiles = layout.tiles.map { if (it.key == key) it.copy(size = it.size.next()) else it })

    fun toJson(layout: DeckLayout): String {
        val arr = JSONArray()
        layout.tiles.forEach { t ->
            val o = JSONObject().put("type", t.type.wire).put("size", t.size.wire)
            if (t.ref.isNotEmpty()) o.put("ref", t.ref)
            if (t.label.isNotEmpty()) o.put("label", t.label)
            arr.put(o)
        }
        return JSONObject().put("v", VERSION).put("seeded", layout.seeded).put("tiles", arr).toString(2)
    }

    /** Tolerant: unknown/invalid/duplicate tiles are dropped; unreadable JSON gives the default layout. */
    fun fromJson(s: String?): DeckLayout {
        if (s.isNullOrBlank()) return default()
        val o = runCatching { JSONObject(s) }.getOrNull() ?: return default()
        val arr = o.optJSONArray("tiles") ?: return default()
        var l = DeckLayout(emptyList(), seeded = o.optBoolean("seeded", false))
        for (i in 0 until arr.length()) {
            val t = arr.optJSONObject(i) ?: continue
            val type = TileType.of(t.optString("type")) ?: continue
            val ref = t.optString("ref", "").ifEmpty { t.optString("action", "") }
            val size = TileSize.of(t.optString("size")) ?: TileSize.SMALL
            l = add(l, DeckTile(type, ref, t.optString("label", ""), size))
        }
        return l
    }
}

/** A tile as shown: name, whether the PC still has it (PC items only). */
data class ResolvedTile(val tile: DeckTile, val title: String, val missing: Boolean, val kind: String? = null, val icon: String? = null)

object DeckResolve {
    /**
     * Joins the layout with the PC catalogue. [config] null = not received yet: PC tiles keep their saved label and
     * are not marked missing. A PC item the owner removed on the PC is kept but greyed "Not on PC".
     */
    fun resolve(layout: DeckLayout, config: DeckConfig?): List<ResolvedTile> = layout.tiles.map { t ->
        when (t.type) {
            TileType.MEDIA -> ResolvedTile(t, t.label.ifEmpty { "Now Playing" }, false)
            TileType.VOLUME -> ResolvedTile(t, t.label.ifEmpty { "Volume" }, false)
            TileType.WACOS -> ResolvedTile(t, t.label.ifEmpty { WacosAction.of(t.ref)?.label ?: t.ref }, false)
            TileType.KEYS -> ResolvedTile(t, t.label.ifEmpty { KeyCombo.display(t.ref) }, false)
            TileType.URL -> ResolvedTile(t, t.label.ifEmpty { DeckUrl.host(t.ref) }, false)
            TileType.PC -> {
                val item = config?.items?.firstOrNull { it.id == t.ref }
                ResolvedTile(t, t.label.ifEmpty { item?.name ?: t.ref }, missing = config != null && item == null,
                    kind = item?.kind, icon = item?.icon)
            }
        }
    }

    /** Catalogue items not on the deck yet (for the add sheet). */
    fun addableCatalogue(layout: DeckLayout, config: DeckConfig?): List<CatalogueItem> =
        config?.items.orEmpty().filter { i -> DeckLayouts.isCatalogueId(i.id) && layout.tiles.none { it.type == TileType.PC && it.ref == i.id } }
}

/** "ctrl+shift+t": modifiers (ctrl, alt, shift, win) + exactly one key. */
object KeyCombo {
    val MODIFIERS = listOf("ctrl", "alt", "shift", "win")
    /** Named keys: the deck.key set plus what the PC combo parser accepts (DeckInput.cs BuildKeys). */
    val NAMED = listOf("esc", "tab", "enter", "backspace", "delete", "insert", "left", "right", "up", "down", "home", "end",
        "pageup", "pagedown", "space", "printscreen", "pause", "capslock", "menu", "apps", "volumemute", "volumedown", "volumeup",
        "medianext", "mediaprev", "mediastop", "mediaplaypause", "semicolon", "equals", "plus", "comma", "minus", "period",
        "slash", "backslash", "quote") + (1..24).map { "f$it" }
    /** Single-character keys besides a-z and 0-9 (US layout punctuation; '+' is the separator, use "plus"). */
    const val PUNCT = ";=,-./`[\\]'"
    private val MOD_ALIAS = mapOf("control" to "ctrl", "cmd" to "win", "command" to "win", "meta" to "win", "super" to "win",
        "windows" to "win", "option" to "alt", "opt" to "alt")
    private val KEY_ALIAS = mapOf("escape" to "esc", "return" to "enter", "del" to "delete", "ins" to "insert", "pgup" to "pageup",
        "pgdn" to "pagedown", "bksp" to "backspace", "prtsc" to "printscreen", "arrowleft" to "left", "arrowright" to "right",
        "arrowup" to "up", "arrowdown" to "down")

    /** True for a key name deck.keys/deck.key accepts. */
    fun isKey(k: String) = k in NAMED || (k.length == 1 && (k[0] in 'a'..'z' || k[0] in '0'..'9' || k[0] in PUNCT))

    /** Normalised combo ("ctrl+alt+shift+win+key" order) or null if invalid. */
    fun parse(s: String): String? {
        val parts = s.trim().lowercase().split('+').map { it.trim() }
        if (parts.isEmpty() || parts.any { it.isEmpty() }) return null
        val mods = mutableSetOf<String>()
        var key: String? = null
        for (p in parts) {
            val m = MOD_ALIAS[p] ?: p
            if (m in MODIFIERS) {
                if (!mods.add(m)) return null
                continue
            }
            val k = KEY_ALIAS[p] ?: p
            if (key != null || !isKey(k)) return null
            key = k
        }
        key ?: return null
        return (MODIFIERS.filter { it in mods } + key).joinToString("+")
    }

    /** "Ctrl+Shift+T" for labels. */
    fun display(combo: String): String = combo.split('+').joinToString("+") { p ->
        when {
            p == "win" -> "Win"
            p.length == 1 -> p.uppercase()
            p.matches(Regex("f\\d+")) -> p.uppercase()
            else -> p.replaceFirstChar { it.uppercase() }
        }
    }

    /** Applies sticky modifiers to a single typed character: "c" + [ctrl] -> "ctrl+c"; null if not a combo key. */
    fun withMods(ch: String, mods: Collection<String>): String? {
        val k = ch.lowercase()
        if (mods.isEmpty() || !isKey(k) || k.length != 1) return null
        return parse((mods + k).joinToString("+"))
    }
}

object DeckUrl {
    /** http/https URL with a host, no spaces/control characters, <= 2048 chars; returns it trimmed, else null. */
    fun parse(s: String): String? {
        val u = s.trim()
        if (u.isEmpty() || u.length > 2048 || u.any { it.isWhitespace() || it.isISOControl() }) return null
        val uri = runCatching { URI(u) }.getOrNull() ?: return null
        val scheme = uri.scheme?.lowercase() ?: return null
        if (scheme != "http" && scheme != "https") return null
        if (uri.host.isNullOrEmpty() || uri.isOpaque) return null
        return u
    }

    fun host(u: String): String = runCatching { URI(u).host }.getOrNull()?.removePrefix("www.") ?: u
}

/** Packs tiles into a grid of [columns] (first fit, row by row), so a large 2x2 tile sits beside small ones. */
object DeckGrid {
    data class Cell(val col: Int, val row: Int, val w: Int, val h: Int)

    /** Columns for a window width in dp: ~100 dp cells, at least 4 (cover screen), at most 10. */
    fun columnsFor(widthDp: Float, minCellDp: Float = 100f, gapDp: Float = 12f): Int =
        ((widthDp + gapDp) / (minCellDp + gapDp)).toInt().coerceIn(4, 10)

    fun pack(sizes: List<TileSize>, columns: Int): List<Cell> {
        val cols = max(1, columns)
        val used = mutableListOf<BooleanArray>()
        fun free(r: Int, c: Int): Boolean = r >= used.size || !used[r][c]
        fun mark(r: Int, c: Int) { while (used.size <= r) used += BooleanArray(cols); used[r][c] = true }
        val out = ArrayList<Cell>(sizes.size)
        for (s in sizes) {
            val w = min(s.w, cols)
            val h = s.h
            var placed: Cell? = null
            var r = 0
            while (placed == null) {
                for (c in 0..cols - w) {
                    var ok = true
                    loop@ for (dr in 0 until h) for (dc in 0 until w) if (!free(r + dr, c + dc)) { ok = false; break@loop }
                    if (ok) { placed = Cell(c, r, w, h); break }
                }
                r++
            }
            for (dr in 0 until placed.h) for (dc in 0 until placed.w) mark(placed.row + dr, placed.col + dc)
            out += placed
        }
        return out
    }

    fun rows(cells: List<Cell>): Int = cells.maxOfOrNull { it.row + it.h } ?: 0
}

/**
 * Mac-like pointer acceleration: slow finger = ~1 PC pixel per dp (precise), fast finger = up to [MAX_GAIN]x.
 * gain(v) = speed * (MIN_GAIN + (MAX_GAIN - MIN_GAIN) * v^2 / (v^2 + HALF^2)), v in dp/ms.
 */
object PointerAccel {
    const val MIN_GAIN = 1.0f
    const val MAX_GAIN = 5.0f
    const val HALF = 1.0f          // dp/ms at which the gain is halfway
    const val MIN_SPEED = 0.4f
    const val MAX_SPEED = 3.0f

    fun gain(velocityDpPerMs: Float, speed: Float = 1f): Float {
        val v = abs(velocityDpPerMs)
        val s = speed.coerceIn(MIN_SPEED, MAX_SPEED)
        return s * (MIN_GAIN + (MAX_GAIN - MIN_GAIN) * v * v / (v * v + HALF * HALF))
    }

    /** dp movement over dtMs -> PC pixels. */
    fun apply(dxDp: Float, dyDp: Float, dtMs: Float, speed: Float = 1f): Pair<Float, Float> {
        val dist = sqrt(dxDp * dxDp + dyDp * dyDp)
        if (dist == 0f) return 0f to 0f
        val g = gain(dist / max(dtMs, 1f), speed)
        return dxDp * g to dyDp * g
    }
}

/**
 * Natural (Mac) scrolling: content follows the fingers. Returns Windows wheel units (120 = one notch):
 * dy > 0 = WHEEL up/forward (fingers moved down), dx > 0 = HWHEEL right (fingers moved left).
 */
object DeckScroll {
    const val UNITS_PER_DP = 3f     // ~40 dp of finger travel per notch

    fun fromFingers(dxDp: Float, dyDp: Float): Pair<Float, Float> = (-dxDp * UNITS_PER_DP) to (dyDp * UNITS_PER_DP)
}

/** Live typing: what changed between two field values -> backspaces to send, then text to send. */
object TypingDiff {
    data class Edit(val backspaces: Int, val inserted: String)

    fun diff(old: String, new: String): Edit {
        var p = 0
        val n = min(old.length, new.length)
        while (p < n && old[p] == new[p]) p++
        // do not split a surrogate pair
        if (p > 0 && p < old.length && Character.isLowSurrogate(old[p]) && Character.isHighSurrogate(old[p - 1])) p--
        return Edit(old.codePointCount(p, old.length), new.substring(p))
    }
}

/** Builders for every phone -> PC deck message (field names per the protocol table). */
object DeckMsg {
    const val TEXT_MAX = 4000
    /** deck.key names (the protocol enum; combos accept more, see [KeyCombo.NAMED]). */
    val KEYS = listOf("esc", "tab", "enter", "backspace", "delete", "left", "right", "up", "down", "home", "end", "pageup",
        "pagedown", "space") + (1..12).map { "f$it" }

    private fun m(t: String) = JSONObject().put("t", t)
    private fun r2(v: Float): Double = Math.round(v * 100.0) / 100.0

    fun open() = m("deck.open")
    fun close() = m("deck.close")
    fun media(action: String): JSONObject {
        require(action in setOf("toggle", "play", "pause", "next", "prev"))
        return m("deck.media").put("action", action)
    }
    fun volumeLevel(level: Int) = m("deck.volume").put("level", level.coerceIn(0, 100))
    fun volumeMute(mute: Boolean) = m("deck.volume").put("mute", mute)
    fun volumeStep(step: Int) = m("deck.volume").put("step", step)
    fun wacos(action: WacosAction, clip: Boolean? = null, display: Int? = null): JSONObject {
        val o = m("deck.wacos").put("action", action.wire)
        if (clip != null) o.put("clip", clip)
        if (display != null) o.put("display", display)
        return o
    }
    fun run(id: String): JSONObject {
        require(DeckLayouts.isCatalogueId(id))
        return m("deck.run").put("id", id)
    }
    fun url(url: String): JSONObject? = DeckUrl.parse(url)?.let { m("deck.url").put("url", it) }
    fun keys(combo: String): JSONObject? = KeyCombo.parse(combo)?.let { m("deck.keys").put("combo", it) }
    fun mouse(dx: Float, dy: Float) = m("deck.mouse").put("dx", r2(dx)).put("dy", r2(dy))
    fun click(button: String, action: String = "click", count: Int? = null): JSONObject {
        require(button in setOf("left", "right", "middle") && action in setOf("click", "down", "up"))
        val o = m("deck.click").put("button", button).put("action", action)
        if (count != null) o.put("count", count.coerceIn(1, 2))
        return o
    }
    fun scroll(dx: Float, dy: Float) = m("deck.scroll").put("dx", r2(dx)).put("dy", r2(dy))

    /** deck.text messages, each <= [TEXT_MAX] UTF-16 units, never splitting a surrogate pair. */
    fun text(s: String): List<JSONObject> {
        val out = mutableListOf<JSONObject>()
        var i = 0
        while (i < s.length) {
            var end = min(s.length, i + TEXT_MAX)
            if (end < s.length && Character.isHighSurrogate(s[end - 1])) end--
            out += m("deck.text").put("s", s.substring(i, end))
            i = end
        }
        return out
    }

    fun key(key: String, mods: Collection<String> = emptyList()): JSONObject? {
        if (key !in KEYS) return null
        val o = m("deck.key").put("key", key)
        val ms = KeyCombo.MODIFIERS.filter { it in mods }
        if (ms.isNotEmpty()) o.put("mods", JSONArray(ms))
        return o
    }
}

/** Parsers for PC -> phone deck messages (pure; the feature turns them into UI state). */
object DeckParse {
    fun config(o: JSONObject): DeckConfig {
        val items = mutableListOf<CatalogueItem>()
        o.optJSONArray("items")?.let { a ->
            for (i in 0 until a.length()) {
                val it = a.optJSONObject(i) ?: continue
                val id = it.optString("id")
                if (!DeckLayouts.isCatalogueId(id)) continue
                items += CatalogueItem(id, it.optString("name", id).take(60), it.optString("kind"), it.optString("icon").ifEmpty { null })
            }
        }
        val mons = mutableListOf<Monitor>()
        o.optJSONArray("monitors")?.let { a ->
            for (i in 0 until a.length()) {
                val it = a.optJSONObject(i) ?: continue
                mons += Monitor(it.optInt("index", i), it.optString("name"), it.optBoolean("primary"), it.optInt("w"), it.optInt("h"))
            }
        }
        return DeckConfig(items, o.optBoolean("allowInput", true), mons, o.optBoolean("wacos", true))
    }
}
