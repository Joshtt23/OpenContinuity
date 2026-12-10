# FoldLink protocol (Companion on the Fold <-> FoldLink on the PC)

Design: ADR-0006. One TLS WebSocket (`wss://<pc>:47821/link`), PC certificate pinned by SHA-256 from the pairing QR code.

## Frames
- Text frames: one JSON object, `{"t": "<type>", ...}`, max 1 MB.
- Binary frames: max 64 MB. Announce them with a JSON message first (e.g. `{"t":"camera.photo","sid":..,"bytes":..}`), then send the bytes.
  A binary frame goes to every feature's `onBinary`/`OnBinary`; the feature that announced it claims it (the binary right
  after the header belongs to it: FoldLink delivers messages and binaries in order on its UI thread).

## Core (LinkService / LinkServer)
| type | direction | fields |
|---|---|---|
| hello | phone→PC | device, key \| token |
| welcome | PC→phone | pc, key? (only on first pairing) |
| denied | PC→phone | (then close 1008) |
| status | phone→PC | battery (0-100), charging |

## Features (one file each: `apps/companion/.../<Name>Feature.kt` listed in `Features.all`; `desktop/foldlink/FoldLink/<Name>Feature.cs` listed in `Features.All`)
| prefix | owner | messages |
|---|---|---|
| ring | core | ring, ring.stop (PC→phone); ring.state{on} (phone→PC) |
| deck | DeckFeature (Control Deck, #13) | phone→PC: deck.open, deck.close, deck.media{action}, deck.volume{level?,mute?,step?}, deck.wacos{action,clip?,display?}, deck.run{id}, deck.url{url http/https}, deck.keys{combo}, deck.mouse{dx,dy}, deck.click{button,action,count?}, deck.scroll{dx,dy}, deck.text{s}, deck.key{key,mods?}. PC→phone: deck.config{items[{id,name,kind,icon?}],allowInput,monitors[],wacos}, deck.media.state{has,title,artist,app,playing,canPrev,canNext,art?}, deck.volume.state{level,mute}, deck.error{for,text}, deck.notice{text}. The PC runs only catalogue items from its own `deck.json` (by id); see `research/continuity/inner-screen-2026-12-03.md` |
| desk | DeskFeature (#6 Desk mode) | desk.state{present, why: active\|locked\|idle} (PC→phone; on connect, on every change, heartbeat every 60 s; phone undoes quiet after 3 min without one); desk.phone{enabled, quiet, mode: dnd\|vibrate} (phone→PC; after every desk decision and on connect) |
| media | MediaFeature (#11 Universal remote) | media.fold.get, media.fold.cmd{action}, media.fold.vol{level \| delta}, media.pc.state{…} (PC→phone); media.fold.state{…}, media.pc.get, media.pc.cmd{action}, media.pc.vol{level \| delta \| mute} (phone→PC). Details below. |
| file | SendToFold (#15) both sides; shared engine `FileTransfer.kt` / `FileTransfer.cs` | sender→receiver: file.offer{id (32 hex), name, size, mime, purpose "send"\|"handoff", count?, index?}, file.done{id, sha256 hex}; receiver→sender: file.accept{id}, file.reject{id, why}, file.ack{id, received} (at least every 4 MiB), file.saved{id, ok, why?}; either: file.cancel{id}. Chunks are binary frames (below). |
| handoff | Handoff (H) | handoff.url{url (http/https only), title?} both ways; handoff.text{text ≤ 512 KB} phone→PC (PC clipboard) |
| camera | CameraFeature | camera.open{sid,mode,facing,w?,h?}, camera.shoot{sid}, camera.flip{sid}, camera.close{sid} (PC→phone); camera.state{sid,state,facing?,why?}, camera.frame{sid,seq,rot,mirror,w,h,bytes}+binary, camera.photo{sid,bytes,name,parts}+parts binaries, camera.shot{sid,ok:false,why} (phone→PC). See below. |
| call | CallFeature | call.incoming, call.active, call.ended, call.result (phone→PC); call.answer, call.decline (PC→phone). PC: forwarded to WacOS over the pipe (below); tray balloon for a ringing / missed call when no WacOS client is connected |
| sms | SmsFeature | sms.message, sms.cleared, sms.result (phone→PC); sms.reply, sms.read (PC→phone). PC: pipe |
| activity | ActivityFeature | activity.update, activity.end, activity.pc.action (phone→PC); activity.pc.update, activity.pc.end (PC→phone). PC: pipe |
| display | DisplayFeature (Fold Display) | display.start{hostUuid, hostName?, appUuid?, appName?}, display.cancel{} (PC→phone); display.state{state: starting\|needs_tap\|failed, why} (phone→PC). See below. |

### File transfer frames (`file.`)
Binary frame = `"CGF1"` (4 ASCII bytes) + transfer id (16 raw bytes, the hex `id` of file.offer) + offset (int64 big-endian)
+ payload (≤ 1 MiB). Offsets must be contiguous from 0; a gap, overlap or overrun cancels the transfer. Only frames with
this magic and a known id are claimed (other features ignore them).
- Flow control: the sender keeps ≤ 8 MiB sent-but-unacknowledged (OkHttp's queue fails above 16 MiB; Kestrel's send awaits).
- End: after the last chunk the sender sends file.done with the SHA-256 of what it sent; the receiver checks size and hash,
  then makes the file visible and replies file.saved{ok:true}, else deletes it and replies {ok:false, why}.
- file.cancel{id} from either side; link loss aborts every transfer and deletes partial data (PC `Downloads\<name>.part`,
  phone MediaStore row with IS_PENDING=1). Receivers also abort a transfer idle for 2 minutes.
- Limits: 16 GB per file, ≤ 4 concurrent incoming, refuse if free space < size + 512 MB. Names are sanitised (last path
  segment only, no reserved/invalid characters, no trailing dots) and made unique (`name (2).ext`). Nothing is opened
  automatically; PC files get a Mark of the Web (Zone.Identifier, ZoneId=3).
- Batches: files go one at a time; count/index let the receiver show one summary for the batch.

Add a row per feature prefix (camera., media., desk., call., sms., activity., deck., ...).

## PC local interfaces (Send to Fold)
- `FoldLink.exe --send <path>...`: a second instance forwards the paths (UTF-8, one per line) over the named pipe
  `\\.\pipe\CustomGalaxy.FoldLink.Send` (DACL: current user only, NETWORK denied) and exits; the running FoldLink batches
  paths arriving within 700 ms into one job. Registered for files by `desktop/foldlink/install-send-to-fold.ps1`.

### media. (item #11 Universal remote)
| type | direction | fields / meaning |
|---|---|---|
| media.fold.get | PC→phone | ask for a full media.fold.state (the tray sends it when "Fold Media" opens) |
| media.fold.cmd | PC→phone | action: `toggle` \| `play` \| `pause` \| `next` \| `prev` (other values ignored) |
| media.fold.vol | PC→phone | `level` 0-100 (STREAM_MUSIC, mapped onto the stream's steps) or `delta` (-100..100, a non-zero delta moves at least one step) |
| media.fold.state | phone→PC | access (notification access granted), active, app (label), title, artist, album, playing, position_ms, duration_ms, vol 0-100, art? |
| media.pc.get | phone→PC | ask for a full media.pc.state (the PC Media panel sends it when it opens) |
| media.pc.cmd | phone→PC | action as above; applied to the GSMTC current session (no session: the matching media key) |
| media.pc.vol | phone→PC | `level` 0-100 \| `delta` \| `mute` bool: default playback device master volume (Core Audio) |
| media.pc.state | PC→phone | active, app, title, artist, album, playing, vol 0-100, muted, art? |

- `art`: base64 JPEG, at most 160 px on the long side. Absent = unchanged since the last state; `""` = no art. Receivers
  drop art that is not base64 or longer than 96 KiB of text; text fields are cut to 200 characters, control characters removed.
- States are sent on connect, on `*.get`, and on change: the phone coalesces changes over 300 ms and does not resend
  for normal playback progress (only on a seek > 2.5 s); the PC coalesces over 250 ms and polls volume once a second
  while connected.
- The phone needs notification access for Companion (that grant is what lets an app read and control other apps'
  MediaSessions); without it media.fold.state has `access:false`, `active:false` and only the volume, and
  media.fold.cmd falls back to a media key event.

## camera.
The Fold's camera on the PC: Take Photo (FoldImport) and the "Fold Camera" webcam. One session at a time; `sid` is a
short random string chosen by the PC; a message with an unknown `sid` is ignored.

PC → phone
- `camera.open {sid, mode: "photo"|"webcam", facing: "back"|"front", w?, h?}`: webcam mode carries the stream size the
  PC app chose (default 1920x1080).
- `camera.shoot {sid}`, `camera.flip {sid}`, `camera.close {sid}`.

Phone → PC
- `camera.state {sid, state, facing?, why?, photo?}` (`photo` = "WxH" of the full-resolution capture, on `ready`); state: `opening` (why `look_at_fold`: the camera
  screen was started; for a photo session on a dark or locked Fold it turns the screen on and shows over the lock
  screen without unlocking; webcam sessions never do) | `ready` | `needs_tap` (a high-priority notification was posted;
  for photo sessions it also wakes a dark screen, never during a call; why `no_overlay` (no "Display over other apps"
  grant), `background` (the started screen wasn't shown - resumed with the screen on - within 2.5 s), `in_call` (a call
  is ringing or active; never auto-opened, no wake), `locked` / `screen_off` (webcam on a locked/dark Fold), `no_wake`
  (the screen had to be woken but Android allows neither a full-screen intent nor the TURN_SCREEN_ON wake lock),
  `notifications_off`; on a locked Fold `,locked` is appended, e.g. `no_overlay,locked`: tapping the notification then
  asks for an unlock first) | `paused` (why
  `hidden`: the camera screen went to the background, e.g. the Fold was folded to the cover screen; preview stops until
  `ready` again) | `denied` (no CAMERA permission; why `locked`: the permission prompt
  is never shown over the lock screen, unlock the Fold) | `error` (why `fg_denied`: the webcam session couldn't keep the
  camera in the background) | `closed`.
  `closed` why `locked_idle`: a photo session over the lock screen got no shot for 60 s (the screen is never kept on
  while locked).
  The Take Photo window shows: opening/look_at_fold "Look at your Fold", needs_tap "Tap the notification on your
  Fold" (locked: "Unlock your Fold and tap the notification"; in_call: "On a call - tap the notification on your
  Fold" / "On a call - unlock your Fold and tap the notification"), denied/locked "Unlock your Fold to allow camera
  access", paused "Paused - open the camera on your Fold" with Take
  Photo and Flip disabled until `ready`, denied "Allow camera access on the Fold". FoldLink logs every state with its why.
- `camera.frame {sid, seq, rot, mirror, w, h, bytes}` + one binary JPEG. Preview ~15 fps, long side ~1280, quality ~70;
  webcam mode 1920x1080-class up to 30 fps, quality ~85. `rot` = clockwise degrees the PC rotates the image to show it
  upright (CameraX rotationDegrees); `mirror` = flip horizontally *after* rotating (front camera).
- `camera.photo {sid, bytes, name, parts}` + exactly `parts` binary frames in order (each <= 4 MiB; OkHttp's per-send
  limit is 16 MiB), concatenated = the original full-resolution JPEG with EXIF (e.g. `IMG_20261203_141502.jpg`).
  `parts` absent = 1. Limits: `bytes` <= 256 MiB, 1 <= `parts` <= 64, total length == `bytes`; otherwise FoldLink
  discards the photo and tells the window `{"t":"shot","ok":false,"why":"bad_photo"}`. Other text messages (e.g.
  status) may arrive between the parts; the phone pauses preview while sending, and FoldLink ignores a `camera.frame`
  header that arrives mid-photo so it cannot take a part. FoldLink copies each part once into a buffer of `bytes`.
  Abort rule: a partly received photo is discarded, and no more binaries are claimed for it, when FoldLink receives
  for that sid a `camera.shot` (forwarded to the window as usual) or any `camera.state` (the window gets `bad_photo`),
  or a new `camera.photo` header (`bad_photo`), or the session ends or the link drops.
  Only a requested photo is accepted: FoldLink forwards one `camera.shoot` at a time and accepts a `camera.photo` for
  the current sid only while that shot is pending (cleared by the photo, `bad_photo` or `camera.shot`). An unsolicited
  photo is dropped (its parts are swallowed); a photo header for another sid is ignored. At most one photo is queued
  per window, and the window itself ignores a photo unless it pressed Take Photo and is not already saving.
- `camera.shot {sid, ok: false, why}` when a capture fails, or when the phone aborts a photo mid-send (e.g. why
  `link_busy`).

Rules: the phone drops preview frames while its send queue is over ~1.5 MB; the PC keeps only the newest frame per
consumer. `camera.close` from the PC, or `camera.state closed` from the phone, ends the session; so does a link
disconnect. Take Photo wins over the webcam: FoldLink closes a webcam session to open a photo one, and reopens the
webcam session when the photo window closes (if the webcam is still in use). A webcam session the user stopped on the
phone stays stopped until the media source reconnects. When the media source disconnects, FoldLink waits 3 s before
`camera.close` (apps reconnect when they change the media type).

### Take Photo pipe (FoldImport ↔ FoldLink)
`\\.\pipe\CustomGalaxy.FoldLink.Camera.<current user SID>`, FoldLink is the server. DACL `D:P(A;;GA;;;<user SID>)`
(current user only), `PIPE_REJECT_REMOTE_CLIENTS`, the first instance is created with `FILE_FLAG_FIRST_PIPE_INSTANCE` and
FoldLink always keeps a listening instance so the name cannot be taken (a client that connects and closes at once
only gets its instance replaced). FoldImport connects with a 400 ms timeout at impersonation level Identification and
checks that the server process (`GetNamedPipeServerProcessId` → process token) runs as the current user.

Framing both ways: `[1 byte kind 'J' | 'B'][int32 LE length][payload]`; JSON max 1 MB, binary max 64 MB (a preview
frame) or 256 MiB (the photo, always one 'B' frame). FoldImport never sends 'B'; FoldLink refuses one over 1 MiB.
- FoldImport → FoldLink: `{"t":"open","facing":"back"}`, `{"t":"shoot"}`, `{"t":"flip"}`, `{"t":"close"}`.
- FoldLink → FoldImport: `{"t":"state",state,facing?,why?,phone?,photo?}` (the camera.state values plus `offline`;
  the window shows `photo` as e.g. "50 MP"),
  `{"t":"frame",rot,mirror,w,h}` + B (JPEG, newest only), `{"t":"photo",name}` + B (the phone's bytes, unmodified),
  `{"t":"shot","ok":false,why}` (the phone's camera.shot, or `bad_photo` from FoldLink).
- Phone not connected → `{"t":"state","state":"offline"}` and FoldLink closes the pipe (FoldImport then uses Windows'
  connected camera, CameraForm). Pipe closed by FoldImport = `camera.close` to the phone; `camera.state closed` from
  the phone = `state closed` and FoldLink closes the pipe (FoldImport closes its window). A newer FoldImport window
  replaces an older one (`state closed`, why `replaced`).
- FoldImport writes the photo byte-for-byte into the right-clicked folder (unique name; staging + UAC for protected
  folders) and closes the window after a successful save, like macOS Continuity Camera. The phone's name is kept only
  if it is a `.jpg`/`.jpeg` of `[A-Za-z0-9 _.()-]` and not a device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9);
  otherwise `IMG_<yyyyMMdd_HHmmss>.jpg`. Preview frames over 64 megapixels are not decoded; the photo is never decoded.

### Webcam pipe (media source DLL ↔ FoldLink)
`\\.\pipe\CustomGalaxy.FoldLink.VCam.<user SID>` (per user, e.g. `...VCam.S-1-5-21-...`), FoldLink is the
server. Security descriptor `O:<user SID>D:P(A;;GA;;;SY)(A;;0x12019b;;;LS)(A;;GA;;;<user SID>)`: the owner is set
explicitly to the user (the source checks the pipe owner before sending its hello); the Frame Server hosts the source as
LocalService, which gets read/write but not FILE_CREATE_PIPE_INSTANCE (0x12019B, not GRGW = 0x12019F), so no
LocalService process can add server instances. `PIPE_REJECT_REMOTE_CLIENTS`, first instance as above.
- Which user: before `IMFVirtualCamera::Start` FoldLink
  1. sets the string attribute `{AC454080-D706-4551-AD52-99A40CF95A9B}` = the user SID on the virtual camera
     (`IMFAttributes::SetString`; failure = no camera, logged), and
  2. calls `AddRegistryEntry(L"FoldLinkUserSid", SubkeyPath = NULL (one constant, `VirtualCamera.SidEntrySubkey`),
     REG_SZ, UTF-16 SID incl. the terminating NUL, byte count)` (failure is only logged).
  The source finds the SID in this order: the attribute → the device-interface registry value → the user of the
  process that loaded it (if not a service) when the pipe's server image is FoldLink.exe → otherwise it shows the
  slate. It then connects to `...VCam.<SID>`, checks that the pipe owner is that SID and that the pipe's server process
  runs as that SID (`GetNamedPipeServerProcessId` → process token user), and only then sends its hello.
- FoldLink creates the virtual camera only after it owns the pipe name (first instance created). If the name is taken
  (squatter) or the pipe is lost later, the camera is removed and the tray item reads "Use Fold as Webcam
  (unavailable)"; FoldLink retries every 5 s and recreates the camera when it owns the name again.

All integers little-endian.
- Client hello, 16 bytes: `"FLVC"`, u32 version = 1, u32 width, u32 height (the media type the app chose; even,
  64..4096). FoldLink closes the pipe on anything else or on no hello within 5 s.
- Server frame: 32-byte header `"FLVF"`, u32 width, u32 height, u32 format (1 = NV12), u32 payloadBytes, u64 reserved
  (0), u32 flags (bit 0 = placeholder: no phone), then payloadBytes of NV12 (Y plane w*h, then interleaved UV w*h/2),
  width/height equal to the hello's. Sent whenever a new frame exists (no fixed rate); the first frame after the hello
  is a placeholder (dark slate) until the phone streams.
- FoldLink decodes each JPEG off the UI thread, rotates by `rot`, mirrors, letterboxes into width x height (black
  bars) and converts to NV12, BT.709 limited range. Only the newest JPEG is converted.
- The client connects in IMFMediaSource::Start, reads on a worker thread, keeps the latest frame, repeats it at its own
  30 fps clock, shows a slate with no pipe, reconnects every ~1 s while started, disconnects on Stop/Shutdown.
- The virtual camera ("Fold Camera", MFCreateVirtualCamera, session lifetime, current user, source CLSID
  `{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}`) exists while FoldLink runs, the DLL is registered and the tray item
  "Use Fold as Webcam" is on (`camera.json` in FoldLink's data folder).

Headless self-test: `tests/foldlink-camera` (test port on loopback, pipe names with a `.test-<random>` suffix, temp
data folder; never the live FoldLink).

## display. (Fold Display: the inner screen as a PC monitor)
PC: `DisplayFeature.cs` + `Apollo.cs`; phone: `DisplayFeature.kt` + `DisplayProtocol.kt`. Research and evidence:
`research/continuity/fold-display-toggle-2026-12-03.md`.
- `display.start {hostUuid, hostName?, appUuid?, appName?}` (PC→phone): open Artemis straight into that Apollo app.
  `hostUuid` is Apollo's `root.uniqueid` (sunshine_state.json), required, a UUID, passed **with its case unchanged**
  (Artemis compares it with `equals`). `appUuid` (apps.json `uuid` of "Desktop") or `appName` (at least one). Names:
  ≤ 100 characters, no control characters (the PC leaves out a host name that breaks this). Anything else ->
  `display.state failed bad_request`. The phone builds an explicit intent to
  `com.limelight.noir/com.limelight.ShortcutTrampoline` with string extras `UUID`, `Name`, `AppUUID`, `AppName`; the
  PC cannot choose the component or add extras.
- Phone rules: Artemis not installed (or its trampoline not exported) -> failed `not_installed`; a call ringing or
  active (`LaunchRules.inCall`, same check as the camera) -> failed `in_call`, nothing shown; locked or screen off ->
  notification "PC wants to use the Fold as a display" (the tap needs the unlock; Artemis is never shown over the lock
  screen) and `needs_tap` `locked`/`screen_off`; no "Display over other apps" -> notification, `needs_tap` `no_overlay`.
  The tap opens the companion's own non-exported `DisplayTapActivity`, which checks for a call again (`failed in_call`)
  and then starts Artemis (`starting tapped`). The notification times out after 85 s;
  otherwise the activity is started from the service and `starting` `launched` is sent. A start that throws ->
  notification, `needs_tap` `background`; notifications blocked -> why `notifications_off`.
- `display.cancel {}` (PC→phone): drop the tap notification (the toggle was turned off before the stream came up, or
  the stream came up without the tap).
- `display.state {state, why}` (phone→PC) as above. A blocked background start is silent on Android, so `starting`
  only means "asked"; the PC treats the stream as up when the virtual monitor is attached.
- PC "on" = the Virtual Display Driver monitor is attached to the desktop (Apollo's session hook
  `desktop/second-display/fold-display-mode.ps1` attaches it at session start and detaches it at the end). Starting /
  tap-needed time out after 90 s ("Didn't start", and `display.cancel` so a late tap does nothing).
- PC "off": Apollo's web API on `https://127.0.0.1:<port+1>` (default 47990), TLS pinned to the exact certificate in
  `C:\Program Files\Apollo\config\credentials\cacert.pem` (config key `cert`), and only while the port's listener
  is ApolloService's process or its child (listener table + service PID + parent PID; else nothing is sent,
  "Apollo not verified"); `POST /api/login`
  `{"username","password"}` -> cookie `auth`; `POST /api/apps/close` (Content-Type `application/json`) ->
  `{"status":true}`; a 401 logs in again once. Credentials: `%LOCALAPPDATA%\CustomGalaxy\secrets\apollo-web.bin`
  (DPAPI CurrentUser, `{"user":"...","password":"..."}`, `scripts\set-secret.ps1 apollo-web`), never logged.
  Apollo keeps one web session: this login signs a browser out of Apollo's web UI.

## Phone in WacOS: calls, texts, live activities (phone <-> PC)
All times are epoch ms in the **phone's** clock unless marked. The phone adds `now` (its epoch ms at send) to call and
activity messages so the PC can estimate the clock skew (`now - pc_time_at_receipt`).

phone -> PC
| type | fields |
|---|---|
| call.incoming | id, name?, number?, label? ("Mobile", "Suspected spam"), photo? (base64 JPEG, <=128 px, <=48 KB), emergency, waiting (call waiting), canAnswer, canDecline, now. Re-sent with the **same id** when more is known (name, photo): treat as an update |
| call.active | id, now (the ringing call was answered, on the phone or from the PC) |
| call.ended | id, missed, name?, number?, now. May be re-sent for the same id with name/number once the missed-call notification arrives |
| call.result | id, action ("answer" \| "decline"), ok, how? ("telecom" \| "notification"), reason? ("not-ringing": the phone is no longer ringing or the id is stale, "emergency", "no-permission", "no-decline-action", "failed") |
| sms.message | thread (opaque, made on the phone; not the notification key), app (label), pkg, title (conversation or sender), group, from, text (images -> "[Photo]"), ts, canReply, canMarkRead. Only new incoming messages, never our own |
| sms.cleared | thread (the notification went away: read or dismissed on the phone) |
| sms.result | thread, ref (the reply's ref; `""` for sms.read), action ("reply" \| "read"), ok, reason? ("no-reply-action", "no-read-action", "needs-phone", "empty", "failed") |
| activity.update | key (opaque), pkg, app, title, text?, short? (short critical text), category?, progress? + max?, indeterminate?, chrono? {base, countDown}, icon? (base64 PNG <=64 px, only on the first update of a key and when it changes), ongoing, promoted, now. At most 1/s per key, unchanged payloads dropped; countdowns are rendered locally from chrono |
| activity.end | key |
| activity.pc.action | key, action ("cancel" \| "dismissed"): the owner tapped Cancel on / swiped away the PC's Live Update on the phone |

PC -> phone
| type | fields |
|---|---|
| call.answer / call.decline | id (acted on only if it is the current ringing call) |
| sms.reply | thread, text (<= 2000 chars), ref (echoed in sms.result) |
| sms.read | thread, ref? |
| activity.pc.update | key, kind ("timer" \| "progress"), title, text?, endsAt? (running timer), remainingMs? (paused timer), paused?, progress? (0-100), indeterminate? |
| activity.pc.end | key |

Phone safety rules (Companion; FoldLink and WacOS rely on them, never work around them):
- **No outgoing-call events.** Only incoming calls are reported (IDLE -> OFFHOOK is never sent).
- **Emergency:** never auto-answer anything. If the number is an emergency number, `emergency:true` and `canDecline:false`;
  a call.decline for it is refused (`call.result ok:false`). WacOS must not show a Decline button when canDecline is false.
- **PendingIntents and notification keys never leave the phone.** `thread` and `key` are opaque ids made on the phone.
  Answer/Decline use TelecomManager; the notification's own answer/decline intent is a fallback only if it is a
  broadcast/service intent (never a background activity start).
- **Reply only through the messaging app's own notification reply action** (RemoteInput), and mark-as-read only through its
  own SEMANTIC_ACTION_MARK_AS_READ action. Never SmsManager, never another app or channel. If the action needs the phone
  unlocked/open, the result is `ok:false, reason:"needs-phone"`; nothing is retried over another route.
- **One-time codes:** texts arrive as the notification shows them; with sensitive-notification redaction on (Android 15+),
  OTP texts may arrive redacted. Nothing tries to work around that.

## PC -> WacOS (named pipe)
FoldLink is the only process that talks to the phone. WacOS (local build, `fone.rs`) gets phone events from FoldLink over a
local named pipe and sends actions back on the same pipe. Code: `desktop/foldlink/FoldLink/PipeHub.cs` (+ CallFeature,
SmsFeature, ActivityFeature, PhoneBridge). Self-test: `FoldLink.exe --pipe-selftest | Out-String; $LASTEXITCODE` (random
pipe name; exits before the single-instance mutex, tray and server).

### Pipe
- Name: `\\.\pipe\CustomGalaxy.FoldLink.Events`. Server: FoldLink. Several clients at once (max 16).
- Security descriptor: owner = current user; DACL protected (no inherited ACEs): **allow** current user
  ReadWrite | CreateNewInstance | Synchronize, **deny** NETWORK (S-1-5-2) FullControl. Nobody else is allowed.
- Squatting: the first instance is created with `PipeOptions.FirstPipeInstance` (FILE_FLAG_FIRST_PIPE_INSTANCE, present in
  .NET 8; verified by the self-test). If the name already exists (another process owns it), FoldLink logs
  "name already in use by another process, not serving" and runs without the pipe. A new listening instance is always
  created before a connected one is handed off, so the name is never free while FoldLink runs.
- FoldLink logs each client's process image (GetNamedPipeClientProcessId; log only, no decision is based on it).

### Framing
- UTF-8 JSON objects, one per line, `\n` terminated, no BOM, max 1 MB per line in both directions (a client that sends a
  longer line is disconnected). `\r\n` and a leading BOM from clients are tolerated.
- Non-ASCII text is sent as raw UTF-8; `"`, `\`, control characters and characters outside the BMP are `\u` escaped, so
  **emoji arrive as surrogate-pair escapes** (`🙂`): clients must decode `\u` escapes including surrogate pairs.
- Each client has its own bounded queue (256 lines, drop oldest) drained by its own writer: a slow or stuck client never
  blocks FoldLink or the other clients; it just loses its oldest lines.

### FoldLink -> WacOS
| type | fields | when |
|---|---|---|
| hello | v (1), phone (name \| null) | first line after connecting |
| (replay) | see below | right after hello |
| link | phone (name \| null) | the phone connected / disconnected |
| error | for (the action's type), reason ("phone-offline", "bad-request", "too-long") | answer to a WacOS action that was not sent |
| call.\*, sms.\*, activity.\* | as in the phone -> PC table above, **verbatim** | every phone message of these prefixes, including activity.pc.action and call.result / sms.result |

Replay (after hello, before anything live): the current call(s) (`call.incoming` with the latest info and photo while
ringing; `call.active` with the incoming call's name/number added once answered), every live `activity.update` (latest,
with its last icon re-attached), then the last 20 `sms.message` received in the last 30 minutes whose thread was not
cleared. Every replayed line carries `"replay":true` (live lines never do; `hello` doesn't): show replayed state
silently (no ring sound, no banner/card burst, no notification sound for the replayed texts). In replayed messages
`now` is moved forward by the time since FoldLink received them, so a skew estimate made from them stays right.

On phone disconnect (and when a new phone connection replaces an old one) FoldLink first emits `activity.end` for every
phone activity and `call.ended {id, missed:false, now?}` for every open call, clears its state, then sends `link`.

### WacOS -> FoldLink
Only these types are accepted and forwarded to the phone; anything else (including invalid JSON) is ignored silently. Only
the listed fields are passed on (others are dropped).

| type | fields passed on | required |
|---|---|---|
| call.answer, call.decline | id | id |
| sms.reply | thread, text, ref | thread, text (<= 2000 chars, else error "too-long") |
| sms.read | thread, ref | thread |
| activity.pc.update | key, kind, title, text, endsAt, remainingMs, paused, progress, indeterminate | key, kind |
| activity.pc.end | key | key |

- `endsAt` is in the PC's clock; FoldLink shifts it into the phone's clock (using the skew from the phone's last `now`)
  when the clocks differ by more than 2 s.
- If the phone is not connected (or the send fails) FoldLink answers that client only with
  `{"t":"error","for":"<type>","reason":"phone-offline"}`; for `sms.reply` it also sends
  `{"t":"sms.result","thread":..,"ref":..,"action":"reply","ok":false,"reason":"phone-offline"}`. A missing required field
  gives `error` with reason "bad-request" (plus sms.result for sms.reply); too long a reply gives "too-long" likewise.
- Length limits: `id`, `thread`, `key`, `ref` must be strings of <= 256 chars (longer -> `error` "too-long", non-string ->
  "bad-request"; for sms.reply plus `sms.result ok:false`). sms.reply `text` <= 2000 chars (longer -> "too-long").
  activity.pc.update `title` and `text` are display strings: longer than 256 chars they are **truncated** to 256, not refused.
- Results of forwarded actions come from the phone as `call.result` / `sms.result` (broadcast to every client).
- WacOS keys for its own Live Updates: "wacos.timer", "wacos.copy".

### Client behaviour (WacOS)
- Connect; when the pipe is absent, retry quietly every 2-5 s; log once per state change.
- Treat `hello` as a reset of phone calls and activities: any not in the replay that follows are gone.
- Never resend an action on another route; show the phone's result.
