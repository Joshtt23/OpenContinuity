# Feature status

_Last reviewed: 2026-12-10._ Test devices: Galaxy Z Fold8 Ultra (SM-F976U1, Android 17, One UI 9.0), Galaxy Tab S9 FE (Android 16, One UI 8.5), Windows 11 PCs.

Labels: **Doc** documented · **Src** source-verified · **Emu** emulator tested · **SamHW** Samsung hardware tested · **Fold** working on the Fold · **Built** builds and passes unit/self-tests, hardware test pending · **Exp** experimental · **Blocked**.

## Phone setup as code

| Feature | Status | Notes |
|---|---|---|
| Toolchain bootstrap (SDK, adb, emulator, scrcpy, JADX), user scope, undoable | **Emu** | `scripts/bootstrap.ps1`; `rollback.ps1 -Bootstrap` undoes it |
| detect / backup / deploy (journaled) / verify / rollback / diff-settings | **Emu**, **SamHW** | Round trip: 14/14 verified, second run 0 changes, rollback restores every key, including deleting keys that did not exist before |
| Day-one profiles on the Fold (`android-base, ios-inspired, samsung-one-ui, foldable, privacy`) | **Fold** | verify 18/18 |
| Gesture navigation over ADB | **SamHW** | Samsung key alone only hides buttons; full recipe = gestural overlay + `navigation_mode=2` |
| Quick-settings tile order over ADB | **Blocked** | SystemUI reverts the write; set it in the panel editor |
| Third-party lock-screen widgets on One UI 9 | **Blocked** (Src) | AODService allowlist; see [research](../research/samsung-one-ui/lockscreen-widget-allowlist-2026-12-02.md) |
| iOS-inspired look (icons, gestures, wallpapers) | **Fold** | Partly manual (Good Lock). [Guide](ios-inspired-setup.md), `scripts/apply-look.ps1` |

## PC ↔ phone continuity (FoldLink + Companion)

Protocol: [docs/protocol/foldlink.md](protocol/foldlink.md). Design: [ADR-0006](decisions/0006-fold-pc-companion.md).

| Feature | Status | Notes |
|---|---|---|
| QR pairing, TLS with a pinned certificate | **Fold** | |
| Phone battery and charging in the PC tray / panel | **Fold** | Signal strength not yet |
| Ring the phone from the PC | **Fold** | Tray menu or `FoldLink.exe --ring` |
| Control Deck on the Fold's inner screen | **Fold** | PC-side catalogue of buttons |
| Mac-style control panel on the tray icon | **Built** | `FoldLink.exe --panel-selftest` |
| Photo backup to `Pictures\Fold` every 15 min; screenshots appear on the PC | **Fold** | PC only (Link to Windows folder) |
| Import from Fold (right-click): photo library, file browser, Take Photo | **Fold** | `desktop/import-from-fold` |
| Full-quality Take Photo with preview on both screens | **Built** | |
| Phone as a PC webcam (Windows virtual camera) | **Built** | Virtual camera registers; app test pending |
| Universal media remote, both directions | **Built** | |
| Handoff-style "Continue on PC / Fold" | **Built** | |
| Send to Fold from the PC right-click menu | **Built** | |
| Desk mode (phone quiet at the PC, loud when away) | **Built** | Off until enabled on the phone |
| Phone as a second display (Apollo + Artemis, sized virtual monitor) | **Built** / **Exp** | Background start of Artemis on the phone is experimental |
| Unlock the PC from the phone | Not started | Needs a security review first |
| Microsoft Cross-Device Resume | **Blocked** | Never fired on One UI 9 + Windows 11 in testing |
| Windows Hello from the phone | **Blocked** | Needs IR camera or fingerprint hardware |

## Mac-style desktop (WacOS)

WacOS itself runs from the official release or from `scripts/build-wacos.ps1`. The integrations below were built as **local, personal modifications** of WacOS. Its license forbids redistributing them, so their code is **not** in this repo; only the design notes in [`research/continuity/`](../research/continuity/) are. See [ADR-0005](decisions/0005-wacos-reference-submodule.md).

| Feature | Status (local build) |
|---|---|
| Phone calls ring in the island (answer/decline); texts as notifications with reply; shared live activities | **Built** |
| Spotify device picker in Control Center and the island | Working on the PC |
| Weather from Windows location; Google Calendar and Stocks widgets | Working on the PC / **Built** |
| Stage Manager per display; Dock follows the mouse across monitors; multi-monitor placement | **Built** |

## Android prototypes

| App | Status | Notes |
|---|---|---|
| `apps/telecom-prototype`: managed ConnectionService | **Emu**, **SamHW** | Samsung Phone renders a third-party managed call, including video (VideoProvider) |
| `apps/stripe-mrr-widget` | **SamHW** | Home widget works; the lock-screen variant is blocked on One UI 9 |
| `apps/wow-forever` (submodule) | Builds (Exp) | Foldable "laptop mode" research; not yet run on the Fold |

## Apple interoperability

See [docs/apple-bridge/CAPABILITY_MATRIX.md](apple-bridge/CAPABILITY_MATRIX.md). Summary: Apple ID (email) iMessage through a BlueBubbles Mac reached E5 in one session. Phone-number iMessage needs a relay iPhone or an unproven relay-less method. Native iMessage inside Google Messages is **Blocked** on unrooted hardware ([ADR-0003](decisions/0003-native-messages-blocked.md)).
