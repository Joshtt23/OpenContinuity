# Validation Data: relay iPhone vs generating it without one (2026-12)

Part of the [AppleBridge](../../docs/apple-bridge/README.md) workstream. Educational and research use only. Research note, 2026-12-04. Based on the [repository audit](repository-audit-2026-12.md); all claims are Source-code verified or Community reports, and nothing here is tested (E1 at most).

This answers the central question: **for phone-number iMessage without a Mac, must you rely on a relay iPhone, or can Apple's "validation data" be generated without one?**

Short answer: **both are possible. A dedicated always-on relay iPhone is the reliable path that can be proven today. Generating the data without one (relay-less) is real, exists upstream, and would remove the iPhone, but it is experimental and breaks often. Plan on the relay; research the relay-less path in parallel; switch when it is proven.**

## What "registration" actually needs

Registering an iMessage handle (phone number or Apple ID) takes several independent pieces. Only one of them is what a relay provides.

| Piece | What it is | Where it can run |
|---|---|---|
| 1. Account auth | Apple ID login + 2FA, or phone-number auth | Any device |
| 2. Anisette / ADI | Per-"machine" identity data from Apple's ADI provisioning | A computer running Apple's ADI library (a "ClearADI"/anisette server), self-hostable |
| 3. **Validation data (NAC)** | A per-session blob proving the request comes from genuine Apple hardware | **This is the hard part.** A relay iPhone, or an emulator/reimplementation running on the Android phone (or a computer) |
| 4. Albert activation cert | FairPlay device certificate / signing | rustpush ships `certs/legacy-fairplay`; works in public CI |
| 5. SMS gateway handshake | `REG-REQ` sent over the SIM; ties the number to the identity | **The Android phone's own SIM** (already in `openbubbles-app` Kotlin) |

The relay iPhone's **only** job is piece 3. Pieces 1, 4 and 5 never need Apple hardware; piece 2 needs Apple's ADI code but can run on the phone itself (ClearADI).

So if piece 3 can be produced on the Android phone itself, no iPhone or second device is needed at all.

## Can piece 3 be produced without Apple hardware?

Yes, in principle, and it does not require cracking OpenBubbles' specific closed binary. The algorithm is already public in two forms:

- **Binary emulation (the pypush lineage).** Run Apple's own `IMDAppleServices` Mach-O under an emulator, feeding it a set of hardware identifiers. This runs Apple's real code, so it is correct by construction, but it is sensitive to Apple updates and needs the binary. pypush's old `sms-registration` branch did exactly this.
- **Algorithm reimplementation (open-madrid).** The NAC/"absinthe" and ClearADI algorithms transcribed to Kotlin, running natively with no emulator. open-madrid has this today. Its catch is provenance: it is transcribed from OpenBubbles' closed binary.

OpenBubbles itself keeps piece 3 closed (the `OpenAbsinthe-Stub` submodule is empty) **on purpose**: partly so Apple can't easily patch it, partly as the basis of their paid hosted service. That is a business and cat-and-mouse choice, not a cryptographic secret. So the problem is not discovery; it is **getting an existing open emulation working and keeping it working**. The keeping-it-working part is the whole difficulty, and it is exactly why real Apple hardware (a relay) is more durable.

### Why it's not the default

The relay-less path is fragile against Apple's server-side changes. The live evidence:

- OpenBubbles **issue #278** shows registration failing before the phone-number step: `Failed to parse Albert Cert!`, then "Token not found"; the SMS-less path fails with `missing field 'challenge'`. This happens across carriers, not just AT&T.
- OpenBubbles deliberately **moved away** from open emulation toward relays and their hosted service.
- open-madrid only claimed to work a day after its own spec still logged rejections (2026-10-17). Treat it as experimental.

## Where does the relay-less code run? The phone can host it

The validation computation does **not** need a separate computer. It can run on the Android phone itself:

- **open-madrid** is a Kotlin implementation of NAC + ClearADI anisette that runs on Android directly.
- **OpenBubbles 2.0** runs the NAC on the phone (in a closed binary), after a one-time import of hardware identifiers.

So the ideal end-state is **everything on the phone, no iPhone and no always-on computer**. A desktop is only a convenience for prototyping and debugging, since it is easier to iterate on than the phone. It is not required at runtime.

**But hosting it on the phone does not make it work, or make it safer.** Two things are independent of where the code runs:

- **The identity is the hard part.** Registering a *phone number* requires presenting an **iPhone-class identity**. This is why "a Mac cannot register your Android number", and why open-madrid implements NAC and IDS registration but **not** phone-number registration. Synthesizing a convincing iPhone identity without a real iPhone is the unproven, fragile piece, equally unproven on the phone or on a desktop. A real relay iPhone sidesteps it by *being* a genuine iPhone.
- **The fragility and account risk are the same.** On-phone emulated ADI/NAC is still "not real Apple hardware", so it carries the same exposure to Apple's anti-abuse checks (the kind that broke the accessory network for non-Apple anisette in 2026-10) as a desktop would.

Bottom line: target on-device, prototype wherever is convenient, but the relay-vs-relay-less question is about *real vs synthesized identity*, not *phone vs computer*.

## Licensing and provenance

rustpush and pypush are SSPL-1.0, and open-madrid is transcribed from a closed binary (an IP risk despite its Apache label). The iPhone relay apps have no licence. For this public repo:

- None of that code, and no code that links it, is ever committed here.
- Any experiment that uses it runs locally, outside the repo. Only redacted written findings come back.
- See [ARCHITECTURE.md § Licensing boundary](../../docs/apple-bridge/ARCHITECTURE.md#licensing-boundary).

## Recommendation

1. **Primary (reliable now): a dedicated always-on relay iPhone.** An always-on device at a fixed location removes most of what made relays "fragile": there is no pocket phone, no battery cycling, and no foreground-app babysitting with the `relayserver` daemon. The one real residual risk is Apple blocking a fabricated hardware identity; mitigate by trying the phone's **real** identity before the "Report as Mac" fallback.
2. **Research track (the goal): relay-less validation running on the Android phone itself.** Get open-madrid, or an on-device anisette + NAC, to register a **test** identity with no iPhone and no second device. Prototype on a computer first if that is easier to debug, but the target is on-device. The specific thing to prove is a phone-number registration with a synthesized iPhone-class identity. If that holds up over a renewal cycle and a couple of Apple-side changes, it replaces the iPhone entirely. Until then it is not a dependency.
3. **Test before buying.** Both the Mac path (Phase 1) and the relay-less experiment (prototyped on a computer, then on the phone) can run on existing hardware before any iPhone is purchased. Only buy a relay once you know whether the relay-less path is viable.

This maps to the validation-data approach and next experiments in [PLAN.md](../../docs/apple-bridge/PLAN.md#approach-to-validation-data).

## Important caveat

Every relay-less approach presents itself to Apple as genuine Apple hardware and uses undocumented endpoints. It can stop working whenever Apple changes something, and it carries the account risk noted in [THREAT_MODEL.md](../../docs/apple-bridge/THREAT_MODEL.md). None of this is proven for AppleBridge yet: it is all E1 (identified upstream) at best until a physical test says otherwise.
