# Samsung One UI config portability via ADB (iPhone to Galaxy Z Fold8 Ultra)

Researched 2026-11-28 against live web sources. Nothing was downloaded or run.
Target: Galaxy Z Fold8 Ultra, unrooted, Knox intact, configured from a Windows PC over ADB.

**Confidence labels**

- **Documented**: stated by Samsung, Google/AOSP developer docs, or the project's own README.
- **Source-verified**: read directly in published source code (for example, the Pearity repo).
- **Community report**: forum, blog, or press claims that were not confirmed by the vendor.
- **Unverified**: from older or indirect evidence, or inferred. Check it on the device before relying on it.

**Before writing any key, run this check:** `adb shell settings list system|secure|global > before.txt`, change the setting in the One UI menus, dump again, and diff the two files. Samsung key names vary by firmware. Several community guides recommend this same method ([slions.net guide](https://slions.net/threads/samsung-galaxy-survival-guide.117/)).

---

## 1. Galaxy Z Fold8 Ultra identity and display

| Item | Value | Confidence | Source |
|---|---|---|---|
| Model numbers | SM-F976B, SM-F976B/DS, SM-F976U, SM-F976U1 | Community report (iFixit, SHI reseller) | iFixit, SHI |
| US unlocked | **SM-F976U1**. The U1 suffix follows Samsung's usual US-unlocked convention. SM-F976U is the carrier variant. No samsung.com/us spec page was retrievable. | Community report / Unverified (suffix convention) | iFixit, SHI |
| Global SKU example | SM-F976BZKVGTO (Latin America) | Documented | samsung.com/latin_en |
| Launch | Announced at Unpacked in July 2026 (One UI 9 stable announced 2026-07-22). Released August 2026. | Community report | Android Authority, iFixit |
| Launch OS | Android 17 / One UI 9. Samsung's page lists an "Android 17" user manual and "One UI 9" features. | Documented | samsung.com/latin_en |
| Main display | 8.0", 2504 x 2256 (QXGA+), Dynamic AMOLED 2X, 120 Hz max | Documented | samsung.com/latin_en |
| Cover display | 6.5", 2520 x 1080 (FHD+), Dynamic AMOLED 2X. Samsung's page gives no refresh rate. iFixit says 120 Hz LTPO. | Documented (size and resolution) / Community report (120 Hz) | samsung.com/latin_en, iFixit |
| Physical density (calculated) | Main about 421 ppi (diagonal 3370 px / 8.0"). Cover about 422 ppi (2742 px / 6.5"). | Calculated from the documented figures | n/a |
| Dimensions | 158.4 x 143.2 x 4.1 mm unfolded, 158.4 x 72.8 x 8.9 mm folded, 215 g | Documented | samsung.com/nz, latin_en |
| Updates | Security updates until 2033-07-31 (Latin America page). The NZ page promises 7 OS upgrades. | Documented | samsung.com |

**AVD approximation.** Create a custom hardware profile in Android Studio:

- Main/inner screen: 2256 x 2504 portrait (2504 x 2256 landscape), 8.0".
- Cover screen: 1080 x 2520, 6.5".
- Use the 420 dpi bucket (`hw.lcd.density=420`) and a 120 Hz refresh rate.
- Base it on the built-in foldable profile so it has two displays and a hinge.

One UI's default *logical* density probably differs from 420. Read the real values once you have the phone with `adb shell wm size` and `adb shell wm density`, run with the device folded and again unfolded (Unverified). An AVD runs AOSP or Google APIs images, so Samsung-private keys have no effect there. Use it only to test AOSP keys and the scripts themselves.

## 2. `adb shell settings` keys

General rules:

- **Namespaces and permissions (Documented).** `Settings.Global` and `Settings.Secure` can be read by apps but not written. Writing them needs `WRITE_SECURE_SETTINGS`, which the ADB `shell` user holds ([Settings.Global docs](https://developer.android.com/reference/android/provider/Settings.Global)). `system` keys can be written by shell.
- **Samsung-private keys can lose effect (Community report).** Keys that are not in AOSP may be ignored, overwritten by Samsung Settings or SystemUI, or reset after a reboot or firmware update ([XDA One UI Optimization Guide thread](https://xdaforums.com/t/samsung-one-ui-optimization-guide.4376755/page-186)). Read each one back after a reboot.
- **None of these touch Knox (Unverified, inferred).** `settings put` writes only the SettingsProvider database. It does not trip the Knox warranty bit, which is tied to bootloader and unofficial-binary state.

### Candidate keys

| Purpose | Namespace | Key | iOS-like value | Confidence | Source |
|---|---|---|---|---|---|
| Window animation scale | global | `window_animation_scale` | `0.5` (Pearity's iOS value; 1.0 is the default) | Documented (key) | developer.android.com Settings.Global; Pearity |
| Transition animation scale | global | `transition_animation_scale` | `0.5` | Documented | same |
| Animator duration scale | global | `animator_duration_scale` | `0.5` | Documented | same |
| Font scale | system | `font_scale` | `1.0` (float multiplier) | Documented | developer.android.com Settings.System |
| Bold text | secure | `font_weight_adjustment` | `0` = off (300 = bold) | Source-verified (Pearity) | Pearity SettingCatalogue.kt |
| Touch sounds | system | `sound_effects_enabled` | `0` (iOS has no tap sounds) | Documented | Settings.System |
| System haptics | system | `haptic_feedback_enabled` | `1` (deprecated for apps in API 33, but the key still exists) | Documented | Settings.System |
| Keyboard haptics (Samsung Keyboard) | system | `haptic_feedback_keyboard` (Pearity marks it COMMUNITY) | `1`. Samsung Keyboard actually stores this in its own app prefs, so set it in Keyboard settings. | Unverified | Pearity |
| Screen timeout | system | `screen_off_timeout` | `30000` (ms) | Documented | Settings.System |
| Battery % in status bar | system | `status_bar_show_battery_percent` | `1`. On One UI 8.5+ the percentage is always shown and the toggle became "Show battery background". | Source-verified (Pearity) / Documented (8.5 behaviour) | Pearity; SamMobile; samsung.com/uk |
| Motion smoothness (Samsung) | secure | `refresh_rate_mode` | `1` = Adaptive (up to 120 Hz). `0` = Standard 60 Hz. `2` = High/fixed on some older devices. Mapping is inconsistent across devices. Revert with `settings delete secure refresh_rate_mode`. | Community report | XDA, SammyPolice, DroidWin |
| Peak / min refresh (AOSP) | system | `peak_refresh_rate` / `min_refresh_rate` | `120.0` / leave the default. One UI may ignore these in favour of `refresh_rate_mode`. | Source-verified (Pearity) / Unverified on One UI | Pearity |
| Gesture nav: swipe gestures vs buttons (Samsung) | global | `navigation_bar_gesture_while_hidden` | `1` = swipe gestures, `0` = buttons | Community report (old, SetEdit era); recheck on One UI 9 | XDA via search |
| Gesture nav: gesture type (Samsung) | global | `navigation_bar_gesture_detail_type` | candidate: `1` = swipe from sides and bottom (iOS-like plus back) | Unverified; confirm with the diff method | none found |
| AOSP nav mode | secure | `navigation_mode` (0 = 3-button, 2 = gestural) | Effectively read-only. AOSP switches it through overlays, and Samsung uses its own keys. Do not rely on it. | Unverified on One UI | n/a |
| Gesture hint (home pill) | global | `navigation_bar_gesture_hint` | `1` = show the pill (iOS-like). `0` hides it (works with NavStar "Transparent hint"). Pearity puts it in *secure*, but Android Police uses *global*. | Community report (global) | Android Police (One UI 6.1) |
| Extra nav-bar options (Samsung) | global | `navigationbar_splugin_flags` | `4` unhides extra nav-bar options in Settings | Community report | slions.net (One UI 6.1) |
| Back gesture sensitivity (AOSP) | secure | `back_gesture_inset_scale_left` / `_right` | `1.0` = default. Lower is narrower and `0` disables. | Community report / Source-verified (Pearity) | DroidWin, Pearity |
| Bottom gesture area (Samsung) | global | `bottom_gesture_inset_scale` | Reported to have **no effect since One UI 6.1.1**. Use Home Up instead. | Community report | Samsung Community |
| Dark mode on/off | (command) | `adb shell cmd uimode night yes|no|auto` | `auto` follows the schedule | Community report (works, per r/tasker) | Reddit r/tasker |
| Dark mode (Samsung key) | system / secure | `display_night_theme` (system), `ui_night_mode` (secure, 2 = dark) | Writing these is reported to have no effect or to throw an error. Set the **schedule** in Settings > Display > Dark mode settings. | Community report (negative) | Reddit r/tasker; samsung.com/us |
| Banner notifications | global | `heads_up_notifications_enabled` | `1` | Source-verified (Pearity) | Pearity |
| Notification pop-up style (Brief/Detailed) | ? | No key found | Set "Detailed" in the UI (Settings > Notifications > Notification pop-up style). Edge lighting was renamed "Lighting effect" in One UI 8. | Unverified | samsung.com One UI 8 notification guide |
| Show more status-bar icons | ? | No key found | Use the UI or QuickStar | Unverified | none |
| Lock: notifications on lock screen | secure | `lock_screen_show_notifications` | `1` | Source-verified (Pearity; AOSP key) | Pearity |
| Lock: show content | secure | `lock_screen_allow_private_notifications` | `1` | Source-verified (Pearity) | Pearity |
| Lock: power button locks instantly | secure | `lock_screen_power_button_instantly_locks` | `1` | Source-verified (Pearity) | Pearity |
| Lock after timeout | secure | `lock_screen_lock_after_timeout` | `0` (ms) | Source-verified (Pearity) | Pearity |
| Always On Display | secure | `doze_always_on` (AOSP). Samsung uses `aod_mode` (system), but only S8–S10-era evidence exists. | `1` (iPhone 14 Pro and later AOD) | Source-verified (Pearity) / Community report (`aod_mode`) | Pearity |
| Raise to wake | secure | `doze_pulse_on_pick_up` | `1` | Source-verified (Pearity) | Pearity |
| Side key long press | global | `function_key_config_longpress_type` | `1` = Power off menu (iPhone-like side-key behaviour), `0` = Bixby (inferred) | Community report (Tab Active3, about 2022; one admin said MDM writes failed) | SOTI forum |
| Side key double press | global | `function_key_config_doublepress_value` (package/activity). Related `..._doublepress` / `_type` keys are likely. | e.g. Camera | Community report (XDA guide, page 403'd; seen via search snippet) | XDA |
| Continue apps on other devices | system | `mcf_continuity` (with `mcf_continuity_permission_denied`, `mcf_permission_denied`) | `1` = on | Community report (users set 0 to disable; reported to sometimes reset) | XDA Optimization Guide |
| Link to Windows / Call & text on other devices | ? | No key confirmed | Toggle in the UI. Find candidates with the diff method. | Unverified | none |

**Most reliable, Documented AOSP keys:** `window_animation_scale`, `transition_animation_scale`, `animator_duration_scale`, `font_scale`, `screen_off_timeout`, and `sound_effects_enabled`. Next come the AOSP lock-screen and doze secure keys. Samsung-private keys (`refresh_rate_mode`, `navigation_bar_*`, `function_key_config_*`, `mcf_*`) all rest on community reports.

## 3. Good Lock

- **US availability (Community report).** Good Lock has been offered in every country since the global rollout began on 2025-04-14 (One UI 7). It is on the Galaxy Store, and modules update from inside Good Lock. A 2026 source does not name the US explicitly, but earlier coverage lists the US among the supported markets. RegiStar is reported to be Galaxy Store-only in some markets. ([SamScopes, 2026-11-09](https://samscopes.com/good-lock-guide/); [SamMobile](https://www.sammobile.com/news/good-lock-global-launch-has-something-in-common-with-one-ui-7-and-it-is-not-good/))
- **One UI 9 status (Community report).** During the beta, Home Up, LockStar, MultiStar, NavStar, NotiStar, and QuickStar did not work ([Gadget Hacks](https://samsung.gadgethacks.com/news/one-ui-9-good-lock-compatibility-list-which-modules-work-in-beta/)). Per SamScopes, the Good Lock team announced on 2026-08-27 that "all Good Lock apps are now ready". Remaining known issues:
  - QuickStar: status-bar icon control
  - Home Up: backup and DIY Home
  - LockStar: missing flashlight shortcut
  - Sound Assistant: wrong output icon
  - Sound Assistant got One UI 9.0 support in an August 2026 update ([SamMobile](https://www.sammobile.com/news/new-good-lock-sound-assistant-update-brings-one-ui-9-0-support/)).
- **Backup and restore.**
  - **Home Up** has built-in backup and restore of the home-screen layout and settings (Community report, consistent across sources). On One UI 9 a restore can fail as "broken or damaged" when folder labels use custom colours. The workaround is to reset label colours to default before backing up, and Samsung says a fix is coming (Android Authority, 2026-09). Home Up 18.0.00.30 fixed a DIY Home layout error after **Smart Switch** restore, so Smart Switch carries at least some Home Up data ([SamMobile, 2026-08](https://www.sammobile.com/news/new-good-lock-home-up-update-brings-five-changes/)).
  - **Other modules.** Sources say only that "some modules have their own backup and restore". No 2026 source confirms backup or export for Theme Park, LockStar, QuickStar, NavStar, One Hand Operation+, Keys Cafe, Sound Assistant, NotiStar, MultiStar, or RegiStar. All Unverified. Check each module's overflow menu.
  - **No Good Lock-wide backup outside Korea.** Galaxy To Share is Korea-only. SamScopes advises screenshotting your settings (Community report).
  - **File location and cross-device or cross-version restore.** No source found. Unverified. If a module offers an export, look under `/sdcard/Download/` or `/sdcard/Documents/` with `adb shell ls -R /sdcard | findstr /i goodlock` (or the module name). Expect restores to be tied to the module version: Home Up's One UI 9 bugs show the backup format is fragile.
- **Home Up animation controls (Community report; [SamMobile Guru, 2026-10-28](https://sammyguru.com/one-ui-9-animation-tuning-home-up-guide/)).**
  - Home Up > Gesture settings > **Home gesture animation tuning** (closing): Simple tuning (one slider), or **Advanced tuning**. Advanced tuning splits into icon movement, icon scale, wallpaper, and home screen, with controls including *Icon movement damping* (about 0.82–0.94), *Tracking position* (about 0.35–0.8), and a *Vertical move* checkbox.
  - **App open animation tuning** (opening, added in One UI 8): Simple tuning, which defaults to speed 50 "Moderate", or Advanced, with *Window position*, *Vertical move*, and *Early icon fade*.
  - These settings live in Home Up's private prefs, not `settings`. Use system animation scales for the global speed.

## 4. Pearity (github.com/thejaustin/pearity)

- **Repo and license (Documented).** Exists. Public, MIT license, about 20 stars, 39 commits.
- **Last commit (Source-verified).** 2026-10-18, `1221078`, merging PR #6 "revitalize … 60 catalogue settings, batch iOS defaults, profile backup/restore, and Manifest.db parser".
- **What it is.** A Jetpack Compose Android app. Each setting gets a tri-state toggle (Android / Custom / iOS). It writes `Settings.System/Secure/Global` through Shizuku (recommended), root, or `rish`. The only non-settings command is `wm density`. It has no `pm` or `cmd` calls in the catalogue (Source-verified).
- **Catalogue.** `app/src/main/kotlin/com/thejaustin/pearity/data/repository/SettingCatalogue.kt` holds 60 entries. Several of them flag their own confidence as COMMUNITY or UNVERIFIED. Known issues in the code:
  - Two entries write `transition_animation_scale` (iOS 0.5 vs "Reduce Motion" 0.01).
  - `camera_double_tap_power_gesture_disabled` has inverted semantics.
  - `navigation_bar_gesture_hint` is placed in *secure*, while Android Police uses *global*.
  - Several Samsung keys (`edge_panel_enabled`, `smart_stay_enabled`, `reduce_animations`, `touch_sensitivity_mode`) are guesses.
- **Other notable files.** `utils/SmartSwitchImporter.kt` and the iOS `Manifest.db` parser suggest it tries to read iOS backup data.
- **Safety.** Reading the code for ideas is fine: it is MIT licensed, and reading is passive. Do not install or run it. Treat its keys as candidates, not as verified.

## 5. Samsung Remote Test Lab

- **Operating in 2026 (Documented).** The RTL landing page is live (© 2026). A Samsung developer news post from 2026-07-29 says the **Galaxy Z Fold8** and Z Flip8 are available, alongside S26, tablets, watches, and TVs. **Fold8 Ultra and Fold7 are not named** in the post or on the landing page.
- **ADB (Documented).** Yes, through **Remote Debug Bridge (RDB)**:
  1. Run the host `rdb.exe` app and click Connect in the web client.
  2. The device appears in `adb devices` and in Android Studio as a physical device.
  3. Accept the RSA prompt on the device.
- **Limits.** Usage is credit-based, and partners get more credits and time. A Samsung forum thread (undated) reported RDB problems with the web client, and one reported ADB showing "offline" on Linux/WSL but working on Windows (Community report).
- **Good fit for this project.** A real Fold8 running One UI 9, reachable over ADB, can be used to dump `settings list` and validate Samsung keys before the user's phone arrives. Devices are wiped between sessions (Unverified).

## 6. Smart Switch from iPhone

- **Methods (Documented, Samsung support 2026).**
  - **Wired:** USB-C to Lightning, or USB-C to USB-C.
  - **Wireless:** On One UI 9 / Android 17, the Galaxy shows a QR code, and the iPhone (iOS 26.6+) transfers without installing an app.
  - **iCloud import:** Contacts, Calendar (+Reminders), Notes, Images, Videos, Documents. Large iCloud libraries should be downloaded to a PC first and then transferred over a wired connection.
  - **After a wireless transfer:** a wired step on the "conversations and settings" tip card handles WhatsApp, Reminders, Bluetooth pairings, blocked contacts, and bookmarks.
- **What transfers (Documented):** photos, videos, contacts, messages (SMS/MMS; turn off iMessage first), and some settings (keyboard, navigation). Smart Switch also matches iOS apps to Android equivalents to download.
- **What does NOT transfer:**
  - **Passwords and Apple Keychain:** "Passwords and Apple Keychain data are not transferred via Smart Switch" (Documented). This includes passkeys (Unverified that Samsung names passkeys explicitly). Move them through a cross-platform password manager or Google Password Manager import.
  - **iCloud-only "Optimise Storage" photos:** not copied unless they are first downloaded to the phone ("Download and Keep Originals") or pulled from iCloud (Documented).
  - **Apple-owned apps** (e.g. Apple Music) cannot be transferred; download the Android versions instead (Documented).
  - **App data, logins, and preferences** "may not always transfer" (Documented).
  - **iMessage history:** Samsung does not list it. Messages transfer, but transfer of iMessage-only threads and attachments is not confirmed by Samsung (Unverified). Deregister iMessage.
  - **eSIM:** not covered by these pages (Unverified).

## 7. Universal Android Debloater NG

- **Status (Documented, GitHub API).** Active, not archived. Latest releases are **v1.3.1** and v1.3.0 (both 2026-11-02). Last push 2026-11-28. GPL-3.0.
- **Removal levels.** The app filters packages by "removal level" from `resources/assets/uad_lists.json`. The levels are Recommended, Advanced, Expert, and Unsafe. Their definitions live in the wiki "Debloat Lists" page, which was not read here, so the level names are Unverified this session. The Samsung list carries per-package descriptions and levels. Use it as a lookup reference only, consistent with the plan of no wholesale debloat. UAD-NG uses `pm uninstall --user 0`, which does not trip Knox (Unverified).

## 8. Samsung features over ADB

- **Side key.** Community reports support `global function_key_config_longpress_type` (1 = Power off menu) and `global function_key_config_doublepress_value` (package/activity). They are from older One UI and are not documented by Samsung. Samsung's Knox docs instead configure side-key behaviour through Knox Service Plugin policies. Expect the UI to be more reliable. Validate on RTL or on the device with the diff method.
- **Continuity.** `system mcf_continuity` (with `mcf_continuity_permission_denied` and `mcf_permission_denied`) is the community-reported key for "Continue apps on other devices" (Community report; reported to sometimes reset). No confirmed keys were found for **Link to Windows** or **Call & text on other devices** (Unverified). These features also depend on Samsung account and app state, so a settings key alone may not activate them.

---

## Sources

- Samsung Galaxy Z Fold8 Ultra, Latin America business page (specs): https://www.samsung.com/latin_en/business/smartphones/galaxy-z/galaxy-z-fold8-ultra-sm-f976bzkvgto/
- Samsung NZ Fold8 Ultra specs page: https://www.samsung.com/nz/smartphones/galaxy-z-fold8-ultra/specs/
- iFixit device page: https://www.ifixit.com/Device/Samsung_Galaxy_Z_Fold8_Ultra
- SHI listing (SM-F976U1): https://www.shi.com/product/52184449/Samsung-Galaxy-Z-Fold8-Ultra
- Android Authority, One UI 9 stable: https://www.androidauthority.com/samsung-one-ui-9-stable-3690019/
- Android Settings.Global reference: https://developer.android.com/reference/android/provider/Settings.Global
- Android Settings.System reference: https://developer.android.com/reference/android/provider/Settings.System
- Pearity repo: https://github.com/thejaustin/pearity
- Pearity catalogue: https://github.com/thejaustin/pearity/blob/main/app/src/main/kotlin/com/thejaustin/pearity/data/repository/SettingCatalogue.kt
- Pearity commits API: https://api.github.com/repos/thejaustin/pearity/commits
- Android Police, hide gesture bar on One UI 6.1: https://www.androidpolice.com/hide-gesture-bar-samsung-one-ui-61-circle-to-search/
- slions.net Samsung Galaxy Survival Guide: https://slions.net/threads/samsung-galaxy-survival-guide.117/
- Samsung Community, bottom_gesture_inset_scale on One UI 6.1.1: https://us.community.samsung.com/t5/Galaxy-S24/OneUI-6-1-1-support-for-bottom-gesture-inset-scale/m-p/3018581
- DroidWin, disable back gesture via ADB: https://droidwinom.pages.dev/posts/how-to-disable-back-gesture-left-or-right-on-android-via-adb
- XDA, refresh_rate_mode (S21 Ultra): https://xdaforums.com/t/adb-command-to-force-galaxy-21-ultra-refresh-rate-at-120hz.4225681/
- SammyPolice, hidden refresh rates: https://sammypolice.com/how-to-unlock-hidden-refresh-rates-on-samsung-devices-72/
- Samsung US, refresh rate support: https://www.samsung.com/us/support/answer/ANS00086005/
- SOTI forum, function_key_config_longpress_type: https://pulse.soti.net/community/thread/7629785d-f3a3-4865-90a4-69173f5820bf
- XDA, launching private activities / function_key_config_doublepress_value: https://xdaforums.com/t/guide-how-to-launch-private-activities-on-samsung-devices-without-root-or-system-shell-band-selection-battery-dev-menu-and-more.4728418/
- Samsung Knox, device key mapping: https://docs.samsungknox.com/admin/knox-platform-for-enterprise/knox-service-plugin/configure-advanced-policies/device-key-mapping-for-non-rugged-devices
- XDA, Samsung One UI Optimization Guide (mcf_continuity): https://xdaforums.com/t/samsung-one-ui-optimization-guide.4376755/page-186
- Reddit r/tasker, dark mode keys: https://reddit.birdcat.cafe/r/tasker/comments/1l86jxx/dev_how_does_tasker_programmatically_toggle/mx592jf/?context=3
- Samsung US, dark mode schedule: https://www.samsung.com/us/support/answer/ANS00082645
- SamMobile, battery indicator in One UI 8.5: https://www.sammobile.com/news/how-to-change-battery-indicator-one-ui-8-5/
- Samsung UK, battery percentage: https://www.samsung.com/uk/support/mobile-devices/hide-or-show-battery-percentage/
- Samsung, One UI 8 notification settings: https://www.samsung.com/au/support/mobile-devices/how-to-use-updated-notification-settings-in-samsung-one-ui-8/
- SamScopes Good Lock guide (2026-11-09): https://samscopes.com/good-lock-guide/
- SamMobile Guru, Home Up animation tuning (2026-10-28): https://sammyguru.com/one-ui-9-animation-tuning-home-up-guide/
- SamMobile, Home Up 18.0.00.30: https://www.sammobile.com/news/new-good-lock-home-up-update-brings-five-changes/
- Android Authority, Home Up backup issue: https://androidauthority.com/good-lock-home-up-backup-issues-3714410
- Gadget Hacks, One UI 9 Good Lock beta compatibility: https://samsung.gadgethacks.com/news/one-ui-9-good-lock-compatibility-list-which-modules-work-in-beta/
- SamMobile, Sound Assistant One UI 9.0: https://www.sammobile.com/news/new-good-lock-sound-assistant-update-brings-one-ui-9-0-support/
- SamMobile, Good Lock global launch: https://www.sammobile.com/news/good-lock-global-launch-has-something-in-common-with-one-ui-7-and-it-is-not-good/
- Samsung Remote Test Lab: https://developer.samsung.com/remote-test-lab
- Samsung Dev news, July 2026 RTL devices: https://developer.samsung.com/sdp/news/en/2026/07/29/july-2026-samsung-dev-insight
- Samsung RTL RDB guide: https://developer.samsung.com/remote-test-lab/blog/en/2022/07/13/connect-to-devices-on-remote-test-lab-using-rdb-in-android-studio
- Samsung forum, RDB thread: https://forum.developer.samsung.com/t/remote-debug-bridge/19240
- Samsung MY, iOS to Galaxy with the updated Smart Switch: https://www.samsung.com/my/support/mobile-devices/transfer-data-from-ios-to-galaxy-device/
- Samsung UK, iPhone to Galaxy with Smart Switch: https://www.samsung.com/uk/support/mobile-devices/how-to-transfer-data-from-an-iphone-or-ipad-to-a-new-galaxy-device-with-smart-switch/
- UAD-NG repo: https://github.com/Universal-Debloater-Alliance/universal-android-debloater-next-generation
- UAD-NG releases API: https://api.github.com/repos/Universal-Debloater-Alliance/universal-android-debloater-next-generation/releases
