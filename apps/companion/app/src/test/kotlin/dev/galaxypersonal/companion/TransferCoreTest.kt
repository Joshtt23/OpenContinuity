package dev.galaxypersonal.companion

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TransferCoreTest {
    private val id = "00112233445566778899aabbccddeeff"

    @Test fun frameRoundTrip() {
        val f = TransferFrame.encode(id, 5_000_000_000L, byteArrayOf(1, 2, 3, -6))
        assertEquals(32, f.size)
        assertArrayEquals("CGF1".toByteArray(), f.copyOfRange(0, 4))
        assertEquals(0x00.toByte(), f[4]); assertEquals(0xff.toByte(), f[19])
        // big-endian 5_000_000_000 = 0x00000001_2A05F200
        assertArrayEquals(byteArrayOf(0, 0, 0, 1, 0x2A, 0x05, 0xF2.toByte(), 0), f.copyOfRange(20, 28))
        val d = TransferFrame.decode(f)!!
        assertEquals(id, d.id); assertEquals(5_000_000_000L, d.offset); assertEquals(28, d.start); assertEquals(4, d.length)
        assertEquals((-6).toByte(), f[d.start + 3])
    }

    @Test fun frameMatchesPcLayout() {
        // same bytes FoldLink's TransferFrame.Encode produces (checked by --selftest-transfer)
        val f = TransferFrame.encode(id, 0x0102030405060708, byteArrayOf(9))
        assertArrayEquals(byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8), f.copyOfRange(20, 28))
        assertEquals(9.toByte(), f[28])
    }

    @Test fun foreignFramesNotClaimed() {
        assertNull(TransferFrame.decode(byteArrayOf(0x89.toByte(), 'P'.code.toByte(), 'N'.code.toByte(), 'G'.code.toByte())))
        assertNull(TransferFrame.decode(ByteArray(27)))
        val neg = TransferFrame.encode(id, 0, ByteArray(0)); neg[20] = 0x80.toByte()
        assertNull(TransferFrame.decode(neg))
        assertNull(TransferFrame.decode(ByteArray(TransferFrame.HEADER + TransferFrame.MAX_PAYLOAD + 1).also { "CGF1".toByteArray().copyInto(it) }))
        assertTrue(TransferFrame.decode(TransferFrame.encode(id, 0, ByteArray(0))) != null)
    }

    @Test fun ids() {
        val a = TransferFrame.newId()
        assertTrue(TransferFrame.isValidId(a)); assertEquals(32, a.length)
        assertFalse(TransferFrame.isValidId("../etc")); assertFalse(TransferFrame.isValidId(null)); assertFalse(TransferFrame.isValidId(id + "0"))
    }

    @Test fun flowWindow() {
        val w = FlowWindow(8L shl 20)
        repeat(8) { w.onSent(1 shl 20) }
        assertFalse(w.canSend(1)); assertEquals(8L shl 20, w.inFlight)
        assertTrue(w.onAck(4L shl 20)); assertTrue(w.canSend(4 shl 20)); assertFalse(w.canSend((4 shl 20) + 1))
        assertFalse(w.onAck(3L shl 20)); assertFalse(w.onAck(9L shl 20)); assertEquals(4L shl 20, w.acked)
        assertTrue(w.onAck(8L shl 20)); assertEquals(0L, w.inFlight)
    }

    @Test(expected = IllegalStateException::class) fun windowCannotOverflow() {
        val w = FlowWindow(2); w.onSent(2); w.onSent(1)
    }

    @Test fun sanitize() {
        assertEquals("evil.sh", FileNames.sanitize("../../data/evil.sh"))
        assertEquals("a_b_c_d_e_.txt", FileNames.sanitize("C:\\x\\a<b>c:d|e?.txt"))
        assertEquals("file", FileNames.sanitize(".."))
        assertEquals("file", FileNames.sanitize(""))
        assertEquals("file", FileNames.sanitize(null))
        assertEquals("name", FileNames.sanitize("name. . ."))
        assertEquals("a_b_c.txt", FileNames.sanitize("a\u0001b\tc.txt"))
        assertEquals(".bashrc", FileNames.sanitize(".bashrc"))
        val long = FileNames.sanitize("x".repeat(300) + ".jpeg")
        assertEquals(180, long.length); assertTrue(long.endsWith(".jpeg"))
    }

    @Test fun mime() {
        assertEquals("image/jpeg", FileNames.safeMime("image/jpeg"))
        assertEquals("application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            FileNames.safeMime("application/vnd.openxmlformats-officedocument.wordprocessingml.document"))
        assertEquals("application/octet-stream", FileNames.safeMime("text/html; charset=utf-8\n"))
        assertEquals("application/octet-stream", FileNames.safeMime("../../x"))
        assertEquals("application/octet-stream", FileNames.safeMime(null))
    }
}
