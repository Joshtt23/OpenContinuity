# Plan

## Goal

A maintainable, secure, mostly open-source way to use phone-number iMessage, FaceTime and Find My from an Android phone, and later Windows, without a Mac that must stay on. Research only; see the [README](README.md) for the terms-of-service position.

## Strategy

1. **Reach genuine interoperability first, then build UI.** Every phase ends with a physical test against real Apple devices ([TESTING.md](TESTING.md)).
2. **Mac first, as a reference; relay iPhone next; direct client last.** Each step removes one dependency on Apple hardware.
3. **Reuse upstream code behind provider interfaces** ([ARCHITECTURE.md](ARCHITECTURE.md)). Write new code only where nothing exists.
4. **Test on hardware you already have before buying any.** Both the Mac reference and the relay-less experiment need no extra purchase.
5. **Separate test Apple ID** before any registration attempt.

## Phases

| Phase | Outcome | Exit criterion | Status |
|---|---|---|---|
| 0. Research | Audit, architecture, plans | Documents reviewed | Done |
| 1. Mac reference | BlueBubbles on a Mac, iMessage on the Android phone | P1-03 and P1-04 pass (E5) | **Partial**: Apple ID email handle at E5 (single session); phone-number handle failed ([findings](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md)). Phone-number iMessage moves to Phases 2–3 |
| 2. Relay iPhone | Working self-hosted relay | P2-04 passes | Not started; only if the relay-less path stalls |
| 3. Mac-independent messaging | OpenBubbles + own relay (or relay-less), Mac off | P3-02 (E5), then P3-06 (E6) | Blocked on Phase 2 or the relay-less experiment |
| 4. AppleBridge client | Kotlin app with providers, messaging UI | AppleBridge passes Phase 1/3 tests | Blocked on Phase 3 at E5 |
| 5. FaceTime | Calls via Telecom; web-client media first, native media researched | P5-01 to P5-03 (E5) | Research |
| 6. Find My | Devices + receive people; outgoing as research | P6-01, P6-02 (E5); P6-03 only if a path emerges | Research |
| 7. Native/desktop integration | Contacts, share sheet, DeX, Windows, integration with the rest of this repo | Per-feature E4/E5 | Not started |
| 8. Hardening | Audits, soak tests, rollback | E6 on core messaging | Not started |

Phase 3 deliberately uses the **existing OpenBubbles app** before AppleBridge has its own client. That shows the transport works with a real carrier number and relay before any code is written against it.

## Approach to validation data

Phone-number iMessage without a Mac needs validation data from somewhere (see [validation data](../../research/apple-interoperability/validation-data-2026-12.md)). Two tracks:

- **(a) Reliable path:** a dedicated always-on relay iPhone ([HARDWARE.md](HARDWARE.md#relay-iphone)), with the phone's real identity tried before ValidationRelay-plus's "Report as Mac" fallback.
- **(b) Research path:** relay-less validation running on the Android phone itself, to remove the iPhone later.

Try (b) first, since it needs no purchase; fall back to (a) if it stalls.

## Next experiments

### Phase 1 leftovers

- [ ] Find out where messages to an unregistered number land (blue or green on the sender's iPhone; which device receives them). If blue, messages from iPhone users may be going to an old Apple device.
- [ ] P1-05 (attachments) and P1-06 (Mac asleep) with a genuine Apple counterpart on a separate test Apple ID.
- [ ] Optional, as a documented security trade-off: SIP off for BlueBubbles Private API (tapbacks, replies, typing, effects, FaceTime detection). Needs physical access to the Mac's Recovery mode.

### Relay-less experiment on the Android phone

Goal: phone-number iMessage with **no relay iPhone**.

**Do not experiment on a main Apple ID.** A failed or abusive registration can get an account flagged ([THREAT_MODEL.md](THREAT_MODEL.md) T5). Use a dedicated Apple ID that will own the phone-number handle.

Tooling: drive the phone from a computer over adb (wireless debugging) for APK installs and `logcat`, which is how registration failures get diagnosed.

- [ ] Pair adb with the phone.
- [ ] Install the public OpenBubbles app (Apache-2.0).
- [ ] **Milestone A: direct iMessage for an email handle, Mac-independent.** Use a Mac's hardware-info export once to seed validation data and import it into OpenBubbles on the phone. This confirms the direct stack works end to end on the phone. The Mac is then not needed, but it still cannot register the number.
- [ ] **Milestone B: phone-number registration from the phone's SIM.** Attempt SMS registration (`REG-REQ`). Capture every step and error via logcat. This is the step that fails upstream in issue #278.
  - If it succeeds: relay-less works; no relay purchase needed.
  - If it fails: record the failure point, then fall back to a relay iPhone.

### Fallback: Phase 2 relay

- [ ] Acquire a relay iPhone per [HARDWARE.md](HARDWARE.md#buying-a-relay-iphone).
- [ ] Deploy a self-hosted registration-relay broker on the Windows host (TLS, overlay network only).
- [ ] P2-01 to P2-05.

### Then: Phase 3

- [ ] Sustained phone-number messaging with the Mac off: P3-02 to P3-05.
- [ ] If it works: start the 14-day soak (P3-06) and move on to Phase 4 in parallel.

### Research tracks (in parallel, no code commitment)

- [ ] If OpenBubbles' own validation path fails, look at open-madrid or an on-device anisette + NAC, run locally and never committed here.
- [ ] Build rustpush from source at a pinned commit, outside this repo, and record whether `certs/legacy-fairplay` activation still works (would move direct messaging to E2/E4 without closed parts).
- [ ] Follow OpenBubbles issue #281 (open-sourcing the 2.0 frontend) and rustpush licensing.
- [ ] FaceTime: read `rustpush/src/facetime.rs` and `avconference.rs` in depth; prototype a core-telecom call wrapper around the WebView path.
- [ ] Find My: prototype FMIP device listing (pyicloud flow) from Kotlin.
- [ ] Track FindMy.py PR #279 (accessory-network fix).

## Open questions

- Whether ValidationRelay-plus's "Report as Mac" (fabricated identity) is acceptable if real-iPhone validation fails. Decide after P2-04.
- Scope of integration with the rest of this repo and Windows. Define before Phase 7.

## What is not planned

- Own servers or cloud services.
- Becoming the default SMS app.
- Location spoofing.
- Third-party hosted relays.
- A Kotlin rewrite of the Apple protocols.
