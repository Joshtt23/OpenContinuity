package dev.galaxypersonal.companion.deck

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.Language
import androidx.compose.material.icons.filled.MusicNote
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle

/** "+" sheet: add Now Playing / Volume, WacOS actions, PC catalogue items, a key combo or a URL. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AddSheet(config: DeckConfig?, onDismiss: () -> Unit) {
    val ctx = LocalContext.current
    val view = LocalView.current
    val layout by DeckStore.layout.collectAsStateWithLifecycle()
    val keys = layout.tiles.map { it.key }.toSet()
    fun add(t: DeckTile) { view.tick(); DeckStore.update(ctx) { DeckLayouts.add(it, t) } }

    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = DeckColors.sheet) {
        LazyColumn(Modifier.fillMaxWidth().imePadding().padding(horizontal = 20.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            item { Text("Add to Deck", style = TitleStyle.copy(fontSize = 22.sp), modifier = Modifier.padding(bottom = 8.dp)) }

            val media = listOfNotNull(
                DeckTile(TileType.MEDIA, size = TileSize.LARGE).takeIf { it.key !in keys },
                DeckTile(TileType.VOLUME, size = TileSize.WIDE).takeIf { it.key !in keys },
            )
            if (media.isNotEmpty()) {
                item { Section("PC Media") }
                items(media, key = { it.key }) { t ->
                    AddRow(if (t.type == TileType.MEDIA) Icons.Filled.MusicNote else Icons.AutoMirrored.Filled.VolumeUp,
                        if (t.type == TileType.MEDIA) "Now Playing" else "Volume", null) { add(t) }
                }
            }

            val wacos = WacosAction.entries.filter { "wacos:${it.wire}" !in keys }
            if (wacos.isNotEmpty()) {
                item { Section("WacOS") }
                items(wacos, key = { "w:" + it.wire }) { a -> AddRow(wacosIcon(a), a.label, null) { add(DeckTile(TileType.WACOS, a.wire)) } }
            }

            item { Section("PC shortcuts") }
            val pc = DeckResolve.addableCatalogue(layout, config)
            if (config == null) item { Hint("Connect to the PC to see its shortcuts.") }
            else if (pc.isEmpty()) item { Hint("Everything from the PC catalogue is on the deck. Add more on the PC: FoldLink tray > Control Deck > Edit Shortcuts.") }
            items(pc, key = { "p:" + it.id }) { i -> AddRow(pcIcon(i.kind, i.icon), i.name, i.kind) { add(DeckTile(TileType.PC, i.id)) } }

            item { Section("Key combination") }
            item { ComboForm { combo, label -> add(DeckTile(TileType.KEYS, combo, label)) } }
            item { Section("Open a web page") }
            item { UrlForm { url, label -> add(DeckTile(TileType.URL, url, label)) } }
            item { Spacer(Modifier.height(32.dp)) }
        }
    }
}

@Composable
private fun Section(text: String) =
    Text(text.uppercase(), color = DeckColors.dim, fontSize = 12.sp, letterSpacing = 0.6.sp, modifier = Modifier.padding(top = 16.dp, bottom = 2.dp))

@Composable
private fun Hint(text: String) = Text(text, color = DeckColors.dim, fontSize = 14.sp, modifier = Modifier.padding(vertical = 4.dp))

@Composable
private fun AddRow(icon: ImageVector, title: String, sub: String?, onAdd: () -> Unit) {
    var added by rememberSaveable { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(DeckColors.tile)
        .clickable(enabled = !added) { added = true; onAdd() }.padding(horizontal = 14.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, null, tint = DeckColors.text, modifier = Modifier.size(24.dp))
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(title, style = TitleStyle)
            if (!sub.isNullOrEmpty()) Text(sub, style = SubStyle)
        }
        Box(Modifier.size(30.dp).clip(CircleShape).background(if (added) Color(0xFF34C759) else DeckColors.accent), contentAlignment = Alignment.Center) {
            Icon(if (added) Icons.Filled.Check else Icons.Filled.Add, if (added) "Added" else "Add", tint = Color.White, modifier = Modifier.size(18.dp))
        }
    }
}

@Composable
private fun ComboForm(onAdd: (String, String) -> Unit) {
    var combo by rememberSaveable { mutableStateOf("") }
    var label by rememberSaveable { mutableStateOf("") }
    val parsed = KeyCombo.parse(combo)
    val err = combo.isNotBlank() && parsed == null
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(combo, { combo = it }, Modifier.fillMaxWidth(), singleLine = true,
            label = { Text("Keys, e.g. ctrl+shift+t or win+d") }, isError = err,
            leadingIcon = { Icon(Icons.Filled.Keyboard, null) },
            keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, keyboardType = KeyboardType.Ascii),
            supportingText = {
                Text(when {
                    err -> "Use ctrl, alt, shift, win plus one key (a-z, 0-9, f1-f12, esc, tab, enter, arrows…)."
                    parsed != null -> "Sends ${KeyCombo.display(parsed)}"
                    else -> "Modifiers: ctrl, alt, shift, win (cmd). One key."
                })
            })
        OutlinedTextField(label, { label = it.take(40) }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("Name (optional)") })
        Button(onClick = { if (parsed != null) { onAdd(parsed, label); combo = ""; label = "" } }, enabled = parsed != null) { Text("Add Key Combination") }
    }
}

@Composable
private fun UrlForm(onAdd: (String, String) -> Unit) {
    var url by rememberSaveable { mutableStateOf("") }
    var label by rememberSaveable { mutableStateOf("") }
    val parsed = DeckUrl.parse(url)
    val err = url.isNotBlank() && parsed == null
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(url, { url = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("https://…") }, isError = err,
            leadingIcon = { Icon(Icons.Filled.Language, null) },
            keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, keyboardType = KeyboardType.Uri),
            supportingText = { Text(if (err) "Only http:// and https:// addresses." else "Opens in the PC's default browser.") })
        OutlinedTextField(label, { label = it.take(40) }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("Name (optional)") })
        Button(onClick = { if (parsed != null) { onAdd(parsed, label); url = ""; label = "" } }, enabled = parsed != null) { Text("Add Web Page") }
    }
}
