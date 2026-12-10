# Native integration of a third-party transport (iMessage/FaceTime via unofficial backend) into stock Samsung/Google apps — unrooted feasibility

**Device model:** Samsung Galaxy Z Fold8 Ultra, Android 16/17 (One UI 8/9), **unrooted**, production **user** build.
**Attacker/integrator tools:** ordinary app, ADB shell (UID 2000), Shizuku (runs service as shell UID 2000).
**Date of research:** 2026-11-28.
**Claim labels:** `Documented` (official docs), `Source-verified` (AOSP code quoted below), `Community report` (press/forum/3rd-party), `Hypothesis` (my inference).

AOSP code quoted is from `main` branch of the Google source mirror (android.googlesource.com), fetched 2026-11-28. Line numbers are from those fetched revisions and will drift between releases.

---

## 0. Two facts that gate everything

**(a) Shell UID holds `MODIFY_PHONE_STATE`.** `Source-verified`. `frameworks/base/packages/Shell/AndroidManifest.xml` declares `<uses-permission android:name="android.permission.MODIFY_PHONE_STATE"/>` (line 257) and `com.android.shell` is a priv-app, so the permission (protectionLevel `signature|privileged|role`, `core/res/AndroidManifest.xml` line ~3005) is granted to UID 2000. **Shizuku invokes binder transactions as this UID.** This is the single most important lever: any telephony binder method whose only guard is `MODIFY_PHONE_STATE` is reachable from an ordinary app *through Shizuku*, even though the app itself can never hold that permission (it is not a runtime permission and cannot be `pm grant`-ed).

**(b) `cmd phone cc …` is dead on this device.** `Source-verified`. `packages/services/Telephony/.../TelephonyShellCommand.java` `handleCcCommand()`:
```java
// Only allowed in rooted device in a non user build.
if (!UserHandle.isSameApp(Binder.getCallingUid(), Process.ROOT_UID)
        || TelephonyUtils.IS_USER) {
    getErrPrintWriter().println("cc: Permission denied.");
    return -1;
}
```
Requires **ROOT_UID AND a non-user build**. Shell UID is 2000 (not root) and a retail Samsung is `IS_USER==true`, so `cc get-value/set-value/set-values-from-xml` is categorically denied. Rules out the `cmd phone cc set-value KEY_CARRIER_CERTIFICATE_STRING_ARRAY …` idea entirely.

---

## 1. CarrierMessagingService — binding for OUTGOING SMS

### What the platform requires to bind a 3rd-party CarrierMessagingService
`Source-verified`. `frameworks/opt/telephony/.../SMSDispatcher.java`:
- `sendSmsByCarrierApp()` (≈L1768) and `sendMultipartText()` (≈L1988) call `getCarrierAppPackageName()`; only if it returns non-null does `SmsSender.sendSmsByCarrierApp()` bind via `CarrierMessagingServiceWrapper.bindToCarrierMessagingService()`.
- `getCarrierAppPackageName()` (L3160):
```java
CarrierPrivilegesTracker cpt = mPhone.getCarrierPrivilegesTracker();
...
List<String> carrierPackages = cpt.getCarrierPackageNamesForIntent(
        new Intent(CarrierMessagingService.SERVICE_INTERFACE));
if (carrierPackages != null && carrierPackages.size() == 1) {
    return carrierPackages.get(0);
}
// else fall back to an ImsService implementing RCS that also implements CarrierMessagingService
return CarrierSmsUtils.getImsRcsPackageForIntent(mContext, mPhone, ...);
```
So the package must **(i)** declare a `<service>` with `android.service.carrier.CarrierMessagingService` intent filter, **and (ii)** hold **carrier privileges** (`getCarrierPackageNamesForIntent` only returns packages whose signing cert matches a `UiccAccessRule`). `CarrierPrivilegesTracker.getCarrierPackageNamesForIntent()` (L1121) filters resolved packages by `getCarrierPrivilegeStatusForPackage()`. The alternate path (ImsService-RCS) additionally requires being the configured RCS ImsService — unreachable unrooted (see §7).

Note: exactly one carrier-privileged candidate must resolve (`size()==1`); if the real carrier app is also privileged you get a collision.

### Where carrier privilege comes from (and whether shell can grant it)
`Source-verified`. `CarrierPrivilegesTracker` matches a package cert against three rule sources, checked in `isPackageMaybePrivileged()` / `getPackagePrivilegedStatus()` (L840–1035):
1. **UICC rules** — ARA-M certs on the SIM. Not writable unrooted.
2. **CarrierConfig rules** — `KEY_CARRIER_CERTIFICATE_STRING_ARRAY`, loaded in `getCarrierConfigRules()` (L515): decoded only if `mCarrierConfigManager.isConfigForIdentifiedCarrier(carrierConfigs)` is true.
3. **Test-override rules** — `mTestOverrideRules`; **"Non-null (whether empty or not) test override rule will ignore the UICC and CC rules"** (comment at L843).

**Route A — override `KEY_CARRIER_CERTIFICATE_STRING_ARRAY` via `CarrierConfigManager.overrideConfig`.** `ICarrierConfigLoader.overrideConfig(subId, overrides, persistent)` is guarded only by `@EnforcePermission(MODIFY_PHONE_STATE)` (`CarrierConfigLoader.java` L1445–1447; AIDL confirms `@EnforcePermission("MODIFY_PHONE_STATE")`). Shell holds it, so **historically reachable via Shizuku**.
   - **Persistence:** `persistent=false` lives only in `mOverrideConfigs[phoneId]` (RAM) → cleared on reboot/process restart. `persistent=true` writes XML (`saveConfigToXml(..., OVERRIDE_PACKAGE_ADDITION, …)` L1467) and is restored on boot in `EVENT_DO_FETCH_DEFAULT` (L298) — i.e. a persistent override *does* survive reboot. `Source-verified`.
   - **BUT blocked since Oct 2025.** `Community report` (Android Authority, Oct–Nov 2025; corroborated by PiunikaWeb, GadgetHacks): Google's October 2025 update "added a check to the overrideConfig API, blocking access if the calling process was the shell user," producing `overrideConfig cannot be invoked by shell`. This is exactly what killed Pixel IMS (§3). The explicit shell rejection was not present in the `main` revision I fetched (the `@EnforcePermission` still reads `MODIFY_PHONE_STATE`), so it likely landed in a release/QPR branch or via a hidden check; treat "shell overrideConfig works" as **false on a patched Android 16/17 build**. `Hypothesis` that it is permanently closed.
   - Also note even unblocked it needs `isConfigForIdentifiedCarrier` true, so the override bundle must carry carrier-identifying fields.

**Route B — `setCarrierTestOverride` (test-only carrier-privilege rules).** `Source-verified` + `Hypothesis` for reachability. `PhoneInterfaceManager.setCarrierTestOverride(...)` (L10278) calls only `enforceModifyPermission()` → `MODIFY_PHONE_STATE` (L3935). It forwards `carrierPrivilegeRules` to `cpt.setTestOverrideCarrierPrivilegeRules()`, which sets `mTestOverrideRules` that *override* UICC+CC checks. Shell holds `MODIFY_PHONE_STATE`, so an app **through Shizuku** can call `ITelephony.setCarrierTestOverride(subId, …, carrierPrivilegeRules=<hash of its own signing cert>, …)` and thereby make itself carrier-privileged for CarrierMessagingService binding.
   - **Persistence:** `handleSetTestOverrideRules()` (L1006) stores in-memory only → **lost on reboot and on phone-process death**; must be re-applied each boot while Shizuku runs. `Source-verified`.
   - **Test-only:** API is `@TestApi/@hide`. There is **no `cmd phone` wrapper** for the rules variant; `set-carrier-service-package-override` exists but `setTestOverrideCarrierServicePackage` "requires the provided package to be carrier privileged" already, so it cannot bootstrap privilege by itself.
   - No user-build block is present in this path (unlike `cc`). `Source-verified`.

### Does Google Messages RCS bypass CarrierMessagingService?
`Source-verified` + `Documented`. Yes. The CarrierMessagingService outgoing hook is inside `SMSDispatcher` (the legacy SMS/PDU path). RCS in Google Messages runs over Jibe/IMS and does **not** traverse `SMSDispatcher`, so intercepting outgoing sends here only catches **SMS fallback**, never RCS.

### Does MMS go through it?
`Source-verified` (by absence) + `Documented`. Not through `SMSDispatcher`. MMS send/download uses a separate `CarrierMessagingService.onSendMms/onDownloadMms` path via `MmsService`, gated by the same carrier-privilege requirement. So a carrier-privileged app can also hook MMS, but it is a different method, not the SMS one quoted above.

### Verdict Q1
Binding a 3rd-party CarrierMessagingService for **outgoing SMS** is reachable unrooted **only** by granting the app carrier privileges via `setCarrierTestOverride` through Shizuku (Route B) — **non-persistent, test-only, re-applied every boot**. Route A (`overrideConfig`) is blocked for shell since Oct 2025 and the `cc` shell command is user-build-blocked. It intercepts **SMS only**; RCS and MMS do not use this path.

---

## 2. Incoming path — getting a message INTO Google Messages

### The normal barriers
`Source-verified`.
- `SMS_DELIVER` broadcast is sent **only by the platform** to the default SMS app (`InboundSmsHandler`); apps cannot `am broadcast -a android.provider.Telephony.SMS_DELIVER` because `BROADCAST_SMS` is `signature` (`core/res/AndroidManifest.xml` ~L6740) and the receiver is protected.
- Writing to the Telephony provider needs the default-SMS role: `SmsProvider.insertInner()` path uses `ProviderUtil.isAccessRestricted()` = `!isSystemOrPhone(uid) && !isDefaultSmsApplication(...)`. The `WRITE_SMS` app-op backing is `MODE_IGNORED` by default with `setDisableReset(true)` (`AppOpsManager.java` L2741). Even if you held the (deprecated, `normal`, `removed`) `WRITE_SMS` permission, inserting into `content://sms` does **not** generate the `SMS_DELIVER` that makes Messages render a received message — at best it mutates the DB. Also the provider is `android:singleUser` with `readPermission READ_SMS`; non-default writers are second-class.
- `CarrierServicesSmsFilter.onReceiveTextSms` (the inbound carrier hook) can only **drop or pass** an already-received SMS (`RECEIVE_OPTIONS_DEFAULT`); it cannot synthesize a new inbound message. `Source-verified`.

### The reachable injection: `injectSmsPdu` via Shizuku
`Source-verified` (code) + `Hypothesis` (end-to-end behavior). `IccSmsInterfaceManager.injectSmsPdu()`:
```java
public void injectSmsPdu(byte[] pdu, String format, PendingIntent receivedIntent) {
    if (mContext.checkCallingOrSelfPermission(android.Manifest.permission.MODIFY_PHONE_STATE)
            != PackageManager.PERMISSION_GRANTED) {
        mSmsPermissions.enforceCallerIsImsAppOrCarrierApp("injectSmsPdu");
    }
    ...
    mDispatchersController.injectSmsPdu(pdu, format, false /* isOverIms */, ...);
}
```
First guard is **`MODIFY_PHONE_STATE`** — which **shell holds**. Exposed on the `ISms` binder (`SmsController.injectSmsPduForSubscriber`, L678, which only adds a telephony-feature check). `injectSmsPdu` feeds `SmsDispatchersController.injectSmsPdu` → `InboundSmsHandler`, which runs the **real inbound pipeline and dispatches `SMS_DELIVER` to the default SMS app**. So an app, **through Shizuku (shell UID → MODIFY_PHONE_STATE)**, can call `ISms.injectSmsPduForSubscriber(subId, pdu, "3gpp", sentIntent, deliveryIntent)` and Google Messages will show it as a **received SMS**. No default-SMS role, no root needed.
- There is **no `cmd phone` subcommand** for inject (grep of TelephonyShellCommand: none), so it must be a direct binder call via Shizuku, not a plain `adb shell cmd`.
- Caveat: the PDU must be a valid 3GPP/3GPP2 SMS-DELIVER. Content is limited to SMS semantics (text/MMS-notification), not RCS richness. `Hypothesis`: works for plain text; media/reactions would degrade.

### Verdict Q2 / native iMessage-in-Google-Messages
**Technically feasible unrooted to make Google Messages display injected inbound "SMS" and (via §1 Route B) reroute outbound SMS to an external backend — but only as degraded SMS/MMS, not as RCS, and only while Shizuku is alive.** You can build an "iMessage-over-SMS-looking" bridge that appears natively in Google Messages. You **cannot** make it appear as a native RCS chat, and every leg depends on Shizuku running (lost on reboot). This is fragile, test-API-dependent, and not a supported or durable integration.

---

## 3. Pixel IMS (kyujin-cho/pixel-volte-patch)

- **Mechanism:** `Documented` (repo README). Uses the internal `telephony.ICarrierConfigLoader.overrideConfig()` API **through Shizuku** to force VoLTE carrier-config keys; checks `ImsManager.isVolteEnabledByPlatform()`. Same `overrideConfig` binder analyzed in §1 Route A (shell holds `MODIFY_PHONE_STATE`).
- **Android 16/17 status:** `Community report` (Android Authority, PiunikaWeb, GadgetHacks, Oct–Nov 2025). Google's **October 2025** update added a shell-UID check to `overrideConfig` → `overrideConfig cannot be invoked by shell`, breaking the Shizuku method. Repo issue #398 / FAQ: on **Android 16 QPR2 Beta 3+** the patch "may be reset on reboot" and must be re-run. Workarounds reported: an Instrumentation-component indirection (vvb2060 patched build; applies config when Shizuku starts) and a TakaiSaisei build that avoids Shizuku. All non-root workarounds still die on reboot because Shizuku stops at restart.
- **Samsung:** `Community report` — **no evidence it works on Samsung.** The project targets Tensor Pixels (Android 11+); searches returned zero Samsung success reports. Samsung carrier-config/IMS is managed by Samsung's own stack; the override keys and `isVolteEnabledByPlatform` gating differ. `Hypothesis`: even where the binder call succeeds, Samsung's IMS may ignore AOSP carrier-config VoLTE keys.
- **Bearing on this project:** confirms §1 Route A (`overrideConfig` via shell) is the exact API Google shut down for shell callers, reinforcing that carrier-config overrides are not a durable unrooted lever on current builds.

---

## 4. Managed ConnectionService (CAPABILITY_CALL_PROVIDER, not self-managed)

### Registration requirements
`Source-verified`. `packages/services/Telecomm/.../TelecomServiceImpl.java` `registerPhoneAccount()` (L880):
- `enforcePhoneAccountModificationForPackage()` (L3203): passes if caller holds `MODIFY_PHONE_STATE` **OR** (the device has `FEATURE_CONNECTION_SERVICE` via `enforceTelecomFeature()` **and** the account belongs to the caller's own package). Phones have the telecom feature, so **an ordinary app can register a managed `CAPABILITY_CALL_PROVIDER` account for its own package with no special permission.** `REGISTER_CALL_PROVIDER` is no longer enforced here (only `CAPABILITY_SIM_SUBSCRIPTION` → `enforceRegisterSimSubscriptionPermission()`, L908, and self-managed → `enforceRegisterSelfManaged()`).
- So a managed call-provider account is **registerable unrooted**. `Source-verified`.

### Enabling / user action
`Documented` + `Community report`. A managed (non-SIM) call-provider account is **disabled by default**; the user must enable it under **Settings → (Connections/Calls) → Calling accounts / "Calls" → Calling accounts**. Google Voice, Signal (older managed mode), and SIP accounts all appear there. Until enabled, Telecom will not route outgoing calls or show it in the account picker.

### Samsung dialer behavior
`Community report` + `Hypothesis`.
- Samsung Phone (`com.samsung.android.dialer`) historically **does** surface enabled managed `CAPABILITY_CALL_PROVIDER` accounts in its "Calling accounts" settings and account picker (this is how Google Voice / SIP worked on Galaxy). `Community report` (general Android/Samsung behavior; no single authoritative citation found).
- **In-call UI / `Connection.VideoProvider`:** `Hypothesis` — risky. Samsung's in-call UI renders its own surfaces. Third-party **managed** accounts generally get the standard audio in-call UI, but **video** via `Connection.VideoProvider` for a third-party account is **not reliably rendered** by OEM dialers; Samsung's video-call button is wired to specific providers.
- **Samsung's video-call button mechanism:** `Community report` (Beebom, One UI 9 beta, 2025): One UI 9 beta adds the default dialer integrating/showing VoIP calls from specific apps — **"currently limited to WhatsApp and Google Meet."** This is an **allowlist** mechanism, not an open `VideoProvider` API, implying third-party video accounts are **not** generically shown. `Documented` (AOSP, source.android.com "Support third-party calling apps"): Android 17 (API 37) devices with the dialer role must support per-app VoIP call-log integration controls — but that governs call-log entries, not arbitrary video in-call UI.
- Reports: Signal/WhatsApp use **self-managed** ConnectionService (CAPABILITY_SELF_MANAGED) and render **their own** in-call UI — they do **not** rely on Samsung's dialer UI. Google Voice uses a managed account and appears in the picker but uses standard audio UI. `Community report`.

### Verdict Q4
Registering a managed call-provider account is reachable unrooted; **the user must manually enable it in Calling accounts.** Samsung's picker will likely list it for audio, but **do not expect Samsung's in-call UI to render a third-party `VideoProvider`** — Samsung's video/Meet button is an allowlist (WhatsApp, Google Meet as of One UI 9 beta). For a FaceTime-like experience, self-managed + your own full-screen in-call UI is the realistic route (but that is not "native Samsung dialer UI").

---

## 5. Contacts Provider custom data rows / sync adapters on Samsung

- **What's needed:** `Documented` (developer.android.com Contacts Provider). Create an account type with an authenticator + a **sync adapter**, and declare custom `Data` MIME-type rows; the UI action/label/icon come from a `contacts.xml` (`<ContactsSource>` / `<ContactsDataKind>`) resource referenced by the sync-adapter metadata. This is exactly how WhatsApp/Signal/Telegram show "Message via …" rows.
- **Samsung rendering:** `Community report` — **inconsistent / not guaranteed.** Samsung Contacts is a custom app, not AOSP Contacts. Reports: (a) custom-account contacts stopped appearing in Samsung Contacts after an **Aug 2021** security patch (Android 11) while Google Contacts still showed them; a Samsung ContactProvider bug for read-only providers, partly fixed in Android 12; (b) a custom MIME row that shows on HTC/emulator rendered on Samsung only in a generic **"Connected via"** section **without a clickable icon** — i.e. Samsung may list the row but not honor the custom action/icon the way AOSP does.
- **Verdict Q5:** `Hypothesis` — The standard sync-adapter + `contacts.xml` custom-MIME approach is registerable unrooted and *may* produce a row in Samsung Contacts, but **Samsung does not reliably render third-party custom-action rows/icons** the way AOSP Contacts does. Must be tested on the exact One UI 8/9 build; behavior is version-dependent and has regressed before.

---

## 6. mautrix-gmessages

- **Status/license/language:** `Documented` (repo). Active (800+ commits, 2025 PRs). **License AGPL-3.0** (+ LICENSE.exceptions). Written in **Go** (go.mod; topics go/golang). A **Matrix↔Google Messages puppeting bridge**.
- **`libgm` standalone:** `Source-verified` (repo tree) + `Hypothesis`. `pkg/libgm` exists as a Go package implementing the Google Messages **web** protocol: `client.go`, `pair.go`/`pair_google.go` (QR + Google-account pairing), `longpoll.go` (receive), `methods.go`/`http.go` (send), `media.go`, `crypto/`, `gmproto/` (protobuf). It is importable as a Go package independent of the Matrix glue (the bridge imports it), but it has no standalone README/`go.mod` of its own — it ships inside the bridge module, so "standalone use" means vendoring/importing `go.mau.fi/mautrix-gmessages/pkg/libgm`. **AGPL applies** to any product embedding it.
- **Features:** `Documented` (ROADMAP.md). Plain text, media/files, replies (RCS), reactions (RCS), typing (RCS), read receipts (incl. groups, RCS), message deletions (own device only). Mirrors whatever the user's phone's Google Messages supports (SMS + RCS).
- **Runs on Android?** `Hypothesis`. It is a server-side bridge that drives the **Google Messages web pairing** — it needs the user's **phone to stay online and paired** (same model as messages.google.com/web). It is Go, so `gomobile` compilation is conceivable, but it is architected as a **companion service**, not an on-device app; practically you'd run `libgm` in a service that pairs with the phone's Google Messages. For *this* project, note it bridges **Google Messages (RCS/SMS)**, not iMessage — relevant only as the RCS side.
- **Google enforcement:** `Community report` — the repo/README surface **no** documented bans; general risk exists (unofficial web-pairing client) but no enforcement action was found in sources.

---

## 7. AOSP RCS: TestRcsApp / ImsTestService / single registration

- `Source-verified`. `PERFORM_IMS_SINGLE_REGISTRATION` (`core/res/AndroidManifest.xml` ~L1460) has protectionLevel **`internal|role`** with the comment: **"Only granted if the application is a system app AND is in the Default SMS Role. Revoked when taken out of the Default SMS Role."** An unrooted side-loaded app is **not** a system app, so it can never hold this permission.
- `Documented`. `ACCESS_RCS_USER_CAPABILITY_EXCHANGE`, `BIND_IMS_SERVICE` and the ImsService/RCS feature registration are `signature|privileged` — require platform signature or `/system/priv-app` placement. AOSP's `TestRcsApp`/`ImsTestService` are build-time test artifacts signed/placed with platform privileges; they are not installable-as-privileged on a retail device without root/custom image.
- **Verdict Q7:** `Source-verified` — AOSP single-registration RCS (becoming the device's RCS ImsService) is **not reachable unrooted.** This also closes the `getCarrierAppPackageName()` RCS-ImsService fallback in §1.

---

## Feasibility matrix

| # | Route | Core requirement | Reachable unrooted? | Evidence |
|---|-------|------------------|---------------------|----------|
| 1A | Carrier privilege via `CarrierConfigManager.overrideConfig` (`KEY_CARRIER_CERTIFICATE_STRING_ARRAY`) | `MODIFY_PHONE_STATE` (shell has it) via Shizuku | **No (blocked since Oct 2025)** | `CarrierConfigLoader` L1445 `@EnforcePermission(MODIFY_PHONE_STATE)`; AndroidAuthority Oct-2025 shell block |
| 1B | `cmd phone cc set-value/-values-from-xml` | ROOT_UID **and** non-user build | **No** | `TelephonyShellCommand.handleCcCommand()` "Only allowed in rooted device in a non user build" |
| 1C | Carrier privilege via `setCarrierTestOverride(...carrierPrivilegeRules...)` through Shizuku | `MODIFY_PHONE_STATE` only; test-only; in-RAM | **Yes, but non-persistent (lost on reboot), test-API** | `PhoneInterfaceManager.setCarrierTestOverride` L10278 → `enforceModifyPermission`; `CarrierPrivilegesTracker` mTestOverrideRules L843/L1006 |
| 1D | Bind 3rd-party CarrierMessagingService for outgoing SMS (after 1C) | carrier privilege + CarrierMessagingService intent-filter | **Yes (depends on 1C); SMS only, not RCS/MMS-path** | `SMSDispatcher` L1768/L3160 |
| 2A | `am broadcast SMS_DELIVER` | `BROADCAST_SMS` (signature) | **No** | `core/res/AndroidManifest.xml` BROADCAST_SMS signature |
| 2B | Write inbound into Telephony provider | default-SMS role / system | **No (and no SMS_DELIVER generated)** | `ProviderUtil.isAccessRestricted`; `AppOpsManager` OP_WRITE_SMS MODE_IGNORED |
| 2C | `ISms.injectSmsPduForSubscriber` through Shizuku → Google Messages shows inbound SMS | `MODIFY_PHONE_STATE` (shell has it) | **Yes (SMS semantics only)** | `IccSmsInterfaceManager.injectSmsPdu` L673; `SmsController` L678 |
| 3 | Pixel IMS VoLTE via `overrideConfig`/Shizuku | shell overrideConfig | **No on patched A16/17; never shown on Samsung** | repo README; AndroidAuthority/PiunikaWeb Oct-2025 |
| 4A | Register **managed** `CAPABILITY_CALL_PROVIDER` account | own-package + telecom feature (no special perm) | **Yes** | `TelecomServiceImpl.registerPhoneAccount` L880, `enforcePhoneAccountModificationForPackage` L3203 |
| 4B | User enables it in "Calling accounts" | manual user toggle | **Yes (manual)** | Documented Telecom behavior |
| 4C | Samsung dialer renders 3rd-party `Connection.VideoProvider` in-call video | Samsung allowlist (WhatsApp/Meet) | **No / unknown** | Beebom One UI 9 beta; source.android.com |
| 5 | Samsung Contacts shows custom-MIME action row via sync adapter + contacts.xml | sync adapter + ContactsSource | **Unknown — unreliable on Samsung** | dev.android.com Contacts Provider; Samsung forum/SO regressions |
| 6 | Embed mautrix `libgm` (Go) for Google Messages RCS | companion service, phone paired; AGPL | **Yes as a service (not on-device app); RCS side only, not iMessage** | repo tree pkg/libgm; ROADMAP; AGPL-3.0 |
| 7 | Become device RCS ImsService / single registration | `PERFORM_IMS_SINGLE_REGISTRATION` (internal\|role, system+SMS-role), BIND_IMS_SERVICE (signature\|privileged) | **No** | `core/res/AndroidManifest.xml` L1460; privileged IMS perms |

---

## Bottom-line verdict

A **native, durable iMessage/FaceTime-in-stock-Samsung-apps** integration is **not feasible unrooted**. The only reachable levers all collapse to *SMS semantics or self-rendered UI*, and the richest ones are test-only and die on reboot:

- **Outgoing SMS interception** is possible only by self-granting carrier privilege through `setCarrierTestOverride` via Shizuku (test API, in-RAM, re-applied every boot). `overrideConfig` and `cmd phone cc` are both closed on a retail Android 16/17 user build.
- **Incoming** messages can be injected into Google Messages via `ISms.injectSmsPdu` through Shizuku (shell's `MODIFY_PHONE_STATE`) — but only as **plain SMS**, never native RCS.
- **Calls:** a managed call-provider account registers and (once the user enables it) shows in Samsung's picker for **audio**; Samsung's in-call **video** is an OEM allowlist (WhatsApp/Google Meet), so a FaceTime-like native video button is out — fall back to self-managed + your own in-call UI.
- **Contacts** custom-action rows are standard but **render unreliably** on Samsung Contacts.
- **RCS single-registration** (becoming the RCS stack) is firmly system-only.
- **mautrix-gmessages** is an AGPL **Go companion bridge** for Google Messages RCS/SMS (not iMessage) and is not an on-device solution.

Everything workable hinges on **Shizuku staying alive** (it stops at reboot on unrooted devices) and on **test/hidden APIs** Google is actively tightening (the Oct-2025 shell block on `overrideConfig` is the clearest signal). Treat all of §1C/§2C as brittle research hacks, not a shippable native integration.

---

## Sources

AOSP (android.googlesource.com, `main`, fetched 2026-11-28):
- `frameworks/opt/telephony/.../SMSDispatcher.java` — getCarrierAppPackageName L3160, sendSmsByCarrierApp L1768, sendMultipartText L1988
- `frameworks/opt/telephony/.../CarrierPrivilegesTracker.java` — test-override L843/L1006, CC rules L515, getCarrierPackageNamesForIntent L1121
- `frameworks/opt/telephony/.../CarrierSmsUtils.java` — getImsRcsPackageForIntent
- `frameworks/opt/telephony/.../CarrierServicesSmsFilter.java` — inbound filter (drop/pass only)
- `frameworks/opt/telephony/.../IccSmsInterfaceManager.java` — injectSmsPdu L673
- `frameworks/opt/telephony/.../SmsController.java` — injectSmsPduForSubscriber L678
- `frameworks/opt/telephony/.../SmsPermissions.java` — enforceCallerIsImsAppOrCarrierApp L87
- `packages/services/Telephony/.../TelephonyShellCommand.java` — handleCcCommand (user-build block), set-carrier-service-package-override
- `packages/services/Telephony/.../CarrierConfigLoader.java` — overrideConfig L1445 (@EnforcePermission MODIFY_PHONE_STATE), persistent XML L1467/L298
- `packages/services/Telephony/.../PhoneInterfaceManager.java` — setCarrierTestOverride L10278, enforceModifyPermission L3935, setCarrierServicePackageOverride L10307
- `frameworks/base/telephony/.../ICarrierConfigLoader.aidl` — @EnforcePermission("MODIFY_PHONE_STATE") overrideConfig
- `frameworks/base/core/java/android/service/carrier/CarrierMessagingServiceWrapper.java` — bindToCarrierMessagingService L81
- `packages/providers/TelephonyProvider/.../SmsProvider.java` + `ProviderUtil.java` — isAccessRestricted, insert path
- `frameworks/base/core/java/android/app/AppOpsManager.java` — OP_WRITE_SMS MODE_IGNORED L2741
- `frameworks/base/packages/Shell/AndroidManifest.xml` — MODIFY_PHONE_STATE L257, REGISTER_CALL_PROVIDER L262, etc.
- `frameworks/base/core/res/AndroidManifest.xml` — PERFORM_IMS_SINGLE_REGISTRATION (internal|role) L1460, BROADCAST_SMS (signature) L6740, MODIFY_PHONE_STATE, REGISTER_CALL_PROVIDER, BIND_CARRIER_SERVICES
- `packages/services/Telecomm/.../TelecomServiceImpl.java` — registerPhoneAccount L880, enforcePhoneAccountModificationForPackage L3203

Primary docs:
- developer.android.com — Contacts Provider; TelecomManager / PhoneAccount
- source.android.com — Support third-party calling apps (self-managed vs managed; Android 17 call-log controls)

Repos:
- github.com/kyujin-cho/pixel-volte-patch — README.en.md; FAQ/issue #398
- github.com/mautrix/gmessages — ROADMAP.md; pkg/libgm tree; AGPL-3.0 LICENSE

Press / community (dated 2025–2026):
- androidauthority.com "Pixel IMS broken by October update" / "update fix" (shell overrideConfig block)
- piunikaweb.com (2025-10-10) VoLTE/VoWiFi Pixel IMS workaround
- android.gadgethacks.com — Google blocks Pixel VoLTE
- gadgets.beebom.com — One UI 9 beta dialer WhatsApp/Google Meet call integration
- forum.developer.samsung.com / Stack Overflow — custom contacts rows not shown on Samsung Contacts (Aug-2021 regression; "Connected via" section)
