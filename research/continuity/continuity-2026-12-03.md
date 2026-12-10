# Section "continuity": Universal remote, Handoff, Send to Fold, Desk mode (2026-12-03)

Owner-approved items #11, H, #15 and #6. The protocol is in `docs/protocol/foldlink.md` (`media.`, `handoff.`, `file.` + CGF1 binary frames, `desk.`).
Per-item notes:
- `universal-remote-2026-12-03.md`
- `handoff-options-2026-12-03.md` (also lists what else can hand off)
- `desk-mode-2026-12-03.md`

## Design (decided by the section manager)
- **One Feature file per item on each side.** Files and handoff share one transfer engine (`FileTransfer.kt` / `FileTransfer.cs`):
  - 1 MiB binary chunks tagged `CGF1` + id + offset;
  - at most 8 MiB unacknowledged (OkHttp's send queue fails above 16 MB);
  - SHA-256 check at the end; cancel and link loss clean up partial files.
- **PC windows** (toasts, progress, picker): FoldLink draws its own Mac-like panels on the monitor under the pointer, or the foreground window's monitor for the hotkey, sized for that monitor's DPI. It does not use balloon tips, because WacOS mirrors Windows toasts into its own banner.
- **No WacOS changes.** WacOS forwards tray clicks to FoldLink (`shell/src/tray.rs:458`), so FoldLink's own menu and submenus appear in the menu bar (Source-code verified). In WacOS Finder the flat "Send to Fold" verb is under Quick Actions or Shift+right-click (see wacos-baseline).
- **Universal remote:**
  - The PC's media shows on the phone as a MediaStyle notification **without** a session token, so the Fold's headset buttons are never taken over.
  - The PC no longer injects media keys, so the remote can't reset desk mode's idle timer.
- **Desk mode:**
  - Do Not Disturb uses an app-owned "At the desk" rule (AutomaticZenRule, the supported route on API 35+), which the system restores when it turns off.
  - Vibrate only switches Normal to Vibrate and gives up its claim if the owner touches the ringer.
  - It restores the previous mode when:
    - the PC reports away, or the link is lost;
    - no heartbeat arrives for 3 min (watchdog);
    - the phone boots, the app updates, or any process starts;
    - the app is opened.
- **Handoff safety:**
  - Only http/https links are accepted, in both directions.
  - The PC auto-opens at most 1 link per 3 s; later ones become a toast with an Open button. Any phone app can call the share target, which is an accepted risk.
  - Clipboard text from the phone is kept out of Clipboard History and cloud sync.
  - Received files get Mark of the Web and are never opened automatically.

## Verified (merge 52f39f4 on sec/continuity)
| What | How | Label |
|---|---|---|
| All Android APIs used (MediaSessionManager, NotificationListenerService, AutomaticZenRule, MediaStore IS_PENDING, SYSTEM_ALERT_WINDOW background start) | javap on the API 37 android.jar + developer.android.com | Documented / Source-code verified |
| Core Audio and UI Automation COM vtables | Windows SDK 22621 headers | Source-code verified |
| Phone logic (desk state machine, media model, transfer frames/window, share-text classifier) | JVM unit tests, all passing | Builds + unit-tested |
| PC engine: 320 MB loopback transfer, cancel, link loss, corruption, path traversal, file growth, Mark of the Web | `FoldLink.exe --selftest-transfer` 36/36 | Builds + unit-tested |
| Address-bar URL read (live, read-only, Edge) + URL normalization | `--selftest-handoff` 38/38 | Builds + tested on this PC |
| GSMTC session and volume read (live, read-only) | `--selftest-media` | Builds + tested on this PC |
| Lock and idle presence (live, read-only) | `--selftest-desk` | Builds + tested on this PC |
| Independent review | 2 reviewers; 0 blocking findings; all should-fix items fixed or declined with a reason | n/a |
| Everything on the Fold, look and DPI of the panels across the 4 monitors, verb in WacOS Finder | not yet run | Needs hardware test |

## Known gaps
- Presence counts only keyboard and mouse, so watching a video for 5 minutes counts as away.
- A force-stopped app can't restore until it runs again; the owner can turn "At the desk" off in Settings > Modes.
- Whether the owner's DND exceptions apply under "At the desk" on One UI 9: Experimental.
- Opening links directly from the background on One UI: Experimental. The heads-up notification is always posted as the fallback.
- Folders aren't sent. Explorer starts one FoldLink process per selected file (MultiSelectModel=Player).
- Reading the Chromium address bar is a heuristic (toolbar first, then the whole window).
- The phone's volume observer uses `Settings.System` `volume_*` keys (Community).
