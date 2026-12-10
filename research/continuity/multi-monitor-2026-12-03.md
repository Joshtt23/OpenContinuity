# WacOS on several monitors: audit and fixes (2026-12-03)

Owner's request: "ensuring everything works across multiple monitors and setups but most importantly my setup, like Control Center right now you can click on any screen but it always opens on main, so just overall making sure everything isn't designed only for one screen."

**Where the code is:** WacOS branch `sec/multi-monitor` in `cg-work\multi-monitor\wacos` (local only, never pushed). It is based on `local/fold` @ `e9b9f57` and has 9 commits, `dff7d30..74e30e0`.

**The owner's layout,** used as the test fixture:

| Display | Size | Position | Notes |
|---|---|---|---|
| DISPLAY2 | 3440×1440 | (0,0) | Primary |
| DISPLAY1 | 1920×1080 | (714,-1080) | Above the primary |
| DISPLAY3 | 1440×2560 | (-1440,-1111) | Portrait, on the left |
| DISPLAY4 | 1440×2560 | (3440,-1109) | Portrait, on the right |

A menu bar is drawn on every monitor (`barra_todos_monitores`, default 1).

**Mac reference:**
- Anything opened from a display's menu bar opens on that display, under the clicked item.
- Hotkey panels and new windows open on the active display.
- Alerts open on their parent window's display.
- The notch and island stay on one display.

## Design
- **`shell/src/telas.rs` (new):** one place that decides "which monitor".
  - Pure geometry helpers: `indice_do_ponto`, `indice_mais_proximo`, `encaixar`, `sob_o_icone`, `a_direita`, `centralizar` and `nome_curto`. They are unit-tested on the exact layout above, including negative coordinates, portrait monitors and points in the gaps between monitors.
  - Win32 wrappers: `do_ponto`, `do_ponteiro`, `da_janela`, `principal`, `todos`, `nome`/`por_nome` (a device name such as `\\.\DISPLAY3` or `DISPLAY3`), `escala` (monitor DPI), `area_livre` (the work area minus WacOS's own bar and Dock), and `topo_dos_paineis` (below that monitor's own bar, if it has one).
  - `ativo()` is the Mac's "active display": the monitor of the foreground app window, else the monitor of the pointer.
  - **Invocation origin.**
    - `menubar::click` calls `marcar_origem(monitor of the clicked bar, clicked item's screen rect)` before it dispatches. A hot corner and Force Quit do the same.
    - Panels call `de_invocacao()`, which returns the origin if there is one, else `ativo()`. App launches use `para_abrir()`, which returns the origin, else the pointer's monitor (a Dock icon is under the pointer).
    - The origin is cleared when the click handler returns (a `LimpaOrigem` guard; menus are modal, so whatever the click opened is already open). It also expires after 1.5 s as a safety net.
  - `levar(hwnd, hm)` moves a hidden window onto the target monitor *before* its size is computed. The process is per-monitor-DPI-v2, so `GetDpiForWindow`/`ui::scale` then return that monitor's DPI. Before this, panels on a monitor with a different scale were sized with the previous monitor's DPI.
- **`comum/src/telainicial.rs` (new), for apps.**
  - `shell::abrir` puts `WACOS_TELA=<device>|<tick>` into its own environment just before `ShellExecuteEx`, so the child process inherits it.
  - `telainicial::monitor()` reads the value once and removes it. The value counts only if it is under 10 s old, and the app uses it only during its first 3 s. Otherwise the app uses the pointer's monitor.
  - Also provides `escala` (monitor DPI), `encaixar` and `encaixar_salvo`. `encaixar_salvo` pulls saved window placements back inside a monitor, in workspace coordinates.
  - Non-WacOS apps ignore the variable.

## Checklist

**Status labels:** **B+UT** means it builds and the unit tests pass. **SV** means source-verified. **HW** means it needs the integrator's on-screen test.

### Opened from the menu bar or a hotkey

| Surface | Before | After | Status |
|---|---|---|---|
| **Control Center** (`central.rs`) | Always at the primary's right edge, at the primary's DPI | On the monitor whose bar was clicked, right-aligned under that bar (or centred under the clicked item if it is further left), at that monitor's DPI. Already open on another monitor: one click moves it (the Mac does the same). The brightness slider sets the DDC brightness of the CC's monitor; keys and the island still set the primary's | B+UT, SV, HW |
| CC "Edit controls" gallery and Tahoe veil | Gallery used the old DPI; veil used `MONITOR_DEFAULTTOPRIMARY` and scaled the bar height twice | Gallery uses CC's monitor and DPI; veil uses CC's monitor and that monitor's bar height | B, SV, HW |
| **Notification Center** (clock click, hot corner) | Primary | The clicked clock's monitor. The height uses that monitor's work area (its Dock) and the size its DPI | B, HW |
| Notification banners | Primary | The active display (foreground app's, else the pointer's). They stay there while the stack is visible. `notificacoes_tela=principal` in `ajustes.txt` restores primary-only | B, HW |
| **Spotlight** (bar icon, Cmd+Space, hot corner) | Pointer's monitor, but sized with the old DPI | Clicked bar's monitor, else the active display. Moved first so the size uses the right DPI. The Leopard layout uses that monitor's bar height | B, HW |
| **Siri** | Took Spotlight's place but the old DPI | Same place; moved first so the size uses the right DPI | B, HW |
| **Launchpad** | Primary only | The hot corner's or active display, full screen there, including portrait monitors (the backdrop cache is keyed by size). The icon cache is sized by the largest short side of any monitor, so it does not grow to 256 px because of the portrait monitors | B, HW |
| **Mission Control** | Primary, showing only the primary's windows | The hot corner's or active display, showing that display's windows. **Gap:** the Mac shows every display at once; here it is one display per invocation | B, HW |
| Leopard Spaces (Win+F8), Time Machine travel | Primary | The display asked from | B |
| **Sound menu** (bar icon) | Placed on the clicked bar but sized at the primary bar's DPI | The clicked bar's monitor and DPI | B, HW |
| Volume HUD (keys) | Under the primary bar's sound icon | Under the active display's own sound icon, at its DPI | B, HW |
| Menu bar menus (Apple, app, Wi-Fi, Bluetooth, battery, input, clock right-click) and tray icons | Already per bar (`show_at` uses the clicked bar; tray gets the screen point) | Unchanged (verified) | SV |
| About This PC, What's New | Pointer's monitor at the old DPI | Clicked bar's monitor, at its DPI | B |
| **Hot corners** (`cantos.rs`) | Already on every monitor's corners, but the panel opened on the primary | The panel opens on the corner's monitor | B, HW |
| Dashboard, app switcher (`seletor.rs`) | Pointer's monitor | Unchanged (Mac-like) | SV |

### Island, alerts, Quick Look and apps

| Surface | Before | After | Status |
|---|---|---|---|
| **Dynamic Island** and its expanded views | Primary, sized at the primary bar's DPI. The expanded views are drawn in the same window | Still the primary (the Mac notch is on one display), now at that monitor's DPI. New optional setting `ilha_monitor=DISPLAY1` (or another device name) in `ajustes.txt` moves the island, its drag strip and its fullscreen check | B, HW |
| **Alerts** (`alertas.rs`, which replaces the Mac-style dialogs) | Centred on the parent; sized at whatever DPI the window had last | Centred on the parent's monitor, sized at that monitor's DPI and kept inside its free area. Shell confirmations (Empty Trash, Shut Down…) go to the display asked from instead of always the pointer's | B, HW |
| Open/Save (DialogoMac launches the Finder `--escolher --pai`) | The pointer's monitor's DPI and work area, no clamp | The owner window's monitor and DPI, clamped. A saved size is reused only on that monitor | B, HW |
| **Quick Look** | Sized from the pointer's monitor even while open elsewhere; decode cap from the primary | On open: the active display (the Finder window that asked); while open: its own monitor; moved first so the DPI is right. The decode cap uses the biggest side of any monitor | B, HW |
| **Force Quit** (Option-Command-Esc) | Pointer's monitor, system DPI | The active display (the foreground app's) | B, HW |
| **Screenshot** (toolbar, default selection) | Primary | The display asked from, else the pointer's | B, HW |
| **Apps launched by the Shell** through the shared `app2d::create_main` (Force Quit, TextEdit, Calendar, Weather, Contacts, Photos, Reminders, Music, Clock, Time Machine) | Pointer's monitor at the **system** DPI | The display asked from (clicked bar or hot corner), else the pointer's, at that monitor's DPI. Saved windows are pulled back inside a monitor if they hang off it | B+UT, HW |
| Finder, Settings, Terminal, Preview, Calculator, QuickTime | Finder, Terminal, Preview and Calculator used the pointer; **Settings used the primary only** (`SPI_GETWORKAREA` + system DPI); QuickTime used system DPI | All use the display asked from at its DPI. Finder moves a remembered position on another display to the same place on this one (clamped). Settings restores its saved place only on the same display | B, HW |
| **Desktop widgets** (`widgets.rs`) | One grid, primary only | Each monitor has its own grid. Dragging a widget onto another monitor snaps it to that grid. Saved as `g:rc,row@\\.\DISPLAYn`; the old `g:rc,row` form still means the primary. A monitor that is unplugged falls back to the primary | B, HW |
| Wallpaper and desktop windows (`mesa.rs`) | Already one desktop window per monitor; desktop icons on the primary (Mac-like) | Unchanged | SV |

**Out of scope:**
- The Dock (follow-the-mouse) and Stage Manager belong to the `desktop-wm` section.
- The menu bar's fullscreen sticky edge was already done (`e9b9f57`).

## How this was verified
- **Unit tests.**
  - `cargo test -p wacos-shell telas`: 7 tests on the owner's exact layout. They cover the point→monitor lookup at every edge, nearest monitor for points in the gaps, clamping on a negative-x portrait monitor, the under-icon and right-aligned panel placement on each of the 4 monitors, centring, and device-name normalisation.
  - `cargo test -p wacos-comum telainicial`: 2 tests. One for the `WACOS_TELA` freshness window, including tick wrap-around. One for clamping a saved window onto the left portrait monitor.
- **Builds.** `cargo build --workspace --exclude wacos-ferramentas --exclude wacos-gancho-teste` succeeds. There are no new warnings; the only remaining unused-import warning was already there in the Finder.
- **Independent review** by a subagent given the spec and the diff, not our conclusions.
  - No blocking issues.
  - 9 should-fix items, all fixed in `74e30e0`. The origin leaking into unrelated opens, panels dropping by a bar height on monitors with no bar, the brightness write going to the wrong monitor after close, a widget jumping on drop, the Finder remap landing on the wrong display, `WACOS_TELA` inherited by later windows and grandchildren, the workspace-coordinate offset in saved windows, `ilha_monitor` short names, and the Launchpad icon cache size.
  - No on-screen test was run; the owner's PC was not touched.

## Integrator on-screen test steps
Build with `scripts\wacos-dev.ps1` from the merged tree. Then:

1. **Control Center.**
   - Click the CC icon on DISPLAY1's bar. Expected: CC under DISPLAY1's bar at its right end, crisp at DISPLAY1's scale.
   - Repeat on DISPLAY3, DISPLAY4 and DISPLAY2.
   - With CC open on DISPLAY2, click CC on DISPLAY3. Expected: it moves to DISPLAY3 in one click. Click CC on DISPLAY3 again: it closes.
   - With CC on a DDC-capable secondary monitor, move the brightness slider. Expected: that monitor changes, not the primary.
   - Edit controls: the gallery opens beside CC on the same monitor.
2. **Notification Center.** Click the clock on each bar. Expected: the column hangs from that bar on that monitor, as tall as that monitor's free area.
3. **Banners.** Focus an app on DISPLAY4 and trigger a notification (send yourself a toast). Expected: the banner is at DISPLAY4's top right. Then set `notificacoes_tela=principal` and expect the primary.
4. **Spotlight and Siri.**
   - Click the magnifier on DISPLAY1. Expected: Spotlight is centred on DISPLAY1.
   - With an app focused on DISPLAY3, press the Spotlight hotkey. Expected: DISPLAY3.
   - Siri from DISPLAY4's bar: on DISPLAY4.
5. **Hot corners.** Set top-left to Launchpad and bottom-right to Mission Control in Settings. Trigger each on DISPLAY3 and DISPLAY4. Expected: Launchpad full screen on that portrait monitor, Mission Control showing that monitor's windows.
6. **Sound.**
   - Click the speaker on DISPLAY1. Expected: the menu is under it at DISPLAY1's scale.
   - Focus an app on DISPLAY4 and press a volume key. Expected: the HUD is under DISPLAY4's speaker (Tahoe style).
7. **Apple menu on DISPLAY3: About This PC.** Expected: on DISPLAY3. Shut Down…: the confirmation alert is on DISPLAY3.
8. **Apps.**
   - From DISPLAY4's bar or a hot corner, open System Settings (e.g. CC > a module's settings link). Expected: on DISPLAY4.
   - With an app focused on DISPLAY1, press Force Quit. Expected: on DISPLAY1.
   - Open Finder from DISPLAY3's Apple menu. Expected: on DISPLAY3; if it was last on another display, it appears in the same relative place on DISPLAY3.
9. **Open/Save from an app on DISPLAY4** (e.g. Notepad > Open with DialogoMac active). Expected: the Finder sheet centred over Notepad on DISPLAY4.
10. **Quick Look.** Select a file in a Finder window on DISPLAY3 and press Space. Expected: on DISPLAY3, sized at its scale.
11. **Screenshot.** Open it from CC's Screenshot control on DISPLAY1. Expected: the toolbar on DISPLAY1.
12. **Widgets.** Drag the Weather widget from the primary onto DISPLAY3. Expected: it snaps to DISPLAY3's grid; after restarting WacOS it is still on DISPLAY3. Unplug or disable DISPLAY3: it returns to the primary.
13. **Island.** Expected: still at the top centre of DISPLAY2 and crisp. With `ilha_monitor=DISPLAY1` and a WacOS restart: on DISPLAY1.
14. **Mixed DPI** (if the owner's monitors differ in scale, or set DISPLAY1 to 125 % temporarily *with the owner's OK*). Repeat steps 1, 4 and 6 and check sizes and text sharpness.

## Known gaps
- **Mission Control** shows one display per invocation (the active one), not all displays at once as on the Mac.
- **Liquid Glass "real glass"** (refraction) is assembled from the primary only (`backdrop_rg.rs`). On other monitors, panels fall back to frosted glass, which is existing behaviour (issue #538). Making refraction multi-monitor is a larger GPU change.
- **Menu-bar text colour** adapts to the top of the primary's wallpaper on every bar.
- **Notification Center** has no one-click move between monitors (unlike CC): clicking the clock on another bar first closes it.
- **Siri in mixed DPI:** its vertical anchor comes from Spotlight's place computed at Spotlight's last DPI, so it can be a few pixels off.
- **Hotkey-launched apps** (and apps opened from a keyboard-opened Spotlight) use the pointer's display, not strictly the active display.
- **A resident Finder** that receives an "open" from a second instance uses the pointer's display.
- **Settings UI:** no switches were added for `ilha_monitor` or `notificacoes_tela`; they are `ajustes.txt` keys for now.
