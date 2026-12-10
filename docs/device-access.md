# Connecting devices

## Galaxy tablet / Fold: wireless debugging (no cable needed)
1. Settings → About tablet → Software information → tap **Build number** 7×.
2. If **Auto Blocker** is on (Settings → Security and privacy), it blocks USB commands. Turn it off for the session and back on afterwards.
3. Settings → Developer options → **Wireless debugging** → on → **Pair device with pairing code**.
4. On the desktop (same Wi-Fi):
   ```powershell
   adb pair <ip>:<pairing-port>      # enter the 6-digit code
   adb connect <ip>:<debug-port>     # port shown on the Wireless debugging screen
   .\scripts\detect-device.ps1
   .\scripts\backup.ps1 -Label first-look
   ```
5. Mirror/control: `scrcpy -s <ip>:<port>`.

Read-only first: detect and backup change nothing on the device. Deploys to the tablet use `-WhatIf` first.

## Samsung Remote Test Lab
developer.samsung.com/remote-test-lab → sign in with a Samsung developer account → pick **Galaxy Z Fold8 (One UI 9)** →
use *Remote Debug Bridge* to get an `adb connect` endpoint. Then run `detect-device.ps1` (writes to
`device-inventory/remote-test-lab` once classified) and the `diff-settings.ps1` key-discovery loop.
Sessions are time-limited and devices are wiped afterwards, so log findings straight into
`research/samsung-one-ui/discovered-keys.md`.

## Validating a Samsung key (the promotion procedure)
1. `.\scripts\diff-settings.ps1 -Before`
2. Flip one toggle in Settings on the device
3. `.\scripts\diff-settings.ps1 -After` → note namespace/key/before/after
4. Flip back in the UI and confirm the key returns
5. Write the key back via ADB and confirm the **UI reflects it** (some keys are write-only mirrors)
6. Record the result in `discovered-keys.md` with device, One UI build and date. Set the profile item's `confidence` to `samsung-verified` (treated like `community` by deploy), with source "diff on <device> <build>".
