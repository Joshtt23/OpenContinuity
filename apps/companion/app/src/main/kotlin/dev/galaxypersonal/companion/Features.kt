package dev.galaxypersonal.companion

import android.content.Context
import org.json.JSONObject

/**
 * One feature = one file implementing [Feature], listed in [Features.all]. LinkService handles hello/welcome/denied
 * and hands every other message to the feature that claims its type. Send with [LinkService.send].
 * Message types are "<feature>.<verb>" (e.g. "camera.start"); see docs/protocol/foldlink.md.
 */
interface Feature {
    /** Message types (PC -> phone) this feature handles. */
    val types: Set<String>
    fun onMessage(c: Context, m: JSONObject) {}
    /** Text frames only for now; binary frames go to [onBinary] of every feature. */
    fun onBinary(c: Context, data: ByteArray) {}
    fun onConnected(c: Context) {}
    fun onDisconnected(c: Context) {}
}

object Features {
    // Add new features here (one line each).
    val all: List<Feature> = listOf(
        RingFeature,
        DeckFeature,
        DeskFeature,
        MediaFeature,
        SendToFoldFeature,
        HandoffFeature,
        CameraFeature,
        CallFeature,
        SmsFeature,
        ActivityFeature,
        DisplayFeature,
    )

    fun dispatch(c: Context, m: JSONObject) {
        val t = m.optString("t")
        all.firstOrNull { t in it.types }?.onMessage(c, m)
    }
}

object RingFeature : Feature {
    override val types = setOf("ring", "ring.stop")
    override fun onMessage(c: Context, m: JSONObject) = if (m.optString("t") == "ring") Ringer.start(c) else Ringer.stop(c)
    override fun onDisconnected(c: Context) = Ringer.stop(c)
}
