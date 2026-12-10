# Fold Display toggle (2026-12-03)

Goal: one tile in FoldLink's control panel ("Fold Display") that turns the Fold's inner screen into a PC monitor and
back, without opening Artemis by hand. Builds on the second-display setup (Virtual Display Driver + Apollo 0.4.6 +
Artemis, `research/continuity/inner-screen-second-display-2026-12-03.md`).

Status: **Source-code verified** (Artemis v20.2.6, Apollo v0.4.6), PC side **tested headlessly** against a fake Apollo
API, phone rules **JVM tested**. **Not yet tried on the Fold** (Experimental until the owner runs the hardware steps below).

## Sources read (untrusted, not run; shallow clones outside the repo)
- Artemis: `ClassicOldSong/moonlight-android` tag `v20.2.6` (package `com.limelight.noir`).
- Apollo: `ClassicOldSong/Apollo` tag `v0.4.6` (master is 106 commits ahead; `confighttp.cpp` differs only by an include).
- Upstream Moonlight Android for comparison.

## Findings
### Starting a stream from another app (Artemis) — Source-code verified
- Package `com.limelight.noir` (release `applicationIdSuffix ".noir"`), classes stay `com.limelight.*`
  (`app/build.gradle` namespace). Target: `com.limelight.noir/com.limelight.ShortcutTrampoline`.
- `ShortcutTrampoline` is `exported="true"`, no permission; its only filter is VIEW of `*.art` files, so an explicit
  component intent is needed. `AppView` and `Game` are not exported (Game cannot be started directly).
- Extras (all **String**; `AppId` is read with `getStringExtra` then `parseInt`, an int extra is ignored):
  `UUID` host uniqueid, `Name` host name (used only if UUID is empty), `AppUUID`, `AppId`, `AppName`, `HDR` (boolean).
  `AppUUID` wins: it launches with `appid=-1&appuuid=<uuid>` and Apollo resolves the app by uuid. `AppName` alone
  needs Artemis's cached app list for that host.
- Behaviour: binds ComputerManagerService, looks the PC up by UUID (**must already be paired/stored** in Artemis,
  else "PC not found"), polls it (Wake-on-LAN if offline), launches when ONLINE and PAIRED; a *different* running app
  shows a quit dialog; the same app resumes. It shows a spinner meanwhile and **finishes in onStop**, so it has to stay
  in the foreground.
- Host UUID comparison is `String.equals` (case-sensitive): we pass Apollo's `uniqueid` with its case unchanged.
- Also exists: `art://launch?host_uuid=..&host_name=..&app_uuid=..&app_name=..` (handled by
  `preferences.AddComputerManually`, forwards to the trampoline). Not used: the explicit intent is narrower.
  Upstream Moonlight's trampoline has the same extras minus `AppUUID`.

### Host and app identity (Apollo) — Source-code verified, layout checked read-only on this PC
- `sunshine_state.json` → `root.uniqueid` (serverinfo `<uniqueid>`; Artemis stores it as the `UUID` column of
  `computers4.db`). Top-level `username`/`salt`/`password` (SHA-256 hash) are the web UI login; FoldLink never reads them.
- `apps.json` apps carry `uuid`; this PC's "Desktop" has one. Numeric app ids are a CRC32 of the name plus the image
  file's hash (fragile from outside), so FoldLink sends `appUuid` + `appName`, never `appId`.
- Host name: `sunshine_name` in sunshine.conf, else the computer name (only a fallback for Artemis).

### Ending the session (Apollo web API) — Source-code verified, fake-server tested
- Web UI on port `port + 1` (47990), HTTPS with the **GameStream certificate** `config/credentials/cacert.pem`
  (config key `cert`). FoldLink pins that exact certificate (byte-for-byte, constant-time compare); chain and host
  name checks are replaced by the pin, nothing else is accepted.
- **No HTTP Basic auth**: `POST /api/login` with JSON `{"username","password"}` returns `Set-Cookie: auth=...`
  (15-day cookie). **Apollo keeps a single web session**: FoldLink's login signs a browser out of the web UI and vice
  versa (FoldLink then logs in again once on a 401).
- `POST /api/apps/close` (Content-Type must be `application/json`, body ignored) terminates the running app, which ends
  the stream; returns `{"status":true}`. No CSRF/Origin check; the only gate is `origin_web_ui_allowed` (default lan).
- Alternatives seen: `POST /api/clients/disconnect {"uuid"}` (one client), `GET /api/clients/list` (`connected`),
  `GET /api/apps` (`current_app`). Not used for state (see below).
- Per-client permissions and `allow_client_commands` do not gate the web UI close.

## Decisions
- **State = the virtual monitor is attached** (EnumDisplayDevices every 2 s, no login). The session hook attaches it on
  stream start and detaches it on stream end, so it is exactly "the Fold is a monitor now". Polling the API was
  rejected: every poll would need the single web session and keep signing the owner's browser out. Side effect: if the
  monitor is attached some other way, the tile shows On; turning it off then asks Apollo to close (harmless).
- **Turning off goes through Apollo**, not the phone: ending the app is what triggers the hook's detach. Before the
  stream is up, Off just sends `display.cancel` (drops the phone's notification).
- **Phone launch rules** (reuse `CameraFeature.inCall`): never during a call (no notification either); a locked or dark
  phone gets a notification whose tap needs the unlock (Artemis is never shown over the lock screen); without "Display
  over other apps" a notification too. The tap goes to the companion's own `DisplayTapActivity` (not exported),
  which checks for a call again before starting Artemis (a call may start while the notification is up). The PC
  cannot pick the component or extras: only validated values; a malformed request is answered `failed bad_request`.
- **The pin alone is not enough on this PC** (found in review, checked read-only with icacls): Apollo's private key
  `C:\Program Files\Apollo\config\credentials\cakey.pem` inherits `BUILTIN\Users:(RX)` and `ALL APPLICATION
  PACKAGES:(RX)`. Any local process could present Apollo's certificate on 127.0.0.1:47990 while ApolloService is
  stopped and catch the login. So before every call FoldLink checks that the port's listener is ApolloService's own
  process or its child (`sunshine.exe` runs in the user's session, parent = the service PID; listener table +
  `QueryServiceStatusEx` + Toolhelp, no admin). Verified read-only on this PC: listener PID's parent = ApolloService's
  PID. Otherwise nothing is sent ("Apollo not verified"). **Recommendation (owner, admin, not done):** restrict
  `cakey.pem` to SYSTEM and Administrators, e.g. `icacls "C:\Program Files\Apollo\config\credentials\cakey.pem"
  /inheritance:r /grant:r SYSTEM:F Administrators:F`, then restart ApolloService. (Anyone with the key can also
  impersonate the GameStream host to Artemis.)
- Credentials: `%LOCALAPPDATA%\CustomGalaxy\secrets\apollo-web.bin` via `scripts\set-secret.ps1 apollo-web`
  (DPAPI CurrentUser; the script now checks the JSON shape). Never logged; `ApolloLogin.ToString()` hides it.

## Owner setup (once)
1. `scripts\set-secret.ps1 apollo-web` and paste one line: `{"user":"<Apollo web UI username>","password":"<its password>"}`
   (only needed for turning **off**; On works without it).
2. Artemis on the Fold must already be paired with Apollo (it is) and have the PC saved. No Artemis setting is needed.
3. Companion needs "Display over other apps" (already granted for camera/Handoff) and notifications on.
4. Install the new Companion APK and the new FoldLink build (the usual install scripts; not done by this change).

## Hardware test steps (Fold, unlocked, not on a call)
1. PC control panel → Fold Display → expect "Starting…", Artemis opens on the Fold, connects to Desktop, the Fold
   monitor attaches, tile shows **On** within a few seconds.
2. Click again → "Turning off…", the stream ends in Artemis, the monitor detaches, tile **Off**. Check that a browser
   signed in to Apollo's web UI got signed out (expected).
3. Lock the Fold → toggle On → tile "Unlock the Fold"; a notification appears; unlock + tap → stream starts.
4. During a call (or ringing) → toggle On → "On a call", nothing opens on the phone.
5. Phone unfolded vs folded: the session hook sizes the monitor to what Artemis asks for (existing behaviour).
6. Without the secret → toggle Off → "Set Apollo login" with the set-secret hint in the tooltip.
7. Look at `%LOCALAPPDATA%\CustomGalaxy\FoldLink\foldlink.log` (`display:` lines): no username/password in it.

## Unverified / risks
- **Background start on Android 16 / One UI 9 (Experimental)**: the trampoline is started from the companion's
  service relying on the "Display over other apps" background-activity-launch exemption. Android 15+ reportedly ties
  that exemption to a visible overlay window; a blocked start is silent, so the phone may say `starting` while nothing
  opens. The PC then shows "Didn't start" after 90 s. If this happens on the Fold, the fix is to always post the
  notification (as Handoff does) or to bring up a companion activity first.
- Whether the trampoline's dialog flow (different app running → "quit?" dialog) appears when the PC already streams
  something else to another client.
- Whether `terminate` runs the app's undo commands as well as the global ones (the hook's `-Off` is a global undo, so
  the detach should happen either way).
