# Known Limitations

What is not possible, or not yet possible, as of 2026-12, and why.

## Hard limits (no known solution)

- **An Android phone cannot share its location into Apple Find My.** No maintained code exists. It would mean imitating an iPhone as the account's "My Location" device, using Apple's non-public secure-location protocol. The only alternative is a relay iPhone sharing *its own* location, which matches the phone's only if both travel together. Spoofing the iPhone's GPS is deceptive and out of scope.
- **Phone-number iMessage reliably needs Apple hardware somewhere.** The proven path uses a relay iPhone (or a Mac for Apple-ID-only use). A relay-less path, generating the validation data on the Android phone itself, is possible in principle but unproven and often broken; see [validation data](../../research/apple-interoperability/validation-data-2026-12.md).
- **A Mac cannot register the Android phone's number.** Mac hardware info only covers Apple ID (email) handles.
- **SharePlay and FaceTime screen sharing:** not implemented anywhere.

## Fragile (works today, may break without notice)

- **iPhone relays.** The original ValidationRelay is deprecated. The maintained fork impersonates a Mac because Apple refuses iPhone serials (since about October 2026). A **dedicated always-on relay removes most of the operational fragility**: no pocket phone, no battery churn, and `relayserver` (a self-restarting daemon) avoids the foreground-app babysitting. The residual risk is Apple blocking the fabricated identity; trying the phone's real identity first reduces it. Apple can still break this at any time.
- **Relay-less validation** (no iPhone at all) exists upstream (open-madrid, the pypush lineage) but is **experimental and frequently broken** (OpenBubbles issue #278). It is a research goal, not a dependency.
- **Registration renewal** needs the relay online. If the relay is down when renewal is due, iMessage stops until it is back.
- **FaceTime through Apple's web client** depends on patching Apple's JavaScript and auto-admitting join requests. Any change to facetime.apple.com can break it.
- **Find My accessory network** (own AirTags) is currently broken for non-Apple sign-ins (since 2026-10-12).
- **OpenBubbles 2.0 is closed source.** Behaviour seen in the Play Store app may not exist in public source.

## Constraints chosen by design

- **No default-SMS role.** AppleBridge sits next to Google/Samsung Messages so RCS keeps working.
- **No SIP or Apple-account weakening by default.** This limits BlueBubbles to AppleScript features (no tapbacks, edits or typing from the Mac path).
- **No public exposure.** Everything runs over a private overlay network (for example Tailscale), so the phone has no Mac-path messaging off that network. With the overlay client running on the phone, this is normally fine.
- **No third-party hosted relays** (Beeper broker, OpenBubbles Oasis).

## Platform constraints

- The Mac relays nothing while asleep. A lid-closed MacBook cannot be a permanent host.
- A relay iPhone running ValidationRelay-plus must stay in the foreground with the screen on, and must be reopened by hand after a reboot.
- Samsung battery management kills background connections unless the app is set to "Never sleeping".
- rustpush hard-codes the `us` country code for phone handles. Fine for a US number; international contacts need checking.

## Licensing

- This public repo contains AppleBridge docs only.
- Code that links SSPL-1.0 rustpush or pypush, and code from no-licence or questionable-provenance repos, must never be committed here. Any experiment using them runs locally, outside the repo. See [ARCHITECTURE.md § Licensing boundary](ARCHITECTURE.md#licensing-boundary).
