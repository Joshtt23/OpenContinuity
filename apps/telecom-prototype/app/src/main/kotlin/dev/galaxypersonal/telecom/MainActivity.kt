package dev.galaxypersonal.telecom

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.telecom.TelecomManager
import android.util.Log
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
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import dev.galaxypersonal.telecom.ui.theme.TelecomPrototypeTheme

/**
 * Control panel. Also scriptable over adb for automated tests:
 *   am start -n dev.galaxypersonal.telecom/.MainActivity --es cmd register|incoming|incoming-video|outgoing|outgoing-video|unregister [--es number 5551234]
 */
class MainActivity : ComponentActivity() {
  private var status by mutableStateOf("")

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    enableEdgeToEdge()
    val needed = arrayOf(Manifest.permission.CALL_PHONE, Manifest.permission.READ_PHONE_NUMBERS)
      .filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
    if (needed.isNotEmpty()) requestPermissions(needed.toTypedArray(), 1)
    handleCommand(intent)
    setContent { TelecomPrototypeTheme { Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) { Panel() } } }
  }

  override fun onNewIntent(intent: Intent) { super.onNewIntent(intent); handleCommand(intent) }
  override fun onResume() { super.onResume(); refresh() }

  private fun handleCommand(i: Intent?) {
    val cmd = i?.getStringExtra("cmd") ?: return
    val number = i.getStringExtra("number") ?: "5550100"
    Log.i(TAG, "adb cmd=$cmd")
    runCatching {
      when (cmd) {
        "register" -> Accounts.register(this)
        "unregister" -> Accounts.unregister(this)
        "incoming" -> Accounts.simulateIncoming(this, number, video = false)
        "incoming-video" -> Accounts.simulateIncoming(this, number, video = true)
        "outgoing" -> Accounts.placeOutgoing(this, number, video = false)
        "outgoing-video" -> Accounts.placeOutgoing(this, number, video = true)
        else -> Log.w(TAG, "unknown cmd $cmd")
      }
    }.onFailure { Log.e(TAG, "cmd $cmd failed: $it"); status = "Error: ${it.message}" }
    refresh()
  }

  private fun refresh() {
    status = when (Accounts.isEnabled(this)) {
      null -> "Account not registered"
      false -> "Registered - NOT enabled (Settings > Calling accounts)"
      true -> "Registered and enabled"
    }
    Log.i(TAG, "status: $status")
  }

  @Composable
  private fun Panel() {
    Column(
      Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp),
      verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
      Text("Telecom prototype", style = MaterialTheme.typography.headlineSmall)
      Text("Dummy managed ConnectionService. No Apple connectivity.", style = MaterialTheme.typography.bodyMedium)
      Text(status, style = MaterialTheme.typography.titleMedium)
      Button({ handleCommand(Intent().putExtra("cmd", "register")) }, Modifier.fillMaxWidth()) { Text("Register calling account") }
      OutlinedButton({ startActivity(Intent(TelecomManager.ACTION_CHANGE_PHONE_ACCOUNTS)) }, Modifier.fillMaxWidth()) { Text("Open Calling accounts settings") }
      Button({ handleCommand(Intent().putExtra("cmd", "incoming")) }, Modifier.fillMaxWidth()) { Text("Simulate incoming audio call") }
      Button({ handleCommand(Intent().putExtra("cmd", "incoming-video")) }, Modifier.fillMaxWidth()) { Text("Simulate incoming video call") }
      Button({ handleCommand(Intent().putExtra("cmd", "outgoing")) }, Modifier.fillMaxWidth()) { Text("Place outgoing audio call") }
      Button({ handleCommand(Intent().putExtra("cmd", "outgoing-video")) }, Modifier.fillMaxWidth()) { Text("Place outgoing video call") }
      OutlinedButton({ handleCommand(Intent().putExtra("cmd", "unregister")) }, Modifier.fillMaxWidth()) { Text("Unregister account") }
    }
  }
}
