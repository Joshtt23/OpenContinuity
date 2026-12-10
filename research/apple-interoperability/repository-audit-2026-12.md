# Repository Audit (2026-12)

Part of the [AppleBridge](../../docs/apple-bridge/README.md) workstream. Educational and research use only. Claims are Source-code verified unless marked as docs or issue reports.

Source-level audit, carried out **2026-12-04**. Each repository was shallow-cloned and read; nothing was built or run. Feature claims are about **public source** unless marked otherwise. The audit gives every capability **E1** at most.

Status labels: **implemented** (code present and wired up) · **experimental** (code present, incomplete or untested) · **closed** (stub in public source; real code only in binaries or on a server) · **absent**.

## 1. Summary of findings

1. **No fully open-source path to phone-number iMessage exists.** rustpush implements the protocol, but generating validation data ("NAC") on non-Apple hardware is a closed stub. The public alternative is an **iPhone relay**: a real iPhone computes the validation data.
2. **rustpush is SSPL-1.0**, with an unrestricted exception granted only to OpenBubbles (`LICENSE`, `LICENSE.exceptions`, verified). It is not OSI-approved and not GPL-compatible. This is the main licensing constraint: code that links it is never committed to this public repo.
3. **OpenBubbles 2.0 (the Play Store build) is closed source.** It is an unpublished Kotlin rewrite. The maintainer says this was unintentional and the frontend will "likely" be opened (issue #281). The public `openbubbles-app` is the older Flutter app.
4. **iPhone relays are under pressure.** The original ValidationRelay was deprecated on 2026-12-01. Its maintained fork, ValidationRelay-plus, now sends a **fabricated Mac identity** because "Apple has refused iPhone serials since October 2026". That is fragile and an account-risk factor.
5. **FaceTime:** ringing (signaling) works natively in public source. The shipped call path runs media in **Apple's own web client** inside a WebView. rustpush gained **native FaceTime media** between 2026-08 and 2026-10, but no public app uses it.
6. **Find My:** Devices work through the iCloud web API (pyicloud). People-receive exists only in rustpush. **People-send has no maintained implementation.** Since **2026-10-12**, the offline accessory network has been broken for non-Apple anisette.
7. **BlueBubbles works as a Mac reference**, but its bundled Private-API helper predates macOS 26. Its Find My Devices support is disabled on macOS 15+.

## 2. Direct protocol clients

### OpenBubbles/rustpush

| | |
|---|---|
| Licence | SSPL-1.0, plus an exception for OpenBubbles only (GitHub shows NOASSERTION) |
| Last commit | 2026-10-12 (`b3c96c2`) · Rust · not archived |
| Bindings | None of its own. openbubbles-app wraps it with flutter_rust_bridge (Dart) and a small UniFFI (Kotlin) surface |

| Capability | Status | Where |
|---|---|---|
| APNs connection | implemented | `src/aps.rs` |
| Apple ID login, 2FA | implemented | `src/auth.rs` |
| IDS registration + renewal (re-registers 5 min before cert expiry) | implemented | `src/ids/user.rs`, `src/ids/identity_manager.rs` |
| iMessage send/receive, group chats | implemented | `src/imessage/messages.rs` |
| Tapbacks, edit, unsend, typing, read receipts | implemented | `src/imessage/` |
| Attachments (MMCS) | implemented | `src/icloud/mmcs.rs` |
| Phone-number registration (SMS) | implemented | `auth.rs::authenticate_phone`; carrier gateway lookup in `util.rs::get_gateways_for_mccmnc` |
| Phone-number registration (SMS-less, EAP-AKA) | experimental | `authenticate_smsless`; Android needs an ADB grant or Shizuku |
| Validation data from relay iPhone | implemented | `src/relay.rs` (`RelayConfig`, `/api/v1/bridge/get-validation-data`) |
| Validation data from Mac hardware info (NAC) | **closed** | `src/macos.rs` → `open-absinthe` submodule = `OpenAbsinthe-Stub` (`todo!()`) |
| Device activation ("Albert") signing keys | **withheld** | `certs/fairplay/*` gitignored; CI uses `certs/legacy-fairplay` |
| Anisette | partial | public builds use a remote anisette server; `remote-clearadi` is a closed stub |
| FaceTime signaling (ring, decline, links, LetMeIn) | implemented | `src/facetime.rs` |
| FaceTime native media (SRTP, QuickRelay/QUIC, H.264/HEVC, AAC/EVS RTP) | experimental | `src/avconference.rs` (~6.5k lines, added 2026-08-13 to 2026-10-12); issue #45 reports choppy audio |
| SharePlay | absent | commented out (`facetime.rs:716`) |
| Find My People: receive | implemented | `src/findmy.rs` (`FindMyFriendsClient`, imitates a Mac's `fmfd`) |
| Find My Devices | implemented | `src/findmy.rs` (FMIP initClient/refresh) |
| Find My People: send own location | absent | none |
| Known bug | | Hard-codes country `us` for phone handles |

### OpenBubbles/openbubbles-app

| | |
|---|---|
| Licence | Apache-2.0 (but links SSPL rustpush) |
| Last commit | `rustpush` branch 2026-04-14; `v2-rustpush` 2026-07-06 · Dart/Flutter + Kotlin · fork of BlueBubbles |
| Latest GitHub release | v1.15.0+205 (2026-01-04). The Play Store 2.0 has no public source |

- **Phone-number registration (Android side):** `SMSAuthGateway.kt` sends `REG-REQ?v=3;…` to Apple's carrier gateway. `PDUReceiver.kt` catches the reply as a data SMS ("On some carriers (i.e. AT&T)").
- **Validation sources:** Mac-Hardware-Info QR export (one-time; the Mac is not needed afterwards; up to 20 users per Mac). Or an iPhone relay through `registration-relay.beeper.com` with a **hard-coded Beeper token** (`hw_inp.dart:146`). Or the paid hosted service "Oasis" (`hw.openbubbles.app`).
- **A Mac's hardware info cannot register the Android phone number** (OpenBubbles docs). Phone-number registration without a Mac needs a relay iPhone or the hosted service.
- **FaceTime UI:** WebView loads facetime.apple.com with a patched `main.js` (`CachedWebview.kt`, `FaceTimeActivity.kt`). Full-screen notification plus a camera/microphone foreground service. No Android Telecom.
- Both public branches pin rustpush commits from before native FaceTime media.

### JJTech0130/pypush

SSPL ("purchased by Beeper"). `main` was last updated 2026-03-15. `main` contains **APNs only**; the iMessage, IDS and cloud modules are empty placeholders. The stale 2023 branch `sms-registration` holds the original proof of concept: SMS registration, plus NAC by emulating an Apple binary downloaded at runtime. **Historical reference only.**

### fenleon/open-madrid

Apache-2.0, Kotlin, about 3 months old (last commit 2026-10-17). Implemented: APNs, Apple ID login, anisette, NAC, IDS registration. **No message send/receive, no phone-number registration.** **Provenance red flag:** files such as `NacSign.kt` and `ClearAdi*.kt` describe themselves as transcriptions of OpenBubbles' closed binary. **Do not use as a dependency.** The Apache label does not settle the IP question.

### OpenBubbles/site and the documentation

The site repo has no licence (last updated 2026-11-22). The docs give no AT&T-specific guidance beyond "different carriers may not play nicely".

- **Issue #278** (titled AT&T eSIM) is **not carrier-specific.** It is reproduced on T-Mobile US and Sky UK, with iPhone relays. It fails *before* the phone-number step (`Failed to parse Albert Cert!`, then "Token not found"; SMS-less fails with `missing field 'challenge'`). No maintainer response.
- **Issue #281:** the 2.0 closed-source situation (see §1).

## 3. Apple-device bridges (Mac-hosted)

| Repo | Licence | Last activity | Role |
|---|---|---|---|
| BlueBubblesApp/bluebubbles-server | Apache-2.0 | v1.9.12, 2026-10-27 | Mac server (Electron) |
| BlueBubblesApp/bluebubbles-app | Apache-2.0 | v2.1.6, 2026-11-03 | Android/desktop client (Flutter) |
| BlueBubblesApp/bluebubbles-helper | Apache-2.0 | 2026-05-06 (release 0.0.21 from 2024-11) | Private-API dylib |
| BlueBubblesApp/bluebubbles-docs | none | 2026-08-13 | Docs: link, don't copy |
| jesec/imessage-rs | MIT | 2026-02-23 (2 commits) | Experimental Rust reimplementation of the BlueBubbles API |
| mautrix/imessage | AGPL-3.0 | 2026-05-14 (dependency bump) | Legacy Matrix bridge, maintenance only |

### BlueBubbles server

- **Runs on macOS only** (10.15+, 11+ on Apple Silicon). The Mac must be awake: `caffeinate` does not prevent sleep when the lid closes.
- **Receive:** polls `chat.db`. Needs Full Disk Access, not SIP changes.
- **Send without SIP changes:** AppleScript handles text and attachments.
- **Private API** (tapbacks, replies, edit/unsend, typing, group management, mark-read) needs **SIP and library validation disabled**. It injects into Messages.app. The bundled dylibs date from 2024-11-19, and the helper repo's macOS 26 fixes are not shipped. **Treat Private API on macOS 26 as unverified.**
- **macOS 26 chat-ID format** fixed in v1.9.10.
- **FaceTime:** incoming-call notification by default. Experimental mode: the Mac answers, creates a web link and admits the phone, then leaves after 15 s. **No media bridging.**
- **Find My Devices:** disabled on macOS 15+ (encrypted cache, `findMyInterface.ts`). **Find My friends:** passive and degraded from macOS 14.
- **API:** about 66 REST routes plus Socket.IO. **One shared password passed in the query string.** Listens on all interfaces on port 1234.
- **Push:** FCM is optional. The client also supports a persistent socket or UnifiedPush.
- **Private-overlay-only setup** (for example Tailscale) is possible with a custom URL but not documented. Do not use public tunnels such as Tailscale Funnel.

### jesec/imessage-rs

A Mac-hosted reimplementation of the BlueBubbles API, not a direct protocol client. It is notable as the **only project that decrypts the macOS 15+ Find My cache**: it reads a Keychain key from inside FindMy.app (`FindMyActions.swift:44`) and decrypts with ChaCha20-Poly1305. It binds to localhost only and is not compatible with the BlueBubbles app. Inactive since 2026-02. **Reference only.**

### mautrix/imessage

Legacy (not on the newer bridgev2 framework). Its `bluebubbles` backend is its most complete. Beeper's forks are archived. **Not used.**

## 4. iPhone validation relay and device tooling

| Repo | Licence | Last activity | Notes |
|---|---|---|---|
| JJTech0130/ValidationRelay | **none** | Deprecated 2026-12-01 | Author: "almost certain that my version no longer works" |
| mkitchingh/ValidationRelay-plus | **none** | v1.2.0 2026-11-06; commits to 2026-12-04 | Maintained fork |
| jakecrowley/relayserver | **none** | v0.0.9 2026-11-30 | Jailbreak daemon alternative to the app |
| opa334/TrollStore | MIT | 2.1.1, 2026-04-01 | Permanent-signing installer |
| libimobiledevice | LGPL-2.1 | 2026-11-25 | USB device tooling |
| palera1n | MIT | 2026-07-27 | Jailbreak for iOS 15+ (USB, DFU exploit) |

The three relay repos have no licence. **AppleBridge may link to them but not vendor or redistribute them.**

How a relay works (from `ValidationRelay-Bridging-Header.h`, `absd.defs`):

1. The app calls Apple's `absd` daemon over Mach IPC: `NACInit` → `initializeValidation` → `NACKeyEstablishment` → `NACSign`. The result is the IDS validation data.
2. This needs private entitlements, so **TrollStore or a jailbreak is required.** A normal sideload is not enough.
3. The phone holds an **outbound websocket to a broker**: by default Beeper's `registration-relay.beeper.com`, configurable. There is no direct LAN mode.
4. Self-hostable brokers exist: `beeper/registration-relay`, `mkitchingh/registration-relay-selfhost` (AGPL-3.0, Docker; not audited beyond metadata). ValidationRelay-plus accepts only `wss://`, so TLS is needed even inside a private overlay network.

Other relay facts:

- **Deployment target iOS 14.0. Nothing supports iOS 13.**
- The relay iPhone **does not need a SIM**. The number is verified on the Android side (inference; no telephony code in the relay).
- ValidationRelay-plus must **stay in the foreground with the screen on**.
- ValidationRelay-plus adds "Report as Mac" (`MacIdentity.swift`): a **randomly generated fake iMac serial**. Its own guide lists Apple account-block errors 6005/6009.
- The community guide (mkitchingh pnr.html) requires Advanced Data Protection and Contact Key Verification to be **off** on the Apple account.

Firmware compatibility is in [HARDWARE.md](../../docs/apple-bridge/HARDWARE.md#relay-iphone).

## 5. Find My

Three different systems. **Do not conflate them:**

- **A. Accessory network.** Crowd-sourced Bluetooth reports for *your own beacons and AirTags*. **Not** Find My People.
- **B. Find My Devices** (FMIP). Locations of the account's own Apple devices.
- **C. Find My People** (FMF). Locations shared between people.

| Project | Licence | Last activity | Covers | Status (2026-12) |
|---|---|---|---|---|
| timlaing/pyicloud | MIT | 2026-12-01 | B | **Working.** SRP + 2FA; no anisette or Mac needed. Used by Home Assistant |
| picklepete/pyicloud | MIT | 2024-10 | B | Obsolete |
| OpenBubbles/rustpush | SSPL | 2026-10-12 | A, B, C-receive | Implemented; C-send absent |
| malmeloo/FindMy.py | MIT | v0.10.2, 2026-09-14 | A | Report fetch broken since 2026-10-12; fix PR #279 open |
| seemoo-lab/openhaystack | AGPL-3.0 | code 2024-07 | A | Dormant; needs a Mac |
| dchristl/macless-haystack | AGPL-3.0 | 2026-03-15 | A | Broken by the token change |
| wanderdev0/OpenTagViewer | MIT | 2026-12-02 | A (Android) | Best permissive Android reference; hit by the token change |
| alexisbosman/poof, FindMySpot | none | 2018 | C-send (legacy) | Abandoned; dead login flow; predates iOS 17 "secure locations" |

- **Accessory-network break:** since 2026-10-12, Apple issues `searchPartyToken` only to sign-ins whose anisette came from real macOS/iOS. Android and Windows anisette now get HTTP 401 on report fetches (FindMy.py #278, macless-haystack #248).
- **Sending location (C-send):** a non-Apple device would have to imitate the account's "My Location" iPhone, including the non-public secure-location protocol. **Classified absent / research-grade.**

## 6. Android platform and libraries

| Item | Licence | Version (2026-12) | Decision |
|---|---|---|---|
| androidx.core:core-telecom | Apache-2.0 | **1.1.0 stable** (verified on Google Maven) | Use for calls |
| libphonenumber | Apache-2.0 | 9.0.45 | Use for E.164 handle matching |
| androidx.window + material3-adaptive | Apache-2.0 | 1.5.1 / 1.3.0 | Use for foldable layouts |
| Tink + Android Keystore | Apache-2.0 | n/a | Use for secrets (`security-crypto` is deprecated) |
| UniFFI | MPL-2.0 | 0.33.0 | Use for Rust ↔ Kotlin |
| io.github.webrtc-sdk:android | MIT/BSD-3 | M150 | Defer (only if native WebRTC is needed) |
| RikkaApps/Shizuku | Apache-2.0 | app stale since 2025-06 | **Don't use.** Supported APIs cover the needs; only SMS-less registration would need it |
| mautrix/gmessages | AGPL-3.0 | 2026-11-16 | Design reference only |
| org.webrtc:google-webrtc | n/a | dead (~M88) | Don't use |

Platform constraints:

- **Never take the default-SMS role.** It would break RCS.
- A persistent APNs connection needs a `remoteMessaging` foreground service; **avoid `dataSync`** (time-limited).
- Samsung needs the app set to "Never sleeping" with unrestricted battery use.
- With targetSdk 36, the UI must be fully adaptive on large screens.

## 7. Licence summary

| Licence | Projects | Consequence for AppleBridge |
|---|---|---|
| Permissive (Apache/MIT/BSD/MPL) | BlueBubbles, openbubbles-app, pyicloud, FindMy.py, OpenTagViewer, TrollStore, palera1n, AndroidX, libphonenumber, UniFFI | Free to reuse |
| LGPL-2.1 | libimobiledevice | Tool only; not linked |
| AGPL-3.0 | mautrix, openhaystack, macless-haystack, registration-relay | Use over a network boundary only, or not at all |
| **SSPL-1.0** | rustpush, pypush | Linking makes the combined work SSPL. See [ARCHITECTURE.md § Licensing boundary](../../docs/apple-bridge/ARCHITECTURE.md#licensing-boundary) |
| None (all rights reserved) | ValidationRelay(-plus), relayserver, bluebubbles-docs, site | Link only; use the released binaries as-is |

## 8. Links verified

All upstream repository links checked for this audit resolved on 2026-12-04. None of the repositories is archived.
