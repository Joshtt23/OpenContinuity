# One UI 9 lock-screen widget picker: third-party allowlist (2026-12-02)

**Claim level: Source-code verified** (decompiled AODService_v80 and DressRoom from the Fold8 Ultra, One UI 9.0, build F976U1UEU3AZI8) + **Samsung hardware tested** (picker on the Fold does not list Stripe MRR).

## Finding
The lock-screen widget picker (DressRoom `com.samsung.android.lockscreen.editor`, `AvailableTileStoreRepositoryImpl`) gets its list from AODService (`IAppWidgetFacade.getWidgetList`). AODService builds it from `getInstalledProvidersForProfile(8705, …)` and then validates each provider:

1. The Samsung metadata bundle (`hidden_semLegacy/Monotone/ColorfulAppWidgetInfo`) must have `widgetSize`, `widgetStyle` and `targetHost` matching the lock host (targetHost 2, sizes 1x1|2x1, monotone). **Our widget passes this step.**
2. `AppWidgetPolicy.isAllowedTile(pkg)` (`t10.a`). It is allowed only if the app is a **system app**, is **signed with the platform key**, or its package **and signing-certificate SHA-256** are in a hard-coded allowlist (`g99`). In this build that list has only `com.sec.android.app.shealth` and `jp.co.rakuten.pay`.

A sideloaded or Play app can't meet any of these three conditions on a stock device, so **Stripe MRR (or any third-party widget) can't be added to the One UI 9 lock screen**. It worked on the Tab S9 FE (One UI 8.5), whose older AODService didn't enforce this.

Also seen: the picker drops `targetCellHeight == 2` tiles except on tablets and the "MultiFold" main screen.

## Options that do not need root
- An ongoing, silent notification from the MRR app with `VISIBILITY_PUBLIC`, so its text still shows while "hide content" is on. It appears in the lock-screen notification list, not as a widget.
- Android 16+ promoted ongoing notification (Live Updates) for the Now Bar. Whether One UI 9 shows third-party Live Updates there is unverified.
- Keep MRR on the home screen (works).

Decompiled sources live in the session scratchpad only, not in the repo.

## Update: Now Bar works (Samsung hardware tested, 2026-12-02)
- The MRR app now posts an Android 16 Live Update: `setRequestPromotedOngoing(true)` + `setShortCriticalText`, with permissions `POST_NOTIFICATIONS` and `POST_PROMOTED_NOTIFICATIONS`. The system set `FLAG_PROMOTED_ONGOING`, but One UI didn't show it: SystemUI's `NotificationEntry.isPromotedState()` uses Samsung's allowed-app list (`NotificationManager.getAllowedOngoingActivityAppList`, the apps under Lock screen → Now bar → Live notifications). Third-party apps on that list include Maps, Perplexity and Google Finance.
- The developer flag **`secure/enable_notification_nowbar_test=1`** (`SettingsHelper.INDEX_DEVELOP_RON_TEST`) makes `isPromotedState()` return true, i.e. stock Android 16 behaviour. After applying it with `profiles/now-bar.json`, **the Stripe MRR pill appears in the lock-screen Now Bar on the Fold.**
- Lock-screen privacy: with "hide content when locked" on, the pill shows only the app name. The app needs "Show content" (Settings → Notifications → App notifications → Stripe MRR → Show or hide content when locked).
- Undo: `rollback.ps1` with the now-bar journal (sets the key back to absent).
