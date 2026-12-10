# Phone in WacOS: calls, texts, shared live activities (2026-12-03)

Section "phone-in-wacos" (items #1, #2, #8) plus the FoldLink -> WacOS pipe. Branch `sec/phone-in-wacos` in both the
CustomGalaxy and the WacOS worktrees. Protocol: `docs/protocol/foldlink.md` (call., sms., activity. and the pipe).

Labels: Documented / Source-code verified / Builds+unit-tested / Needs hardware test / Blocked.

## Design
```
Fold (Companion)                       PC (FoldLink tray)                 WacOS shell (local build)
 PhoneListener (notification access)    CallFeature / SmsFeature /          fone.rs: pipe client, mini JSON,
 + TelephonyCallback (call state)  --->  ActivityFeature -> PipeHub   --->   state, dispatch to the UI thread
 CallFeature / SmsFeature /        TLS   \\.\pipe\CustomGalaxy.FoldLink.Events  ilha_fone.rs: call banner + live
 ActivityFeature (Live Updates)    WSS   (owner = user, NETWORK denied)       activities in the island
                                   <---  actions allowlisted  <---           fone_cartao.rs: text / missed-call /
                                                                             call-fallback cards
```
- **#1 Calls.** Ringing comes from `TelephonyCallback.CallStateListener` (READ_PHONE_STATE, no number), fused within 1.5 s
  with the dialer's incoming-call notification (CallStyle `android.callPerson`, verification text, answer/decline
  intents) and Contacts for the photo. No call-screening role (it would displace Samsung's spam screening), no READ_CALL_LOG.
  Answer = `TelecomManager.acceptRingingCall`, Decline = `TelecomManager.endCall` (both ANSWER_PHONE_CALLS, deprecated in
  API 29 but present in SDK 37); fallback = the notification's own answer/decline intent only if it is not an activity
  intent (never force background activity starts). Before acting the phone re-reads the call state (RINGING for a ringing
  call, OFFHOOK for a waiting call) and refuses with `not-ringing` otherwise. Outgoing calls emit nothing; emergency
  numbers get `canDecline:false`; no auto-answer. Missed = rang and ended without OFFHOOK and not declined by us,
  enriched by the missed-call notification. WacOS shows a sticky island banner (photo/initials, name, number/label, red
  Decline, green Answer), then a 4 s "On phone" pill; a missed-call card; a call card when the island is off.
- **Audio.** Answering from WacOS connects the call on the phone (earpiece/speaker/its headset). PC audio only via
  Phone Link "Calls" (Bluetooth HFP, Documented by Microsoft); with it on, Phone Link shows its own popup too.
- **#2 Texts.** Samsung Messages and Google Messages notifications (MessagingStyle). Only new incoming messages; own
  messages never echoed; replies only through that notification's own RemoteInput reply action (refused if it is an
  activity intent); mark-as-read through its own SEMANTIC_ACTION_MARK_AS_READ action. No SmsManager, no other channel,
  no resend of anything. Shown as a Mac-style top-right card (not in the island, as on macOS) with hover Reply / Mark as
  Read, inline text box (Enter sends, Esc closes), Sending/Sent/Failed. OTP texts may arrive redacted (Android 15+
  sensitive-content redaction for untrusted listeners; we do not seek the privileged permission).
- **#8 Live activities.** Phone -> PC: promoted-ongoing (Now Bar) and selected ongoing notifications (navigation,
  progress, stopwatch, media, Samsung Clock, Maps, Stripe MRR), throttled 1/s per key, countdowns rendered on the PC from
  `chrono`. Shown in the island's closed wings (rotating every 4 s) and a hover list. PC -> phone: the WacOS island timer
  (`wacos.timer`) and file-copy progress (`wacos.copy`) become Live Update notifications (channel `pc_live`,
  IMPORTANCE_DEFAULT, silent, `setRequestPromotedOngoing` guarded to API 36.1, chronometer countdown, ProgressStyle),
  with Cancel and dismiss reported back.
- **Pipe.** JSON lines, 1 MB cap, owner = current user, NETWORK SID denied, `FirstPipeInstance` (a squatter makes
  FoldLink refuse to serve), up to 16 clients, drop-oldest queues. `hello`, then a replay (`"replay":true`) of the open
  call, activities and recent texts; `link` on phone changes. WacOS may send only call.answer/decline, sms.reply/read,
  activity.pc.update/end; field length caps. The WacOS client opens with SQOS identification and refuses a pipe whose
  owner is not the current user.
- **Multi-monitor.** Calls and live activities draw inside the island window and follow it. Cards use
  `notificacoes::banner_monitor()` (shared with `banner_place`) and the banner anchor, the DPI of that monitor, and are
  re-placed on each show and on WM_DPICHANGED / WM_DISPLAYCHANGE.

## What was verified and how
| Claim | Level |
|---|---|
| Companion call fusion, stale/not-ringing refusal, waiting-call handling, emergency refusal, missed detection, SMS dedup + tombstones, activity throttle/resync, Live Update mapping | Builds+unit-tested (41 JVM tests) |
| FoldLink pipe: ACL read back (user allow, NETWORK deny, owner user), second server refused, hello/replay with `replay:true`, allowlist, field caps, offline errors, slow client, 1 MB cap | Builds+self-tested (`FoldLink.exe --pipe-selftest`, 44/44) |
| WacOS parser/reducer, WIC decode of photos/icons, round trip over a real pipe incl. owner check, phone offline/back, PC timer export | Builds+self-tested (`WacOSShell.exe --fone-selftest`) |
| Message fields consistent across Kotlin, C#, Rust and the doc | Source-code verified (independent review) |
| TelephonyCallback, CallStyle extras, RemoteInput reply, FLAG_PROMOTED_ONGOING, ProgressStyle, POST_PROMOTED_NOTIFICATIONS | Documented |
| Samsung incallui uses CallStyle with person/intents; acceptRingingCall/endCall work on One UI 9; Messages reply intents are broadcasts; Clock/Maps carry promoted/chrono extras; PC Live Update shows in the Now Bar | Needs hardware test |
| Island/card visuals in all island styles and on the 4-monitor layout | Needs on-screen test (`--fone-demo` fake server) |

Two independent reviews: the first found 1 blocking (PC decline could hang up a call just answered on the phone) and 9
should-fix issues; all fixed; the re-review found one remaining gap (PC Live Update lost when FoldLink swaps a dead
phone session without `link{phone:null}`), fixed in WacOS `9f70db4`.

## Known gaps
- A replayed `call.incoming` (WacOS restarted while the phone rings) rings again on the PC if `fone_toque` is on
  (default off); the call is genuinely still ringing, so this is intended, though the doc says replay is silent.
- If a dialer reuses one notification key for the waiting and the ongoing call, a waiting call declined on the phone
  could be reported active (plausible only; check on the Fold).
- A waiting call that disappears without a missed-call notification is reported `missed:false`.
- App labels/icons for packages outside `<queries>` come from the notification's ApplicationInfo; untested on hardware.
- New WacOS strings are pt/en pairs (`tr_pick`); other languages fall back to English.
- Now Bar for third-party promoted notifications needs the `now-bar` profile (still `unverified`, via deploy.ps1).
