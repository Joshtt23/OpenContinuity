# 0002: Configuration as journaled, confidence-gated ADB profiles

**Context.** The owner wants a reproducible, reversible configuration ready before the phone arrives. Emulator firmware can't be cloned to a Samsung. Most Samsung keys are undocumented and change between One UI versions.

**Decision.**
- Profiles are JSON with `settings`, `commands` (apply/check/revert/stateKeys), `packages`, `manual`. Every item has `purpose`, `confidence` and `source`.
- `deploy.ps1` snapshots first, journals the original value before each write, reads back to verify, and skips items already in the desired state (idempotent).
- `unverified` items run only with `-IncludeUnverified`. Samsung keys are promoted only after `diff-settings.ps1` and a round trip on Samsung hardware.
- ADB shell only by default. Shizuku is optional and never required for the daily-driver profiles.

**Consequences.** No root and no persistent background service. Some settings are reset by One UI updates, so `verify.ps1` is the drift detector. Backups contain identifiers and stay out of git.
