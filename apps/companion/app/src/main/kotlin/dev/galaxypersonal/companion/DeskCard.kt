package dev.galaxypersonal.companion

import android.content.Intent
import android.provider.Settings as AndroidSettings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle

/** Desk mode (item #6): owner toggle (off by default), DND / Vibrate choice, notification-policy access grant. */
@Composable
fun DeskCard() {
    val c = LocalContext.current
    val status by DeskFeature.status.collectAsStateWithLifecycle()
    var cfg by remember { mutableStateOf(DeskFeature.config(c)) }
    var access by remember { mutableStateOf(DeskFeature.policyAccess(c)) }
    // back from the access screen (or the app reopened): pick up the grant and undo / apply what's due
    LifecycleResumeEffect(Unit) {
        access = DeskFeature.policyAccess(c)
        cfg = DeskFeature.config(c)
        DeskFeature.reconcile(c)
        onPauseOrDispose { }
    }

    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Desk mode", style = MaterialTheme.typography.titleMedium)
                    Text("Quiet the Fold while you're at your PC (unlocked, used in the last 5 minutes). Back to normal when you leave.",
                        style = MaterialTheme.typography.bodySmall)
                }
                Switch(checked = cfg.enabled, onCheckedChange = {
                    cfg = cfg.copy(enabled = it); DeskFeature.setEnabled(c, it)
                })
            }
            if (cfg.enabled) {
                for ((mode, label) in listOf(QuietMode.DND to "Do Not Disturb (the \"At the desk\" mode)", QuietMode.VIBRATE to "Vibrate")) {
                    Row(Modifier.fillMaxWidth().selectable(selected = cfg.mode == mode, role = Role.RadioButton, onClick = {
                        cfg = cfg.copy(mode = mode); DeskFeature.setMode(c, mode)
                    }), verticalAlignment = Alignment.CenterVertically) {
                        RadioButton(selected = cfg.mode == mode, onClick = null)
                        Text(label, Modifier.padding(start = 8.dp), style = MaterialTheme.typography.bodyMedium)
                    }
                }
                val line = when {
                    cfg.mode == QuietMode.DND && !access -> "Needs Do Not Disturb access (below)."
                    status.quiet -> if (cfg.mode == QuietMode.DND) "At the desk: Do Not Disturb is on." else "At the desk: set to Vibrate."
                    status.present -> "At the desk (nothing to change)."
                    else -> "Not at the desk" + (status.why.takeIf { it.isNotEmpty() }?.let { " ($it)" } ?: "") + "."
                }
                Text(line, style = MaterialTheme.typography.bodyMedium)
                status.error?.let { Text("Last error: $it", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error) }
                if (!access) OutlinedButton(onClick = {
                    c.startActivity(Intent(AndroidSettings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                }, modifier = Modifier.fillMaxWidth()) { Text("Allow Do Not Disturb Access") }
                if (cfg.mode == QuietMode.DND && access) OutlinedButton(onClick = {
                    c.startActivity(DeskFeature.modeSettingsIntent(c).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                }, modifier = Modifier.fillMaxWidth()) { Text("Mode Settings") }
                Text("Which calls and apps still get through is set in Settings > Modes > \"At the desk\" (Mode Settings). " +
                    "You can also turn \"At the desk\" off there at any time. Emergency calls always work: " +
                    "Do Not Disturb and Vibrate only quiet incoming alerts.",
                    style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}
