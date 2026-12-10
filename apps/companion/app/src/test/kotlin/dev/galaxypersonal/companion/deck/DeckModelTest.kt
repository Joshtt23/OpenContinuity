package dev.galaxypersonal.companion.deck

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class DeckLayoutTest {
    private val cat = listOf(
        CatalogueItem("explorer", "File Explorer", "app"),
        CatalogueItem("downloads", "Downloads", "folder"),
        CatalogueItem("github", "GitHub", "url"),
    )

    @Test fun defaultLayoutOrder() {
        val l = DeckLayouts.default()
        assertEquals(DeckTile(TileType.MEDIA, size = TileSize.LARGE), l.tiles[0])
        assertEquals(DeckTile(TileType.VOLUME, size = TileSize.WIDE), l.tiles[1])
        assertEquals(WacosAction.entries.map { it.wire }, l.tiles.drop(2).map { it.ref })
        assertTrue(l.tiles.drop(2).all { it.type == TileType.WACOS && it.size == TileSize.SMALL })
        assertFalse(l.seeded)
    }

    @Test fun defaultWithCatalogueAppendsPcItems() {
        val l = DeckLayouts.default(cat)
        assertTrue(l.seeded)
        assertEquals(listOf("explorer", "downloads", "github"), l.tiles.filter { it.type == TileType.PC }.map { it.ref })
        assertEquals(2 + WacosAction.entries.size + 3, l.tiles.size)
        assertEquals(TileType.PC, l.tiles.last().type)
    }

    @Test fun seedOnlyOnce() {
        val seeded = DeckLayouts.seedCatalogue(DeckLayouts.default(), cat)
        val removed = DeckLayouts.remove(seeded, "pc:github")
        val again = DeckLayouts.seedCatalogue(removed, cat + CatalogueItem("new", "New", "app"))
        assertEquals(removed, again)
    }

    @Test fun seedSkipsInvalidIds() {
        val l = DeckLayouts.seedCatalogue(DeckLayout(emptyList()), listOf(CatalogueItem("Bad Id!", "x", "app"), CatalogueItem("ok", "Ok", "app")))
        assertEquals(listOf("ok"), l.tiles.map { it.ref })
    }

    @Test fun roundTrip() {
        var l = DeckLayouts.default(cat)
        l = DeckLayouts.add(l, DeckTile(TileType.KEYS, "Ctrl+Shift+T", "Reopen tab"))
        l = DeckLayouts.add(l, DeckTile(TileType.URL, "https://example.com/a?b=c", "Example", TileSize.WIDE))
        l = DeckLayouts.resize(l, "wacos:mission")
        val back = DeckLayouts.fromJson(DeckLayouts.toJson(l))
        assertEquals(l, back)
        assertEquals("ctrl+shift+t", back.tiles.first { it.type == TileType.KEYS }.ref)
        assertEquals(TileSize.WIDE, back.tiles.first { it.key == "wacos:mission" }.size)
    }

    @Test fun jsonShape() {
        val o = JSONObject(DeckLayouts.toJson(DeckLayout(listOf(DeckTile(TileType.MEDIA, size = TileSize.LARGE), DeckTile(TileType.PC, "github", "GH")), true)))
        assertEquals(1, o.getInt("v"))
        assertTrue(o.getBoolean("seeded"))
        val t = o.getJSONArray("tiles")
        assertEquals("media", t.getJSONObject(0).getString("type"))
        assertEquals("large", t.getJSONObject(0).getString("size"))
        assertFalse(t.getJSONObject(0).has("ref"))
        assertEquals("pc", t.getJSONObject(1).getString("type"))
        assertEquals("github", t.getJSONObject(1).getString("ref"))
        assertEquals("GH", t.getJSONObject(1).getString("label"))
    }

    @Test fun fromJsonTolerant() {
        assertEquals(DeckLayouts.default(), DeckLayouts.fromJson(null))
        assertEquals(DeckLayouts.default(), DeckLayouts.fromJson("not json"))
        val s = """{"v":1,"tiles":[
            {"type":"wacos","action":"spotlight"},
            {"type":"wacos","ref":"format-c"},
            {"type":"url","ref":"javascript:alert(1)"},
            {"type":"url","ref":"file:///C:/x"},
            {"type":"keys","ref":"ctrl+ctrl+a"},
            {"type":"pc","ref":"../evil"},
            {"type":"bogus"},
            {"type":"media","size":"huge"},
            {"type":"media"},
            {"type":"pc","ref":"explorer"}
        ]}"""
        val l = DeckLayouts.fromJson(s)
        assertEquals(listOf("wacos:spotlight", "media:", "pc:explorer"), l.tiles.map { it.key })
        assertEquals(TileSize.SMALL, l.tiles[1].size)
        assertFalse(l.seeded)
    }

    @Test fun addRejectsDuplicatesAndInvalid() {
        val l = DeckLayouts.default()
        assertEquals(l, DeckLayouts.add(l, DeckTile(TileType.MEDIA)))
        assertEquals(l, DeckLayouts.add(l, DeckTile(TileType.WACOS, "spotlight")))
        assertEquals(l, DeckLayouts.add(l, DeckTile(TileType.URL, "ftp://x")))
        val k = DeckLayouts.add(l, DeckTile(TileType.KEYS, "win+d"))
        assertEquals(k, DeckLayouts.add(k, DeckTile(TileType.KEYS, "WIN + D")))
    }

    @Test fun moveAndReorder() {
        val l = DeckLayout(listOf(DeckTile(TileType.MEDIA), DeckTile(TileType.VOLUME), DeckTile(TileType.WACOS, "spotlight")))
        assertEquals(listOf("volume:", "wacos:spotlight", "media:"), DeckLayouts.move(l, 0, 2).tiles.map { it.key })
        assertEquals(l, DeckLayouts.move(l, 0, 9))
        assertEquals(listOf("wacos:spotlight", "media:", "volume:"),
            DeckLayouts.reorder(l, listOf("wacos:spotlight", "media:", "gone:")).tiles.map { it.key })
    }

    @Test fun resizeCycles() {
        var l = DeckLayout(listOf(DeckTile(TileType.MEDIA)))
        l = DeckLayouts.resize(l, "media:"); assertEquals(TileSize.WIDE, l.tiles[0].size)
        l = DeckLayouts.resize(l, "media:"); assertEquals(TileSize.LARGE, l.tiles[0].size)
        l = DeckLayouts.resize(l, "media:"); assertEquals(TileSize.SMALL, l.tiles[0].size)
    }
}

class DeckResolveTest {
    private val layout = DeckLayout(listOf(DeckTile(TileType.PC, "github"), DeckTile(TileType.PC, "gone", "Old name"),
        DeckTile(TileType.WACOS, "mission"), DeckTile(TileType.KEYS, "ctrl+shift+t"), DeckTile(TileType.URL, "https://www.example.com/x")))

    @Test fun catalogueMerge() {
        val cfg = DeckConfig(items = listOf(CatalogueItem("github", "GitHub", "url"), CatalogueItem("explorer", "File Explorer", "app")))
        val r = DeckResolve.resolve(layout, cfg)
        assertEquals("GitHub", r[0].title); assertFalse(r[0].missing); assertEquals("url", r[0].kind)
        assertEquals("Old name", r[1].title); assertTrue(r[1].missing)
        assertEquals("Mission Control", r[2].title)
        assertEquals("Ctrl+Shift+T", r[3].title)
        assertEquals("example.com", r[4].title)
        assertEquals(listOf("explorer"), DeckResolve.addableCatalogue(layout, cfg).map { it.id })
    }

    @Test fun noConfigYetIsNotMissing() {
        val r = DeckResolve.resolve(layout, null)
        assertFalse(r.any { it.missing })
        assertEquals("github", r[0].title)
        assertTrue(DeckResolve.addableCatalogue(layout, null).isEmpty())
    }
}

class KeyComboTest {
    @Test fun valid() {
        assertEquals("ctrl+shift+t", KeyCombo.parse("ctrl+shift+t"))
        assertEquals("ctrl+shift+t", KeyCombo.parse(" Shift + CTRL + T "))
        assertEquals("win+d", KeyCombo.parse("cmd+d"))
        assertEquals("alt+f4", KeyCombo.parse("alt+F4"))
        assertEquals("ctrl+shift+esc", KeyCombo.parse("control+shift+escape"))
        assertEquals("ctrl+alt+shift+win+5", KeyCombo.parse("win+shift+alt+ctrl+5"))
        assertEquals("f5", KeyCombo.parse("f5"))
        assertEquals("shift+win+s", KeyCombo.parse("win+shift+s"))
        assertEquals("ctrl+pageup", KeyCombo.parse("ctrl+pgup"))
        // same keys as the PC parser: punctuation, f13-f24, media keys
        assertEquals("ctrl+=", KeyCombo.parse("ctrl+="))
        assertEquals("ctrl+plus", KeyCombo.parse("ctrl+plus"))
        assertEquals("ctrl+shift+/", KeyCombo.parse("ctrl+shift+/"))
        listOf(";", "-", ",", ".", "`", "[", "]", "\\", "'").forEach { assertEquals(it, "ctrl+$it", KeyCombo.parse("ctrl+$it")) }
        assertEquals("f24", KeyCombo.parse("F24"))
        assertEquals("mediaplaypause", KeyCombo.parse("mediaplaypause"))
    }

    @Test fun invalid() {
        listOf("", "ctrl", "ctrl+", "+a", "ctrl+a+b", "ctrl+ctrl+a", "hyper+a", "ctrl+f25", "ctrl+plus+a", "ctrl+é", "ctrl+aa", "ctrl++", "rm -rf")
            .forEach { assertNull(it, KeyCombo.parse(it)) }
    }

    @Test fun display() {
        assertEquals("Ctrl+Shift+T", KeyCombo.display("ctrl+shift+t"))
        assertEquals("Win+D", KeyCombo.display("win+d"))
        assertEquals("Alt+F4", KeyCombo.display("alt+f4"))
        assertEquals("Ctrl+Pageup", KeyCombo.display("ctrl+pageup"))
    }

    @Test fun stickyMods() {
        assertEquals("ctrl+c", KeyCombo.withMods("c", listOf("ctrl")))
        assertEquals("ctrl+shift+t", KeyCombo.withMods("T", listOf("shift", "ctrl")))
        assertNull(KeyCombo.withMods("c", emptyList()))
        assertNull(KeyCombo.withMods("é", listOf("ctrl")))
        assertEquals("ctrl+/", KeyCombo.withMods("/", listOf("ctrl")))
        assertNull(KeyCombo.withMods("ab", listOf("ctrl")))
    }
}

class DeckUrlTest {
    @Test fun valid() {
        assertEquals("https://github.com", DeckUrl.parse(" https://github.com "))
        assertEquals("http://192.168.1.10:8080/x?y=1#z", DeckUrl.parse("http://192.168.1.10:8080/x?y=1#z"))
        assertEquals("HTTPS://Example.com/", DeckUrl.parse("HTTPS://Example.com/"))
    }

    @Test fun invalid() {
        listOf("", "github.com", "javascript:alert(1)", "file:///C:/Windows", "ms-settings:display", "ftp://x.com",
            "https://", "https:///path", "http://exa mple.com", "https://a.com/\nb", "mailto:a@b.c", "https:example.com",
            "https://x.com/" + "a".repeat(2100))
            .forEach { assertNull(it, DeckUrl.parse(it)) }
    }

    @Test fun host() = assertEquals("example.com", DeckUrl.host("https://www.example.com/path"))
}

class DeckGridTest {
    @Test fun columns() {
        assertEquals(4, DeckGrid.columnsFor(300f))       // narrow window: never fewer than 4
        assertEquals(4, DeckGrid.columnsFor(390f))       // cover screen
        assertEquals(7, DeckGrid.columnsFor(820f))       // inner screen portrait
        assertEquals(8, DeckGrid.columnsFor(900f))       // inner screen landscape
        assertEquals(10, DeckGrid.columnsFor(3000f))
    }

    @Test fun packDefaultOnFourColumns() {
        val sizes = listOf(TileSize.LARGE, TileSize.WIDE, TileSize.SMALL, TileSize.SMALL, TileSize.SMALL)
        val c = DeckGrid.pack(sizes, 4)
        assertEquals(DeckGrid.Cell(0, 0, 2, 2), c[0])
        assertEquals(DeckGrid.Cell(2, 0, 2, 1), c[1])
        assertEquals(DeckGrid.Cell(2, 1, 1, 1), c[2])
        assertEquals(DeckGrid.Cell(3, 1, 1, 1), c[3])
        assertEquals(DeckGrid.Cell(0, 2, 1, 1), c[4])
        assertEquals(3, DeckGrid.rows(c))
    }

    @Test fun packNeverOverlaps() {
        val sizes = List(40) { TileSize.entries[(it * 7) % 3] }
        for (cols in 1..10) {
            val cells = DeckGrid.pack(sizes, cols)
            val seen = mutableSetOf<Pair<Int, Int>>()
            cells.forEach { c ->
                assertTrue(c.col + c.w <= cols)
                for (r in c.row until c.row + c.h) for (x in c.col until c.col + c.w) assertTrue(seen.add(r to x))
            }
        }
    }
}

class PointerAccelTest {
    @Test fun zeroAndSign() {
        assertEquals(0f to 0f, PointerAccel.apply(0f, 0f, 8f))
        val (x, y) = PointerAccel.apply(-3f, 4f, 8f)
        assertTrue(x < 0 && y > 0)
        assertEquals(-3f / 4f, x / y, 1e-5f)            // direction preserved
    }

    @Test fun slowIsPreciseFastIsAccelerated() {
        assertEquals(1f, PointerAccel.gain(0f), 1e-6f)
        assertTrue(PointerAccel.gain(0.1f) < 1.05f)
        assertTrue(PointerAccel.gain(3f) > 4f)
        assertTrue(PointerAccel.gain(100f) <= PointerAccel.MAX_GAIN)
        assertEquals((PointerAccel.MIN_GAIN + PointerAccel.MAX_GAIN) / 2, PointerAccel.gain(PointerAccel.HALF), 1e-5f)
    }

    @Test fun monotonic() {
        var prev = 0f
        for (i in 0..400) {
            val g = PointerAccel.gain(i / 50f)
            assertTrue(g >= prev)
            prev = g
        }
    }

    @Test fun speedScalesAndClamps() {
        assertEquals(2 * PointerAccel.gain(1.5f), PointerAccel.gain(1.5f, 2f), 1e-5f)
        assertEquals(PointerAccel.gain(1f, PointerAccel.MAX_SPEED), PointerAccel.gain(1f, 99f), 1e-6f)
        assertEquals(PointerAccel.gain(1f, PointerAccel.MIN_SPEED), PointerAccel.gain(1f, 0f), 1e-6f)
    }

    @Test fun zeroDtDoesNotExplode() {
        val (x, _) = PointerAccel.apply(5f, 0f, 0f)
        assertTrue(x <= 5f * PointerAccel.MAX_GAIN)
    }
}

class DeckScrollTest {
    @Test fun natural() {
        val (dx, dy) = DeckScroll.fromFingers(0f, -40f)      // fingers up -> content up -> wheel down (negative)
        assertEquals(0f, dx, 0f); assertEquals(-120f, dy, 1e-4f)
        val (hx, _) = DeckScroll.fromFingers(-40f, 0f)       // fingers left -> scroll right (positive HWHEEL)
        assertEquals(120f, hx, 1e-4f)
    }
}

class TypingDiffTest {
    @Test fun diffs() {
        assertEquals(TypingDiff.Edit(0, "c"), TypingDiff.diff("ab", "abc"))
        assertEquals(TypingDiff.Edit(1, ""), TypingDiff.diff("abc", "ab"))
        assertEquals(TypingDiff.Edit(2, "ne"), TypingDiff.diff("teh", "tne"))
        assertEquals(TypingDiff.Edit(0, ""), TypingDiff.diff("same", "same"))
        assertEquals(TypingDiff.Edit(0, "hello"), TypingDiff.diff("", "hello"))
        // autocorrect replaces a word
        assertEquals(TypingDiff.Edit(2, "he "), TypingDiff.diff("hi teh", "hi the "))
    }

    @Test fun surrogatesCountAsOneBackspace() {
        val e = TypingDiff.diff("a\uD83D\uDE00", "a")
        assertEquals(TypingDiff.Edit(1, ""), e)
        // replace one emoji with another sharing the high surrogate
        assertEquals(TypingDiff.Edit(1, "\uD83D\uDE01"), TypingDiff.diff("\uD83D\uDE00", "\uD83D\uDE01"))
    }
}

class DeckMsgTest {
    @Test fun simpleMessages() {
        assertEquals("""{"t":"deck.open"}""", DeckMsg.open().toString())
        assertEquals("""{"t":"deck.close"}""", DeckMsg.close().toString())
        DeckMsg.media("toggle").let { assertEquals("deck.media", it.getString("t")); assertEquals("toggle", it.getString("action")) }
        DeckMsg.run("github").let { assertEquals("deck.run", it.getString("t")); assertEquals("github", it.getString("id")) }
    }

    @Test fun volume() {
        DeckMsg.volumeLevel(150).let { assertEquals("deck.volume", it.getString("t")); assertEquals(100, it.getInt("level")); assertFalse(it.has("mute")) }
        DeckMsg.volumeLevel(-3).let { assertEquals(0, it.getInt("level")) }
        DeckMsg.volumeMute(true).let { assertTrue(it.getBoolean("mute")); assertFalse(it.has("level")) }
        DeckMsg.volumeStep(-5).let { assertEquals(-5, it.getInt("step")) }
    }

    @Test fun wacos() {
        DeckMsg.wacos(WacosAction.SHOT_REGION).let {
            assertEquals("deck.wacos", it.getString("t")); assertEquals("shot.region", it.getString("action"))
            assertFalse(it.has("clip")); assertFalse(it.has("display"))
        }
        DeckMsg.wacos(WacosAction.MISSION, clip = true, display = 2).let { assertTrue(it.getBoolean("clip")); assertEquals(2, it.getInt("display")) }
        assertEquals(listOf("launchpad", "mission", "spotlight", "stage", "desktop", "shot.full", "shot.region", "shot.toolbar", "control", "notifications").sorted(),
            WacosAction.entries.map { it.wire }.sorted())
    }

    @Test fun urlAndKeys() {
        assertEquals("https://github.com", DeckMsg.url("https://github.com")!!.getString("url"))
        assertNull(DeckMsg.url("javascript:alert(1)"))
        assertEquals("ctrl+shift+t", DeckMsg.keys("Shift+Ctrl+T")!!.getString("combo"))
        assertNull(DeckMsg.keys("ctrl+"))
    }

    @Test fun pointer() {
        DeckMsg.mouse(1.23456f, -7f).let { assertEquals("deck.mouse", it.getString("t")); assertEquals(1.23, it.getDouble("dx"), 1e-9); assertEquals(-7.0, it.getDouble("dy"), 1e-9) }
        DeckMsg.click("left").let { assertEquals("left", it.getString("button")); assertEquals("click", it.getString("action")); assertFalse(it.has("count")) }
        DeckMsg.click("right", "down", 2).let { assertEquals("down", it.getString("action")); assertEquals(2, it.getInt("count")) }
        DeckMsg.scroll(0f, -120f).let { assertEquals("deck.scroll", it.getString("t")); assertEquals(-120.0, it.getDouble("dy"), 1e-9) }
    }

    @Test(expected = IllegalArgumentException::class) fun badButton() { DeckMsg.click("back") }
    @Test(expected = IllegalArgumentException::class) fun badMedia() { DeckMsg.media("stop") }
    @Test(expected = IllegalArgumentException::class) fun badRunId() { DeckMsg.run("../x") }

    @Test fun key() {
        DeckMsg.key("enter")!!.let { assertEquals("deck.key", it.getString("t")); assertEquals("enter", it.getString("key")); assertFalse(it.has("mods")) }
        val k = DeckMsg.key("left", listOf("shift", "ctrl", "bogus"))!!
        assertEquals(JSONArray(listOf("ctrl", "shift")).toString(), k.getJSONArray("mods").toString())
        assertNull(DeckMsg.key("a"))
        assertNull(DeckMsg.key("printscreen"))
        assertEquals(listOf("esc", "tab", "enter", "backspace", "delete", "left", "right", "up", "down", "home", "end", "pageup", "pagedown", "space")
            + (1..12).map { "f$it" }, DeckMsg.KEYS)
    }

    @Test fun textChunks() {
        assertEquals(listOf("hi"), DeckMsg.text("hi").map { it.getString("s") })
        assertTrue(DeckMsg.text("").isEmpty())
        val long = "x".repeat(3999) + "\uD83D\uDE00" + "y".repeat(10)
        val parts = DeckMsg.text(long).map { it.getString("s") }
        assertEquals(long, parts.joinToString(""))
        assertTrue(parts.all { it.length <= DeckMsg.TEXT_MAX })
        assertEquals(3999, parts[0].length)                 // the emoji was not split
        assertEquals(3, DeckMsg.text("z".repeat(8001)).size)
    }
}

class DeckParseTest {
    @Test fun config() {
        val o = JSONObject("""{"t":"deck.config","allowInput":false,"wacos":true,
            "items":[{"id":"github","name":"GitHub","kind":"url"},{"id":"BAD ID","name":"x","kind":"app"},{"id":"dl","name":"Downloads","kind":"folder","icon":"folder"}],
            "monitors":[{"index":0,"name":"DISPLAY2","primary":true,"w":3440,"h":1440},{"index":1,"name":"DISPLAY1","primary":false,"w":1920,"h":1080}]}""")
        val c = DeckParse.config(o)
        assertFalse(c.allowInput)
        assertTrue(c.wacos)
        assertEquals(listOf("github", "dl"), c.items.map { it.id })
        assertEquals("folder", c.items[1].icon)
        assertNull(c.items[0].icon)
        assertEquals(2, c.monitors.size)
        assertTrue(c.monitors[0].primary)
        assertEquals(1920, c.monitors[1].w)
    }

    @Test fun configDefaults() {
        val c = DeckParse.config(JSONObject("""{"t":"deck.config"}"""))
        assertTrue(c.allowInput); assertTrue(c.items.isEmpty()); assertTrue(c.monitors.isEmpty())
    }
}
