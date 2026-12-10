# Credits and third-party projects

CustomOperator builds on other people's work. This page credits every project the repo includes, installs, adapts, or relies on in its research. None of these projects is covered by this repository's MIT license; each keeps its own. If we've missed or misdescribed your project, please open an issue.

Licenses are as stated by each project when we checked (2026-11 to 2026-12). Check the upstream repository for the current terms.

## Included as git submodules

| Path | Project | License | How we use it |
|---|---|---|---|
| `desktop/wacos` | [renzyxreal/WacOS](https://github.com/renzyxreal/WacOS): a macOS-style shell for Windows | WacOS Source-Available License (personal, non-commercial; **no reuse or redistribution**) | Read-and-build reference only. No WacOS code is copied into this repo, and modified builds are never published ([ADR-0005](docs/decisions/0005-wacos-reference-submodule.md)) |
| `apps/wow-forever` | [jaredgei/wow-forever-android](https://github.com/jaredgei/wow-forever-android) (a GameNative fork) | GPL-3.0 | Studied and built locally for the foldable "laptop mode" research |

## Code structure adapted from

| Project | License | Where |
|---|---|---|
| [smourier/VCamSample](https://github.com/smourier/VCamSample) | MIT | `desktop/foldlink/VirtualCamera` follows its architecture (activator → media source → stream). The code is our own |
| [microsoft/Windows-driver-samples](https://github.com/microsoft/Windows-driver-samples) (IndirectDisplay) | MIT | Reference for how virtual displays work ([research](research/continuity/inner-screen-second-display-2026-12-03.md)) |

## Installed or downloaded by our scripts (never committed)

| Project | License | Used by |
|---|---|---|
| [ClassicOldSong/Apollo](https://github.com/ClassicOldSong/Apollo) (fork of [LizardByte/Sunshine](https://github.com/LizardByte/Sunshine)) | GPL-3.0 | `desktop/second-display/install-apollo.ps1`: game-stream host for the Fold Display feature |
| [ClassicOldSong/moonlight-android](https://github.com/ClassicOldSong/moonlight-android) (Artemis, a fork of [Moonlight](https://github.com/moonlight-stream/moonlight-android)) | GPL-3.0 | Streaming client on the phone; the companion app checks whether it is installed |
| [VirtualDrivers/Virtual-Display-Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) | MIT | `desktop/second-display/install-vdd.ps1`: virtual monitor for the second display |
| [Genymobile/scrcpy](https://github.com/Genymobile/scrcpy) | Apache-2.0 | `scripts/bootstrap.ps1` (via winget): phone screen mirroring |
| [skylot/jadx](https://github.com/skylot/jadx) | Apache-2.0 | `scripts/bootstrap.ps1` (via winget): reading APKs during research |
| Android SDK, platform-tools, emulator | Android SDK License | `scripts/bootstrap.ps1` |

## Libraries our apps depend on

| Library | License | Used in |
|---|---|---|
| [AndroidX](https://developer.android.com/jetpack/androidx) (Core, Activity, Lifecycle, Navigation 3, CameraX, WorkManager, Test) | Apache-2.0 | Android apps in `apps/` |
| [Kotlin coroutines](https://github.com/Kotlin/kotlinx.coroutines) | Apache-2.0 | Android apps |
| [square/okhttp](https://github.com/square/okhttp) | Apache-2.0 | Android apps |
| [JSON-java (org.json)](https://github.com/stleary/JSON-java) | Public domain | Android unit tests |
| [Google code scanner](https://developers.google.com/ml-kit/code-scanning) (Play services) | Google APIs Terms of Service | Companion app QR pairing |
| [JUnit 4](https://github.com/junit-team/junit4) | EPL-1.0 | Android tests |
| [codebude/QRCoder](https://github.com/codebude/QRCoder) | MIT | FoldLink (Windows) pairing QR code |
| .NET runtime and `System.Security.Cryptography.ProtectedData` | MIT | Windows apps in `desktop/` |

## Research references

These projects informed our research notes and design decisions. We read and document them; we do not copy their code. SSPL and no-license code is never committed here ([AGENTS.md](AGENTS.md)).

### Android and Samsung configuration

| Project | License | What we learned | Note |
|---|---|---|---|
| [thejaustin/pearity](https://github.com/thejaustin/pearity) | MIT | Catalogue of iOS-style Android settings. Several profile entries cite it as a source | [config-portability](research/samsung-one-ui/config-portability-2026-11.md) |
| [RikkaApps/Shizuku](https://github.com/RikkaApps/Shizuku) | Apache-2.0 | Privileged API access without root (step 3 of our escalation order) | [device-access](docs/device-access.md) |
| [Universal Android Debloater NG](https://github.com/Universal-Debloater-Alliance/universal-android-debloater-next-generation) | GPL-3.0 | Package-safety knowledge (we never run debloat lists wholesale) | [config-portability](research/samsung-one-ui/config-portability-2026-11.md) |
| [YoruDev-Ryland/WoWForeverywhere](https://github.com/YoruDev-Ryland/WoWForeverywhere) | GPL-3.0 | Alternative WoW Forever fork compared for laptop mode | [dex-inner-screen](research/samsung-one-ui/dex-inner-screen-2026-12-02.md) |

### Windows displays and continuity

| Project | License | What we learned | Note |
|---|---|---|---|
| [SudoMaker/SudoVDA](https://github.com/SudoMaker/SudoVDA) | MIT/CC0 (per README) | Apollo's bundled virtual display; compared and deliberately not installed | [second display](research/continuity/inner-screen-second-display-2026-12-03.md) |
| [nomi-san/parsec-vdd](https://github.com/nomi-san/parsec-vdd) | MIT (wrapper) | Alternative virtual display driver, compared | same |

### Apple interoperability (documentation only)

| Project | License | Role in our research |
|---|---|---|
| [OpenBubbles/openbubbles-app](https://github.com/OpenBubbles/openbubbles-app) | Apache-2.0 (links SSPL rustpush) | Main subject of the [OpenBubbles status](research/apple-interoperability/openbubbles-status-2026-11.md) review |
| [OpenBubbles/rustpush](https://github.com/OpenBubbles/rustpush) | SSPL-1.0 | Capability audit (iMessage, FaceTime, Find My). Never vendored |
| [OpenBubbles/site](https://github.com/OpenBubbles/site), [Mac-Hardware-Info](https://github.com/OpenBubbles/Mac-Hardware-Info), [OpenAbsinthe-Stub](https://github.com/OpenBubbles/OpenAbsinthe-Stub), [relayserver](https://github.com/OpenBubbles/relayserver), [rtc](https://github.com/OpenBubbles/rtc) | Various / none | Docs, validation-data sources and build reproducibility |
| [BlueBubblesApp](https://github.com/BlueBubblesApp) (server, app, helper) | Apache-2.0 | Mac-relay approach ([findings](research/apple-interoperability/bluebubbles-findings-2026-12-05.md)) |
| [JJTech0130/pypush](https://github.com/JJTech0130/pypush) | SSPL-1.0 | Historical protocol reference. Never vendored |
| [JJTech0130/ValidationRelay](https://github.com/JJTech0130/ValidationRelay), [mkitchingh/ValidationRelay-plus](https://github.com/mkitchingh/ValidationRelay-plus), [jakecrowley/relayserver](https://github.com/jakecrowley/relayserver) | None | Validation-data relays ([validation data](research/apple-interoperability/validation-data-2026-12.md)) |
| [opa334/TrollStore](https://github.com/opa334/TrollStore), [staturnzz/amethyst](https://github.com/staturnzz/amethyst), [palera1n](https://github.com/palera1n/palera1n), [nab138/iloader](https://github.com/nab138/iloader), [libimobiledevice](https://github.com/libimobiledevice/libimobiledevice) | MIT / LGPL-2.1 | iPhone relay prerequisites and firmware ranges |
| [timlaing/pyicloud](https://github.com/timlaing/pyicloud), [malmeloo/FindMy.py](https://github.com/malmeloo/FindMy.py), [seemoo-lab/openhaystack](https://github.com/seemoo-lab/openhaystack), [dchristl/macless-haystack](https://github.com/dchristl/macless-haystack), [wanderdev0/OpenTagViewer](https://github.com/wanderdev0/OpenTagViewer) | MIT / AGPL-3.0 | Find My research |
| [mautrix/imessage](https://github.com/mautrix/imessage), [jesec/imessage-rs](https://github.com/jesec/imessage-rs) | AGPL-3.0 / MIT | Alternative bridges, compared |

The full per-repository audit, with commit dates and evidence levels, is in [repository-audit-2026-12.md](research/apple-interoperability/repository-audit-2026-12.md).

### Documentation and community sources

Research notes also cite Android (AOSP) and Samsung developer documentation, Microsoft Learn, [ios.cfw.guide](https://ios.cfw.guide/), Android Police and XDA Developers. Each note lists its exact sources at the bottom.

## Trademarks

Samsung, Galaxy, One UI and DeX are trademarks of Samsung Electronics. Apple, iPhone, iMessage, FaceTime and macOS are trademarks of Apple Inc. Windows is a trademark of Microsoft. Android is a trademark of Google LLC. This project is not affiliated with or endorsed by any of them ([DISCLAIMER](DISCLAIMER.md)).
