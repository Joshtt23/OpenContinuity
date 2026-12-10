# Getting started

How to set up OpenContinuity on a new Windows 11 PC and start developing. Everything runs on Windows PowerShell 5.1.

> Educational and research use only. Read the [Disclaimer](../DISCLAIMER.md). Try deploys on the emulator or a test device before your daily phone.

## 1. Clone

```powershell
git clone --recurse-submodules https://github.com/Joshtt23/OpenContinuity.git
cd OpenContinuity
# Already cloned without submodules?
git submodule update --init --recursive
```

Create the git-ignored folders you will want: `personal\` for your own notes, wallpapers and evidence. `backups\` is created by the scripts.

## 2. Prerequisites by area

| You want to… | Install |
|---|---|
| Configure a phone, use the emulator | `.\scripts\bootstrap.ps1 -AcceptSdkLicenses` (Android SDK, adb, emulator, scrcpy, JADX; user scope, logged and undoable) |
| Build Android apps (`apps\*`) | JDK 17 (set user `JAVA_HOME`), plus the SDK from bootstrap |
| Build FoldLink / Import from Fold | .NET 8 SDK |
| Build the virtual camera DLL | Visual Studio 2022 Build Tools with "Desktop development with C++" |
| Build WacOS | Rust (rustup, stable MSVC toolchain) |
| Phone as second display | Apollo and the Virtual Display Driver, downloaded by you into `%USERPROFILE%\cg-untrusted\second-display` |

## 3. Phone setup as code

1. Connect the phone: USB, or wireless debugging ([device-access.md](device-access.md)). Samsung's **Auto Blocker** blocks ADB; turn it off for the session and back on afterwards.
2. Run, in order:
   ```powershell
   .\scripts\detect-device.ps1                                      # read-only facts -> device-inventory\
   .\scripts\backup.ps1                                             # read-only snapshot -> backups\
   .\scripts\deploy.ps1 -Profile android-base,ios-inspired -WhatIf   # dry run
   .\scripts\deploy.ps1 -Profile android-base,ios-inspired
   .\scripts\verify.ps1 -Profile android-base,ios-inspired
   .\scripts\rollback.ps1                                           # undo the last deploy
   ```
3. `-IncludeUnverified` applies `unverified` items too. Use it only on test devices.
4. Optional look: `.\scripts\apply-look.ps1 -Prefix <name>` with wallpapers made by `scripts\tools\make_logo_wallpaper.py --name <name>` (put them in `personal\assets\wallpapers\`).

How profiles work, and how a Samsung key gets promoted: [README](../README.md#how-claims-are-labelled), [device-access.md](device-access.md).

## 4. Emulator

```powershell
.\emulator\create-avd.ps1
emulator -avd galaxy-fold-api37 -snapshot clean-baseline
.\tests\roundtrip.ps1 -Profile android-base,ios-inspired,development
```

A stock emulator is not One UI. Samsung-specific behaviour needs Samsung hardware or [Samsung Remote Test Lab](device-access.md#samsung-remote-test-lab).

## 5. FoldLink (PC) + Companion (phone)

```powershell
.\desktop\foldlink\install.ps1                 # publishes to %LOCALAPPDATA%\Programs\CustomGalaxy\FoldLink, starts at sign-in, one LAN-only firewall rule
.\desktop\foldlink\install-send-to-fold.ps1    # optional: "Send to Fold" right-click verb
.\desktop\foldlink\VirtualCamera\build.ps1     # optional webcam: build, then (admin) install-virtual-camera.ps1
.\desktop\import-from-fold\install.ps1         # optional: "Import from Fold..." right-click + photo backup task

cd apps\companion
.\gradlew.bat assembleDebug
adb install -r app\build\outputs\apk\debug\app-debug.apk
```

Open Companion on the phone, tap **Pair with PC** and scan the QR code shown by FoldLink. Each installer takes `-Uninstall`. Secrets (for example the Apollo web login) are stored per Windows user with `.\scripts\set-secret.ps1 <name>`.

## 6. WacOS (Mac-style desktop)

`desktop\wacos` is the upstream WacOS source, for reading and building only ([ADR-0005](decisions/0005-wacos-reference-submodule.md)).

```powershell
.\scripts\build-wacos.ps1      # outputs to the submodule's git-ignored dist folder; installs nothing
```

Keep any personal changes on a local branch inside `desktop\wacos` and never push them to GitHub or any other host (the license forbids redistributing modified builds). To back them up, use a bare repo on your own PC as a local fork, and disable pushing to the upstream:

```powershell
git init --bare $env:USERPROFILE\Github\WacOS-local.git
cd desktop\wacos
git remote add fork $env:USERPROFILE\Github\WacOS-local.git
git push -u fork <your-branch>
git config remote.pushDefault fork
git remote set-url --push origin DISABLED-do-not-publish-WacOS-mods
```

## 7. Where things go

| What | Where |
|---|---|
| A finding | `research/<area>/<topic>-<yyyy-mm-dd>.md`, with evidence labels |
| A decision | `docs/decisions/NNNN-<title>.md`, plus a row in its README |
| A feature's status | [STATUS.md](STATUS.md) |
| Anything about your own devices, accounts or life | `personal/` (git-ignored) |

Rules for AI agents: [AGENTS.md](../AGENTS.md).
