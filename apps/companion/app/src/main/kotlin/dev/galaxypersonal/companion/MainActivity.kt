package dev.galaxypersonal.companion

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning

class MainActivity : ComponentActivity() {

    private val askPermissions = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { LinkService.start(this) }
    private val askPhone = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { CallFeature.refresh(this); phoneTick++ }
    /** Bumped on resume / after a grant so the Phone in WacOS status re-reads permissions. */
    private var phoneTick by mutableStateOf(0)
    private val askCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { resumed++ }
    /** Bumped on resume so permission rows re-read their state. */
    private var resumed by mutableIntStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        handle(intent)
        setContent {
            MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
                Surface(Modifier.fillMaxSize()) { Screen() }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    override fun onResume() {
        super.onResume()
        resumed++
        if (Settings.linkOn(this)) LinkService.start(this)
        phoneTick++
    }

    /** cgfold://pair?... from the QR scanner, the camera app, or adb. */
    private fun handle(i: Intent?) {
        val link = i?.data?.toString()?.let { PairLink.parse(it) } ?: return
        pair(link)
    }

    private fun pair(link: PairLink) {
        LinkService.stop(this)
        PairStore.startPairing(this, link)
        Settings.setLinkOn(this, true)
        val wanted = listOf(Manifest.permission.POST_NOTIFICATIONS, "android.permission.ACCESS_LOCAL_NETWORK")
            .filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (wanted.isEmpty()) LinkService.start(this) else askPermissions.launch(wanted.toTypedArray())
    }

    private fun scan() {
        val opts = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(this, opts).startScan()
            .addOnSuccessListener { code ->
                val link = code.rawValue?.let { PairLink.parse(it) }
                if (link == null) Toast.makeText(this, "That isn't a FoldLink pairing code.", Toast.LENGTH_LONG).show() else pair(link)
            }
            .addOnFailureListener { Toast.makeText(this, "Scanner unavailable: ${it.message}", Toast.LENGTH_LONG).show() }
    }

    /** Camera for PC: camera access, and "Display over other apps" so the camera screen can open by itself. */
    @Composable
    private fun CameraSetup() {
        val camera = remember(resumed) { checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED }
        val overlay = remember(resumed) { android.provider.Settings.canDrawOverlays(this) }
        Column(Modifier.fillMaxWidth().padding(top = 8.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Camera for PC", style = MaterialTheme.typography.titleMedium)
            Text("Lets the PC open this phone's camera for Take Photo and as a webcam. With Display over other apps " +
                "the camera screen opens by itself, even on a dark or locked phone (only the viewfinder shows over the lock " +
                "screen); without it you tap a notification.", style = MaterialTheme.typography.bodySmall)
            if (!camera) OutlinedButton(onClick = { askCamera.launch(Manifest.permission.CAMERA) }, modifier = Modifier.fillMaxWidth()) {
                Text("Allow Camera")
            }
            if (!overlay) OutlinedButton(onClick = {
                startActivity(Intent(android.provider.Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:$packageName")))
            }, modifier = Modifier.fillMaxWidth()) { Text("Allow Display over Other Apps") }
            if (camera && overlay) Text("Ready.", style = MaterialTheme.typography.bodySmall, color = Color(0xFF34C759))
        }
    }

    @Composable
    private fun Screen() {
        val state by LinkService.state.collectAsStateWithLifecycle()
        var on by remember { mutableStateOf(Settings.linkOn(this)) }
        val paired = PairStore.load(this)?.key != null || state is LinkService.State.Connected

        Column(
            Modifier.fillMaxSize().verticalScroll(rememberScrollState()).safeDrawingPadding().padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Column(Modifier.widthIn(max = 520.dp).fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                Text("PC Link", style = MaterialTheme.typography.headlineLarge)
                Card(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        val (title, detail, color) = when (val s = state) {
                            LinkService.State.Unpaired -> Triple("Not paired", "On the PC, open FoldLink and choose Pair a Phone.", Color.Gray)
                            is LinkService.State.Connecting -> Triple("Connecting to ${s.pc}…", "", Color(0xFFFF9F0A))
                            is LinkService.State.Connected -> Triple("Connected to ${s.pc}", "Battery and Play Sound are available on the PC.", Color(0xFF34C759))
                            is LinkService.State.Offline -> Triple(s.pc, s.why, Color.Gray)
                            LinkService.State.Refused -> Triple("Pair again", "The PC doesn't recognise this phone (pairing code used or expired, or the PC forgot it).", Color(0xFFFF453A))
                        }
                        Text(title, style = MaterialTheme.typography.titleLarge, color = color)
                        if (detail.isNotEmpty()) Text(detail, style = MaterialTheme.typography.bodyMedium)
                    }
                }
                if (paired) {
                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("Link to PC", style = MaterialTheme.typography.titleMedium)
                            Text("Keeps a connection to the PC while it's reachable.", style = MaterialTheme.typography.bodySmall)
                        }
                        Switch(checked = on, onCheckedChange = {
                            on = it; Settings.setLinkOn(this@MainActivity, it)
                            if (it) LinkService.start(this@MainActivity) else LinkService.stop(this@MainActivity)
                        })
                    }
                }
                if (paired) DeskCard()
                if (paired) MediaCard()
                if (paired) PhoneInWacOS()
                Spacer(Modifier.height(8.dp))
                Button(onClick = { scan() }, modifier = Modifier.fillMaxWidth()) { Text(if (paired) "Pair with a Different PC" else "Pair with PC") }
                if (paired) {
                    Button(onClick = { startActivity(Intent(this@MainActivity, dev.galaxypersonal.companion.deck.DeckActivity::class.java)) },
                        modifier = Modifier.fillMaxWidth()) { Text("Control Deck") }
                    OutlinedButton(onClick = { Ringer.stop(this@MainActivity) }, modifier = Modifier.fillMaxWidth()) { Text("Stop Sound") }
                    CameraSetup()
                    TextButton(onClick = {
                        LinkService.stop(this@MainActivity); PairStore.forget(this@MainActivity); on = true
                        Settings.setLinkOn(this@MainActivity, true)
                    }) { Text("Forget this PC") }
                }
                if (paired) SendToFoldCard()
                if (paired) HandoffCard()
            }
        }
    }

    // ---- Phone in WacOS: calls, texts and live activities on the PC -------------------------------------------------

    private val phonePerms = listOf(Manifest.permission.READ_PHONE_STATE, Manifest.permission.ANSWER_PHONE_CALLS, Manifest.permission.READ_CONTACTS)

    @Composable
    private fun PhoneInWacOS() {
        @Suppress("UNUSED_EXPRESSION") phoneTick   // recompose on resume / after a grant
        val nm = getSystemService(NotificationManager::class.java)
        val phoneOk = phonePerms.all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }
        val listenerOk = nm.isNotificationListenerAccessGranted(PhoneListener.component(this))
        val promotedOk = Build.VERSION.SDK_INT >= 36 && nm.canPostPromotedNotifications()
        Card(Modifier.fillMaxWidth()) {
            Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("Phone in WacOS", style = MaterialTheme.typography.titleMedium)
                Text("Calls, texts and live activities on the PC. Call audio stays on the phone.", style = MaterialTheme.typography.bodySmall)
                Text((if (phoneOk) "✓ " else "• ") + "Calls and contacts", style = MaterialTheme.typography.bodyMedium)
                Text((if (listenerOk) "✓ " else "• ") + "Notification access", style = MaterialTheme.typography.bodyMedium)
                Text((if (promotedOk) "✓ " else "• ") + "Live Updates", style = MaterialTheme.typography.bodyMedium)
                if (!phoneOk) OutlinedButton(onClick = { askPhone.launch(phonePerms.toTypedArray()) }, modifier = Modifier.fillMaxWidth()) { Text("Allow Calls and Contacts") }
                if (!listenerOk) OutlinedButton(onClick = { openListenerSettings() }, modifier = Modifier.fillMaxWidth()) { Text("Notification Access") }
                if (!promotedOk) OutlinedButton(onClick = { openPromotedSettings() }, modifier = Modifier.fillMaxWidth()) { Text("Live Updates") }
            }
        }
    }

    private fun openListenerSettings() {
        val detail = Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS)
            .putExtra(android.provider.Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME, PhoneListener.component(this).flattenToString())
        runCatching { startActivity(detail) }.onFailure {
            runCatching { startActivity(Intent(android.provider.Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
        }
    }

    private fun openPromotedSettings() {
        val i = if (Build.VERSION.SDK_INT >= 36) Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_PROMOTION_SETTINGS)
        else Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS)
        i.putExtra(android.provider.Settings.EXTRA_APP_PACKAGE, packageName)
        runCatching { startActivity(i) }.onFailure {
            runCatching { startActivity(Intent(android.provider.Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(android.provider.Settings.EXTRA_APP_PACKAGE, packageName)) }
        }
    }
}
