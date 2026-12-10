# Architecture

Status: **recommendation (E0).** Based on the [repository audit](../../research/apple-interoperability/repository-audit-2026-12.md). No AppleBridge code exists yet.

## Principles

1. **Providers, not a monolith.** Each Apple capability sits behind a small interface. Swapping the Mac for a relay iPhone, or a relay for a direct client, must not touch the UI.
2. **Reuse before writing.** Wrap upstream code; don't fork it unless a change is required.
3. **No backend servers.** The only always-on components are a relay iPhone (if used) and a Windows host for the broker. Everything talks over a private overlay network (for example Tailscale); never public tunnels.
4. **Prove before building.** UI is built only on top of a provider that has reached E4.

## Overview

```
┌──────────────────────── Android phone (Kotlin) ─────────────────────────────────┐
│  UI (Compose, adaptive)   Notifications   Telecom (core-telecom)   Contacts     │
│                │                                                                │
│        ┌───────┴────────────── Provider interfaces ─────────────────┐           │
│        │ Messaging │ Attachments │ Calling │ Location │ Registration │ Push    │
│        └───────┬───────────────┬──────────────┬─────────────┬────────┘          │
│   bluebubbles provider   rustpush provider (separate module, SSPL)   fmip       │
└────────┬─────────────────────────┬───────────────────────────────┬──────────────┘
         │ overlay net (HTTPS/WSS) │ APNs/IDS (Apple, E2E)         │ iCloud HTTPS
         ▼                         ▼                               ▼
  Mac + BlueBubbles         Apple servers  ◄── validation data ── relay iPhone
  (Phase 1 reference only)                     via self-hosted broker on a
                                               Windows host, over the overlay net
```

## Provider interfaces

Each interface is small and asynchronous (Kotlin `Flow` for events, `suspend` functions for actions). It reports its own capabilities, so the UI hides features a provider can't do.

| Interface | Responsibility | Planned implementations |
|---|---|---|
| `MessagingProvider` | Conversations, send/receive, tapbacks, edits, typing, read state | `bluebubbles`, `rustpush` |
| `AttachmentProvider` | Upload/download and caching of media | Same as messaging (MMCS, or the BlueBubbles REST API) |
| `RegistrationProvider` | Gives a direct client what it needs to register: validation data, phone-number registration state, renewal | `iphone-relay`; research: `on-device-validation` (relay-less, runs on the phone, see [validation data](../../research/apple-interoperability/validation-data-2026-12.md)); `mac-hwinfo` (Apple ID only, not phone number) |
| `CallingProvider` | Incoming/outgoing call signaling and media session | `rustpush-web` (native ring + Apple web client), `bluebubbles-link`, research: `rustpush-native` |
| `LocationProvider` | Own devices; people sharing with you; (research) sharing yours | `fmip` (devices), `rustpush-fmf` (people, receive) |
| `PushTransport` | Keeps the app woken for new events | APNs socket (direct), or BlueBubbles socket / UnifiedPush |

A provider declares its capabilities as data, for example `supportsEdit`, `supportsPhoneNumberHandle` or `requiresMacOnline`. The capability matrix and the UI both read from that declaration.

## Transports, in order of use

1. **Phase 1: BlueBubbles (Mac reference).** The Android app talks to the BlueBubbles server's REST/Socket.IO API over the overlay network. Fast to reach E5, but needs the Mac awake. Use AppleScript mode; Private API requires disabling SIP, which is a security trade-off to avoid by default.
2. **Phase 3+: rustpush (direct).** The phone holds its own APNs connection and Apple identity. Messages are end-to-end encrypted on the phone. Validation data comes from a relay iPhone via `RegistrationProvider`. The Mac is not needed.

Both stay available. BlueBubbles remains the fallback while the direct path is stabilising.

## Technology choices

| Layer | Choice | Why |
|---|---|---|
| Android app | Kotlin, Jetpack Compose, material3-adaptive | Supported APIs; foldable and DeX layouts |
| Shared protocol layer | **Rust (rustpush) via UniFFI** | rustpush is the only broad implementation. Rewriting it in Kotlin would duplicate years of reverse engineering. UniFFI also targets other languages for Windows later |
| Calls | `androidx.core:core-telecom` 1.1.0 | Current recommended VoIP API; Bluetooth/watch routing |
| Secrets | Android Keystore (StrongBox when available) + Tink | Hardware-backed; no plaintext keys on disk |
| Phone numbers | libphonenumber | Correct E.164 matching (rustpush hard-codes `us`) |
| Windows | Phase 7. Start as a client of the same providers. A Rust core via UniFFI C# bindings, or the BlueBubbles API | Decide after Android reaches E5 |

Rejected:

- **A full Kotlin rewrite of the protocol now.** open-madrid shows the cost, and its provenance problem.
- **Flutter.** flutter_rust_bridge is Dart-only; native Kotlin is preferred.
- **Shizuku.** Not needed for supported features.
- **Forking the OpenBubbles app.** Its 2.0 rewrite is closed, and the public Flutter app is the older generation.

## Licensing boundary

rustpush and pypush are **SSPL-1.0**. Any binary that links them becomes a combined work under SSPL. SSPL is not OSI-approved and not GPL-compatible. This repo is public, so:

- **This repo contains AppleBridge docs only.** No AppleBridge code lives here yet.
- **Code that links SSPL-1.0 rustpush or pypush must never be committed here.**
- **Code from no-licence or questionable-provenance repos must never be committed here.** That includes the iPhone relay apps (no licence) and open-madrid (transcribed from a closed binary despite its Apache label). Link to them; don't vendor them.
- Any experiment that uses such code runs locally, outside this repo, and its results come back only as redacted written findings.
- If AppleBridge code is ever written, all rustpush-dependent code goes in **one module plus one Rust crate** (`providers/rustpush/`) kept in a separate, appropriately licensed location. The rest talks to it only through the provider interfaces, so it builds and runs without it, using the BlueBubbles provider.
- Distributing a build that links rustpush, or offering it as a service, brings SSPL obligations and is out of scope.

## Possible code layout

Created only when code arrives, and only for the parts that may be published under this repo's terms. The rustpush module would live elsewhere.

```
android/
  app/                 UI, notifications, Telecom glue
  core/                provider interfaces, models, capability declarations
  providers/
    bluebubbles/       REST + Socket.IO client
    fmip/              Find My Devices client
```

## Data flow and trust

Covered in [THREAT_MODEL.md](THREAT_MODEL.md). In short:

- **BlueBubbles:** the Mac sees all plaintext.
- **Direct client:** only the phone does. The relay iPhone and broker see validation requests, not messages.
