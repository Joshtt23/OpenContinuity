# Roadmap

Workstreams are independent; none blocks another. Progress is measured by features that work on real hardware, not by scripts or reports. Current state: [docs/STATUS.md](docs/STATUS.md).

## 1. Phone setup as code
- [ ] Validate every `community` / `unverified` Samsung key with `diff-settings.ps1` on One UI 9 hardware; promote or drop each.
- [ ] Find keys for Link to Windows, "Call & text on other devices" and notification pop-up style.
- [ ] Locate Home Up's backup file so a home-screen layout can be restored by script.

## 2. PC ↔ phone continuity (FoldLink + Companion)
- [ ] Hardware-test every **Built** feature on the Fold: Take Photo, webcam, media remote, Handoff, Send to Fold, desk mode, second display.
- [ ] Signal strength in the tray.
- [ ] Unlock the PC from the phone, after a written security review.
- [ ] Packaged releases (signed Companion APK, FoldLink installer) so the pair can be installed without building.

## 3. Mac-style Windows desktop
- [ ] Rebase local WacOS integrations onto the current upstream (`renzyxreal/WacOS`).
- [ ] Ask the WacOS author for permission to publish integration patches, or move the integrations into FoldLink so they need no WacOS changes.

## 4. Android prototypes
- [ ] Native-dialer FaceTime-style calling: connect a real backend to `apps/telecom-prototype` once AppleBridge has one.
- [ ] Foldable "laptop mode" for WoW Forever: posture handling (game on the top half, touchpad and keyboard on the bottom).

## 5. Apple interoperability (AppleBridge)
Plan: [docs/apple-bridge/PLAN.md](docs/apple-bridge/PLAN.md).
- [ ] Finish the Mac reference tests (attachments, Mac asleep).
- [ ] Relay-less phone-number registration experiment from the Android phone's own SIM.
- [ ] Relay iPhone path if relay-less stalls.

## Not planned
- Linux, macOS or iOS tooling (no ADR yet).
- Rooting or modifying the daily phone.
