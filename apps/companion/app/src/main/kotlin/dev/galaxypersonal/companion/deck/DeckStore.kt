package dev.galaxypersonal.companion.deck

import android.content.Context
import android.util.AtomicFile
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File

/** The owner's deck layout in app-private storage (filesDir/deck_layout.json), plus small deck preferences. */
object DeckStore {
    private const val FILE = "deck_layout.json"
    private var loaded = false
    private val _layout = MutableStateFlow(DeckLayout(emptyList()))
    val layout: StateFlow<DeckLayout> = _layout

    @Synchronized
    fun load(c: Context) {
        if (loaded) return
        val f = AtomicFile(File(c.filesDir, FILE))
        val text = runCatching { String(f.readFully(), Charsets.UTF_8) }.getOrNull()
        _layout.value = DeckLayouts.fromJson(text)
        loaded = true
    }

    @Synchronized
    fun update(c: Context, change: (DeckLayout) -> DeckLayout) {
        load(c)
        val next = change(_layout.value)
        if (next == _layout.value) return
        _layout.value = next
        val json = DeckLayouts.toJson(next)
        val dir = c.applicationContext.filesDir
        writer.execute { write(File(dir, FILE), json) }
    }

    /** One background thread, so writes never block the UI and land in order (the last layout wins). */
    private val writer = java.util.concurrent.Executors.newSingleThreadExecutor { r -> Thread(r, "deck-layout").apply { isDaemon = true } }

    /**
     * Atomic: AtomicFile writes "<name>.new" and renames it over the file (API 30+), so a crash mid-write leaves the
     * previous layout intact.
     */
    private fun write(file: File, json: String) {
        val f = AtomicFile(file)
        val out = runCatching { f.startWrite() }.getOrNull() ?: return
        try {
            out.write(json.toByteArray(Charsets.UTF_8))
            f.finishWrite(out)
        } catch (e: Exception) {
            f.failWrite(out)
        }
    }

    private fun prefs(c: Context) = c.getSharedPreferences("deck", Context.MODE_PRIVATE)

    fun pointerSpeed(c: Context) = prefs(c).getFloat("pointer_speed", 1f)
    fun setPointerSpeed(c: Context, v: Float) = prefs(c).edit().putFloat("pointer_speed", v).apply()

    /** Monitor WacOS panels open on (-1 = the pointer's monitor, the PC default). */
    fun display(c: Context) = prefs(c).getInt("display", -1)
    fun setDisplay(c: Context, v: Int) = prefs(c).edit().putInt("display", v).apply()
}
