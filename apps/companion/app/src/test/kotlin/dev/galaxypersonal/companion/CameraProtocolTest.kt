package dev.galaxypersonal.companion

import dev.galaxypersonal.companion.CameraProtocol.Command
import dev.galaxypersonal.companion.CameraProtocol.Facing
import dev.galaxypersonal.companion.CameraProtocol.Mode
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer
import java.time.LocalDateTime

class CameraProtocolTest {

    private fun parse(json: String) = CameraProtocol.parse(JSONObject(json))

    @Test fun openPhotoDefaults() {
        assertEquals(Command.Open("ab1", Mode.Photo, Facing.Back, 1280, 960), parse("""{"t":"camera.open","sid":"ab1"}"""))
        assertEquals(Command.Open("x", Mode.Photo, Facing.Front, 1280, 960),
            parse("""{"t":"camera.open","sid":"x","mode":"photo","facing":"front","w":640,"h":480}"""))
    }

    @Test fun openWebcamSizes() {
        assertEquals(Command.Open("s", Mode.Webcam, Facing.Back, 1920, 1080), parse("""{"t":"camera.open","sid":"s","mode":"webcam"}"""))
        assertEquals(Command.Open("s", Mode.Webcam, Facing.Front, 1280, 720),
            parse("""{"t":"camera.open","sid":"s","mode":"webcam","facing":"front","w":1280,"h":720}"""))
        // odd sizes are rounded down to even (NV21 needs even sizes)
        assertEquals(Command.Open("s", Mode.Webcam, Facing.Back, 1278, 720),
            parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":1279,"h":721}"""))
        assertEquals(Command.Open("s", Mode.Webcam, Facing.Back, 1920, 1080),
            parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":null,"h":null}"""))
    }

    @Test fun openRejectsBadFields() {
        assertNull(parse("""{"t":"camera.open","sid":"s","mode":"video"}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","facing":"side"}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","facing":1}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":100,"h":1080}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":8000,"h":1080}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":"1920","h":1080}"""))
        assertNull(parse("""{"t":"camera.open","sid":"s","mode":"webcam","w":1920.5,"h":1080}"""))
    }

    @Test fun sidValidation() {
        assertNull(parse("""{"t":"camera.shoot"}"""))
        assertNull(parse("""{"t":"camera.shoot","sid":""}"""))
        assertNull(parse("""{"t":"camera.shoot","sid":12}"""))
        assertNull(parse("""{"t":"camera.shoot","sid":"a b"}"""))
        assertNull(parse("""{"t":"camera.shoot","sid":"${"a".repeat(65)}"}"""))
        assertEquals(Command.Shoot("A-z_9"), parse("""{"t":"camera.shoot","sid":"A-z_9"}"""))
    }

    @Test fun otherCommands() {
        assertEquals(Command.Flip("s"), parse("""{"t":"camera.flip","sid":"s"}"""))
        assertEquals(Command.Close("s"), parse("""{"t":"camera.close","sid":"s"}"""))
        assertNull(parse("""{"t":"camera.zoom","sid":"s"}"""))
        assertNull(parse("""{"t":"camera.state","sid":"s"}"""))
        assertEquals(setOf("camera.open", "camera.shoot", "camera.flip", "camera.close"), CameraProtocol.types)
    }

    @Test fun builders() {
        val st = CameraProtocol.state("s", CameraProtocol.READY, Facing.Front)
        assertEquals("""{"t":"camera.state","sid":"s","state":"ready","facing":"front"}""".let(::JSONObject).toMap(), st.toMap())
        val tap = CameraProtocol.state("s", CameraProtocol.NEEDS_TAP, why = "locked")
        assertEquals(mapOf("t" to "camera.state", "sid" to "s", "state" to "needs_tap", "why" to "locked"), tap.toMap())

        val f = CameraProtocol.frame("s", 7, -90, true, 1280, 960, 12345)
        assertEquals(mapOf("t" to "camera.frame", "sid" to "s", "seq" to 7L, "rot" to 270, "mirror" to true,
            "w" to 1280, "h" to 960, "bytes" to 12345), f.toMap().mapValues { (k, v) -> if (k == "seq") (v as Number).toLong() else v })

        val p = CameraProtocol.photo("s", 999, "IMG_20261203_141502.jpg", 1)
        assertEquals(mapOf("t" to "camera.photo", "sid" to "s", "bytes" to 999, "name" to "IMG_20261203_141502.jpg", "parts" to 1), p.toMap())

        val ready = CameraProtocol.state("s", CameraProtocol.READY, Facing.Back, photo = "8160x6120")
        assertEquals(mapOf("t" to "camera.state", "sid" to "s", "state" to "ready", "facing" to "back", "photo" to "8160x6120"), ready.toMap())

        val shot = CameraProtocol.shotFailed("s", "busy")
        assertEquals(mapOf("t" to "camera.shot", "sid" to "s", "ok" to false, "why" to "busy"), shot.toMap())
    }

    @Test fun photoName() {
        assertEquals("IMG_20261203_141502.jpg", CameraProtocol.photoName(LocalDateTime.of(2026, 12, 3, 14, 15, 2)))
        assertEquals("IMG_20270101_000000.jpg", CameraProtocol.photoName(LocalDateTime.of(2027, 1, 1, 0, 0, 0)))
    }

    @Test fun profiles() {
        assertEquals(70, CameraProtocol.profile(Mode.Photo).jpegQuality)
        assertEquals(85, CameraProtocol.profile(Mode.Webcam).jpegQuality)
        assertTrue(CameraProtocol.profile(Mode.Photo).minIntervalMs > CameraProtocol.profile(Mode.Webcam).minIntervalMs)
    }

    // ---- throttle + backpressure ----

    @Test fun gateThrottles15fpsFrom30fpsCamera() {
        val g = FrameGate(66)
        var sent = 0
        for (i in 0 until 30) if (g.admit(i * 1000L / 30, 0)) sent++   // one second of 30 fps frames
        assertEquals(15, sent)
    }

    @Test fun gateLets30fpsThroughWithJitter() {
        val g = FrameGate(33)
        var t = 0L
        var sent = 0
        for (i in 0 until 30) { t += if (i % 2 == 0) 31 else 35; if (g.admit(t, 0)) sent++ }
        assertEquals(30, sent)
    }

    @Test fun gateDropsWhileQueueIsFullOrPaused() {
        val g = FrameGate(33)
        assertFalse(g.admit(0, FrameGate.MAX_QUEUED + 1))
        assertTrue(g.admit(1, FrameGate.MAX_QUEUED))          // a dropped frame does not count for the interval
        g.paused = true
        assertFalse(g.admit(1000, 0))
        g.paused = false
        assertTrue(g.admit(1000, 0))
    }

    // ---- chunked photo ----

    @Test fun photoPartsSplitInOrderAndCoverEverything() {
        val mb4 = 4 * 1024 * 1024
        assertEquals(4194304, PhotoParts.PART_MAX)
        assertEquals(listOf(0 to 1), PhotoParts.split(1))
        assertEquals(listOf(0 to mb4), PhotoParts.split(mb4))
        assertEquals(listOf(0 to mb4, mb4 to 1), PhotoParts.split(mb4 + 1))
        val size = 61_234_567                                  // a ~60 MB full-sensor JPEG
        val parts = PhotoParts.split(size)
        assertEquals((size + mb4 - 1) / mb4, parts.size)
        var next = 0
        for ((off, len) in parts) { assertEquals(next, off); assertTrue(len in 1..mb4); next = off + len }
        assertEquals(size, next)
        // concatenating the parts gives back the original bytes
        val data = ByteArray(10_007) { (it * 31).toByte() }
        val joined = PhotoParts.split(data.size, 1000).flatMap { (o, l) -> data.copyOfRange(o, o + l).asList() }.toByteArray()
        assertArrayEquals(data, joined)
    }

    @Test fun photoPartsCap() {
        assertEquals(64, PhotoParts.split(PhotoParts.PHOTO_MAX).size)
        assertTrue(PhotoParts.split(PhotoParts.PHOTO_MAX + 1).isEmpty())
        assertTrue(PhotoParts.split(0).isEmpty())
        assertTrue(PhotoParts.split(-5).isEmpty())
    }

    @Test fun sendPacerWaitsAndGivesUpAfterAStall() {
        val p = SendPacer(maxQueued = 8_000_000, stallMs = 20_000)
        assertEquals(SendPacer.Step.Go, p.step(0, 7_999_999))
        assertEquals(SendPacer.Step.Wait, p.step(100, 8_000_000))
        assertEquals(SendPacer.Step.Wait, p.step(20_099, 9_000_000))
        assertEquals(SendPacer.Step.Go, p.step(20_099, 1_000))     // progress resets the stall clock
        assertEquals(SendPacer.Step.Wait, p.step(30_000, 8_500_000))
        assertEquals(SendPacer.Step.Wait, p.step(49_999, 8_500_000))
        assertEquals(SendPacer.Step.GiveUp, p.step(50_000, 8_500_000))
    }

    // ---- rotation ----

    @Test fun rotationFromOrientation() {
        assertEquals(0, CameraMath.rotationFor(0, 0))
        assertEquals(3, CameraMath.rotationFor(90, 0))
        assertEquals(2, CameraMath.rotationFor(180, 0))
        assertEquals(1, CameraMath.rotationFor(270, 0))
        assertEquals(2, CameraMath.rotationFor(-1, 2))          // unknown (flat): keep
        assertEquals(0, CameraMath.rotationFor(50, 0))          // hysteresis around the 45 degree boundary
        assertEquals(0, CameraMath.rotationFor(355, 0))
        assertEquals(3, CameraMath.rotationFor(60, 0))
        assertEquals(3, CameraMath.rotationFor(40, 3))          // coming back: stays until 35
        assertEquals(0, CameraMath.rotationFor(30, 3))
        assertEquals(1, CameraMath.rotationFor(320, 1))
        assertEquals(0, CameraMath.rotationFor(330, 1))
    }

    // ---- YUV_420_888 -> NV21 ----

    /** A 4x2 image: Y = 0..7, U = 100,101, V = 200,201. */
    private val yPix = ByteArray(8) { it.toByte() }
    private val expected = byteArrayOf(0, 1, 2, 3, 4, 5, 6, 7, 200.toByte(), 100, 201.toByte(), 101)

    @Test fun nv21FromPlanarTight() {
        val out = ByteArray(12)
        CameraMath.yuv420ToNv21(4, 2,
            ByteBuffer.wrap(yPix), 4, 1,
            ByteBuffer.wrap(byteArrayOf(100, 101)), 2, 1,
            ByteBuffer.wrap(byteArrayOf(200.toByte(), 201.toByte())), 2, 1, out)
        assertArrayEquals(expected, out)
    }

    @Test fun nv21FromSemiPlanarWithRowPadding() {
        // Y rows padded to 6, chroma interleaved (pixel stride 2) like most Android devices, rows padded to 8;
        // the V buffer starts one byte before U in the same memory (V,U,V,U...).
        val y = byteArrayOf(0, 1, 2, 3, 9, 9, 4, 5, 6, 7, 9, 9)
        val vu = byteArrayOf(200.toByte(), 100, 201.toByte(), 101, 9, 9, 9, 9)
        val out = ByteArray(12)
        CameraMath.yuv420ToNv21(4, 2,
            ByteBuffer.wrap(y), 6, 1,
            ByteBuffer.wrap(vu, 1, 7).slice(), 8, 2,
            ByteBuffer.wrap(vu, 0, 8).slice(), 8, 2, out)
        assertArrayEquals(expected, out)
    }

    @Test fun nv21WithYPixelStrideAndBufferPositions() {
        val y = ByteArray(1 + 16).also { for (i in 0 until 8) it[1 + i * 2] = i.toByte() }   // pixel stride 2, starts at 1
        val ub = ByteBuffer.wrap(byteArrayOf(7, 100, 101)).also { it.position(1) }
        val vb = ByteBuffer.wrap(byteArrayOf(200.toByte(), 201.toByte()))
        val yb = ByteBuffer.wrap(y).also { it.position(1) }
        val out = ByteArray(12)
        CameraMath.yuv420ToNv21(4, 2, yb, 8, 2, ub, 2, 1, vb, 2, 1, out)
        assertArrayEquals(expected, out)
        assertEquals(1, yb.position())   // positions untouched
        assertEquals(1, ub.position())
    }

    @Test(expected = IllegalArgumentException::class) fun nv21RejectsOddSize() {
        CameraMath.yuv420ToNv21(3, 2, ByteBuffer.allocate(6), 3, 1, ByteBuffer.allocate(2), 2, 1, ByteBuffer.allocate(2), 2, 1, ByteArray(9))
    }

    private fun JSONObject.toMap(): Map<String, Any?> = keys().asSequence().associateWith { get(it) }
}
