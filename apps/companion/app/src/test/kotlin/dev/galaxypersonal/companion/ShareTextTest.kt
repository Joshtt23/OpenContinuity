package dev.galaxypersonal.companion

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ShareTextTest {
    private fun link(url: String, title: String? = null) = ShareText.Link(url, title)
    private fun text(t: String) = ShareText.Text(t)

    @Test fun plainUrl() {
        assertEquals(link("https://example.com/a?b=1#c"), ShareText.classify("https://example.com/a?b=1#c"))
        assertEquals(link("https://youtu.be/abc?t=42"), ShareText.classify("  https://youtu.be/abc?t=42\n"))
        assertEquals(link("http://intranet.local:8080/x"), ShareText.classify("http://intranet.local:8080/x"))
    }

    @Test fun urlWithTitle() {
        assertEquals(link("https://news.site/story", "Big story"), ShareText.classify("Big story https://news.site/story"))
        assertEquals(link("https://news.site/story", "Big story"), ShareText.classify("Big story\nhttps://news.site/story"))
        assertEquals(link("https://news.site/story", "From subject"), ShareText.classify("https://news.site/story", "From subject"))
        assertEquals(link("https://maps.app.goo.gl/xyz", "Cafe - Google Maps"), ShareText.classify("Cafe - Google Maps (https://maps.app.goo.gl/xyz)"
            .replace("(", "").replace(")", "")))
    }

    @Test fun trailingPunctuationIsNotPartOfTheUrl() {
        assertEquals(link("https://example.com/x", "See"), ShareText.classify("See https://example.com/x."))
    }

    @Test fun textStaysText() {
        assertEquals(text("just some words"), ShareText.classify("just some words"))
        assertEquals(text("two https://a.com and https://b.com"), ShareText.classify("two https://a.com and https://b.com"))
        val essay = "word ".repeat(100) + "https://example.com"
        assertEquals(text(essay.trim()), ShareText.classify(essay))
        assertEquals(text("javascript:alert(1)"), ShareText.classify("javascript:alert(1)"))
        assertEquals(text("ftp://x.org/f"), ShareText.classify("ftp://x.org/f"))
        assertEquals(text("https://user:pw@evil.com/"), ShareText.classify("https://user:pw@evil.com/"))
        assertNull(ShareText.classify("   "))
        assertNull(ShareText.classify(null))
    }

    @Test fun httpUrlValidation() {
        assertEquals("https://example.com/", ShareText.httpUrl(" https://example.com/ "))
        assertEquals("HTTP://EXAMPLE.COM", ShareText.httpUrl("HTTP://EXAMPLE.COM"))
        assertNull(ShareText.httpUrl("intent://scan/#Intent;scheme=zxing;end"))
        assertNull(ShareText.httpUrl("file:///sdcard/x"))
        assertNull(ShareText.httpUrl("content://x/y"))
        assertNull(ShareText.httpUrl("https://"))
        assertNull(ShareText.httpUrl("https://exa mple.com"))
        assertNull(ShareText.httpUrl("https://" + "a".repeat(9000) + ".com"))
        assertNull(ShareText.httpUrl(null))
    }

    @Test fun escapedTextMustFitTheMessageLimit() {
        // 400 KB of control characters: under the 512 KB text cap, but JSON-escaped (\u0001 = 6 bytes each) it is 2.4 MB
        val nasty = "\u0001".repeat(400 * 1024)
        val json = org.json.JSONObject().put("t", "handoff.text").put("text", nasty).toString()
        org.junit.Assert.assertTrue(nasty.toByteArray().size <= ShareText.MAX_TEXT_BYTES)
        org.junit.Assert.assertFalse(ShareText.fitsInMessage(json))
        val plain = org.json.JSONObject().put("t", "handoff.text").put("text", "x".repeat(500 * 1024)).toString()
        org.junit.Assert.assertTrue(ShareText.fitsInMessage(plain))
    }
}
