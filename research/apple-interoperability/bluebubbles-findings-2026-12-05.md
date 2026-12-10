# BlueBubbles reference setup: findings (2026-12-05)

Part of the [AppleBridge](../../docs/apple-bridge/README.md) workstream, Phase 1 (Mac reference). Educational and research use only. Generalized summary of private test records; device details, account names, numbers and message content are left out.

## Setup

- A personally owned, unmanaged Mac running BlueBubbles server v1.9.12 (Intel build, signed and notarized), in **AppleScript mode**: Private API off, SIP on, no Firebase, no public tunnel (ngrok, Cloudflare and zrok disabled).
- The server was reached only over a private overlay network (Tailscale), with a custom server URL.
- The Mac was set up and controlled remotely. Full Disk Access had to be granted by hand in System Settings, the one step macOS does not allow remotely.
- Client: the BlueBubbles Android app on the Android phone, connected by QR code over the overlay network.
- Counterpart: a genuine iPhone on a **different** Apple ID.

## Results

| Test | Result | Level |
|---|---|---|
| P1-02: server running, reachable over the overlay network with authentication | `ping` and `server/info` answered; a wrong password returned HTTP 401. Not tested: unreachability from outside the overlay network | E4, partial |
| P1-03/P1-04, **Apple ID email handle** | iPhone → Android phone arrived in the BlueBubbles app; the reply from the Android phone was delivered to the iPhone as iMessage (blue), from the email address | **E5, single session** |
| P1-03/P1-04, **phone-number handle** | Messages sent by the iPhone to the phone number never reached the Mac. Replies from the Android phone always went out from the email address | **Fail** |

## Why the phone-number handle failed

- The number had once been the Mac's main iMessage address, but was **no longer registered** to the Apple ID's devices.
- Apple keeps a number registered for iMessage only while an iPhone holding that SIM re-verifies it. The SIM was in the Android phone, so no iPhone re-verified it.
- A Mac cannot register a phone number: Mac hardware info covers Apple ID (email) handles only.

**Conclusion:** a Mac running BlueBubbles cannot provide phone-number iMessage while the number's SIM lives in an Android phone. Phone-number registration has to come from the Android phone itself: SMS registration over its own SIM, plus validation data from a relay iPhone or a relay-less method. See [PLAN.md](../../docs/apple-bridge/PLAN.md) Phases 2–3 and [validation-data-2026-12.md](validation-data-2026-12.md).

## Still open

- Whether the sender's iPhone showed the phone number as iMessage (blue) or SMS (green), and where that message landed.
- Attachments (P1-05) and Mac-asleep behaviour (P1-06).
- E6 for the email handle (14-day soak) has not been attempted.

Evidence levels: see [CAPABILITY_MATRIX.md](../../docs/apple-bridge/CAPABILITY_MATRIX.md).
