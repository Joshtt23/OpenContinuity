package dev.galaxypersonal.companion.deck

import android.view.HapticFeedbackConstants
import android.view.View
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Monitor
import androidx.compose.material.icons.filled.OpenInFull
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import dev.galaxypersonal.companion.DeckFeature
import dev.galaxypersonal.companion.LinkService
import dev.galaxypersonal.companion.Settings
import kotlinx.coroutines.delay

/** Control Center look: translucent white tiles on a dark, blurred-looking backdrop. */
object DeckColors {
    val tile = Color.White.copy(alpha = 0.12f)
    val tileBorder = Color.White.copy(alpha = 0.09f)
    val tileOn = Color.White.copy(alpha = 0.92f)
    val text = Color.White
    val dim = Color.White.copy(alpha = 0.6f)
    val accent = Color(0xFF0A84FF)
    val red = Color(0xFFFF453A)
    val orange = Color(0xFFFF9F0A)
    val sheet = Color(0xFF1C1C1E)
}

val TileShape = RoundedCornerShape(24.dp)

fun View.tick() = performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)

@Composable
fun DeckApp(onClose: () -> Unit) {
    val ctx = LocalContext.current
    val link by LinkService.state.collectAsStateWithLifecycle()
    val deck by DeckFeature.state.collectAsStateWithLifecycle()
    val connected = link is LinkService.State.Connected

    // first deck.config after a default layout: append the PC catalogue once
    LaunchedEffect(deck.config) { deck.config?.let { cfg -> DeckStore.update(ctx) { DeckLayouts.seedCatalogue(it, cfg.items) } } }

    var mode by rememberSaveable { mutableIntStateOf(0) }       // 0 = Deck, 1 = Trackpad
    var editing by rememberSaveable { mutableStateOf(false) }
    var adding by rememberSaveable { mutableStateOf(false) }
    var banner by remember { mutableStateOf<DeckFeature.Banner?>(null) }
    LaunchedEffect(Unit) { DeckFeature.banners.collect { banner = it } }
    LaunchedEffect(banner) { if (banner != null) { delay(3500); banner = null } }

    MaterialTheme(colorScheme = darkColorScheme(primary = DeckColors.accent, surface = DeckColors.sheet, background = Color.Black)) {
        Box(Modifier.fillMaxSize().background(Color(0xFF07080D))) {
            Backdrop()
            Column(Modifier.fillMaxSize().safeDrawingPadding()) {
                Header(mode = mode, onMode = { mode = it; editing = false }, editing = editing,
                    onEdit = { editing = !editing }, onAdd = { adding = true }, onClose = onClose, monitors = deck.config?.monitors.orEmpty())
                if (!connected) StatusStrip(notConnectedText(link, Settings.linkOn(ctx)), DeckColors.orange)
                else if (mode == 1 && deck.config?.allowInput == false)
                    StatusStrip("Mouse and keyboard control is off on the PC (FoldLink tray > Control Deck).", DeckColors.orange)
                Box(Modifier.weight(1f).fillMaxWidth()) {
                    if (mode == 0) DeckBoard(deck, connected, editing, onEditing = { editing = it })
                    else TrackpadScreen(enabled = connected && deck.config?.allowInput != false)
                }
            }
            AnimatedVisibility(banner != null, Modifier.align(Alignment.TopCenter).safeDrawingPadding().padding(top = 64.dp),
                enter = slideInVertically() + fadeIn(), exit = slideOutVertically() + fadeOut()) {
                val b = banner
                if (b != null) Toast(b)
            }
        }
        if (adding) AddSheet(deck.config, onDismiss = { adding = false })
    }
}

private fun notConnectedText(s: LinkService.State, linkOn: Boolean): String = when {
    !linkOn -> "Fold not connected to PC: Link to PC is off in Companion."
    s is LinkService.State.Unpaired -> "Fold not connected to PC: not paired yet."
    s is LinkService.State.Connecting -> "Fold not connected to PC: connecting to ${s.pc}…"
    s is LinkService.State.Offline -> "Fold not connected to PC: ${s.why}."
    s is LinkService.State.Refused -> "Fold not connected to PC: pair again in Companion."
    else -> "Fold not connected to PC"
}

/** Dark wallpaper with soft colour glows, standing in for Control Center's blur. */
@Composable
private fun Backdrop() {
    Box(Modifier.fillMaxSize().background(Brush.radialGradient(listOf(Color(0x553A4BD8), Color.Transparent), center = Offset(0f, 0f), radius = 1600f)))
    Box(Modifier.fillMaxSize().background(Brush.radialGradient(listOf(Color(0x44B03A8E), Color.Transparent), center = Offset(2400f, 2600f), radius = 1800f)))
    Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Color.Transparent, Color(0x99000000)))))
}

@Composable
private fun StatusStrip(text: String, color: Color) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp).clip(RoundedCornerShape(14.dp))
        .background(color.copy(alpha = 0.18f)).padding(horizontal = 14.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(8.dp).clip(CircleShape).background(color))
        Spacer(Modifier.width(10.dp))
        Text(text, color = DeckColors.text, fontSize = 14.sp)
    }
}

@Composable
private fun Toast(b: DeckFeature.Banner) {
    Row(Modifier.widthIn(max = 560.dp).padding(horizontal = 24.dp).clip(RoundedCornerShape(20.dp))
        .background(Color(0xEE2C2C2E)).border(1.dp, DeckColors.tileBorder, RoundedCornerShape(20.dp))
        .padding(horizontal = 18.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(8.dp).clip(CircleShape).background(if (b.error) DeckColors.red else DeckColors.accent))
        Spacer(Modifier.width(10.dp))
        Text(b.text, color = DeckColors.text, fontSize = 15.sp)
    }
}

@Composable
private fun Header(mode: Int, onMode: (Int) -> Unit, editing: Boolean, onEdit: () -> Unit, onAdd: () -> Unit, onClose: () -> Unit, monitors: List<Monitor>) {
    val ctx = LocalContext.current
    Box(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp)) {
        RoundButton(Icons.Filled.Close, "Close deck", Modifier.align(Alignment.CenterStart), onClose)
        Segmented(listOf("Deck", "Trackpad"), mode, onMode, Modifier.align(Alignment.Center))
        if (mode == 0) Row(Modifier.align(Alignment.CenterEnd), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            if (editing) RoundButton(Icons.Filled.Add, "Add tile", onClick = onAdd)
            else if (monitors.size > 1) {
                var open by remember { mutableStateOf(false) }
                var display by remember { mutableIntStateOf(DeckStore.display(ctx)) }
                Box {
                    RoundButton(Icons.Filled.Monitor, "Display for WacOS panels", onClick = { open = true })
                    DropdownMenu(open, onDismissRequest = { open = false }) {
                        DropdownMenuItem(text = { Text((if (display < 0) "✓ " else "") + "Display with the pointer") },
                            onClick = { display = -1; DeckStore.setDisplay(ctx, -1); open = false })
                        monitors.forEach { m ->
                            val name = "${m.name.ifEmpty { "Display ${m.index + 1}" }} (${m.w}×${m.h}${if (m.primary) ", main" else ""})"
                            DropdownMenuItem(text = { Text((if (display == m.index) "✓ " else "") + name) },
                                onClick = { display = m.index; DeckStore.setDisplay(ctx, m.index); open = false })
                        }
                    }
                }
            }
            RoundButton(if (editing) Icons.Filled.Check else Icons.Filled.Edit, if (editing) "Done" else "Edit deck", onClick = onEdit,
                highlighted = editing)
        }
    }
}

@Composable
fun RoundButton(icon: ImageVector, desc: String, modifier: Modifier = Modifier, onClick: () -> Unit, highlighted: Boolean = false, size: Dp = 44.dp) {
    val view = LocalView.current
    Box(modifier.size(size).clip(CircleShape).background(if (highlighted) DeckColors.accent else DeckColors.tile)
        .clickable { view.tick(); onClick() }, contentAlignment = Alignment.Center) {
        Icon(icon, desc, tint = DeckColors.text, modifier = Modifier.size(size * 0.5f))
    }
}

/** iOS-style segmented control. */
@Composable
fun Segmented(options: List<String>, selected: Int, onSelect: (Int) -> Unit, modifier: Modifier = Modifier) {
    val view = LocalView.current
    Row(modifier.clip(RoundedCornerShape(12.dp)).background(DeckColors.tile).padding(3.dp)) {
        options.forEachIndexed { i, s ->
            val on = i == selected
            Box(Modifier.clip(RoundedCornerShape(9.dp)).background(if (on) Color.White.copy(alpha = 0.28f) else Color.Transparent)
                .clickable { if (!on) { view.tick(); onSelect(i) } }.padding(horizontal = 22.dp, vertical = 8.dp)) {
                Text(s, color = DeckColors.text, fontSize = 15.sp, fontWeight = if (on) FontWeight.SemiBold else FontWeight.Normal)
            }
        }
    }
}

val TitleStyle = TextStyle(color = DeckColors.text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
val SubStyle = TextStyle(color = DeckColors.dim, fontSize = 13.sp)

/**
 * A deck tile frame: rounded translucent card; in edit mode it wiggles, shows remove (x) and resize buttons, and its
 * content does not react to taps (the parent handles dragging).
 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun TileFrame(
    modifier: Modifier,
    editing: Boolean,
    wigglePhase: Int,
    enabled: Boolean,
    onClick: (() -> Unit)?,
    onLongClick: () -> Unit,
    onRemove: () -> Unit,
    onResize: () -> Unit,
    dragModifier: Modifier,
    active: Boolean = false,
    content: @Composable () -> Unit,
) {
    val view = LocalView.current
    val angle = if (editing) {
        val t = rememberInfiniteTransition(label = "wiggle")
        t.animateFloat(-1.4f, 1.4f, infiniteRepeatable(tween(130 + (wigglePhase % 3) * 15), RepeatMode.Reverse), label = "a").value *
            (if (wigglePhase % 2 == 0) 1f else -1f)
    } else 0f
    val dim by animateFloatAsState(if (enabled || editing) 1f else 0.45f, label = "dim")
    Box(modifier.graphicsRotation(angle)) {
        Box(Modifier.fillMaxSize().clip(TileShape).background(if (active) DeckColors.tileOn else DeckColors.tile)
            .border(1.dp, DeckColors.tileBorder, TileShape)
            .combinedClickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = ripple(color = Color.White),
                onClick = { if (enabled && onClick != null && !editing) { view.tick(); onClick() } },
                onLongClick = { if (!editing) { view.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS); onLongClick() } },
            ).alpha(dim)) {
            content()
        }
        if (editing) {
            // swallow taps (they would leave edit mode) and drag the tile
            Box(Modifier.fillMaxSize().pointerInput(Unit) { detectTapGestures { } }.then(dragModifier))
            Box(Modifier.align(Alignment.TopStart).padding(2.dp).size(26.dp).clip(CircleShape).background(Color(0xFF8E8E93))
                .clickable { view.tick(); onRemove() }, contentAlignment = Alignment.Center) {
                Icon(Icons.Filled.Close, "Remove", tint = Color.Black, modifier = Modifier.size(16.dp))
            }
            Box(Modifier.align(Alignment.BottomEnd).padding(4.dp).size(26.dp).clip(CircleShape).background(Color(0xFF8E8E93))
                .clickable { view.tick(); onResize() }, contentAlignment = Alignment.Center) {
                Icon(Icons.Filled.OpenInFull, "Change size", tint = Color.Black, modifier = Modifier.size(14.dp))
            }
        }
    }
}

private fun Modifier.graphicsRotation(deg: Float): Modifier =
    if (deg == 0f) this else this.then(Modifier.graphicsLayer(rotationZ = deg))

/** Icon + label, centred (small) or in a row (wide/large). */
@Composable
fun IconLabel(icon: ImageVector, title: String, subtitle: String?, size: TileSize, active: Boolean = false, warn: Boolean = false) {
    val fg = if (active) Color.Black else DeckColors.text
    if (size == TileSize.SMALL) {
        Column(Modifier.fillMaxSize().padding(8.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            Icon(icon, null, tint = fg, modifier = Modifier.size(30.dp))
            Spacer(Modifier.height(8.dp))
            Text(title, color = fg, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis, lineHeight = 14.sp,
                textAlign = TextAlign.Center)
            if (!subtitle.isNullOrEmpty()) Text(subtitle, color = if (warn) DeckColors.orange else DeckColors.dim, fontSize = 10.sp, maxLines = 1)
        }
    } else {
        Row(Modifier.fillMaxSize().padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(if (size == TileSize.LARGE) 64.dp else 44.dp).clip(CircleShape)
                .background(if (active) DeckColors.accent else Color.White.copy(alpha = 0.16f)), contentAlignment = Alignment.Center) {
                Icon(icon, null, tint = DeckColors.text, modifier = Modifier.size(if (size == TileSize.LARGE) 34.dp else 24.dp))
            }
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = TitleStyle.copy(color = fg, fontSize = if (size == TileSize.LARGE) 18.sp else 15.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (!subtitle.isNullOrEmpty()) Text(subtitle, style = SubStyle.copy(color = if (warn) DeckColors.orange else fg.copy(alpha = 0.6f)), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
    }
}
