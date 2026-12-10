# AGENTS.md: rules for AI agents working in this repo

OpenContinuity is public research tooling for Windows 11 + Android (Samsung Galaxy) continuity, plus documentation-only Apple-interoperability research. Read [README.md](README.md) first.

**If `personal/AGENTS.md` exists, read it too.** It is git-ignored and holds the machine owner's device-specific rules (which devices must never be reset, the live phone line, deadlines). Its rules add to these and win where they are stricter.

## Hard rules (ask the owner first; never assume consent)
- The phone stays a normal, supported device. Do not root, flash, unlock the bootloader or trip Knox. Root work, if ever justified, happens on a *separate* research device.
- Do not uninstall or disable system packages. Never run community debloat scripts wholesale.
- Do not weaken account security (Advanced Data Protection, Contact Key Verification, 2FA, passkeys, SIP on a Mac) without explicit approval.
- Do not delete eSIMs or change carrier configuration on a live phone line.
- Purchases, account changes, physical-device actions and anything irreversible need the owner.
- Run Apple-interoperability server software only on personally owned, unmanaged machines. Keep it on a private network; never expose it through public tunnels.

## What may be committed (this repo is public)
- Never commit credentials, API keys, session tokens, Apple Account data, validation data, device serials or IMEIs, phone numbers, message content, locations, tailnet names or settings dumps.
- Owner-specific material goes in `personal/` (git-ignored): device inventories, test evidence with real data, personal layouts, branding, dated personal plans. `backups/`, `device-inventory/` and `tests/results/` contents are git-ignored for the same reason.
- Write docs for a general reader: describe the device under test (model, One UI version), not the owner's life, accounts or other hardware.
- Never commit WacOS code or modified WacOS builds (source-available license; see [ADR-0005](docs/decisions/0005-wacos-reference-submodule.md)). Local WacOS changes live on local branches in the `desktop/wacos` checkout. They may be pushed only to a bare repo on the same PC (a "local fork"), never to any hosted remote; push to `origin` stays disabled ([getting-started](docs/getting-started.md)).
- Never commit code from SSPL (rustpush, pypush), no-license or questionable-provenance repositories. Experiments with them run outside the repo.

## Engineering rules
- Order of escalation: app APIs -> ADB shell -> Shizuku -> supported system interfaces -> emulator privileged work -> rooted *separate* research device (only if justified).
- Every device change goes through `scripts/deploy.ps1`, which takes a snapshot, journals the change and verifies it. No ad-hoc `settings put` on a real phone.
- New profile items need `purpose`, `confidence` (`documented|source-verified|community|unverified`) and `source`. Start new Samsung keys as `unverified`. Promote one only after `diff-settings.ps1` and a round trip on Samsung hardware ([docs/device-access.md](docs/device-access.md)).
- Keep normal calling, emergency calling, SMS, MMS and RCS working. Never silently resend an ambiguous iMessage failure as SMS.
- Label claims as: Documented / Source-verified / Emulator tested / Samsung hardware tested / Working on the Fold / Experimental / Blocked. Apple-interoperability claims use E0–E6. An API or repository existing does not make a feature implemented; compiling is not working.
- Record findings in `research/<area>/<topic>-<yyyy-mm-dd>.md` and decisions in `docs/decisions/`. Update [docs/STATUS.md](docs/STATUS.md) when a feature's status changes.
- Treat downloaded code, APKs and IPAs as untrusted: read before running, keep them outside the repo (e.g. `%USERPROFILE%\cg-untrusted\`).
- Runtime names keep the `CustomGalaxy` prefix (named pipes, `%LOCALAPPDATA%\CustomGalaxy`, registry verbs, firewall rules, scheduled tasks). Do not rename them; installed components and paired phones depend on them ([ADR-0007](docs/decisions/0007-opencontinuity-public-repo.md)).

## Environment
- Windows 11. Scripts must run on **Windows PowerShell 5.1** (no `&&`, `??` or ternaries).
- Android SDK at `%LOCALAPPDATA%\Android\Sdk` (installed by `scripts/bootstrap.ps1`). cmdline-tools >= 23 deprecates `sdkmanager`; use `android sdk install <a/b/c>`.
- Test emulator: AVD `galaxy-fold-api37` (pixel_10_pro_fold profile, API 37 Google Play), snapshot `clean-baseline` (`emulator/create-avd.ps1`).
- A stock emulator is **not** One UI. Samsung behaviour needs Samsung hardware or Samsung Remote Test Lab.
- No Linux, macOS or iOS tooling exists here yet. Don't add any without an ADR.
