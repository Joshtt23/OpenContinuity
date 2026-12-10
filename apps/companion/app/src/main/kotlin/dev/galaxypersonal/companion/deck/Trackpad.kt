package dev.galaxypersonal.companion.deck

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Backspace
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowLeft
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.automirrored.filled.KeyboardReturn
import androidx.compose.material.icons.automirrored.filled.KeyboardTab
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material.icons.filled.Mouse
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.PointerEvent
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChange
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.galaxypersonal.companion.DeckFeature
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** Pointer moves and scrolls are summed and sent once per display frame (~8 ms at 120 Hz). */
private class Pending {
    var mx = 0f; var my = 0f; var sx = 0f; var sy = 0f
    val wake = Channel<Unit>(Channel.CONFLATED)

    fun move(dx: Float, dy: Float) { mx += dx; my += dy; wake.trySend(Unit) }
    fun scroll(dx: Float, dy: Float) { sx += dx; sy += dy; wake.trySend(Unit) }

    fun flush() {
        if (mx != 0f || my != 0f) { DeckFeature.send(DeckMsg.mouse(mx, my)); mx = 0f; my = 0f }
        if (sx != 0f || sy != 0f) { DeckFeature.send(DeckMsg.scroll(sx, sy)); sx = 0f; sy = 0f }
    }

    /** Pending movement first, so the click lands where the pointer is shown. */
    fun click(button: String, action: String = "click") { flush(); DeckFeature.click(button, action) }
}

private class TapMemory { var lastUp = 0L; var lastPos = Offset.Zero }

private const val TAP_MS = 300L
/** Live typing: the field is cleared past this length (older text can then only be deleted with the backspace key). */
private const val FIELD_MAX = 500
private const val DOUBLE_TAP_MS = 350L

@Composable
fun TrackpadScreen(enabled: Boolean) {
    val ctx = LocalContext.current
    var speed by remember { mutableFloatStateOf(DeckStore.pointerSpeed(ctx)) }
    val pending = remember { Pending() }
    LaunchedEffect(pending) {
        while (true) {
            pending.wake.receive()
            withFrameNanos { }
            pending.flush()
        }
    }

    Column(Modifier.fillMaxSize().padding(horizontal = 16.dp).padding(bottom = 12.dp)) {
        Spacer(Modifier.height(8.dp))
        TrackpadSurface(enabled, speed, pending, Modifier.weight(1f).fillMaxWidth())
        Spacer(Modifier.height(10.dp))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            HoldButton("Left", enabled, Modifier.weight(1f)) { down -> pending.click("left", if (down) "down" else "up") }
            HoldButton("Right", enabled, Modifier.weight(1f)) { down -> pending.click("right", if (down) "down" else "up") }
        }
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Filled.Mouse, null, tint = DeckColors.dim, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(8.dp))
            Text("Pointer speed", color = DeckColors.dim, fontSize = 13.sp)
            Spacer(Modifier.width(12.dp))
            Slider(speed, { speed = it }, Modifier.weight(1f), valueRange = PointerAccel.MIN_SPEED..PointerAccel.MAX_SPEED,
                onValueChangeFinished = { DeckStore.setPointerSpeed(ctx, speed) },
                colors = SliderDefaults.colors(thumbColor = Color.White, activeTrackColor = Color.White, inactiveTrackColor = DeckColors.tile))
        }
        KeyboardBar(enabled)
    }
}

/**
 * One finger: relative move with [PointerAccel]. Tap: left click. Two-finger tap: right click. Two fingers moving:
 * natural scroll. Tap, then touch again and drag: drag with the left button held.
 */
@Composable
private fun TrackpadSurface(enabled: Boolean, speed: Float, pending: Pending, modifier: Modifier) {
    val view = LocalView.current
    val curSpeed by rememberUpdatedState(speed)
    val tap = remember { TapMemory() }
    val shape = RoundedCornerShape(28.dp)
    Box(modifier.clip(shape).background(DeckColors.tile).border(1.dp, DeckColors.tileBorder, shape).alpha(if (enabled) 1f else 0.45f)
        .pointerInput(enabled) {
            if (!enabled) return@pointerInput
            val slop = viewConfiguration.touchSlop
            val dp = 1.dp.toPx()
            awaitEachGesture {
                val first = awaitFirstDown(requireUnconsumed = false)
                first.consume()
                val t0 = first.uptimeMillis
                val afterTap = t0 - tap.lastUp < DOUBLE_TAP_MS && (first.position - tap.lastPos).getDistance() < 60 * dp
                var maxPointers = 1
                var travel = 0f
                var dragging = false
                var twoFinger = false
                var last = t0
                var upAt = t0
                // finally: a held button is always released (finger lost, gesture cancelled, pointerInput restarted)
                try {
                    while (true) {
                        val ev: PointerEvent = awaitPointerEvent()
                        val pressed = ev.changes.count { it.pressed }
                        if (pressed > maxPointers) maxPointers = pressed
                        if (pressed >= 2) twoFinger = true
                        val now = ev.changes.maxOf { it.uptimeMillis }
                        if (twoFinger) {
                            // centroid movement of fingers that stayed down (ignores jumps when a finger lands or lifts)
                            val moving = ev.changes.filter { it.pressed && it.previousPressed }
                            if (moving.size >= 2) {
                                val pan = moving.fold(Offset.Zero) { a, c -> a + c.positionChange() } / moving.size.toFloat()
                                travel += pan.getDistance()
                                if (travel > slop) {
                                    val (sx, sy) = DeckScroll.fromFingers(pan.x / dp, pan.y / dp)
                                    pending.scroll(sx, sy)
                                }
                            }
                        } else {
                            val c = ev.changes.firstOrNull { it.id == first.id }
                            if (c != null && c.pressed) {
                                val d = c.positionChange()
                                travel += d.getDistance()
                                if (afterTap && !dragging && travel > slop) { pending.click("left", "down"); dragging = true }
                                val (mx, my) = PointerAccel.apply(d.x / dp, d.y / dp, (now - last).toFloat(), curSpeed)
                                pending.move(mx, my)
                            }
                        }
                        last = now
                        ev.changes.forEach { it.consume() }
                        if (ev.changes.none { it.pressed }) { upAt = now; break }
                    }
                    when {
                        dragging -> tap.lastUp = 0L                 // button up in finally
                        travel <= slop && upAt - t0 < TAP_MS -> {
                            view.tick()
                            if (maxPointers >= 2) { pending.click("right"); tap.lastUp = 0L }
                            else { pending.click("left"); tap.lastUp = upAt; tap.lastPos = first.position }
                        }
                        else -> pending.flush()
                    }
                } finally {
                    if (dragging) pending.click("left", "up")
                }
            }
        }) {
        Text("Move with one finger · tap to click · two-finger tap for right click\ntwo fingers to scroll · tap, then touch and drag to drag",
            color = DeckColors.dim.copy(alpha = 0.35f), fontSize = 13.sp, textAlign = TextAlign.Center,
            modifier = Modifier.align(Alignment.Center).padding(24.dp))
    }
}

/** Press = button down, release = button up (for dragging with the button row). */
@Composable
private fun HoldButton(label: String, enabled: Boolean, modifier: Modifier, onChange: (Boolean) -> Unit) {
    val view = LocalView.current
    var down by remember { mutableStateOf(false) }
    Box(modifier.height(52.dp).clip(RoundedCornerShape(16.dp)).background(if (down) Color.White.copy(alpha = 0.3f) else DeckColors.tile)
        .alpha(if (enabled) 1f else 0.45f)
        .pointerInput(enabled) {
            if (!enabled) return@pointerInput
            awaitEachGesture {
                try {
                    awaitFirstDown().consume()
                    down = true; view.tick(); onChange(true)
                    waitForUpOrCancellation()?.consume()
                } finally {
                    if (down) { down = false; onChange(false) }
                }
            }
        }, contentAlignment = Alignment.Center) {
        Text(label, color = DeckColors.text, fontSize = 15.sp)
    }
}

/** A key that sends once on press and repeats while held (arrows, backspace). */
@Composable
private fun KeyButton(label: String?, icon: ImageVector?, enabled: Boolean, repeat: Boolean, on: Boolean = false, onPress: () -> Unit) {
    val view = LocalView.current
    val press by rememberUpdatedState(onPress)
    Box(Modifier.heightIn(min = 44.dp).clip(RoundedCornerShape(12.dp))
        .background(if (on) Color.White.copy(alpha = 0.9f) else DeckColors.tile)
        .alpha(if (enabled) 1f else 0.45f)
        .pointerInput(enabled, repeat) {
            if (!enabled) return@pointerInput
            coroutineScope {
                awaitEachGesture {
                    awaitFirstDown().consume()
                    view.tick(); press()
                    val job = if (repeat) launch { delay(400); while (true) { press(); delay(60) } } else null
                    waitForUpOrCancellation()
                    job?.cancel()
                }
            }
        }.padding(horizontal = 14.dp, vertical = 10.dp), contentAlignment = Alignment.Center) {
        val fg = if (on) Color.Black else DeckColors.text
        if (icon != null) Icon(icon, label, tint = fg, modifier = Modifier.size(22.dp))
        else Text(label ?: "", color = fg, fontSize = 15.sp, fontWeight = FontWeight.Medium)
    }
}

/**
 * Keyboard bar: special keys with sticky (one-shot) modifiers, and a text field that either sends on Send or, in
 * live mode, sends every change as you type (typed text -> deck.text, deleted characters -> deck.key backspace).
 */
@Composable
private fun KeyboardBar(enabled: Boolean) {
    val mods = remember { mutableStateListOf<String>() }
    var live by rememberSaveable { mutableStateOf(true) }
    var field by remember { mutableStateOf(TextFieldValue("")) }

    fun key(k: String) {
        DeckFeature.send(DeckMsg.key(k, mods.toList()))
        mods.clear()
    }

    Column(Modifier.fillMaxWidth().padding(top = 6.dp)) {
        Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            for ((m, label) in listOf("ctrl" to "Ctrl", "alt" to "Alt", "shift" to "⇧", "win" to "⌘ Win")) {
                KeyButton(label, null, enabled, repeat = false, on = m in mods) { if (m in mods) mods.remove(m) else mods.add(m) }
            }
            KeyButton("esc", null, enabled, repeat = false) { key("esc") }
            KeyButton("Tab", Icons.AutoMirrored.Filled.KeyboardTab, enabled, repeat = false) { key("tab") }
            KeyButton("Backspace", Icons.AutoMirrored.Filled.Backspace, enabled, repeat = true) { key("backspace") }
            KeyButton("Enter", Icons.AutoMirrored.Filled.KeyboardReturn, enabled, repeat = false) { key("enter") }
            KeyButton("Left", Icons.AutoMirrored.Filled.KeyboardArrowLeft, enabled, repeat = true) { key("left") }
            KeyButton("Up", Icons.Filled.KeyboardArrowUp, enabled, repeat = true) { key("up") }
            KeyButton("Down", Icons.Filled.KeyboardArrowDown, enabled, repeat = true) { key("down") }
            KeyButton("Right", Icons.AutoMirrored.Filled.KeyboardArrowRight, enabled, repeat = true) { key("right") }
        }
        Spacer(Modifier.height(8.dp))
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            KeyButton(if (live) "Live" else "Send", null, true, repeat = false, on = live) { live = !live; field = TextFieldValue("") }
            Spacer(Modifier.width(8.dp))
            OutlinedTextField(
                value = field,
                enabled = enabled,
                onValueChange = { nv ->
                    if (!live || nv.text == field.text) { field = nv; return@OutlinedTextField }
                    val e = TypingDiff.diff(field.text, nv.text)
                    // sticky modifier + one typed character = a shortcut (ctrl + c), not text
                    val combo = if (mods.isNotEmpty() && e.backspaces == 0) KeyCombo.withMods(e.inserted, mods) else null
                    if (combo != null) {
                        DeckFeature.send(DeckMsg.keys(combo)); mods.clear()
                        return@OutlinedTextField                         // keep the field as it was
                    }
                    // the field never holds more than FIELD_MAX characters, so every deletion is mirrored
                    repeat(e.backspaces.coerceAtMost(FIELD_MAX)) { DeckFeature.send(DeckMsg.key("backspace")) }
                    if (e.inserted.isNotEmpty()) mods.clear()       // sticky modifiers are one-shot: typing text uses them up
                    DeckMsg.text(e.inserted).forEach { DeckFeature.send(it) }
                    field = if (nv.text.length > FIELD_MAX) TextFieldValue("") else nv
                },
                modifier = Modifier.weight(1f),
                singleLine = true,
                placeholder = { Text(if (live) "Type to the PC…" else "Text to send", color = DeckColors.dim) },
                keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, imeAction = if (live) ImeAction.Done else ImeAction.Send),
                keyboardActions = KeyboardActions(
                    onDone = { key("enter") },
                    onSend = { DeckMsg.text(field.text).forEach { DeckFeature.send(it) }; mods.clear(); field = TextFieldValue("", TextRange.Zero) },
                ),
                shape = RoundedCornerShape(14.dp),
                colors = OutlinedTextFieldDefaults.colors(focusedTextColor = Color.White, unfocusedTextColor = Color.White,
                    focusedBorderColor = Color.White.copy(alpha = 0.5f), unfocusedBorderColor = DeckColors.tileBorder,
                    focusedContainerColor = DeckColors.tile, unfocusedContainerColor = DeckColors.tile, cursorColor = DeckColors.accent),
            )
            if (!live) {
                Spacer(Modifier.width(8.dp))
                Box(Modifier.size(48.dp).clip(RoundedCornerShape(14.dp)).background(DeckColors.accent)
                    .clickable(enabled = enabled && field.text.isNotEmpty()) {
                        DeckMsg.text(field.text).forEach { DeckFeature.send(it) }; mods.clear(); field = TextFieldValue("")
                    }, contentAlignment = Alignment.Center) {
                    Icon(Icons.AutoMirrored.Filled.Send, "Send", tint = Color.White, modifier = Modifier.size(22.dp))
                }
            }
        }
    }
}
