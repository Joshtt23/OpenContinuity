# Threat Model

Scope: one person's own devices, in the roles described in [HARDWARE.md](HARDWARE.md). Research use only.

## Assets

| Asset | Where it lives | Impact if exposed |
|---|---|---|
| Apple account credentials, 2FA, auth tokens | Android phone (Keystore); Mac | Account takeover |
| IDS identity keys (iMessage/FaceTime encryption) | Phone (direct) or Mac (BlueBubbles) | Impersonation, message decryption |
| Validation data / hardware identifiers | Relay iPhone, broker, phone | Abuse of the hardware identity; Apple blocks the device or account |
| Message content and attachments | Phone; Mac in BlueBubbles mode | Privacy breach |
| Location data (own devices, friends) | Phone | Physical safety, stalking risk |
| Phone number | Phone, Apple | Spam, SIM-swap targeting |
| BlueBubbles server password | Phone, Mac | Full read/send access to iMessage |

## Trust boundaries

```
 Phone ── overlay net ── Mac (BlueBubbles)      Mac holds plaintext and keys
 Phone ── Apple (APNs/IDS, E2E encrypted)       Apple sees metadata only
 Phone ── broker (Windows) ── relay iPhone      Sees validation requests, not messages
 Phone ── iCloud web APIs (Find My)             Apple sees account + locations
 Phone ── third-party anisette server           Sees that you log in; token-adjacent data
```

| Boundary | What crosses it | Notes |
|---|---|---|
| **BlueBubbles mode** | All messages in plaintext over HTTPS | The Mac is fully trusted. Its API uses **one shared password in the URL query string**: keep it on the private overlay network and rotate it if leaked |
| **Direct mode** | Apple E2E traffic terminates on the phone | Strongest privacy. Keys must stay in the Keystore |
| **Relay broker** | Validation requests and responses | Default broker is **Beeper's public server**, and OpenBubbles hard-codes a Beeper token. **Self-host it on your own Windows host instead** |
| **OpenBubbles hosted ("Oasis")** | Validation data from their iPhones | Third party. **Not used** |
| **Anisette** | Machine-provisioning data during Apple login | Public builds use a remote server. Prefer one you control |

## Threats and mitigations

| # | Threat | Mitigation |
|---|---|---|
| T1 | Secrets committed to Git | `.gitignore` covers keys, env files and validation blobs. Findings are redacted and generalized before commit. Review diffs before every commit |
| T2 | Secrets or content sent to AI tools or logs | Never paste tokens, hardware info, message text, numbers or locations into AI tools. Logs record event types and IDs, never content |
| T3 | BlueBubbles exposed to the internet | Bind to the overlay network; no Tailscale Funnel, ngrok or Cloudflare tunnels; firewall port 1234 to the overlay interface |
| T4 | Relay or broker compromised | Broker on the overlay network only; TLS. The relay holds no Apple account. The relay iPhone is used for nothing else |
| T5 | Apple flags or locks the account | Use a **separate test Apple ID**. ValidationRelay-plus's fake Mac identity is a known risk factor (block codes 6005/6009). Never on a main account until proven |
| T6 | Weakening Apple account protections | Community guides require Advanced Data Protection and Contact Key Verification **off**. Only on a test account, with the trade-off documented |
| T7 | Weakening macOS security | Keep SIP on. BlueBubbles AppleScript mode needs none of this. Private API needs SIP off; treat that as a deliberate, documented trade-off |
| T8 | Lost or stolen phone | Keystore keys need device unlock to be extracted. Deregister the device from the Apple account (appleid.apple.com) |
| T9 | Location misuse | Only receive locations others chose to share. Only ever publish the **true** location of your own device, with visible disclosure. No spoofing |
| T10 | Supply-chain risk from upstream | Pin commits. Review upstream diffs before updating. No code from unlicensed or questionable-provenance repos (for example open-madrid) |
| T11 | Overlay-network TLS certificates reveal machine names | Tailscale `*.ts.net` certificates appear in public Certificate Transparency logs. Use non-identifying machine names |
| T12 | Server software on an organisation-managed device | Run server software only on personally owned, unmanaged machines. Managed devices' security tools may block, delete or report it. On a Mac, check `profiles status -type enrollment` first |
| T13 | Headless Mac server stolen or accessed physically | Turning FileVault off and auto-login on lets a headless Mac recover from power cuts unattended, but anyone holding it can then read its disk, including Messages history and the BlueBubbles server password. Keychain secrets stay protected by the login password. Prefer FileVault on where the machine can be unlocked after a restart; if you accept the trade-off, keep the Mac in a physically secure place and revoke its Apple ID session if it is lost |

## Legal and terms-of-service position

Every non-Mac path uses undocumented Apple protocols and presents itself to Apple as an Apple client. This breaches Apple's terms and can lead to account action. This workstream is educational and research only (see [DISCLAIMER](../../DISCLAIMER.md)), on these conditions:

- Test accounts first.
- No redistribution of Apple binaries or keys.
- No fabricated hardware identities on a main account.
- No public services.
