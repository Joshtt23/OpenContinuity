package dev.galaxypersonal.companion.deck

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.drag
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Launch
import androidx.compose.material.icons.automirrored.filled.ViewQuilt
import androidx.compose.material.icons.automirrored.filled.ViewSidebar
import androidx.compose.material.icons.automirrored.filled.VolumeDown
import androidx.compose.material.icons.automirrored.filled.VolumeOff
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.Apps
import androidx.compose.material.icons.filled.Crop
import androidx.compose.material.icons.filled.DesktopWindows
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.Language
import androidx.compose.material.icons.filled.MusicNote
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PhotoCamera
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Screenshot
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.SkipPrevious
import androidx.compose.material.icons.filled.Terminal
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.galaxypersonal.companion.DeckFeature
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.launch
import kotlin.math.roundToInt

fun wacosIcon(a: WacosAction?): ImageVector = when (a) {
    WacosAction.MISSION -> Icons.AutoMirrored.Filled.ViewQuilt
    WacosAction.LAUNCHPAD -> Icons.Filled.Apps
    WacosAction.SPOTLIGHT -> Icons.Filled.Search
    WacosAction.STAGE -> Icons.AutoMirrored.Filled.ViewSidebar
    WacosAction.DESKTOP -> Icons.Filled.DesktopWindows
    WacosAction.SHOT_FULL -> Icons.Filled.Screenshot
    WacosAction.SHOT_REGION -> Icons.Filled.Crop
    WacosAction.SHOT_TOOLBAR -> Icons.Filled.PhotoCamera
    WacosAction.CONTROL -> Icons.Filled.Tune
    WacosAction.NOTIFICATIONS -> Icons.Filled.Notifications
    null -> Icons.Filled.Apps
}

fun pcIcon(kind: String?, icon: String?): ImageVector = when (icon ?: kind) {
    "folder" -> Icons.Filled.Folder
    "url", "web", "globe" -> Icons.Filled.Language
    "command", "terminal" -> Icons.Filled.Terminal
    "keys", "keyboard" -> Icons.Filled.Keyboard
    else -> Icons.AutoMirrored.Filled.Launch
}

/** Sends a deck message; the tile is disabled when not connected, so a failure here is rare. */
private fun send(m: org.json.JSONObject?) { DeckFeature.send(m) }

@Composable
fun DeckTileView(
    rt: ResolvedTile,
    deck: DeckFeature.State,
    connected: Boolean,
    editing: Boolean,
    phase: Int,
    modifier: Modifier,
    dragModifier: Modifier,
    onLongClick: () -> Unit,
    onRemove: () -> Unit,
    onResize: () -> Unit,
) {
    val ctx = LocalContext.current
    val t = rt.tile
    val enabled = connected && !rt.missing
    val onClick: (() -> Unit)? = when (t.type) {
        TileType.WACOS -> WacosAction.of(t.ref)?.let { a -> { send(DeckMsg.wacos(a, display = DeckStore.display(ctx).takeIf { it >= 0 })) } }
        TileType.PC -> ({ send(DeckMsg.run(t.ref)) })
        TileType.KEYS -> ({ send(DeckMsg.keys(t.ref)) })
        TileType.URL -> ({ send(DeckMsg.url(t.ref)) })
        TileType.MEDIA -> if (t.size == TileSize.SMALL) ({ send(DeckMsg.media("toggle")) }) else null
        TileType.VOLUME -> if (t.size == TileSize.SMALL) ({ send(DeckMsg.volumeMute(!(deck.volume?.mute ?: false))) }) else null
    }
    val active = t.type == TileType.VOLUME && t.size == TileSize.SMALL && deck.volume?.mute == true
    TileFrame(modifier, editing, phase, enabled, onClick, onLongClick, onRemove, onResize, dragModifier, active) {
        when (t.type) {
            TileType.MEDIA -> NowPlaying(deck.media, t.size, enabled && !editing)
            TileType.VOLUME -> VolumeTile(deck.volume, t.size, enabled && !editing)
            TileType.WACOS -> IconLabel(wacosIcon(WacosAction.of(t.ref)), rt.title, if (t.size == TileSize.SMALL) null else "WacOS", t.size)
            TileType.PC -> IconLabel(pcIcon(rt.kind, rt.icon), rt.title, if (rt.missing) "Not on PC" else if (t.size == TileSize.SMALL) null else "PC", t.size, warn = rt.missing)
            TileType.KEYS -> IconLabel(Icons.Filled.Keyboard, rt.title, if (t.size == TileSize.SMALL) null else KeyCombo.display(t.ref), t.size)
            TileType.URL -> IconLabel(Icons.Filled.Language, rt.title, if (t.size == TileSize.SMALL) null else DeckUrl.host(t.ref), t.size)
        }
    }
}

@Composable
private fun MediaButton(icon: ImageVector, desc: String, size: Dp, enabled: Boolean, onClick: () -> Unit) {
    val view = LocalView.current
    Box(Modifier.size(size + 12.dp).clip(CircleShape).clickable(enabled = enabled) { view.tick(); onClick() }.alpha(if (enabled) 1f else 0.35f),
        contentAlignment = Alignment.Center) {
        Icon(icon, desc, tint = DeckColors.text, modifier = Modifier.size(size))
    }
}

@Composable
private fun Art(media: DeckFeature.Media, size: Dp) {
    val art = media.art
    Box(Modifier.size(size).clip(RoundedCornerShape(size / 6)).background(Color.White.copy(alpha = 0.16f)), contentAlignment = Alignment.Center) {
        if (art != null) Image(art, "Album art", Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        else Icon(Icons.Filled.MusicNote, null, tint = DeckColors.dim, modifier = Modifier.size(size / 2))
    }
}

@Composable
private fun NowPlaying(media: DeckFeature.Media, size: TileSize, enabled: Boolean) {
    val title = if (media.has) media.title.ifEmpty { "Unknown" } else "Not Playing"
    val sub = if (media.has) listOf(media.artist, media.app).filter { it.isNotEmpty() }.joinToString(" — ") else ""
    val playIcon = if (media.playing) Icons.Filled.Pause else Icons.Filled.PlayArrow
    when (size) {
        TileSize.SMALL -> Column(Modifier.fillMaxSize().padding(8.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            Icon(playIcon, if (media.playing) "Pause" else "Play", tint = DeckColors.text, modifier = Modifier.size(34.dp))
            Spacer(Modifier.height(6.dp))
            Text(title, color = DeckColors.text, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        TileSize.WIDE -> Row(Modifier.fillMaxSize().padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Art(media, 52.dp)
            Spacer(Modifier.width(10.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = TitleStyle, maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (sub.isNotEmpty()) Text(sub, style = SubStyle, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            MediaButton(playIcon, "Play or pause", 30.dp, enabled && media.has) { send(DeckMsg.media("toggle")) }
            MediaButton(Icons.Filled.SkipNext, "Next", 28.dp, enabled && media.canNext) { send(DeckMsg.media("next")) }
        }
        TileSize.LARGE -> Column(Modifier.fillMaxSize().padding(16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Art(media, 72.dp)
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text(title, style = TitleStyle.copy(fontSize = 17.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (media.artist.isNotEmpty()) Text(media.artist, style = SubStyle.copy(fontSize = 14.sp), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (media.app.isNotEmpty()) Text(media.app, style = SubStyle.copy(fontSize = 12.sp, color = DeckColors.dim.copy(alpha = 0.45f)), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            Spacer(Modifier.weight(1f))
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly, verticalAlignment = Alignment.CenterVertically) {
                MediaButton(Icons.Filled.SkipPrevious, "Previous", 34.dp, enabled && media.canPrev) { send(DeckMsg.media("prev")) }
                MediaButton(playIcon, if (media.playing) "Pause" else "Play", 44.dp, enabled && media.has) { send(DeckMsg.media("toggle")) }
                MediaButton(Icons.Filled.SkipNext, "Next", 34.dp, enabled && media.canNext) { send(DeckMsg.media("next")) }
            }
        }
    }
}

/**
 * Volume: a fat Control Center slider. While the finger is on it the shown level is local and deck.volume level is
 * sent at most every 50 ms (<= 20/s, latest value wins); PC volume.state takes over again shortly after release.
 */
@Composable
private fun VolumeTile(vol: DeckFeature.Volume?, size: TileSize, enabled: Boolean) {
    val view = LocalView.current
    val scope = rememberCoroutineScope()
    var local by remember { mutableStateOf<Float?>(null) }
    var release by remember { mutableStateOf<Job?>(null) }
    LaunchedEffect(Unit) {
        // distinct per gesture: local goes back to null after release
        snapshotFlow { local?.let { (it * 100).roundToInt() } }.filterNotNull().collect { lvl ->
            send(DeckMsg.volumeLevel(lvl))
            delay(50)
        }
    }
    val level = local ?: ((vol?.level ?: 0) / 100f)
    val mute = vol?.mute == true
    val icon = when {
        mute || level == 0f -> Icons.AutoMirrored.Filled.VolumeOff
        level < 0.5f -> Icons.AutoMirrored.Filled.VolumeDown
        else -> Icons.AutoMirrored.Filled.VolumeUp
    }
    if (size == TileSize.SMALL) {
        IconLabel(icon, if (vol == null) "Volume" else if (mute) "Muted" else "${(level * 100).roundToInt()}%", null, size, active = mute)
        return
    }
    Column(Modifier.fillMaxSize().padding(horizontal = 14.dp, vertical = 10.dp), verticalArrangement = Arrangement.Center) {
        if (size == TileSize.LARGE) {
            Text("Sound", style = TitleStyle)
            Spacer(Modifier.height(12.dp))
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            FatSlider(level, enabled && vol != null, icon,
                onChange = { release?.cancel(); local = it },
                onDone = { release = scope.launch { delay(800); local = null } },
                modifier = Modifier.weight(1f))
            Spacer(Modifier.width(8.dp))
            Box(Modifier.size(44.dp).clip(CircleShape).background(if (mute) DeckColors.tileOn else Color.White.copy(alpha = 0.16f))
                .clickable(enabled = enabled && vol != null) { view.tick(); send(DeckMsg.volumeMute(!mute)) }, contentAlignment = Alignment.Center) {
                Icon(Icons.AutoMirrored.Filled.VolumeOff, if (mute) "Unmute" else "Mute", tint = if (mute) Color.Black else DeckColors.text, modifier = Modifier.size(22.dp))
            }
        }
        if (size == TileSize.LARGE) {
            Spacer(Modifier.height(12.dp))
            Text(if (vol == null) "—" else if (mute) "Muted" else "${(level * 100).roundToInt()}%", style = SubStyle)
        }
    }
}

@Composable
fun FatSlider(value: Float, enabled: Boolean, icon: ImageVector, onChange: (Float) -> Unit, onDone: () -> Unit, modifier: Modifier = Modifier) {
    val shape = RoundedCornerShape(22.dp)
    Box(modifier.height(44.dp).clip(shape).background(Color.White.copy(alpha = 0.16f))
        .pointerInput(enabled) {
            if (!enabled) return@pointerInput
            awaitEachGesture {
                val down = awaitFirstDown()
                down.consume()
                try {
                    onChange((down.position.x / size.width).coerceIn(0f, 1f))
                    drag(down.id) { c -> c.consume(); onChange((c.position.x / size.width).coerceIn(0f, 1f)) }
                } finally {
                    onDone()                                  // also on cancellation, so the PC level takes over again
                }
            }
        }) {
        Box(Modifier.fillMaxHeight().fillMaxWidth(value.coerceIn(0f, 1f)).background(if (enabled) Color.White else Color.White.copy(alpha = 0.4f)))
        Icon(icon, null, tint = Color(0xFF8E8E93), modifier = Modifier.align(Alignment.CenterStart).padding(start = 12.dp).size(22.dp))
    }
}
