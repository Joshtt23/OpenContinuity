package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.MediaModel.Action
import dev.galaxypersonal.companion.MediaModel.FoldState
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MediaModelTest {

    @Test fun pickPrefersPlayingThenFirst() {
        data class S(val name: String, val state: Int)
        val paused = S("a", 2); val playing = S("b", 3); val buffering = S("c", 6)
        assertEquals(playing, MediaModel.pick(listOf(paused, playing, buffering)) { MediaModel.isPlaying(it.state) })
        assertEquals(buffering, MediaModel.pick(listOf(paused, buffering)) { MediaModel.isPlaying(it.state) })
        assertEquals(paused, MediaModel.pick(listOf(paused, S("d", 1))) { MediaModel.isPlaying(it.state) })
        assertNull(MediaModel.pick(emptyList<S>()) { true })
    }

    @Test fun playingStates() {
        assertTrue(MediaModel.isPlaying(3))
        assertFalse(MediaModel.isPlaying(2))
        assertFalse(MediaModel.isPlaying(0))
        assertFalse(MediaModel.isPlaying(null))
    }

    @Test fun actions() {
        assertEquals(Action.TOGGLE, MediaModel.parseAction(JSONObject("""{"t":"media.fold.cmd","action":"toggle"}""")))
        assertEquals(Action.PREV, MediaModel.parseAction(JSONObject("""{"action":"prev"}""")))
        assertNull(MediaModel.parseAction(JSONObject("""{"action":"rm -rf"}""")))
        assertNull(MediaModel.parseAction(JSONObject("""{}""")))
    }

    @Test fun volumeMapping() {
        assertEquals(0, MediaModel.levelToIndex(0, 0, 15))
        assertEquals(15, MediaModel.levelToIndex(100, 0, 15))
        assertEquals(8, MediaModel.levelToIndex(50, 0, 15))
        assertEquals(15, MediaModel.levelToIndex(250, 0, 15))
        assertEquals(0, MediaModel.levelToIndex(-5, 0, 15))
        assertEquals(100, MediaModel.indexToLevel(15, 0, 15))
        assertEquals(47, MediaModel.indexToLevel(7, 0, 15))
        assertEquals(0, MediaModel.indexToLevel(3, 3, 3))       // degenerate range
    }

    @Test fun volumeTarget() {
        assertEquals(8, MediaModel.volumeTarget(JSONObject("""{"level":50}"""), 3, 0, 15))
        assertEquals(15, MediaModel.volumeTarget(JSONObject("""{"level":999}"""), 3, 0, 15))
        // a small delta still moves one step
        assertEquals(4, MediaModel.volumeTarget(JSONObject("""{"delta":1}"""), 3, 0, 15))
        assertEquals(2, MediaModel.volumeTarget(JSONObject("""{"delta":-1}"""), 3, 0, 15))
        assertEquals(0, MediaModel.volumeTarget(JSONObject("""{"delta":-1}"""), 0, 0, 15))
        assertEquals(15, MediaModel.volumeTarget(JSONObject("""{"delta":100}"""), 3, 0, 15))
        assertNull(MediaModel.volumeTarget(JSONObject("""{"delta":0}"""), 3, 0, 15))
        assertNull(MediaModel.volumeTarget(JSONObject("""{"level":"loud"}"""), 3, 0, 15))
        assertNull(MediaModel.volumeTarget(JSONObject("""{}"""), 3, 0, 15))
    }

    @Test fun significantIgnoresExpectedProgress() {
        val a = FoldState(true, true, "Spotify", "Song", "Artist", "Album", playing = true, positionMs = 10_000, durationMs = 200_000, vol = 40)
        assertTrue(MediaModel.significant(null, a, 0))
        assertFalse(MediaModel.significant(a, a.copy(positionMs = 15_000), 5_000))      // played on normally
        assertTrue(MediaModel.significant(a, a.copy(positionMs = 60_000), 5_000))       // seek
        assertTrue(MediaModel.significant(a, a.copy(playing = false), 0))
        assertTrue(MediaModel.significant(a, a.copy(vol = 41), 0))
        assertTrue(MediaModel.significant(a, a.copy(title = "Next"), 0))
        val paused = a.copy(playing = false)
        assertFalse(MediaModel.significant(paused, paused, 30_000))                     // paused: position stays
        val none = FoldState(access = true, active = false)
        assertFalse(MediaModel.significant(none, none, 10_000))
    }

    @Test fun foldStateJson() {
        val s = FoldState(true, true, "YouTube Music", "T", "A", "Al", true, 1_000, 2_000, 150)
        val j = MediaModel.foldStateJson(s, null)
        assertEquals("media.fold.state", j.getString("t"))
        assertEquals(100, j.getInt("vol"))
        assertEquals(1_000L, j.getLong("position_ms"))
        assertEquals(2_000L, j.getLong("duration_ms"))
        assertFalse(j.has("art"))
        assertEquals("", MediaModel.foldStateJson(s, "").getString("art"))
        assertEquals("QUJD", MediaModel.foldStateJson(s, "QUJD").getString("art"))
    }

    @Test fun parsePcStateValidates() {
        val m = JSONObject().put("t", "media.pc.state").put("active", true).put("app", "Spotify")
            .put("title", "x".repeat(500)).put("artist", "Bad\u0007Name").put("playing", true).put("vol", 140)
            .put("muted", true).put("art", "QUJD")
        val s = MediaModel.parsePcState(m, null)
        assertTrue(s.active); assertTrue(s.playing); assertTrue(s.muted)
        assertEquals(100, s.vol)
        assertEquals(MediaModel.MAX_TEXT + 1, s.title.length)
        assertEquals("BadName", s.artist)
        assertEquals("QUJD", s.art)

        // art left out = unchanged; invalid art = none
        val s2 = MediaModel.parsePcState(JSONObject().put("active", true).put("title", "y"), s)
        assertEquals("QUJD", s2.art)
        val s3 = MediaModel.parsePcState(JSONObject().put("art", "not base64!"), s)
        assertEquals("", s3.art)
        val s4 = MediaModel.parsePcState(JSONObject().put("art", "A".repeat(MediaModel.MAX_ART_CHARS + 4)), s)
        assertEquals("", s4.art)
        assertFalse(MediaModel.parsePcState(JSONObject(), null).active)
    }

    @Test fun pcMessages() {
        val cmd = MediaModel.pcCmd(Action.NEXT)
        assertEquals("media.pc.cmd", cmd.getString("t"))
        assertEquals("next", cmd.getString("action"))
        assertEquals(100, MediaModel.pcVolLevel(130).getInt("level"))
        assertEquals(-5, MediaModel.pcVolDelta(-5).getInt("delta"))
        assertTrue(MediaModel.pcMute(true).getBoolean("mute"))
        assertEquals("media.pc.get", MediaModel.pcGet().getString("t"))
    }
}
