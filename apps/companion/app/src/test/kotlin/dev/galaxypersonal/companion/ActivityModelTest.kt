package dev.galaxypersonal.companion

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ActivityModelTest {
    private var now = 5_000_000L
    private var n = 0
    private val t = ActivityTracker({ now }) { "a${++n}" }
    private val nkey = "0|com.google.android.apps.maps|1|null|10200"
    private val snap = ActivitySnap(pkg = "com.google.android.apps.maps", app = "Maps", title = "Turn left", text = "200 m",
        category = "navigation", promoted = true)

    private fun sent(o: ActivityTracker.Offer) = (o as ActivityTracker.Offer.Send).msg

    @Test fun payloadShape() {
        val m = sent(t.offer(nkey, snap.copy(short = "200 m", progress = 3, max = 10, chronoBase = 42L, countDown = true), "ICON"))
        assertEquals("activity.update", m.getString("t"))
        assertNotEquals(nkey, m.getString("key"))
        assertEquals("Maps", m.getString("app"))
        assertEquals("200 m", m.getString("short"))
        assertEquals(3, m.getInt("progress")); assertEquals(10, m.getInt("max"))
        assertEquals(42L, m.getJSONObject("chrono").getLong("base"))
        assertTrue(m.getJSONObject("chrono").getBoolean("countDown"))
        assertTrue(m.getBoolean("promoted")); assertTrue(m.getBoolean("ongoing"))
        assertEquals("ICON", m.getString("icon"))
        assertEquals(now, m.getLong("now"))
    }

    @Test fun indeterminateHasNoProgress() {
        val m = ActivityTracker.body("k", snap.copy(indeterminate = true, progress = 5, max = 10))
        assertTrue(m.getBoolean("indeterminate")); assertFalse(m.has("progress"))
    }

    @Test fun unchangedDroppedAndIconOnlyFirstTime() {
        sent(t.offer(nkey, snap, "ICON"))
        now += 5_000
        assertEquals(ActivityTracker.Offer.Drop, t.offer(nkey, snap, "ICON"))
        val m = sent(t.offer(nkey, snap.copy(text = "100 m"), "ICON"))
        assertFalse(m.has("icon"))
        now += 5_000
        assertEquals("ICON2", sent(t.offer(nkey, snap.copy(text = "100 m"), "ICON2")).getString("icon"))
    }

    @Test fun throttledToOnePerSecondKeepsLatest() {
        sent(t.offer(nkey, snap, null))
        now += 300
        val later = t.offer(nkey, snap.copy(text = "150 m"), null)
        assertEquals(ActivityTracker.Offer.Later(700), later)
        now += 100
        assertEquals(ActivityTracker.Offer.Drop, t.offer(nkey, snap.copy(text = "120 m"), null))   // already scheduled
        now += 600
        assertEquals("120 m", t.flush(nkey)!!.getString("text"))
        assertNull(t.flush(nkey))
    }

    @Test fun endOnlyIfSent() {
        assertNull(t.end("never"))
        val key = sent(t.offer(nkey, snap, null)).getString("key")
        val e = t.end(nkey)!!
        assertEquals("activity.end", e.getString("t")); assertEquals(key, e.getString("key"))
        assertNull(t.end(nkey))
    }

    @Test fun endAllEndsWhatThePcKnowsThenResendsWithIcon() {
        val key = sent(t.offer(nkey, snap, "ICON")).getString("key")
        val ends = t.endAll()
        assertEquals("activity.end", ends.single().getString("t")); assertEquals(key, ends.single().getString("key"))
        assertTrue(t.endAll().isEmpty())
        assertEquals("ICON", sent(t.offer(nkey, snap, "ICON")).getString("icon"))
    }

    @Test fun resetResendsWithIcon() {
        sent(t.offer(nkey, snap, "ICON"))
        t.reset()
        now += 10
        assertEquals("ICON", sent(t.offer(nkey, snap, "ICON")).getString("icon"))
    }

    // ---- PC -> phone Live Update mapping ---------------------------------------------------------------------------

    @Test fun runningTimer() {
        val s = PcLive.map(JSONObject().put("key", "wacos.timer").put("kind", "timer").put("title", "Tea").put("endsAt", now + 252_000), now)!!
        assertEquals("Tea", s.title)
        assertEquals(now + 252_000, s.countDownTo)
        assertNull(s.short)   // the chronometer counts; a fixed short text would freeze the chip
        assertNull(s.progress)
    }

    @Test fun pausedTimer() {
        val s = PcLive.map(JSONObject().put("key", "wacos.timer").put("kind", "timer").put("title", "Tea").put("paused", true).put("remainingMs", 65_000), now)!!
        assertNull(s.countDownTo)
        assertEquals("1:05", s.short)
        assertTrue(s.text!!.startsWith("Paused"))
    }

    @Test fun progressAndIndeterminate() {
        val p = PcLive.map(JSONObject().put("key", "wacos.copy").put("kind", "progress").put("title", "Copying").put("progress", 142), now)!!
        assertEquals(100, p.progress); assertEquals("100%", p.short); assertFalse(p.indeterminate)
        val i = PcLive.map(JSONObject().put("key", "wacos.copy").put("kind", "progress").put("title", "Copying").put("indeterminate", true), now)!!
        assertTrue(i.indeterminate); assertNull(i.short); assertNull(i.progress)
    }

    @Test fun malformedRejected() {
        assertNull(PcLive.map(JSONObject().put("kind", "timer"), now))
        assertNull(PcLive.map(JSONObject().put("key", "k").put("kind", "weather"), now))
    }

    @Test fun clockFormat() {
        assertEquals("0:00", PcLive.clock(0))
        assertEquals("0:01", PcLive.clock(1))
        assertEquals("1:02:03", PcLive.clock(3_723_000))
    }
}
