# Fold inner screen as a PC companion (#13): Control Deck + second display (2026-12-03)

Labels: **Documented** / **Source-code verified** / **Builds+unit-tested** / **Needs hardware test** / **Blocked**.
Nothing in this section has run on the Fold or against the live desktop yet. Every on-screen behaviour is **Needs hardware test**.

## 1. Control Deck

### What it is
A full-screen "Control Deck" in Companion (Control Deck button on the main screen when paired), designed for the unfolded
8" inner display (2256x2504 / 2504x2256) and usable folded. Look: macOS Control Center / iPad (dark, translucent rounded
tiles). Two modes: **Deck** and **Trackpad**.
- Tiles: Now Playing (PC media via GSMTC, art, prev/play/next), Volume (default output, slider + mute), WacOS actions
  (Mission Control, Launchpad, Spotlight, Stage Manager, Show Desktop, Screenshot full/region/toolbar, Control Center,
  Notification Center), PC catalogue items (apps, folders, URLs, owner commands, key combos defined on the PC), phone-defined
  key combos and http(s) links.
- Layout: long-press or pencil -> edit (wiggle, drag to reorder, x to remove, resize small/wide/large, "+" sheet).
  Saved in app-private `filesDir/deck_layout.json` (atomic write). Adaptive columns: ~4 folded, ~7-8 unfolded; re-lays out
  live on fold/unfold without losing state.
- Trackpad: 1-finger relative move with a Mac-like acceleration curve (phone side), tap = click, two-finger tap = right click,
  two-finger drag = natural scroll, tap-then-drag = drag, Left/Right hold buttons, pointer-speed slider. Keyboard bar: live
  typing (deck.text, backspaces) or Send mode, Esc/Tab/Enter/arrows, sticky Ctrl/Alt/Shift/Win.

### Protocol
`deck.*` messages over the paired FoldLink link; full list in `docs/protocol/foldlink.md`. Files (one feature per side, plus helpers):
- PC: `desktop/foldlink/FoldLink/DeckFeature.cs`, `DeckInput.cs`, `DeckProtocol.cs`, `DeckCatalogue.cs`, `DeckWacOS.cs`,
  `DeckNative.cs`, `DeckMedia.cs`, `DeckVolume.cs`; self-test `desktop/foldlink/DeckSelfTest`.
- Phone: `apps/companion/.../DeckFeature.kt`, `.../deck/*.kt`; tests `app/src/test/.../deck/DeckModelTest.kt`.

### Security model
- Only the paired, authenticated, certificate-pinned link (Link.cs). Nothing new listens on the network.
- **The phone cannot make the PC run anything new.** Commands, apps, folders and PC-side key combos come only from the
  PC catalogue `%LOCALAPPDATA%\CustomGalaxy\FoldLink\deck.json` (owner edits it on the PC: tray > Control Deck > Edit
  Shortcuts...). The phone refers to items by id; deck.config never sends command lines or paths, and errors sent to the
  phone are generic (details only in foldlink.log).
- The phone may additionally send a fixed enum of WacOS actions, media/volume, http(s) links (re-parsed, any other scheme
  refused, incl. file:, ms-settings:, javascript:, shell:, search-ms:, UNC), and keyboard/mouse input.
- **Keyboard/mouse input is equivalent to a keyboard on the desk**: a compromised paired phone could type Win+R and a
  command. That is inherent to a trackpad/keyboard feature. Mitigations: pairing + pinned TLS; the tray toggle
  "Allow Fold to control mouse and keyboard" (deck.json `allowInput`, default true) turns all input off; typed text,
  keys and pointer moves are never logged (text length only).
- **UIPI (Documented, Windows):** FoldLink runs non-elevated (medium integrity), so `SendInput` cannot drive windows of
  elevated (admin) apps; Windows drops the input silently. The PC detects an elevated/higher-integrity foreground window
  best-effort and sends `deck.notice` once per window. Media, volume and WacOS actions (window messages to the
  non-elevated WacOS shell) are not affected.

### WacOS triggers (Source-code verified, WacOS `rust-teste/shell/src/principal.rs`)
Hotkeys come from one `WH_KEYBOARD_LL` hook (not RegisterHotKey) that accepts injected keys, but the deck uses window
messages to the shell's `ShellMensagens` window instead, because they don't depend on focus, rebinding, "Só Dock" mode or
the hook's health:
- `RegisterWindowMessage("ShellAbrirPainel")` wParam 1 Launchpad, 2 Mission Control, 7 Spotlight, 9 Control Center,
  10 Notification Center (handler ~1623-1652).
- `WM_APP+40` wParam 'D' Show Desktop; `WM_APP+41` wParam 3/4/5 screenshot full/region/toolbar, lParam 1 = clipboard
  (~2011-2018).
- Stage Manager ("Organizador Visual", `palco.rs`) has no hotkey or message: toggled via `WM_COPYDATA` 'SJST'
  `organizador=0|1` (~1738-1749) after reading the current value from `%APPDATA%\Shell\ajustes.txt`.
- If WacOS isn't running: Show Desktop falls back to Win+D, screenshot to Win+Shift+S, others return deck.error.

### Multi-monitor (owner's 4-monitor layout)
- Pointer: target = cursor + delta, clamped into the monitor nearest the target (so it crosses between adjacent monitors and
  never sticks in the gaps of the non-rectangular union, including negative coordinates), sent as absolute
  `MOUSEEVENTF_VIRTUALDESK` coordinates (no double acceleration). FoldLink is PerMonitorV2, so coordinates are physical.
  **Builds+unit-tested** against the owner's layout (D2 primary 3440x1440 @0,0; D1 1920x1080 @714,-1080; D3/D4 1440x2560
  @-1440,-1111 / 3440,-1109). **Needs hardware test** for pixel accuracy with mixed DPI.
- Panels: in upstream WacOS, Spotlight opens on the pointer's monitor (`spotlight.rs:3014`), but Launchpad
  (`launchpad.rs:1373`), Mission Control (`missioncontrol.rs:1659`), Control Center (`central.rs:1583`) and Notification
  Center (`notificacoes.rs:1695`) always opened on the primary. **Local WacOS change** (wacos `sec/inner-screen`): new
  `shell/src/monitor_cursor.rs`; Launchpad and Mission Control now open on the pointer's monitor (setting
  `paineis_no_monitor_do_cursor`, default 1; 0 = old behaviour). Mission Control then shows that monitor's windows (Mac
  per-display behaviour). Launchpad's scale also fits portrait monitors. Control Center / Notification Center left on the
  primary: they size from the primary's menu-bar metrics and DPI before moving, so a correct per-monitor version is more
  than a minimal hook in the shared `central.rs` (follow-up).
- The deck's `display` picker (shown when the PC reports more than one monitor) moves the pointer to that monitor's
  centre before a WacOS action, so the action lands on the chosen display.

### Verification
- PC: `dotnet build desktop/foldlink/FoldLink` 0 warnings; `dotnet run --project desktop/foldlink/DeckSelfTest` passes
  (combo parsing, owner-layout pointer math, VIRTUALDESK normalisation, catalogue validation, URL refusal, ajustes.txt
  parsing, text->INPUT, message validation, INPUT = 40 bytes on x64). No real input or window messages were sent.
- Phone: `gradlew assembleDebug` + `testDebugUnitTest` pass (layout round trip/defaults/catalogue merge, acceleration,
  combo/URL validation, message shapes).
- WacOS: workspace builds; panel change not run.
- Independent review: no blocking findings; should-fix items (stuck mouse button on disconnect, media subscription after
  close, oversized album art, paths in errors, allowInput rewrite hitting comments, live-typing desync) were being fixed
  when this was written (2026-12-03); check the later deck commits on this branch.

## 2. Inner screen as an extended Windows display (research + recommendation, nothing installed)
Full report: `inner-screen-second-display-2026-12-03.md`. Summary:
- **A true extended display needs a virtual display driver (IddCx, UMDF, admin install).** No documented user-mode API adds
  a monitor (Documented/Unverified as an absolute). Test-signing needs Secure Boot off: rejected.
- **Only no-driver path: Windows' in-box Miracast to a Miracast sink.** Samsung "Second Screen" is that sink, documented for
  Galaxy Tab S7-S12 / Tab A11+ / Z TriFold, **not listed for any Z Fold** (Community). Check on the Fold:
  Settings > Connected devices > Second screen. A third-party Miracast sink on a non-rooted phone isn't realistic.
  So there is no no-driver path we can prototype ourselves; a WGC window/region *mirror* would be possible without a
  driver but is not an extended display (phase (a) below if wanted).
- **Recommendation:** (1) check Second Screen on the Fold (zero install). (2) Else Apollo (GPLv3, bundles SudoVDA virtual
  display, NVENC) on the PC + Artemis/Moonlight on the Fold: free, ~10-20 ms LAN (Community), per-client virtual monitor at
  2504x2256. Needs **owner-approved admin install**, after vetting the download outside the repo and verifying the SudoVDA
  signature (`signtool verify /pa /v`), restore point first, firewall rules Private-profile only.
  (3) Fallbacks: spacedesk (free personal, single touch), SuperDisplay (paid, best S Pen pressure).
  (4) DIY FoldLink display only if Apollo falls short: VirtualDrivers VDD (MIT, SignPath-signed, named-pipe control) +
  Desktop Duplication + NVENC HEVC + MediaCodec `KEY_LOW_LATENCY` on a SurfaceView + InjectTouchInput / synthetic pen;
  ~30-60 ms over the TCP WebSocket, UDP/WebRTC to approach Moonlight. Weeks of work; ADR before any driver install.
