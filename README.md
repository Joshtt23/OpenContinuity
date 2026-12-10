# OpenContinuity

Research tooling and working prototypes for making a **Windows 11 PC and a Samsung Galaxy phone work together** the way a Mac and an iPhone do. It also tracks research into Apple interoperability (iMessage, FaceTime, Find My) from Android and Windows.

> **Educational and research purposes only.** Not affiliated with Samsung, Google, Microsoft or Apple. Read the [Disclaimer](DISCLAIMER.md) before running anything.

**Platforms:** Windows 11 (desktop side) and Android 12+ (phone side). Development and testing used a Galaxy Z Fold8 Ultra (One UI 9) and a Galaxy Tab S9 FE (One UI 8.5).
**Not covered:** there is no tooling that runs on macOS, iOS or Linux. Apple appears here only as the *other side* of interoperability research.

## What's inside

| Area | What it is | Where |
|---|---|---|
| **Phone setup as code** | JSON profiles of Android/One UI settings, applied over ADB with a snapshot, journal, verify and one-command rollback. An iOS-inspired look with no launcher swap. | [`scripts/`](scripts/), [`profiles/`](profiles/) |
| **FoldLink + Companion** | A PC tray app (.NET 8) paired with an Android app (Kotlin) over LAN WebSocket/TLS with QR pairing: battery in the tray, ring the phone, send files both ways, media remote, Handoff-style "continue on", desk mode, phone as webcam, the phone's inner screen as a control deck | [`desktop/foldlink/`](desktop/foldlink/), [`apps/companion/`](apps/companion/) |
| **Import from phone** | Right-click "Import from Fold…" on the PC: take a photo, browse phone media, and a 15-minute photo backup into `Pictures\Fold` | [`desktop/import-from-fold/`](desktop/import-from-fold/) |
| **Phone as a second display** | Apollo + Artemis streaming with a virtual monitor sized to the phone's screen | [`desktop/second-display/`](desktop/second-display/) |
| **Mac-style Windows desktop** | [WacOS](https://github.com/renzyxreal/WacOS), a macOS-style shell for Windows, tracked as a read-and-build reference | [`desktop/wacos/`](desktop/wacos/) (submodule) |
| **Android prototypes** | Third-party calling through Android Telecom (FaceTime-style UI research), a Stripe MRR home/lock widget, the WoW Forever Android port used for foldable "laptop mode" research | [`apps/`](apps/) |
| **Apple interoperability** | AppleBridge: architecture, threat model, hardware roles, capability matrix and plan for iMessage, FaceTime and Find My on Android/Windows. **Docs only, no code yet.** | [`docs/apple-bridge/`](docs/apple-bridge/), [`research/apple-interoperability/`](research/apple-interoperability/) |
| **Research notebooks** | Dated findings with evidence labels: One UI settings keys, continuity, Telecom, RCS, AI assistants | [`research/`](research/) |

What works today, and how well it was tested: **[docs/STATUS.md](docs/STATUS.md)**. Where it's going: **[ROADMAP.md](ROADMAP.md)**.

## Quick start

On any Windows 11 PC (Windows PowerShell 5.1 is enough):

```powershell
git clone --recurse-submodules https://github.com/Joshtt23/OpenContinuity.git
cd OpenContinuity

# Android toolchain, user scope, no admin, idempotent: SDK, adb, emulator image, scrcpy, JADX
.\scripts\bootstrap.ps1 -AcceptSdkLicenses
```

Then pick what you need. The full walkthrough, with prerequisites for each part, is in **[docs/getting-started.md](docs/getting-started.md)**.

```powershell
# Phone: identify -> back up -> dry run -> apply -> verify -> (undo)
.\scripts\detect-device.ps1
.\scripts\backup.ps1
.\scripts\deploy.ps1 -Profile android-base,ios-inspired -WhatIf
.\scripts\deploy.ps1 -Profile android-base,ios-inspired
.\scripts\verify.ps1 -Profile android-base,ios-inspired
.\scripts\rollback.ps1

# PC: FoldLink tray app (needs the .NET 8 SDK), then install the Companion APK on the phone and pair by QR
.\desktop\foldlink\install.ps1
```

## Repository layout

| Path | Contents |
|---|---|
| `scripts/` | bootstrap, detect, backup, deploy, verify, rollback, diff-settings, wireless ADB; `lib/` PowerShell modules; `tools/` wallpaper generators |
| `profiles/` | settings profiles (JSON). Every item records `purpose`, `confidence` and `source` |
| `apps/` | Android apps: `companion`, `telecom-prototype`, `stripe-mrr-widget`, `wow-forever` (submodule) |
| `desktop/` | Windows apps and installers: `foldlink`, `import-from-fold`, `second-display`, `wacos` (submodule) |
| `emulator/` | foldable Android emulator (AVD) setup |
| `tests/` | round-trip, UI-automation and Telecom tests; FoldLink camera harness. Results are written to `tests/results/` (git-ignored) |
| `research/` | dated findings, one folder per area. Index: [research/README.md](research/README.md) |
| `docs/` | getting started, status, protocol, architecture decisions, test plans, AppleBridge |
| `device-inventory/` | device facts written by `detect-device.ps1` (git-ignored; serials are hashed) |
| `personal/` | **git-ignored.** Your own notes, device dumps, wallpapers and test evidence |

## How claims are labelled

Every feature and finding carries one of: **Documented** · **Source-verified** · **Emulator tested** · **Samsung hardware tested** · **Working on the Fold** · **Experimental** · **Blocked**. Something that compiles, or an API that exists, does not count as working. Apple-interoperability work uses its own scale, E0 to E6 ([docs/apple-bridge/README.md](docs/apple-bridge/README.md)).

## Safety principles

- No rooting, flashing, bootloader unlocking or Knox-tripping, and no debloat scripts. The phone stays a normal, supported device.
- Every device change goes through `deploy.ps1`, which snapshots, journals and verifies, and can be undone with `rollback.ps1`.
- No credentials in the repo. PC-side secrets are DPAPI-encrypted per Windows user (`scripts/set-secret.ps1`).
- Downloaded third-party code is treated as untrusted. It is read before running and kept outside the repo.

## Working on this repo

- Humans: [docs/getting-started.md](docs/getting-started.md), then [docs/decisions/](docs/decisions/) for why things are the way they are.
- AI coding agents (Claude Code, Codex and others): [AGENTS.md](AGENTS.md) holds the rules.

## Credits

This project stands on other people's work: WacOS, Apollo and Artemis, Virtual Display Driver, VCamSample, Pearity, Shizuku, OpenBubbles, BlueBubbles and many more. [THIRD-PARTY.md](THIRD-PARTY.md) credits every project we include, install, adapt or cite in research, with its license.

## License

[MIT](LICENSE) © 2026 Joshua Traver. You may use, modify and share this code; keep the copyright notice. Submodules and other third-party projects keep their own licenses ([THIRD-PARTY.md](THIRD-PARTY.md)).
