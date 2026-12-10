package dev.galaxypersonal.companion

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

/** Item #15: nothing to grant (Downloads via MediaStore needs no storage permission); explains where files go. */
@Composable
fun SendToFoldCard() {
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Send to Fold", style = MaterialTheme.typography.titleMedium)
            Text(
                "On the PC, right-click files and choose Send to Fold (under Show more options), or use Send Files to Fold " +
                    "in FoldLink's menu. Files arrive in Downloads; tap the notification to open one. Nothing opens by itself.",
                style = MaterialTheme.typography.bodySmall,
            )
        }
    }
}
