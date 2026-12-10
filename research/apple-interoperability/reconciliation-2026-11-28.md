# Reconciliation: ChatGPT report vs. 2026-11 baselines

Sources compared: an AI-generated research report (ChatGPT, checked 2026-11-28; kept out of the repo because it was written about one specific device and account) and the four 2026-11 baselines in `research/`.

## Agree
- OpenBubbles 2.0 (Kotlin) is not public; public trees are older Flutter; OpenAbsinthe-Stub has `todo!()` validation. A custom Apple backend build is blocked for now.
- Mac hardware gives email iMessage/FaceTime/Find My. The phone number needs an online iPhone relay or the hosted service.
- Issue #278 (AT&T eSIM on Fold) is the most relevant failure report. ValidationRelay+ 1.2.0 was reported to fix OpenBubbles 2.0 relay failures.
- FaceTime via a managed ConnectionService is the strongest native route. The emulator prototype now confirms the Telecom side, including VideoProvider binding on AOSP (see `research/facetime/`).
- Contacts custom rows are a documented mechanism; Samsung rendering is untested.
- mautrix/gmessages (AGPL) is the realistic RCS route for a consolidated app.
- Outgoing Find My People publishing is the least established requirement. Relay-iPhone iCloud sign-out conflicts with a Find My publisher role.
- Licences: rustpush SSPL + OpenBubbles exception; gmessages AGPL.

## Differ (needs an experiment, not more reading)
| Point | ChatGPT report | Our baseline | Resolution |
|---|---|---|---|
| `ICarrierConfigLoader.overrideConfig` from shell/Shizuku | Build restriction "not present" in inspected source | Oct-2025 change rejects shell callers (what broke Pixel IMS) | Likely snapshot difference. Test on the emulator (Android 17) and later the Fold, read-only first |
| RCS-IMS fallback via `setBoundImsServiceOverride` (shell) | Open route: our app as configured RCS ImsService → selected for outgoing SMS + allowed to `injectSmsPdu` | Marked closed because `BIND_IMS_SERVICE` is signature/privileged | **Our baseline's reasoning looks wrong.** That permission protects the service *from callers*: the phone process holds it, so an app can declare it. Treat as **open** and do an emulator-only spike. On the Fold it would interfere with Samsung's RCS/IMS stack, so it is not allowed on the daily line |
| Model | SKU SM-F976U (US unlocked) | Guessed SM-F976U1 | Use SM-F976U, XAA = US unlocked |

## Net effect on decisions
- ADR-0003 stands for the *product* decision (no durable unrooted native-Messages bridge). Its "Revisit if" list now includes the outcome of the IMS-override emulator spike.
- Hardware: an always-on relay iPhone is required for phone-number registration; an old iPhone on iOS 13 with a broken port is not usable as one. An Apple Silicon Mac is supported for Mac-based (email) registration.
