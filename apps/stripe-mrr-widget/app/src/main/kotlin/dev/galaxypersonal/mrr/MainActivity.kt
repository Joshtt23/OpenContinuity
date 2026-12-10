package dev.galaxypersonal.mrr

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import dev.galaxypersonal.mrr.ui.theme.MrrTheme

class MainActivity : ComponentActivity() {
  private var status by mutableStateOf("")

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    enableEdgeToEdge()
    refreshStatus()
    setContent { MrrTheme { Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) { Screen() } } }
  }

  override fun onResume() { super.onResume(); refreshStatus() }

  private fun refreshStatus() {
    val keySet = !Store.apiKey(this).isNullOrBlank()
    status = buildString {
      appendLine(if (keySet) "Key: saved on this device" else "Key: not set")
      appendLine("MRR ≈ ${Store.display(this@MainActivity)}  (${Store.subs(this@MainActivity)} subscriptions)")
      appendLine("Updated: ${Store.updatedLabel(this@MainActivity)}")
      if (Store.skipped(this@MainActivity) > 0) appendLine("Skipped ${Store.skipped(this@MainActivity)} tiered/metered items")
      Store.error(this@MainActivity)?.let { appendLine("Last error: $it") }
    }
  }

  @androidx.compose.runtime.Composable
  private fun Screen() {
    var key by androidx.compose.runtime.remember { mutableStateOf("") }
    Column(Modifier.fillMaxSize().safeDrawingPadding().padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
      Text("Stripe MRR widget", style = MaterialTheme.typography.headlineSmall)
      Text("Paste a Stripe RESTRICTED key (rk_…) with read access to Subscriptions only. It is stored only on this device.",
        style = MaterialTheme.typography.bodyMedium)
      OutlinedTextField(key, { key = it }, Modifier.fillMaxWidth(), label = { Text("rk_live_…") },
        singleLine = true, visualTransformation = PasswordVisualTransformation())
      Button({
        val k = key.trim()
        status = when {
          k.startsWith("sk_") -> "Refused: that's a full secret key. Create a restricted key (rk_) with read-only Subscriptions."
          !k.startsWith("rk_") -> "That doesn't look like a restricted key (should start with rk_)."
          else -> { Store.setApiKey(this@MainActivity, k); key = ""; Refresh.now(this@MainActivity); Refresh.schedule(this@MainActivity); "Saved. Refreshing…" }
        }
      }, Modifier.fillMaxWidth()) { Text("Save key and refresh") }
      OutlinedButton({ Refresh.now(this@MainActivity); status = "Refreshing…" }, Modifier.fillMaxWidth()) { Text("Refresh now") }
      OutlinedButton({ refreshStatus() }, Modifier.fillMaxWidth()) { Text("Show status") }
      OutlinedButton({ Store.setApiKey(this@MainActivity, null); refreshStatus() }, Modifier.fillMaxWidth()) { Text("Remove key") }
      Text(status, style = MaterialTheme.typography.bodyMedium)
    }
  }
}
