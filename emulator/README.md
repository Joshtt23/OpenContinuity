# Emulator

| | Value |
|---|---|
| AVD | `galaxy-fold-api37` |
| Hardware profile | `pixel_10_pro_fold` (built-in; hinge/posture regions are tied to the profile) |
| Image | `system-images;android-37.0;google_apis_playstore;x86_64` (Android 17, same as Fold8 Ultra launch OS) |
| Postures (measured) | folded 1080x2364, unfolded 2076x2152, density 390 |
| Acceleration | WHPX (verified `emulator -accel-check`) |
| Snapshots | `clean-baseline` - freshly booted, nothing deployed |

Real Fold8 Ultra for comparison (Samsung spec pages): main 8.0" 2504x2256, cover 6.5" 2520x1080,
both about 421 ppi, 120 Hz. The emulator is narrower when folded (the Fold8 Ultra cover is a wide 21:9 panel, which differs from Pixel Fold proportions),
so cover-screen layouts must be re-checked on the device.

```powershell
emulator -avd galaxy-fold-api37 -snapshot clean-baseline   # boot to baseline
adb emu fold ; adb emu unfold                               # change posture
adb emu avd snapshot save <name> ; adb emu avd snapshot load clean-baseline
```

**What it can test:** layouts in both postures, app installs (Play Store, needs a Google sign-in, so use a
test account), AOSP settings keys, the deploy/backup/rollback framework, UI automation, Telecom
`ConnectionService` prototypes, assistant role behaviour.

**What it cannot test:** anything One UI (Good Lock, Samsung keys, Samsung Phone/Contacts, Link to Windows,
DeX), carrier IMS/RCS, real SIM telephony.
