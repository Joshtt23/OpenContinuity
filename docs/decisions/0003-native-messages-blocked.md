# 0003: Native iMessage inside Google Messages is not a product goal (unrooted)

**Context.** The owner's strongest preference is iMessage inside the native Messages app. Research on AOSP `main` (see `research/android-platform/native-integration-feasibility-2026-11.md`) found:
- Outgoing: `CarrierMessagingService` binds only for **carrier-privileged** packages. `cmd phone cc` requires root plus a non-user build. `CarrierConfigManager.overrideConfig` has been blocked for shell callers since Oct 2025. The only lever is `ITelephony.setCarrierTestOverride` through Shizuku, which is test-only, held in RAM and **lost on reboot**. It also intercepts **SMS only**: RCS bypasses it, and MMS takes a separate path.
- Incoming: only `ISms.injectSmsPdu` (MODIFY_PHONE_STATE, which shell holds) reaches Google Messages, and only as a plain received SMS.
- Default-SMS-role and IMS single registration need privileged or system permissions.

**Decision.** Do not build the product around the native-Messages route. At best it gives a degraded SMS representation (no iMessage semantics, no HD media, no receipts) that dies at every reboot, relies on test APIs Google is tightening, and risks the user's RCS. A research spike on the **emulator only** is allowed to confirm the analysis.

**Fallback.** P4 consolidated app: Google Messages linked-device transport (mautrix `libgm`) plus an Apple transport, with native Telecom and Contacts integration where possible.

**Revisit if.** The emulator spike of the RCS-IMS override route (`setBoundImsServiceOverride` → configured RCS app is selected for outgoing SMS and may call `injectSmsPdu`) works; see `research/apple-interoperability/reconciliation-2026-11-28.md`. Also if OpenBubbles publishes a service interface or its 2.x source, Google adds a messaging-transport extension point, or a rooted research device becomes justified.
