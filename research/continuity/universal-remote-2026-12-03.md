# Universal remote (item #11), 2026-12-03

Fold <-> PC media control over the FoldLink link. Protocol: `docs/protocol/foldlink.md` (`media.` rows).

## Design
- **Fold -> PC.** `MediaFeature.kt` + `MediaListener` (a NotificationListenerService). The owner grants notification
  access. That grant is what lets `MediaSessionManager.getActiveSessions(ComponentName)` return other apps' sessions.
  The feature picks the first playing session, or else index 0 (the documented priority order). It sends
  `media.fold.state` (art: JPEG up to 160 px) on connect, on `media.fold.get` and on change (300 ms coalescing; normal
  playback progress is not a change). The volume is STREAM_MUSIC. For a remote-playback session
  (`PLAYBACK_TYPE_REMOTE`, cast / Connect), it uses `MediaController.setVolumeTo` and the session's own volume.
  With no session or no access, commands fall back to `AudioManager.dispatchMediaKeyEvent`.
- **PC tray.** "Fold Media" submenu: now-playing line, app, an access hint, Play/Pause, Next, Previous and a volume
  slider (a TrackBar in a ToolStripControlHost). The slider is sized for the DPI of the monitor under the pointer and
  corrected after the menu is shown. The mouse wheel moves it only while the pointer is over it.
- **PC -> Fold.** `MediaFeature.cs`: GSMTC current session (metadata, thumbnail, Try*Async commands) plus the master
  volume/mute of the default render endpoint (hand-written Core Audio COM: IMMDeviceEnumerator -> IAudioEndpointVolume).
  Volume is polled once a second while connected. With no GSMTC session, phone commands do nothing: there are no
  injected media keys, because synthetic input would reset GetLastInputInfo, which desk mode uses for presence.
- **Phone surface.** A "PC media" notification on its own low-importance channel: MediaStyle **without a session token**
  (so it never takes the phone's media buttons or the player slot), with Prev / Play-Pause / Next / Vol- / Vol+. A
  dismissed notification stays dismissed until the next track. Tapping it opens the PC Media panel (Compose dialog
  activity). `MediaCard` holds the "Show PC media on this phone" toggle and the access grant button.

## How it was verified
| Claim | Label | How |
|---|---|---|
| MediaSession / listener / MediaStyle / AudioManager / PlaybackInfo APIs and constants | Source-code verified | `javap` on `platforms/android-37.0/android.jar` |
| Core Audio interface GUIDs and vtable order | Source-code verified | `endpointvolume.h`, `mmdeviceapi.h` (Windows SDK 10.0.22621) |
| GSMTC member names | Source-code verified | Microsoft.Windows.SDK.NET 10.0.19041.57 projection; compiles |
| Phone pure logic (session choice, volume mapping, change detection, JSON validation) | Builds + unit-tested | `MediaModelTest` (9 JVM tests) |
| PC JSON mapping, app-name mapping; reading GSMTC and volume on this PC | Builds + tested on the PC | `FoldLink.exe --selftest-media` (read-only: reads the live Spotify session, art and volume) |
| Everything on the Fold (access grant, sessions, notification rendering on One UI 9, panel, remote volume) | Needs hardware test | — |
| Tray submenu end to end, slider DPI on the 4-monitor setup | Needs hardware test | — |

## Gaps
- Phone volume changes are seen through a ContentObserver on `Settings.System`, filtered to `volume_*` keys. Those
  key names are not public API (community).
- Without restricted-settings approval, a sideloaded APK may not be able to get notification access on Android 13+
  (App info -> menu -> Allow restricted settings). Not checked on the Fold.
- The PC polls volume rather than using IAudioEndpointVolumeCallback. Position and seek are not shown on the PC.
- App labels fall back to the package name for players that aren't visible through the `<queries>`
  MediaBrowserService entry.
