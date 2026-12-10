package dev.galaxypersonal.companion.deck

import androidx.compose.animation.core.animateIntOffsetAsState
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import dev.galaxypersonal.companion.DeckFeature
import kotlin.math.roundToInt

/**
 * The tile grid: columns follow the window width (cover screen ~4, inner screen 7-9), tiles are packed with
 * [DeckGrid.pack] and positioned absolutely so a large 2x2 tile sits beside small ones. In edit mode tiles wiggle
 * and can be dragged; the new order is saved when the finger lifts.
 */
@Composable
fun DeckBoard(deck: DeckFeature.State, connected: Boolean, editing: Boolean, onEditing: (Boolean) -> Unit) {
    val ctx = LocalContext.current
    val density = LocalDensity.current
    val layout by DeckStore.layout.collectAsStateWithLifecycle()
    val resolved = remember(layout, deck.config) { DeckResolve.resolve(layout, deck.config) }

    BoxWithConstraints(Modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        val cols = DeckGrid.columnsFor(maxWidth.value)
        val gap = 12.dp
        val cell = (maxWidth - gap * (cols - 1)) / cols
        val cellPx = with(density) { cell.toPx() }
        val gapPx = with(density) { gap.toPx() }

        var order by remember { mutableStateOf<List<String>?>(null) }     // tile keys while dragging
        var dragKey by remember { mutableStateOf<String?>(null) }
        var dragPos by remember { mutableStateOf(Offset.Zero) }
        var lastTarget by remember { mutableStateOf<String?>(null) }

        val tiles = order?.let { o -> o.mapNotNull { k -> resolved.firstOrNull { it.tile.key == k } } } ?: resolved
        val cells = DeckGrid.pack(tiles.map { it.tile.size }, cols)
        val rows = DeckGrid.rows(cells)
        fun origin(c: DeckGrid.Cell) = Offset(c.col * (cellPx + gapPx), c.row * (cellPx + gapPx))
        fun rect(c: DeckGrid.Cell) = Rect(origin(c), androidx.compose.ui.geometry.Size(c.w * cellPx + (c.w - 1) * gapPx, c.h * cellPx + (c.h - 1) * gapPx))

        val curTiles by rememberUpdatedState(tiles)
        val curCells by rememberUpdatedState(cells)

        fun dragStart(k: String) {
            val i = curTiles.indexOfFirst { it.tile.key == k }
            if (i < 0) return
            order = curTiles.map { it.tile.key }
            dragKey = k
            lastTarget = null
            dragPos = origin(curCells[i])
        }

        fun dragBy(k: String, d: Offset) {
            if (dragKey != k) return
            dragPos += d
            val keys = curTiles.map { it.tile.key }
            val from = keys.indexOf(k)
            if (from < 0) return
            val c = curCells[from]
            val center = dragPos + Offset((c.w * cellPx) / 2f, (c.h * cellPx) / 2f)
            val to = curCells.indices.firstOrNull { it != from && rect(curCells[it]).contains(center) } ?: run { lastTarget = null; return }
            if (keys[to] == lastTarget) return
            lastTarget = keys[to]
            order = keys.toMutableList().apply { add(to, removeAt(from)) }
        }

        fun dragEnd() {
            val o = order
            dragKey = null
            order = null
            if (o != null) DeckStore.update(ctx) { DeckLayouts.reorder(it, o) }
        }

        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState())
            .pointerInput(editing) { if (editing) detectTapGestures { onEditing(false) } }) {
            Spacer(Modifier.height(8.dp))
            if (tiles.isEmpty()) Text("Long-press or tap the pencil, then + to add tiles.", color = DeckColors.dim, fontSize = 15.sp,
                modifier = Modifier.padding(24.dp).align(Alignment.CenterHorizontally))
            Box(Modifier.fillMaxWidth().height(cell * rows + gap * (rows - 1).coerceAtLeast(0))) {
                tiles.forEachIndexed { i, rt ->
                    key(rt.tile.key) {
                        val c = cells[i]
                        val o = origin(c)
                        val target = IntOffset(o.x.roundToInt(), o.y.roundToInt())
                        val anim by animateIntOffsetAsState(target, label = "tile")
                        val dragging = dragKey == rt.tile.key
                        val pos = if (dragging) IntOffset(dragPos.x.roundToInt(), dragPos.y.roundToInt()) else anim
                        val w = cell * c.w + gap * (c.w - 1)
                        val h = cell * c.h + gap * (c.h - 1)
                        val k = rt.tile.key
                        val dragMod = Modifier.pointerInput(k, cellPx, cols) {
                            detectDragGestures(
                                onDragStart = { dragStart(k) },
                                onDrag = { change, amount -> change.consume(); dragBy(k, amount) },
                                onDragEnd = { dragEnd() },
                                onDragCancel = { dragEnd() },
                            )
                        }
                        DeckTileView(
                            rt = rt,
                            deck = deck,
                            connected = connected,
                            editing = editing,
                            phase = i,
                            modifier = Modifier.offset { pos }.size(w, h).zIndex(if (dragging) 1f else 0f),
                            dragModifier = dragMod,
                            onLongClick = { onEditing(true) },
                            onRemove = { DeckStore.update(ctx) { DeckLayouts.remove(it, k) } },
                            onResize = { DeckStore.update(ctx) { DeckLayouts.resize(it, k) } },
                        )
                    }
                }
            }
            Spacer(Modifier.height(24.dp))
        }
    }
}
