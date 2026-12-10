package dev.galaxypersonal.companion

import android.content.Context
import android.graphics.BitmapFactory
import android.util.Base64
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import dev.galaxypersonal.companion.deck.DeckConfig
import dev.galaxypersonal.companion.deck.DeckMsg
import dev.galaxypersonal.companion.deck.DeckParse
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

/**
 * Control Deck (PC remote: media, volume, WacOS actions, PC catalogue, keys, URLs, trackpad/keyboard).
 * Phone -> PC: deck.open/close/media/volume/wacos/run/url/keys/mouse/click/scroll/text/key (built by [DeckMsg]).
 * PC -> phone: deck.config, deck.media.state, deck.volume.state, deck.error, deck.notice.
 * UI: deck/DeckActivity.kt. The PC only runs catalogue items it defines itself (deck.run sends an id).
 */
object DeckFeature : Feature {
    override val types = setOf("deck.config", "deck.media.state", "deck.volume.state", "deck.error", "deck.notice")

    data class Media(
        val has: Boolean = false, val title: String = "", val artist: String = "", val app: String = "",
        val playing: Boolean = false, val canPrev: Boolean = false, val canNext: Boolean = false, val art: ImageBitmap? = null,
    )

    data class Volume(val level: Int, val mute: Boolean)

    data class State(val config: DeckConfig? = null, val media: Media = Media(), val volume: Volume? = null)

    data class Banner(val text: String, val error: Boolean)

    private val _state = MutableStateFlow(State())
    val state: StateFlow<State> = _state

    private val _banners = MutableSharedFlow<Banner>(extraBufferCapacity = 4, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val banners: SharedFlow<Banner> = _banners

    /** The deck activity is started (between onStart and onStop). */
    @Volatile private var visible = false

    fun opened() { visible = true; send(DeckMsg.open()) }
    fun closed() { visible = false; send(DeckMsg.close()) }

    fun send(m: JSONObject?): Boolean = m != null && LinkService.send(m)

    /** Mouse buttons sent down and not yet up, so they can always be released (activity stop, cancelled gesture). */
    private val held = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    fun click(button: String, action: String = "click"): Boolean {
        when (action) { "down" -> held.add(button); "up" -> held.remove(button) }
        return send(DeckMsg.click(button, action))
    }

    fun releaseButtons() = held.toList().forEach { click(it, "up") }

    override fun onConnected(c: Context) { if (visible) send(DeckMsg.open()) }

    override fun onDisconnected(c: Context) {
        // keep the catalogue (tiles stay laid out), drop live state
        art = null
        held.clear()                          // the link is gone; nothing to release
        _state.update { it.copy(media = Media(), volume = null) }
    }

    override fun onMessage(c: Context, m: JSONObject) {
        when (m.optString("t")) {
            "deck.config" -> _state.update { it.copy(config = DeckParse.config(m)) }
            "deck.media.state" -> { val media = media(m); _state.update { it.copy(media = media) } }
            "deck.volume.state" -> _state.update { it.copy(volume = Volume(m.optInt("level").coerceIn(0, 100), m.optBoolean("mute"))) }
            "deck.error" -> _banners.tryEmit(Banner(m.optString("text").ifEmpty { "The PC couldn't do that." }.take(200), true))
            "deck.notice" -> _banners.tryEmit(Banner(m.optString("text").take(200), false))
        }
    }

    /**
     * The PC sends "art" only when it differs from what the phone has ("" = none) and forgets that on deck.open, so the
     * last art is kept here independently of the track (also across has=false) until the link drops.
     */
    @Volatile private var art: ImageBitmap? = null

    private fun media(m: JSONObject): Media {
        if (m.has("art")) art = m.optString("art").takeIf { it.isNotEmpty() }?.let { decodeArt(it) }
        if (!m.optBoolean("has")) return Media()
        return Media(true, m.optString("title"), m.optString("artist"), m.optString("app"), m.optBoolean("playing"),
            m.optBoolean("canPrev"), m.optBoolean("canNext"), art)
    }

    /** Bounds first, then a power-of-two sample so the bitmap is <= 512 px; any decode failure = no art. */
    private fun decodeArt(b64: String): ImageBitmap? = try {
        if (b64.length > 96 * 1024) null                    // 64 KB image as base64 + slack
        else {
            val bytes = Base64.decode(b64, Base64.DEFAULT)
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) null
            else {
                var sample = 1
                while (maxOf(bounds.outWidth, bounds.outHeight) / sample > 512) sample *= 2
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })?.asImageBitmap()
            }
        }
    } catch (e: Throwable) {                                // IllegalArgumentException (bad base64), OOM, ...
        null
    }
}
