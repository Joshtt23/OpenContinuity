package dev.galaxypersonal.companion

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect

/** Item H: explains Handoff both ways; optional "Display over other apps" so links from the PC open at once. */
@Composable
fun HandoffCard() {
    val c = LocalContext.current
    var overlay by remember { mutableStateOf(android.provider.Settings.canDrawOverlays(c)) }
    LifecycleResumeEffect(Unit) {
        overlay = android.provider.Settings.canDrawOverlays(c)   // back from the settings page
        onPauseOrDispose { }
    }
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Handoff", style = MaterialTheme.typography.titleMedium)
            Text(
                "Phone to PC: Share, then Continue on PC. Links open in the PC's browser, text goes to its clipboard, " +
                    "files to its Downloads.\nPC to phone: press Ctrl+Alt+H in Edge, Chrome or Firefox (or Continue on Fold " +
                    "in FoldLink's menu).",
                style = MaterialTheme.typography.bodySmall,
            )
            Text(
                if (overlay) "Links from the PC open right away (Display over other apps is on)."
                else "Links from the PC arrive as a notification. To open them right away, allow Display over other apps. " +
                    "The app never draws over other apps; Android uses this permission to let it open the link from the background.",
                style = MaterialTheme.typography.bodySmall,
            )
            OutlinedButton(onClick = {
                c.startActivity(Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + c.packageName))
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            }) { Text(if (overlay) "Turn off opening links right away" else "Open links right away") }
        }
    }
}
