# Capability Matrix

Last updated: **2026-12-05** (Phase 1 messaging tests).

This is the single source of truth for what works. A level goes up only when a test from [TESTING.md](TESTING.md) has been run and its result recorded.

**E0** proposed · **E1** upstream implementation identified · **E2** builds · **E3** automated tests pass · **E4** physical-device test passes · **E5** genuine Apple interop · **E6** sustained reliability

**No AppleBridge code exists yet.** Levels above E1 refer to tested upstream setups (for example BlueBubbles), summarized in [bluebubbles-findings-2026-12-05.md](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md). The "Upstream notes" column is context, not evidence.

## Messaging

| Capability | BlueBubbles provider (Mac) | rustpush provider (direct) | Upstream notes |
|---|---|---|---|
| Send/receive text, Apple ID handle | **E5**, single session ([findings](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md)) | E1 | Both widely used |
| Send/receive, **phone-number** handle | **Fails** in the tested setup: the number was no longer registered, because the SIM was in the Android phone and no iPhone re-verified it ([findings](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md)) | E1 | Direct: phone-number registration from the Android phone's own SIM + relay validation |
| Phone-number registration from the Android phone | n/a | E1 | Some carriers (the source names AT&T) reply as a data SMS (`PDUReceiver.kt`). Issue #278 failures are not carrier-specific |
| Registration renewal without a Mac | n/a | E1 | Relay must be online at renewal |
| Attachments | E1 | E1 (MMCS) | |
| Group chats | E1 | E1 | |
| Tapbacks, replies | E1 (Private API → SIP off) | E1 | |
| Edit / unsend | E1 (Private API) | E1 | |
| Typing indicators, read receipts | E1 (Private API for sending) | E1 | |
| Works with Mac powered off | **No** | E1 | Main reason for the direct provider |

## FaceTime

| Capability | Status | Notes |
|---|---|---|
| Incoming FaceTime rings on the Android phone (signaling) | E1 | rustpush `facetime.rs`. Signaling alone is **not** FaceTime support |
| Answer incoming call with audio/video, via Apple web client in a WebView | E1 | OpenBubbles' shipping design. Media is Apple's web client |
| Place outgoing call to a phone number / Apple ID | E1 | Native ring plus the web client joins |
| Native FaceTime media (no web client) | E1, experimental | rustpush `avconference.rs`; no public app uses it |
| Mac answers and hands off a web link | E1 | BlueBubbles experimental; needs Mac awake |
| Android Telecom integration (system call UI, Bluetooth) | E0 | No upstream project does this |
| SharePlay, screen sharing | Not planned | Absent upstream |

## Find My

| Capability | Status | Notes |
|---|---|---|
| Find My Devices (own Apple devices) | E1 | pyicloud iCloud web API (MIT). rustpush also |
| Find My People: receive shared locations | E1 | rustpush only. Secure-location decryption unknown |
| Own AirTags/items (accessory network) | E1, **currently broken** upstream for non-Apple anisette (since 2026-10-12) | |
| **Android phone shares its live location into Apple Find My** | **E0, no implementation exists** | Research only. Complete only when the recipient sees the phone's real, moving location in native Find My |

## Android and desktop integration

| Capability | Status |
|---|---|
| MessagingStyle notifications with inline reply | E0 |
| Conversation shortcuts, bubbles, lock screen | E0 |
| Contacts matching (E.164) | E0 |
| Share sheet target | E0 |
| Foldable list/detail layout, DeX | E0 |
| SMS/RCS preserved (no default-SMS role) | E0 (design rule) |
| Windows desktop client | E0 |
| Integration with the rest of this repo | E0 (scope to be defined) |
