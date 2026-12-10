package dev.galaxypersonal.companion

import android.content.Intent
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle

/** Item #11 Universal remote: owner toggle and the notification-access grant. */
@Composable
fun MediaCard() {
    val c = LocalContext.current
    var access by remember { mutableStateOf(MediaFeature.hasAccess(c)) }
    var show by remember { mutableStateOf(MediaFeature.showPc(c)) }
    val pc by MediaFeature.pc.collectAsStateWithLifecycle()
    LifecycleResumeEffect(Unit) {
        access = MediaFeature.hasAccess(c)
        MediaFeature.accessChanged(c)
        onPauseOrDispose { }
    }

    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Universal Remote", style = MaterialTheme.typography.titleMedium)
            Text("Control the PC's music from this phone, and this phone's music from the PC's Fold Media menu.",
                style = MaterialTheme.typography.bodySmall)
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Show PC media on this phone", style = MaterialTheme.typography.bodyLarge)
                    Text("A silent notification with controls while the PC plays something.", style = MaterialTheme.typography.bodySmall)
                }
                Switch(checked = show, onCheckedChange = { show = it; MediaFeature.setShowPc(c, it) })
            }
            if (access) {
                Text("The PC can see and control music on this phone.", style = MaterialTheme.typography.bodySmall)
            } else {
                Text("To let the PC see and control music on this phone, allow notification access for Companion. " +
                    "Android only offers media control through that permission; Companion ignores the notifications themselves.",
                    style = MaterialTheme.typography.bodySmall)
                OutlinedButton(onClick = { MediaFeature.openAccessSettings(c) }, modifier = Modifier.fillMaxWidth()) {
                    Text("Allow Notification Access")
                }
            }
            if (pc?.active == true) {
                TextButton(onClick = { c.startActivity(Intent(c, PcMediaActivity::class.java)) }) {
                    Text("PC is playing: ${pc?.title?.ifEmpty { pc?.app } ?: ""}")
                }
            }
        }
    }
}
