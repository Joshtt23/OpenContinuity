# Hardware Roles

What each device does in AppleBridge research, what it needs, and what to check before using or buying one. Firmware ranges come from the TrollStore README and ios.cfw.guide, as of 2026-12. Claims marked *(unverified)* still need a physical test.

Run server software only on personally owned, unmanaged machines. Managed devices' security tools may block, delete or report it. On a Mac, check `profiles status -type enrollment` before installing anything.

## Summary

| Role | Purpose | Needed when | Always on? |
|---|---|---|---|
| Client Android phone | Daily phone with the SIM and number; runs the client | Always | n/a |
| Android test tablet (optional) | Experimental and relay-less work away from the daily phone; Apple ID iMessage; large-screen layouts. Phone-number registration needs a SIM, so usually not possible on it | Phase 2 onwards | No |
| macOS reference host | Runs BlueBubbles server for the Phase 1 reference | Phases 1–3 | While testing |
| Apple test counterpart | A genuine iPhone or Mac on a **separate test Apple ID**, to send, receive and call | Phase 1 onwards | No |
| Relay iPhone | Generates validation data for the direct client | Phase 3 onwards | **Yes**: must be online at every registration renewal |
| Windows host | Hosts the self-hosted relay broker; prototyping; later the desktop client | Phase 2 onwards | Yes, for the broker |

## Client Android phone

- Active SIM for the number. Phone-number registration sends and receives SMS; some carriers reply with a **data SMS** (handled by `PDUReceiver.kt` in openbubbles-app).
- Samsung: battery setting "Unrestricted" and the app in "Never sleeping apps", to keep the APNs connection alive.
- Keep Google/Samsung Messages as the **default SMS app** so RCS keeps working.
- Overlay-network client installed, so it can reach the Mac and broker.

## Android test tablet (optional)

Useful for experiments that might misbehave, and for testing large-screen layouts. Apple ID (email) handles work without a SIM. Phone-number registration needs the SIM that holds the number, so it belongs on the client phone.

## macOS reference host (BlueBubbles)

- BlueBubbles server runs on macOS 10.15+ (11+ on Apple Silicon) and ships an Intel build. macOS 26 is supported for basic messaging from v1.9.10.
- **It relays nothing while asleep.** A MacBook with its lid closed sleeps, and `caffeinate` does not prevent that. This is why the Mac is a reference, not the permanent host.
- **No security changes by default.** AppleScript mode needs only Full Disk Access and Automation permissions. Private API needs SIP disabled, and is unverified on macOS 26.
- Mac hardware info can provide validation data for an **Apple ID (email) handle only**. It **cannot register the Android phone's number** (OpenBubbles docs).
- Full Disk Access can only be granted by hand in System Settings, so a fully remote setup still needs one interactive step (Screen Sharing is enough).

### Headless Mac server: settings and trade-offs

An old Mac kept as an always-on BlueBubbles host is often run headless (no monitor or keyboard), controlled over SSH or Screen Sharing on the overlay network. These settings make it recover unattended. Several trade security for availability.

| Setting | Value | Why | Trade-off |
|---|---|---|---|
| Sleep on power | Off, lid-closed included (display may dim) | A server must stay awake | Power use |
| Start up after power failure | On | Recovers after a power cut | None notable |
| Firewall | On; allow only the services you use (for example Screen Sharing) | Limits exposure | Screen Sharing may need its service restarted before the firewall rule takes effect |
| SIP | On | Not needed for AppleScript mode | Private API features unavailable |
| FileVault | On if you can unlock it after a restart; off only as a deliberate choice | With FileVault on, the Mac waits at the unlock screen after a power cut | **Off means anyone holding the Mac can read its disk**, including Messages history and the BlueBubbles password. See [THREAT_MODEL.md](THREAT_MODEL.md) T13 |
| Auto-login | Only with FileVault off | Lets BlueBubbles and the overlay client start after a restart | Same physical-access risk as above |
| Password after sleep or screensaver | Off only if the machine is physically secure | Headless use | Anyone at the machine can use it |
| Unneeded apps and updaters | Remove | Less attack surface and background load | None |
| BlueBubbles | AppleScript mode, Full Disk Access, launch agent at login, keep-awake on | Phase 1 reference | Mac sees all message plaintext |

Verify unattended recovery with a real restart before relying on it. On an old laptop whose battery has failed, check the case and trackpad for swelling.

## Apple test counterpart

A genuine iPhone or Mac, running stock apps, signed into iMessage and FaceTime with a **separate test Apple ID**. E5 requires a real Apple device on another account to see the result. Do not use a device on the same Apple ID as the client; it cannot act as an independent sender.

## Relay iPhone

### What it must do

- Run ValidationRelay-plus (needs **TrollStore**) or relayserver (needs a **jailbreak**). Both require **iOS 14.0 or later**. Nothing supports iOS 13.
- Stay online and powered. With ValidationRelay-plus, the app stays in the foreground with the screen on.
- **No SIM is needed** *(inference from source; verify)*. The phone number is verified from the Android phone.

### iPhones on iOS 13 or a firmware outside TrollStore ranges

| Option | Works? | Notes |
|---|---|---|
| Use as-is on iOS 13 | **No** | No relay software supports iOS 13. TrollStore starts at 14.0 beta 2 |
| checkra1n / palera1n | Only with working USB | Both need a DFU exploit over USB. palera1n is iOS 15+ only |
| Over-the-air update to 16.7.x, then Dopamine jailbreak, then relayserver | Possibly | Needs no USB. **One-way**: the old firmware is lost for good. Dopamine must be installable without a computer (signing status not verified). The jailbreak must be re-applied after every reboot. TrollStore stays impossible (16.7.x is never supported) |
| TrollRestore | Only on its supported ranges | Needs 15.8.x on A8–A11, or another supported range |

An old iPhone on iOS 13 is salvageable only through a one-way update and an on-device jailbreak that must be redone after reboots. Treat that as an experiment, not a permanent relay. **Never update a device you may want to keep on its current firmware without deciding first.**

### Buying a relay iPhone

**First choice: iPhone 6s, 6s Plus, SE (1st gen), 7 or 7 Plus.**

- Their final firmware, **15.8.x**, is TrollStore-installable via TrollRestore. So even a fully updated phone works, and **no firmware luck or downgrade is required**.
- LCD screen: no burn-in from running 24/7.
- Usually very cheap used.
- Needs a computer with a working USB connection *once*, to install.
- *(Unverified: that `absd` validation works on A9/A10 at 15.8.x. Test before relying on it.)*

Other models qualify only if their **current** firmware is in a TrollStore range:

| Model | Acceptable firmware (check before buying) |
|---|---|
| iPhone 8 / 8 Plus / X | 14.0 – 16.6.1, or 15.8.x |
| iPhone XS / XR / 11 and later | 14.0b2 – 16.6.1, 16.7 RC (build 20H18), or 17.0 exactly |

Never 16.7.x (except the RC) or 17.0.1 and later.

**Buyer checklist:**

1. Get a screenshot of **Settings > General > About** showing the iOS version **and build number**.
2. Ask the seller not to update.
3. Confirm Activation Lock is off.
4. Check battery health; replace if swollen.
5. **Never buy on the assumption of a downgrade.** SHSH-blob downgrades work only under narrow conditions.

### 24/7 operation

- Disable automatic iOS updates. An update can end TrollStore eligibility.
- Keep it on a charger. A charge limiter is jailbreak-only.
- Plan for reboots: ValidationRelay-plus must be reopened by hand, relayserver needs a re-jailbreak.
- Use a **separate Apple account or none at all on the relay**. The community guide says to sign out of iMessage on the relay.
- Use it for nothing else.

## Windows host

- Always on, on the overlay network. Hosts the self-hosted registration-relay broker (instead of Beeper's public broker).
- ValidationRelay-plus requires `wss://`, so the broker needs a TLS certificate (Tailscale can issue one for `*.ts.net` names; those names appear in public Certificate Transparency logs, so use a non-identifying machine name).
- Also a convenient place to prototype and debug (adb, logcat) before moving work onto the phone.

## Network

- A private overlay network (for example Tailscale). No ports opened to the internet.
- **Never use public tunnels** (Tailscale Funnel, ngrok, Cloudflare tunnels) for BlueBubbles or the broker.
- Firewall BlueBubbles' port (1234 by default) to the overlay interface; it listens on all interfaces otherwise.
