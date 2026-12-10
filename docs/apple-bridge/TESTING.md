# Testing

How a capability earns each evidence level, and the concrete tests per phase.

## Evidence rules

| Level | Required evidence |
|---|---|
| E1 | Upstream file or commit identified (recorded in the [repository audit](../../research/apple-interoperability/repository-audit-2026-12.md)) |
| E2 | Clean build from a pinned commit; build command recorded |
| E3 | Automated tests pass (unit tests, or a fake provider) |
| E4 | Runs on a physical Android phone and the expected action happens on the device |
| E5 | **A genuine Apple device** (iPhone/Mac, stock apps, another account where relevant) sees the correct result |
| E6 | E5 holds for **14 consecutive days** of normal use, including at least one reboot of each device and one registration renewal |

Never accepted as proof:

- Compiling.
- Simulated tests.
- A signaling event (for example "call ringing").
- A FaceTime link opening.
- A location API returning data that no one checked against a real Apple app.

## Recording results

Keep one private record per test run, with raw logs and screenshots, outside the repo. Publish only a redacted, generalized summary as a dated file in `research/apple-interoperability/` (for example [bluebubbles-findings-2026-12-05.md](../../research/apple-interoperability/bluebubbles-findings-2026-12-05.md)).

Private record template:

```markdown
# <test-id>: <short title>
- Date / tester:
- Devices + OS versions:
- Provider + upstream commit:
- Steps:
- Expected / observed:
- Result: PASS | FAIL | PARTIAL  → level claimed: E?
- Redaction check: no numbers, names, message text, locations, tokens, serials, addresses
```

The public summary leaves out device serials, exact OS builds of personal machines, account names, numbers, addresses and message content.

## Test accounts and devices

- **Apple test account A:** for the Android direct client.
- **A genuine Apple counterpart:** an iPhone or Mac on a *different* Apple ID, to send and receive.
- A main Apple ID is used only for read-only checks, or after a feature has reached E5 on a test account.

## Phase 1: Mac reference (read-only first)

| ID | Test | Pass condition |
|---|---|---|
| P1-01 | Is the phone number still registered for iMessage? On the Mac: Messages > Settings > iMessage, check the number is listed and enabled. Then send from an Apple device on another account to the **phone number** | Message arrives on the Mac as iMessage (blue). **No changes made** |
| P1-02 | Install BlueBubbles server, AppleScript mode, no SIP changes, overlay-network-only URL | Server reachable from the phone over the overlay network; not reachable from outside it |
| P1-03 | Android phone → Apple device, sent from the number | Recipient sees it from the phone number, blue bubble (E5) |
| P1-04 | Apple device → number, received on the Android phone | Notification on the phone within 10 s (E5) |
| P1-05 | Attachments both ways (photo, video, file) | Received intact |
| P1-06 | Mac lid closed / asleep | Documents the failure; confirms the need for Phase 3 |

## Phase 2: Relay iPhone

| ID | Test | Pass condition |
|---|---|---|
| P2-01 | Record the candidate iPhone's model, iOS version and build, battery health (privately) | Matches a supported range in [HARDWARE.md](HARDWARE.md#relay-iphone) |
| P2-02 | Install TrollStore + ValidationRelay-plus (or jailbreak + relayserver) | App runs |
| P2-03 | Self-hosted broker on a Windows host, TLS on the overlay network | Relay connects; registration code issued |
| P2-04 | Validation request from a client | Valid response; with **and** without "Report as Mac" (records whether real iPhone identity still works) |
| P2-05 | Reboot the relay | Time-to-recover recorded; manual steps documented |

## Phase 3: Mac-independent messaging

Mac powered **off** for all tests.

| ID | Test | Pass condition |
|---|---|---|
| P3-01 | OpenBubbles (current release) + own relay + test account, phone-number registration on the phone's carrier | Number appears as an iMessage handle; full log kept locally |
| P3-02 | Bidirectional phone-number messaging with a genuine iPhone | E5 |
| P3-03 | Kill the app, reboot the phone, toggle airplane mode | Reconnects; no missed messages |
| P3-04 | Survive a registration renewal | Messaging continues after the renewal timestamp |
| P3-05 | On failure: capture the step (Albert activation / validation / SMS registration / IDS), error strings, carrier gateway used | Reproducible bug report (compare with OpenBubbles issue #278) |
| P3-06 | 14-day soak | E6 |

## Phase 4: AppleBridge client

Every provider has a fake implementation used in unit tests (E3). E4/E5 test lists mirror P1-03 to P1-05 and P3-02 to P3-04, run through AppleBridge instead.

## Phase 5: FaceTime

Each run uses a genuine Apple participant.

| ID | Test | Pass condition |
|---|---|---|
| P5-01 | Apple device calls the phone's number (audio) | Android phone rings via Telecom; answer; **two-way audio heard by both people for 2+ minutes** |
| P5-02 | Same, video | Both see each other's live video |
| P5-03 | Android phone calls an Apple device (audio, then video) | Rings natively on the iPhone; two-way media |
| P5-04 | Decline, missed call, answered on another device | Correct state on both sides |
| P5-05 | Bluetooth headset / smartwatch | Audio routes and call controls work |

## Phase 6: Find My

| ID | Test | Pass condition |
|---|---|---|
| P6-01 | List own Apple devices | Matches the native Find My app, within its accuracy |
| P6-02 | Receive a location a genuine iPhone shares with the account | Matches what the native app shows |
| P6-03 | **Outgoing:** Android phone shares its location | A recipient's **native Find My app** shows the phone's **actual, changing** location over 30+ minutes of movement. Nothing less counts |

## Phase 8: Hardening

Before E6 is claimed for any feature:

- Dependency audit (`cargo audit`, Gradle dependency check).
- Upstream-update rehearsal.
- Rollback test: uninstall AppleBridge; SMS/RCS and the Apple account still work; device deregistered cleanly.
