# AppleBridge

Educational and research use only. See [DISCLAIMER](../../DISCLAIMER.md).

AppleBridge is a research workstream on Apple interoperability for Android and Windows: phone-number iMessage, FaceTime and Find My on an Android phone, without a Mac that must stay switched on.

**Status: research and planning; no AppleBridge code yet.** Almost every capability is at evidence level E0 or E1: planned, or code for it exists upstream. The one exception is Apple ID (email) iMessage through an upstream BlueBubbles server, which reached E5 in a single session ([findings](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md)).

**Terms of service.** Every non-Mac path uses undocumented Apple protocols and presents itself to Apple as an Apple client. Unofficial Apple-protocol clients breach Apple's terms and can lead to account action, including blocks or locks. Use a separate test Apple ID. See [THREAT_MODEL.md](THREAT_MODEL.md#legal-and-terms-of-service-position).

## The short version

| Goal | Best known path today | Feasibility |
|---|---|---|
| Phone-number iMessage | Direct protocol client (rustpush) on the phone; validation data from a dedicated always-on relay iPhone, or (research) generated on the phone itself with no iPhone | Proven for others (via OpenBubbles); relay-less path unproven |
| FaceTime audio/video | Native ringing via rustpush, call media via Apple's own FaceTime web client | Realistic. Native media exists in rustpush (experimental, unshipped) |
| Find My Devices | iCloud web API (as used by pyicloud) | Realistic |
| Find My People (receive) | fmfmobile client (only in rustpush) | Plausible |
| Android location to Apple Find My (send) | No maintained implementation exists | Research only. Treat as not feasible |

Details: [repository audit](../../research/apple-interoperability/repository-audit-2026-12.md).

## Documents

Design:

- [ARCHITECTURE.md](ARCHITECTURE.md): provider design, technology choices, licensing boundary
- [HARDWARE.md](HARDWARE.md): hardware roles (client phone, Mac reference, test counterpart, relay iPhone, Windows host, network)
- [THREAT_MODEL.md](THREAT_MODEL.md): assets, trust boundaries, risks, terms-of-service position

Plan and status:

- [PLAN.md](PLAN.md): goals, phases, exit criteria, next experiments
- [CAPABILITY_MATRIX.md](CAPABILITY_MATRIX.md): every feature with its evidence level
- [TESTING.md](TESTING.md): how each evidence level is earned, test IDs per phase
- [KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md): what will not work, and why

Research (in `research/apple-interoperability/`):

- [repository-audit-2026-12.md](../../research/apple-interoperability/repository-audit-2026-12.md): what each upstream project actually does, from its source code
- [validation-data-2026-12.md](../../research/apple-interoperability/validation-data-2026-12.md): the phone-number question, relay iPhone vs generating validation data without one
- [bluebubbles-findings-2026-12-05.md](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md): what a BlueBubbles reference setup did and did not achieve

## Evidence levels

Each feature claim carries one of these levels:

| Level | Meaning |
|---|---|
| E0 | Proposed |
| E1 | Upstream implementation identified |
| E2 | Source builds |
| E3 | Simulated or automated tests pass |
| E4 | Physical-device test passes |
| E5 | Genuine Apple interoperability demonstrated |
| E6 | Sustained real-world reliability verified |

Compiling code or passing simulated tests never counts as "works". A level goes up only with a recorded test (see [TESTING.md](TESTING.md)).

## Rules for this workstream

- No secrets, Apple credentials, validation data, hardware identifiers, message content, phone numbers, locations or overlay-network addresses in Git or in AI tool requests.
- Test results are published only as redacted, generalized summaries.
- This public repo holds docs only for AppleBridge. Code that links SSPL-1.0 rustpush or pypush, and code from no-licence or questionable-provenance repos, is never committed here. See [ARCHITECTURE.md § Licensing boundary](ARCHITECTURE.md#licensing-boundary).
- Run server software only on personally owned, unmanaged machines.
