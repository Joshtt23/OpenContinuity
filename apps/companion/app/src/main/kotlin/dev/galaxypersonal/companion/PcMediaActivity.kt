package dev.galaxypersonal.companion

import android.os.Bundle
import android.os.SystemClock
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import dev.galaxypersonal.companion.MediaModel.Action
import kotlin.math.roundToInt

/** Item #11: the small "PC Media" panel (opened from the PC-media notification or the app's card). */
class PcMediaActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
                Surface(shape = RoundedCornerShape(28.dp), tonalElevation = 6.dp) { Panel() }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        MediaFeature.sendToPc(MediaModel.pcGet())
    }

    @Composable
    private fun Panel() {
        val pc by MediaFeature.pc.collectAsStateWithLifecycle()
        val link by LinkService.state.collectAsStateWithLifecycle()
        val pcName = (link as? LinkService.State.Connected)?.pc
        var drag by remember { mutableStateOf<Float?>(null) }
        var lastSend by remember { mutableLongStateOf(0L) }

        Column(Modifier.padding(24.dp).fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Text(if (pcName != null) "Playing on $pcName" else "PC Media", style = MaterialTheme.typography.labelLarge,
                color = MaterialTheme.colorScheme.primary)
            val s = pc
            if (pcName == null) { Text("The PC isn't connected.", style = MaterialTheme.typography.bodyLarge); return@Column }
            if (s == null || !s.active) { Text("Nothing is playing on the PC.", style = MaterialTheme.typography.bodyLarge) }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                val bmp = remember(s?.art) { s?.art?.let { MediaFeature.artBitmap(it) } }
                Box(Modifier.size(88.dp).clip(RoundedCornerShape(12.dp)).background(MaterialTheme.colorScheme.surfaceVariant),
                    contentAlignment = Alignment.Center) {
                    if (bmp != null) Image(bmp.asImageBitmap(), null, Modifier.size(88.dp), contentScale = ContentScale.Crop)
                    else Icon(painterResource(R.drawable.ic_stat_media), null, Modifier.size(36.dp))
                }
                Column(Modifier.weight(1f)) {
                    Text(s?.title?.ifEmpty { null } ?: "—", style = MaterialTheme.typography.titleLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    if (!s?.artist.isNullOrEmpty()) Text(s.artist, style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (!s?.app.isNullOrEmpty()) Text(s.app, style = MaterialTheme.typography.bodySmall, maxLines = 1)
                }
            }
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly, verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = { MediaFeature.pcCommand(Action.PREV) }) { Icon(painterResource(R.drawable.ic_media_prev), "Previous", Modifier.size(32.dp)) }
                IconButton(onClick = { MediaFeature.pcCommand(Action.TOGGLE) }, modifier = Modifier.size(64.dp)) {
                    Icon(painterResource(if (s?.playing == true) R.drawable.ic_media_pause else R.drawable.ic_media_play),
                        if (s?.playing == true) "Pause" else "Play", Modifier.size(48.dp))
                }
                IconButton(onClick = { MediaFeature.pcCommand(Action.NEXT) }) { Icon(painterResource(R.drawable.ic_media_next), "Next", Modifier.size(32.dp)) }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                val muted = s?.muted == true
                IconButton(onClick = { MediaFeature.sendToPc(MediaModel.pcMute(!muted)) }) {
                    Icon(painterResource(if (muted) R.drawable.ic_vol_mute else R.drawable.ic_vol_down), if (muted) "Unmute" else "Mute")
                }
                Slider(
                    value = drag ?: (s?.vol ?: 0).toFloat(),
                    valueRange = 0f..100f,
                    onValueChange = { v ->
                        drag = v
                        val now = SystemClock.uptimeMillis()
                        if (now - lastSend > 120) { lastSend = now; MediaFeature.sendToPc(MediaModel.pcVolLevel(v.roundToInt())) }
                    },
                    onValueChangeFinished = { drag?.let { MediaFeature.sendToPc(MediaModel.pcVolLevel(it.roundToInt())) }; drag = null },
                    modifier = Modifier.weight(1f),
                )
                Icon(painterResource(R.drawable.ic_vol_up), null, Modifier.padding(start = 8.dp))
            }
        }
        LaunchedEffect(pcName) { if (pcName != null) MediaFeature.sendToPc(MediaModel.pcGet()) }
    }
}
