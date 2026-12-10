package dev.galaxypersonal.companion.deck

import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import dev.galaxypersonal.companion.DeckFeature
import dev.galaxypersonal.companion.LinkService
import dev.galaxypersonal.companion.Settings

/**
 * Full-screen Control Deck. Handles fold/unfold and rotation itself (configChanges in the manifest), so Compose just
 * re-lays out for the new window size and nothing is lost. Sends deck.open on start and deck.close on stop.
 */
class DeckActivity : ComponentActivity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.dark(android.graphics.Color.TRANSPARENT), SystemBarStyle.dark(android.graphics.Color.TRANSPARENT))
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        DeckStore.load(this)
        immersive()
        setContent { DeckApp(onClose = { finish() }) }
    }

    override fun onStart() {
        super.onStart()
        if (Settings.linkOn(this)) LinkService.start(this)
        DeckFeature.opened()
    }

    override fun onStop() {
        DeckFeature.releaseButtons()          // never leave a PC mouse button held
        DeckFeature.closed()
        super.onStop()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) immersive()
    }

    /** Hide status and navigation bars; a swipe from the edge shows them for a moment. */
    private fun immersive() {
        WindowCompat.getInsetsController(window, window.decorView).apply {
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            hide(WindowInsetsCompat.Type.systemBars())
        }
    }
}
