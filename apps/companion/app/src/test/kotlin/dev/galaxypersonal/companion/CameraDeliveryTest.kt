package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.PhotoSender.Outcome
import dev.galaxypersonal.companion.PhotoSender.Room
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer

class CameraDeliveryTest {

    /** Returns at most 7 bytes per read, like a slow file/stream. */
    private class Trickle(private val data: ByteArray) : InputStream() {
        private var pos = 0
        override fun read(): Int = if (pos < data.size) data[pos++].toInt() and 0xFF else -1
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            if (pos >= data.size) return -1
            val n = minOf(len, 7, data.size - pos)
            System.arraycopy(data, pos, b, off, n); pos += n
            return n
        }
    }

    private class Recorder {
        val events = mutableListOf<String>()
        val joined = ByteArrayOutputStream()
        var headerParts = -1
    }

    private fun run(data: ByteArray, buf: Int, input: InputStream = Trickle(data), size: Long = data.size.toLong(),
                    rooms: List<Room> = emptyList(), linkDiesAtPart: Int = -1, rec: Recorder = Recorder()): Outcome {
        var asked = 0
        var part = 0
        return PhotoSender.send(input, size, ByteArray(buf),
            room = { (rooms.getOrNull(asked++) ?: Room.Go).also { rec.events += "room:$it" } },
            header = { n -> rec.headerParts = n; rec.events += "header"; true },
            part = { b, len ->
                if (part++ == linkDiesAtPart) false
                else { rec.events += "part:$len"; rec.joined.write(b, 0, len); true }
            })
    }

    @Test fun sendsHeaderThenPartsInOrderAndTheyJoinToTheFile() {
        val data = ByteArray(25) { (it * 7 + 1).toByte() }
        val rec = Recorder()
        assertEquals(Outcome.Sent, run(data, buf = 10, rec = rec))
        assertEquals(3, rec.headerParts)
        assertEquals(listOf("room:Go", "header", "room:Go", "part:10", "room:Go", "part:10", "room:Go", "part:5"), rec.events)
        assertArrayEquals(data, rec.joined.toByteArray())
        assertNull(Outcome.Sent.why)
    }

    @Test fun stallBeforeOrAfterHeaderReportsLinkBusy() {
        val data = ByteArray(25)
        assertEquals(Outcome.Busy, run(data, 10, rooms = listOf(Room.Busy)))
        val rec = Recorder()
        assertEquals(Outcome.Busy, run(data, 10, rooms = listOf(Room.Go, Room.Go, Room.Busy), rec = rec))
        assertEquals(listOf("room:Go", "header", "room:Go", "part:10", "room:Busy"), rec.events)
        assertEquals("link_busy", Outcome.Busy.why)
    }

    @Test fun sessionEndedMidPhotoReportsClosedButLinkGoneReportsNothing() {
        val data = ByteArray(25)
        assertEquals(Outcome.Closed, run(data, 10, rooms = listOf(Room.Go, Room.Go, Room.Closed)))
        assertEquals("closed", Outcome.Closed.why)
        assertEquals(Outcome.Gone, run(data, 10, rooms = listOf(Room.Go, Room.Gone)))
        assertEquals(Outcome.Gone, run(data, 10, linkDiesAtPart = 1))
        assertNull(Outcome.Gone.why)
    }

    @Test fun shortOrFailingFileReportsReadFailed() {
        val data = ByteArray(25)
        assertEquals(Outcome.ReadFailed, run(data, 10, input = ByteArrayInputStream(ByteArray(12)), size = 25))
        val broken = object : InputStream() { override fun read(): Int = throw IOException("gone") }
        assertEquals(Outcome.ReadFailed, run(data, 10, input = broken))
        assertEquals("read_failed", Outcome.ReadFailed.why)
    }

    @Test fun tooLargeOrEmptyIsRefusedBeforeAnythingIsSent() {
        val rec = Recorder()
        assertEquals(Outcome.TooLarge, run(ByteArray(1), 10, size = PhotoParts.PHOTO_MAX + 1L, rec = rec))
        assertEquals(Outcome.TooLarge, run(ByteArray(0), 10, rec = rec))
        assertEquals(emptyList<String>(), rec.events)
        assertEquals("too_large", Outcome.TooLarge.why)
    }

    private fun phone(inCall: Boolean = false, overlay: Boolean = true, photo: Boolean = true, locked: Boolean = false,
                      interactive: Boolean = true, canWake: Boolean = true) =
        LaunchRules.Phone(inCall, overlay, photo, locked, interactive, canWake)

    private fun notify(wake: Boolean, why: String) = LaunchRules.Plan(LaunchRules.Action.Notify, wake, "needs_tap", why)

    @Test fun launchRulesPhoto() {
        val launch = LaunchRules.Plan(LaunchRules.Action.Launch, wake = false, "opening", "look_at_fold")
        // photo: screen off or locked is no longer a reason for the notification; the camera screen wakes itself
        assertEquals(launch, LaunchRules.plan(phone()))
        assertEquals(launch, LaunchRules.plan(phone(locked = true, interactive = false)))
        assertEquals(launch, LaunchRules.plan(phone(locked = true)))
        // no overlay grant: notification + wake when dark; a locked phone needs an unlock to use the tap
        assertEquals(notify(wake = true, "no_overlay,locked"), LaunchRules.plan(phone(overlay = false, locked = true, interactive = false)))
        assertEquals(notify(wake = false, "no_overlay"), LaunchRules.plan(phone(overlay = false)))
        // the wake isn't allowed (no full-screen intent, TURN_SCREEN_ON denied): say so
        assertEquals(notify(wake = false, "no_wake,locked"), LaunchRules.plan(phone(overlay = false, locked = true, interactive = false, canWake = false)))
        // started screen not shown in time: notification + wake
        assertEquals(notify(wake = true, "background,locked"), LaunchRules.fallback(phone(locked = true, interactive = false)))
        assertEquals(notify(wake = false, "background"), LaunchRules.fallback(phone()))
    }

    @Test fun launchRulesCallsNeverWakeOrLaunch() {
        for (overlay in listOf(true, false)) for (locked in listOf(true, false)) for (interactive in listOf(true, false)) {
            val p = phone(inCall = true, overlay = overlay, locked = locked, interactive = interactive)
            val why = if (locked) "in_call,locked" else "in_call"
            assertEquals(notify(wake = false, why), LaunchRules.plan(p))
            assertEquals(notify(wake = false, why), LaunchRules.fallback(p))
        }
    }

    @Test fun launchRulesWebcamNeverWakesOrShowsOverTheLockScreen() {
        assertEquals(LaunchRules.Action.Launch, LaunchRules.plan(phone(photo = false)).action)
        assertEquals(notify(wake = false, "locked"), LaunchRules.plan(phone(photo = false, locked = true)))
        assertEquals(notify(wake = false, "locked"), LaunchRules.plan(phone(photo = false, locked = true, interactive = false)))
        assertEquals(notify(wake = false, "screen_off"), LaunchRules.plan(phone(photo = false, interactive = false)))
        assertEquals(notify(wake = false, "no_overlay"), LaunchRules.plan(phone(photo = false, overlay = false)))
        assertEquals(notify(wake = false, "background,locked"), LaunchRules.fallback(phone(photo = false, locked = true, interactive = false)))
    }

    @Test fun inCallDetection() {
        assertFalse(LaunchRules.inCall(audioMode = 0, callState = 0))          // MODE_NORMAL, CALL_STATE_IDLE
        assertTrue(LaunchRules.inCall(audioMode = 0, callState = 1))           // ringing (audio mode may lag)
        assertTrue(LaunchRules.inCall(audioMode = 0, callState = 2))           // off-hook
        for (m in 1..6) assertTrue("audio mode $m", LaunchRules.inCall(audioMode = m, callState = 0))   // RINGTONE..COMM_REDIRECT
        assertTrue(LaunchRules.inCall(audioMode = 0, callState = null))        // unreadable: treat as a call
        assertFalse(LaunchRules.inCall(audioMode = -1, callState = 0))         // MODE_CURRENT/INVALID-ish: not a call
    }

    @Test fun lockIdle() {
        val idle = LockIdle(60_000)
        assertFalse(idle.expired(0, locked = false, lastShotMs = -1))
        assertFalse(idle.expired(1_000, locked = true, lastShotMs = -1))        // locked from 1 s
        assertFalse(idle.expired(60_999, locked = true, lastShotMs = -1))
        assertTrue(idle.expired(61_000, locked = true, lastShotMs = -1))
        assertFalse(idle.expired(61_000, locked = true, lastShotMs = 30_000))   // a shot restarts the minute
        assertTrue(idle.expired(90_000, locked = true, lastShotMs = 30_000))
        assertFalse(idle.expired(95_000, locked = false, lastShotMs = 30_000))  // unlocking resets
        assertFalse(idle.expired(100_000, locked = true, lastShotMs = 30_000))
        assertTrue(idle.expired(160_000, locked = true, lastShotMs = 30_000))
    }

    @Test fun nv21SeparateChromaBuffersWithPixelStride2UseTheSlowPath() {
        // pixel stride 2 but U and V in separate memory (V[k+1] != U[k]): must not take the interleaved bulk copy
        val y = ByteArray(8) { it.toByte() }
        val u = byteArrayOf(100, 55, 101, 55)
        val v = byteArrayOf(200.toByte(), 66, 201.toByte(), 66)
        val out = ByteArray(12)
        CameraMath.yuv420ToNv21(4, 2, ByteBuffer.wrap(y), 4, 1, ByteBuffer.wrap(u), 4, 2, ByteBuffer.wrap(v), 4, 2, out)
        assertArrayEquals(byteArrayOf(0, 1, 2, 3, 4, 5, 6, 7, 200.toByte(), 100, 201.toByte(), 101), out)
    }

    @Test fun nv21InterleavedBulkCopyOverSeveralRows() {
        // 6x4 image, chroma 3x2, VU interleaved with row stride 8 (padding 0x7F), V buffer = U buffer - 1
        val w = 6; val h = 4; val stride = 8
        val mem = ByteArray(1 + stride * 2) { 0x7F }
        for (r in 0 until 2) for (c in 0 until 3) {
            mem[r * stride + c * 2] = (10 * r + c).toByte()          // V
            mem[r * stride + c * 2 + 1] = (100 + 10 * r + c).toByte() // U
        }
        val vLen = stride + w - 1               // the V plane ends at the last V sample
        val v = ByteBuffer.wrap(mem, 0, vLen).slice()
        val u = ByteBuffer.wrap(mem, 1, vLen).slice()
        val y = ByteBuffer.wrap(ByteArray(w * h) { it.toByte() })
        val out = ByteArray(w * h * 3 / 2)
        CameraMath.yuv420ToNv21(w, h, y, w, 1, u, stride, 2, v, stride, 2, out)
        val expected = ByteArray(w * h) { it.toByte() } + byteArrayOf(0, 100, 1, 101, 2, 102, 10, 110, 11, 111, 12, 112)
        assertArrayEquals(expected, out)
    }
}
