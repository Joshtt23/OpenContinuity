# OpenBubbles and Apple-identity relays: status as of 2026-11-28

Scope: keeping an AT&T (eSIM) number registered for iMessage, and keeping FaceTime and Find My People receive working, on a Samsung Galaxy Fold8 Ultra through OpenBubbles. The candidate relay hardware is an iPhone X on iOS 13.3.1 (dead Lightning port; do not update or reset), an old MacBook (model unknown), and possibly another older iPhone.

Each claim carries one of these labels:
- **[Doc]**: official docs (openbubbles.app, its source repo OpenBubbles/site, or vendor docs)
- **[Src]**: source-verified (I read the code or repo metadata through the GitHub API)
- **[Comm]**: community report (an issue, PR thread or release notes from a non-official fork)
- **[Unv]**: unverified or possibly outdated (general knowledge, or not checked against a primary source)

I downloaded nothing and executed nothing. I read source files as text through raw.githubusercontent.com and the GitHub API.

---

## TL;DR / blockers

1. **A Mac cannot register your phone number.** The quickstart says so directly: "a Mac **cannot register your Android number**" [Doc]. The MacBook can only activate Apple Account (email) iMessage, FaceTime and Find My. **Phone-number registration (PNR) needs an always-online iPhone relay, or the paid OpenBubbles Hosted service** [Doc].
2. **The iPhone X on 13.3.1 is a poor relay candidate.**
   - TrollStore does not support iOS 13 [Doc, TrollStore README: "14.0 beta 2 - 16.6.1, 16.7 RC (20H18), 17.0"].
   - ValidationRelay / ValidationRelay+ have `IPHONEOS_DEPLOYMENT_TARGET = 14.0` [Src].
   - The only remaining route is **jailbreak + relayserver (rootful `-arm` build, iOS 10–14)**.
   - Every iOS 13 jailbreak (Amethyst, unc0ver, Odyssey) must be sideloaded as a signed IPA. The documented install path needs a computer over USB, and the no-computer signing site (jailbreaks.app) is **currently revoked** [Doc].
   - Even if installed, these jailbreaks are semi-untethered. Any reboot or power loss drops the relay until you re-jailbreak, and the jailbreak app itself expires after 7 days on a free Apple ID.
3. **Apple changed activation in October 2026.** Relays must now present a Mac identity, and the official PNR docs still link JJTech ValidationRelay v1.8 (Oct 2024), which **does not work** with OpenBubbles 2.0. The working community relays are mkitchingh/ValidationRelay-plus v1.2.0 (TrollStore) and jakecrowley/relayserver v0.0.5+ (jailbreak) [Comm/Src].
4. **The current app (Play Store 2.0.0, a Kotlin rewrite) is effectively closed source for now.** The public repo matches only the old 1.15 Flutter app. Builds are not reproducible, because the activation/validation crates are closed-source stubs [Doc/Src/Comm].
5. **AT&T eSIM on a Galaxy Z Fold 8 is the exact setup of open issue #278 ("Token not found").** No maintainer has replied. Community reports say the October Mac-identity relay fix resolves this failure in general, but I found **no AT&T-specific success report** [Comm].

---

## 1. OpenBubbles: releases, channels, source, licenses, issues

### Versions and distribution
| Item | Finding | Label |
|---|---|---|
| Latest GitHub release | `v1.15.0+205`, published **2026-01-04 21:10 UTC**. Its only asset is `bluebubbles-linux-x86_64.tar`, and the notes read "Linux build". | [Src] (GitHub API) |
| Current Play Store build | **OpenBubbles 2.0.0 (build 20002296)**, reported in issue #299 (2026-11-21). Issue #278 (2026-10-15) was still on 1.15.0(205) "latest from Play Store", and issues #281/#283 discuss 2.0.0 from 2026-10-19/22. So 2.0.0 reached the Play Store around **mid-October 2026**. I could not read the Play Store page directly (it rendered empty). | [Comm] |
| Channels | Google Play (`com.openbubbles.messaging`), Microsoft Store, and Flathub (`app.openbubbles.OpenBubbles`). The Flathub appstream metadata still lists 1.15.0.0 (timestamp Nov 2024). | [Doc] quickstart; [Src] Flathub API |
| F-Droid / GitHub APKs | **Neither.** No F-Droid package exists (404). Maintainer on #15: "Google holds my private keys" (2024-09-02), and in 2025-11-06 said he does not plan more channels and suggested Aurora Store. | [Src]/[Comm] |
| Kotlin rewrite source | **Not public.** In #281 (2026-10-22) maintainer TaeHagen said going closed "hasn't really been intentional". The "vibe coded UI" needs cleanup before upload, and he plans to open it "at some point". A commenter inspected the APK and found no Dart runtime (Kotlin). | [Comm] (maintainer statement) |
| Public repo/branch matching the current release | **None matches 2.0.0.** `OpenBubbles/openbubbles-app`, default branch `rustpush`, last commit 2026-04-14 ("Publish fixes"). It corresponds to the 1.15.x Flutter app (tag v1.15.0+205). Public `OpenBubbles/rustpush` master was last committed 2026-10-12 ("AppleAccount fixes"). | [Src] |
| Evidence that the shipped rustpush is newer than public | (a) Issue #294 shows a panic at `src/facetime.rs:1794`, but public `facetime.rs` has only 1775 lines. (b) Public `src/relay.rs` implements only `get-version-info` and `get-validation-data`, while 2.0 needs the new relay commands `activate` and `sign-data` (VR+ PR #15, #293). (c) #299 notes that public `get_gateways_for_mccmnc` ignores GID1, but 2.0 filters by GID1. | [Src] + [Comm] |
| Build reproducibility | **Not reproducible / not fully buildable.** `OpenBubbles/OpenAbsinthe-Stub` README: "This repository is closed source, so a mock dependency is present… does not contain any actual functionality." `clearadi-stub` is described as "ClearADI Public Stub". Issue #275 (open) confirms that a public-source build cannot complete registration. The Play-signed APK cannot be checked against source. | [Src]/[Comm] |

### Licenses
| Repo | License | Label |
|---|---|---|
| OpenBubbles/openbubbles-app | Apache-2.0 (fork of BlueBubbles) | [Src] |
| OpenBubbles/rustpush | **Server Side Public License v1 (SSPL)**, plus `LICENSE.exceptions` granting OpenBubbles alone unrestricted rights ("to OpenBubbles to deal in the Software without restriction…"). GitHub shows NOASSERTION. | [Src] |
| OpenBubbles/OpenAbsinthe-Stub | No license file. It is only a placeholder, and the real crate is closed source. | [Src] |
| OpenBubbles/relayserver | No license file (last push 2024-08-20, release 0.0.2) | [Src] |
| jakecrowley/relayserver (active fork) | No license file | [Src] |
| JJTech0130/ValidationRelay; mkitchingh/ValidationRelay-plus | No license file | [Src] |

### Issue status (checked 2026-11-28)
| # | Title (short) | State | Resolution / latest |
|---|---|---|---|
| [278](https://github.com/OpenBubbles/openbubbles-app/issues/278) | PNR fails: "Token not found" (SMS) and "missing field `challenge`" (SMS-less), **AT&T eSIM, Galaxy Z Fold 8**, iPhone 7 iOS 15.8.5 relay | **Open**, 8 comments, no maintainer reply | Many "same here" reports on T-Mobile, Sky UK and others. Logs show `Failed to parse Albert Cert!` and a 1333-byte Albert response (Con-Chad, 2026-11-08). The likely root cause is the October 2026 Apple change. VR+ v1.2.0 release notes say: "Apple rejected the mismatched (Mac and iPhone) registrations which surfaced as 'Token not found'", and its "Report as Mac" option is the fix [Comm]. |
| [281](https://github.com/OpenBubbles/openbubbles-app/issues/281) | "Has OpenBubbles gone closed source?" | **Open**, 16 comments | Maintainer: the rewrite will be open-sourced "at some point". The last comments (willh34, 2026-10-30) say rustpush "is what the rewrite runs on", and that FaceTime fixes visible in the APK are not in public rustpush. |
| [293](https://github.com/OpenBubbles/openbubbles-app/issues/293) | 2.0.0 "Relay device offline" with Validation Relay 1.8 | **Open**, 1 comment (author) | Self-resolved by installing **Validation Relay+ v1.2.0** over v1.8 via TrollStore. v1.8 lacks the `activate`/`sign-data` commands. No maintainer response. Related #290 ("New update broke phone number registration relay"): another user confirmed the VR+ fix "worked perfectly" (2026-11-09). |
| [294](https://github.com/OpenBubbles/openbubbles-app/issues/294) | FaceTime unreliable: outgoing not received, incoming crash (`SendTimedOut` panic at `facetime.rs:1794`) | **Open**, 0 comments | No resolution. Related open issues: #277 (iOS 26.5 callee hangs up), #306 (2026-11-28, frozen preview/black screen). |

Other recent open issues that matter here:
- **#299**: 2.0.0 "Carrier Not Found" on a US Mobile eSIM (an AT&T MVNO) on a **Galaxy Z Flip 7**, caused by GID1 matching. See §8.
- **#296**: login error "Disable hardware authentication keys".
- **#275**: no supported path for custom builds.

---

## 2. Interfaces OpenBubbles exposes to other apps

The only manifest I could check is the public one: `android/app/src/main/AndroidManifest.xml` on branch `rustpush`. It belongs to the **1.15 Flutter app**, so the 2.0 Kotlin manifest is unknown [Src].

| Interface | Detail | Label |
|---|---|---|
| **iMessage-app extension API (bound service, AIDL)** | Third-party apps implement `IMadridExtension` (service action `com.openbubbles.messaging.MadridExtensionService`). OpenBubbles binds to them over Binder for custom/live messages, as with GamePigeon/OpenPigeon and Polls. Production extensions "must be vetted and registered with OpenBubbles", and a developer mode exists for testing. This lets other apps put content into chats, but it does not let them read the message store. | [Doc] extensions pages; [Src] AIDL files |
| Exported broadcast `ExternalIntentReceiver` | Handles only `com.bluebubbles.external.GET_SERVER_URL` (BlueBubbles-server URL to Tasker, password-gated). The comment says "primarily used for Tasker integration". It is legacy and useless in rustpush/direct-APNs mode. | [Src] |
| URI and share intents | A `MainActivity` VIEW handler for the `imessage:` scheme and http/https links, plus SEND / SEND_MULTIPLE for images, video, text, vcard, audio and application/*. | [Src] |
| Other exported components | `FaceTimeActionReceiver` (exported, no filter; used for call notifications). A Shizuku provider guarded by `INTERACT_ACROSS_USERS_FULL`. CredentialProvider and Autofill services for iCloud Keychain passwords (system-bound). UnifiedPush receiver. | [Src] |
| Content provider for messages, REST API, webhooks, Tasker plugin | **None found** in the manifest or docs. | [Src]/[Doc] |

Issue #275 has a community proposal ("Together") for a permission-gated read-only connection. It is unmerged [Comm].

---

## 3. rustpush: FaceTime and media

Public `OpenBubbles/rustpush` master, **last commit 2026-10-12** ("AppleAccount fixes"). 300 commits [Src].

- **Files present** in `src/`: `facetime.rs` (1775 lines), `facetime.proto`, `avconference.rs` (6536 lines), `avconference.proto`, `sampleavcdata.bplist`, `findmy.rs`, `statuskit.rs`, `sharedstreams.rs`, `passwords.rs`, `relay.rs`, `macos.rs`, `activation.rs`, `aps.rs`, `auth.rs`, plus `ids/`, `imessage/`, `icloud/` [Src].
- **Signaling (`facetime.rs`)** [Src]:
  - `FTClient` handles sessions over APNs/IDS: `create_session`, `ring`, `join`, `leave`, `decline_invite`, `add_members`/`remove_members`, `upgrade_to_video`, and "Let Me In" request/approval.
  - It also handles FaceTime links (`get_link_for_usage`, `get_session_link`, `delete_link`), QuickRelay connection (`connect_to_relay`) and local interface selection.
- **Media (`avconference.rs`)** [Src]:
  - It uses the `rtc_rtp` and `rtc_srtp` crates (OpenBubbles maintains the fork `OpenBubbles/rtc`, Apache-2.0, pushed 2026-11-28).
  - **SRTP** uses `Aes128CmHmacSha2mki_32` for audio and `_80` for video.
  - RTP payload types: **H.265/HEVC (100), H.264 (123), AAC (104), AAC-48k (101), EVS (108), RED (20)**.
  - It implements the AVConference media negotiation blobs (VCCC messages, audio/video/bandwidth settings, multiway streams), H.264/HEVC (de)packetization and parameter-set handling, and QuickRelay allocation/QR proto material (IDS QuickRelay).
  - It does no codec encoding or decoding itself, which is left to the platform. That is an inference from the code structure [Unv].
- **License:** SSPL v1 plus an OpenBubbles-only exception (see §1) [Src].
- **Caveat:** the shipped 2.0 build runs a newer, unpublished rustpush (see §1 evidence) [Src/Comm].

---

## 4. Phone-number registration relays

### What the docs say
- **openbubbles.app/docs/pnr** [Doc]:
  - Before setup, disable ADP and Contact Key Verification. Keep the device on and on Wi-Fi at all times. Sign the relay out of Apple ID and turn off iMessage and FaceTime on it.
  - Method 1 is JJTech ValidationRelay via TrollStore (iOS 14–17.0).
  - Method 2 is RelayServer for jailbroken devices: `-arm` for iOS 10–14 (rootful), `-arm64` for iOS 15–16.5 (rootless).
  - Do not use beepserv-rewrite.
  - The page warns: "Phone Number Registration may not be as reliable as Mac registration, and different carriers may not play nicely."
  - **Outdated:** it still links the JJTech v1.8 and OpenBubbles relayserver 0.0.2 releases, both of which predate the October 2026 change [Unv/Outdated].
- **openbubbles.app/docs/renewal** [Doc]:
  - Registration must be renewed periodically.
  - The iPhone path says: "Maintaining registrtation requires the iPhone and relay to stay online… Apple can force a re-registeration at any time, therefore your iPhone must be online at all times."
  - A Mac renews indefinitely without the Mac.
  - To deregister, reset in the app, remove the device at account.apple.com, or use selfsolve.apple.com.
- **mkitchingh.github.io/ValidationRelay-plus/pnr.html** (unofficial, "updated November 2026") [Comm]:
  - It covers the same two methods, updated for "Apple's October 2026 activation change".
  - "Report as Mac" must be on for new installs. Back up the identity with Copy Identity, because "Apple activates each serial number once".
  - Method 2 now points to **jakecrowley/relayserver** (Sileo repo `https://jakecrowley.github.io/relayserver/`).
  - It lists error codes: 6001 (ADP/CKV on), 6005 (temporary block), 6009 (account flagged), 6004 (transient), 5052 (number recently removed).
  - It warns that repeated failed attempts can soft-ban an account.

### Comparison
| Relay | Supported iOS | Needs | Latest release | Status with OpenBubbles 2.0 |
|---|---|---|---|---|
| **JJTech0130/ValidationRelay** (official docs link) | 14+ (TrollStore) | TrollStore | v1.8, 2024-10-31 | **Broken with 2.0.** It lacks `activate`/`sign-data` (#293, #290) [Comm]. |
| **mkitchingh/ValidationRelay-plus** | Deployment target **14.0** [Src]. The guide says iOS 14–17.0 via TrollStore. | TrollStore (no jailbreak) | **v1.2.0, 2026-11-06** ("Use this release"). Last commit 2026-11-24 (docs). | Working per #293/#290 reports. v1.2.0 adds "Report as Mac", which fixes "Token not found" for new installs [Comm]. |
| **jakecrowley/ValidationRelay** (fork) | 14+ (v2.1 fixed crash on iOS < 16) | TrollStore | v2.2, 2026-11-03 ("Implements new relay commands which are now required by OpenBubbles"). v2.0 added "Hybrid Mac Identity". | The VR+ guide says it "may not register successfully in all cases" [Comm]. |
| **OpenBubbles/relayserver** (official) | iOS 10–16.5 (arm/arm64) | Jailbreak | 0.0.2, 2024-08-20 | Stale. It predates the October change [Src]. |
| **jakecrowley/relayserver** (fork of the above) | **`-arm` rootful iOS 10–14**, `-arm64` rootless iOS 15–16.5 | Jailbreak (LaunchDaemon `dev.copper.relayserver`) | **v0.0.8, 2026-11-26** (companion GUI app, Sileo repo). v0.0.5 (2026-11-09) added `use_mac_identity` for "Token not found". Last commit 2026-11-27. | **Source-verified:** `src/relay.rs` handles `get-version-info`, `get-validation-data`, `activate` and `sign-data`, and has a `use_mac_identity` option [Src]. Community-recommended in the VR+ guide [Comm]. |
| OpenBubbles Hosted (paid) | n/a | Subscription, currently a waitlist | — | Officially recommended path for registering an Android number [Doc]. |

**Implication for the iPhone X on 13.3.1:**
- ValidationRelay(+) cannot install, since it needs iOS 14.0 or later [Src].
- The only compatible relay is **jakecrowley/relayserver `-arm` (rootful)** on a jailbroken device [Doc/Src].
- Whether that build works on 13.3.1 and A11 together with Amethyst is not specifically confirmed [Unv].

---

## 5. iPhone X (A11) on iOS 13.3.1 with a dead Lightning port

### Jailbreak options
| Tool | 13.3.1 / A11? | Install requirement | Label |
|---|---|---|---|
| **Amethyst** (staturnzz, MIT) | ios.cfw.guide's iPhone X page lists **12.0–13.7: Amethyst**, which includes 13.3.1. README: "iOS 12/13 jailbreak for all devices". Latest **v1.1, 2026-10-12**. | Signed IPA. The guide installs with PlumeImpactor over a computer connection, and re-signing is needed every 7 days on A11+/iOS 13+. Semi-untethered. | [Doc]/[Src] |
| unc0ver | Supports 11.0–14.3 (incl. 13.3.1, A11) | The guide uses Sideloadly with a USB connection. Re-sign every 7 days. | [Doc] (install page); version-range [Unv] |
| Odyssey | iOS 13.0–13.7 | The guide uses PlumeImpactor via a computer. Re-sign every 7 days. Semi-untethered. | [Doc] |
| checkra1n / palera1n | Would support A11 hardware, but **excluded** because checkm8 needs a USB DFU connection | — | [Unv] (well-known) |

### Installing an IPA with NO USB at all
- **jailbreaks.app** (web-signed Amethyst/unc0ver/Odyssey, the "installation without a computer" path in the guides): **currently revoked**. The site says: "Jailbreaks.app is currently revoked", and apps won't open unless you are already jailbroken with AppSync [Doc, checked 2026-11-28]. It is sometimes re-signed, but not right now.
- **AltStore / AltServer over Wi-Fi:**
  - AltStore's own install guide starts with "Connect your iOS device to your computer", then "enable Wi-Fi sync" [Doc].
  - Apple's Windows device guide says that to set up Wi-Fi sync "the first time… you must connect your Apple device… using a USB or USB-C cable" [Doc].
  - So a **USB connection is required for the initial pairing**. The exception: if the iPhone X was paired with a computer (iTunes/Finder) **and** Wi-Fi sync was turned on *before* the port died, and that computer's pairing record still exists, AltServer may reach it over Wi-Fi [Unv]. That is worth checking without changing anything on the phone. In iTunes, see whether the device shows up wirelessly on the same network.
- **SideStore:** requires iOS 14+. The pairing file is normally generated on a computer (iloader / idevicepair) [Comm]. Not applicable to 13.3.1 [Unv].
- **Paid developer account or paid certificate, ad hoc OTA install:**
  - An Apple Developer Program account (or a paid third-party certificate service such as the FlareStore partner that jailbreaks.app mentions) can sign an IPA for a registered UDID.
  - You can install it over the air from an HTTPS `itms-services://` manifest link in Safari. The UDID can be read via a configuration profile in Safari. **No USB is needed**, and a signature lasts up to a year, which avoids 7-day expiry.
  - This is the most plausible no-USB route, but I did not verify it against Apple's page (the fetch returned only the title). Third-party cert services are of varying trust and can be revoked [Unv].
- **Apple Configurator:** USB only, so excluded.

### TrollStore on 13.3.1
- **Definitely unsupported.** The TrollStore README says: "Supported versions: 14.0 beta 2 - 16.6.1, 16.7 RC (20H18), 17.0", and "16.7.x (excluding 16.7 RC) and 17.0.1+ will NEVER be supported." iOS 13 is below the floor [Doc].

### Operational concerns for this device as a relay
- **Semi-untethered:** after any reboot (battery drain, crash, iOS watchdog) relayserver will not start until you re-run the jailbreak app. That app may itself have expired after 7 days with a free Apple ID [Doc for the semi-untethered and 7-day behavior].
- **Power:** wireless charging keeps the phone powered, but a 24/7 Qi pad with the screen on (as the docs recommend) means heat and battery wear [Unv].
- **Identity:** relayserver with `use_mac_identity` sends a generated Mac serial (`relay.rs`, `use_mac_identity` branch). Back up `/var/mobile/config.json`, because Apple activates each serial once [Src/Comm].

---

## 6. Mac-based registration

- **What it provides:** hardware identifiers. The Mac runs **Mac Hardware Info** (`OpenBubbles/Mac-Hardware-Info`, latest v1.2.0 2024-08-02, "Now supports down to High Sierra"). It shows a QR/activation code that you enter in OpenBubbles [Doc quickstart / Src].
- **macOS versions:** the Xcode project targets `MACOSX_DEPLOYMENT_TARGET = 10.13` (High Sierra) [Src]. A second 13.6 target appears in the project, probably for tests [Unv].
- **Intel vs Apple Silicon:** the code reads `IOPlatformSerialNumber`, `IOPlatformUUID`, `board-id`, ROM and MLB from NVRAM/IODeviceTree. It has fallbacks for Apple Silicon (ROM derived from `unique-chip-id`, `board-id` from `/chosen`, `mlb-serial-number`), so **both Intel and Apple Silicon are supported** [Src].
  - It force-unwraps the IOPower encrypted properties (`Gq3489ugfi`, `Fyp98tpgj`, `oycqAZloTNDm`, `abKPld1EcMni`). A very old Mac lacking them would crash the app [Src; real-world impact Unv].
  - Open issue #2 adds a Wi-Fi-interface fallback for Macs with no Ethernet interface, which matters for MacBook Airs and the 12" MacBook [Src].
- **Must the Mac stay online?** **No.** FAQ: "Once you have setup OpenBubbles, feel free to turn off, discard, or do anything you wish with your Mac." The renewal doc says the Mac path renews indefinitely without the Mac [Doc].
- **Limits** [Doc]:
  - **A Mac cannot register your Android phone number.** You get Apple Account email iMessage, FaceTime, Find My and Shared Albums.
  - One Mac can serve up to 20 users.
  - **Never use a VM**, which risks an account ban.
  - The Mac does not gain access to your account.
- **Combining:** in-app "Change Hardware" switches between a Mac code and a relay code. The relay is needed for the number [Doc].

---

## 7. Apple Account security (official docs)

- **Advanced Data Protection and Contact Key Verification:** both must be **disabled** before PNR ("Pre-Setup | Do this first"). The FAQ and troubleshooting list either being on as a cause of send/receive failure [Doc]. The VR+ guide maps error 6001 to ADP/CKV still on [Comm].
- **Account lock risk:** FAQ ("Is OpenBubbles safe to use?") says: "In extremely rare cases, your account may be temporarily (day or two) or permanently blocked. In permanent cases, a call with Apple support will usually lift the block." [Doc]
  - It warns that sharing hardware identifiers with spammers gets the device blocked.
  - VM-derived identifiers risk a ban.
  - Throttling shows up as green bubbles.
  - Troubleshooting links rentry.org/applebans and says "You may need to create a new account." [Doc]
- **Secondary Apple Account:** the official docs contain **no explicit recommendation** to use a secondary account. The PNR page says you can "skip logging in with Apple Account. This may lead to less issues in some cases." [Doc] The VR+ guide warns that repeated failed attempts can soft-ban an account, so change one variable at a time [Comm].
- **Hardware security keys:** #296 shows a login error "Disable hardware authentication keys and try again!", which implies accounts with FIDO keys are not supported [Comm].

---

## 8. AT&T specific (2025–2026)

- **#278** (2026-10-15, open): **AT&T eSIM, Galaxy Z Fold 8**, OpenBubbles 1.15.0(205), iPhone 7 iOS 15.8.5 relay (JJTech VR via TrollStore). Both SMS and SMS-less PNR failed. Same failure was reported on T-Mobile, Sky UK and others, so it is **not carrier-specific**. It matches the October 2026 Mac-identity change [Comm].
- **#299** (2026-11-21, open): **US Mobile eSIM (AT&T MVNO, MCC/MNC 310280)** on a **Galaxy Z Flip 7**, OpenBubbles 2.0.0 hosted. "Carrier Not Found", because 2.0.0 matches GID1 and Apple's carrier list has no default bundle for 310280 [Comm].
  - The user's workaround was a patched APK.
  - Apple's list includes `FFFF -> ATT_US` under 310280. Postpaid AT&T usually uses MCC/MNC **310410**, which the reporter says is the network US Mobile registers on, so native AT&T may not hit this. Not verified for 310410 [Unv].
- **Success reports for AT&T:** none found in GitHub issues or web search for 2025–2026 [Comm: absence].

---

## Recommended next steps

Constraints honored: do not update or reset the iPhone X, buy no hardware yet, and test with a secondary Apple Account first.

1. **Create or prepare a secondary Apple Account** with ADP off, CKV off and no hardware security keys. Do all first attempts with it. Keep the primary account's ADP/CKV state unchanged until the secondary account works end to end.
2. **Start with the MacBook (no risk to the number):**
   - Identify the model: Apple menu > About This Mac, or `system_profiler SPHardwareDataType`. The macOS version needs to be 10.13 or later.
   - Run Mac Hardware Info from the official release, after reviewing it yourself. Activate OpenBubbles on the Fold with the **secondary** account.
   - This gives you Apple Account email iMessage, FaceTime and Find My receive, and validates the app on One UI. The Mac can then go offline.
3. **Do not attempt PNR on the iPhone X yet.** Do these non-invasive checks first:
   - Note in Settings > General > About whether it is really 13.3.1, and check its storage and battery health.
   - On whatever computer it was last synced with, see whether it appears **wirelessly** in iTunes/Finder. If it does, a pairing record plus Wi-Fi sync exist and AltServer-over-Wi-Fi may be possible without USB.
   - Watch whether jailbreaks.app is signed again.
   - Weigh the paid-developer-certificate OTA route only after deciding the device is worth it.
   - Remember that even when installed, an iOS 13 jailbreak is semi-untethered: every reboot or power loss deregisters until you manually re-jailbreak.
4. **Check the "possibly another older iPhone":** if it is on **iOS 14.0–16.6.1 or 17.0** and can stay on that version, TrollStore + **ValidationRelay+ v1.2.0** ("Report as Mac" on, identity backed up) is the documented and community-proven relay path and needs no jailbreak. It is far more robust than the iPhone X. Do not update it before checking the version.
5. **Before porting the AT&T number to PNR:**
   - Note the Fold's AT&T MCC/MNC/GID1 (expected 310410). Check against #299 that "Carrier Not Found" will not occur.
   - Subscribe to #278 and #299.
   - Turn off iMessage/FaceTime for the number on the old iPhone, or deregister at selfsolve.apple.com, so the number is not claimed twice.
   - Expect possible error 5052 right after removal, and wait.
6. **Consider OpenBubbles Hosted** (waitlist, monthly fee) as the fallback for the phone number if no robust relay device exists. It is the officially recommended route for Android numbers.
7. **Manage expectations for FaceTime:** it works per the docs, but #294, #277 and #306 (open) show crashes and one-way or black video on current builds. Find My People receive is supported. Sharing your own location is not.
8. **Re-check in about a month:** whether the Kotlin 2.x source is published (#281), whether the official PNR docs are updated for the October 2026 change, and whether jakecrowley/relayserver keeps working.

---

## Sources

OpenBubbles official
- https://openbubbles.app/docs/pnr.html
- https://openbubbles.app/docs/renewal.html
- https://openbubbles.app/quickstart.html
- https://openbubbles.app/docs/faq.html
- https://openbubbles.app/docs/troubleshooting.html
- https://openbubbles.app/docs/openbubbles_hosted.html
- https://openbubbles.app/extensions/what-are-extensions.html and /extensions/extension-service.html
- Site source: https://github.com/OpenBubbles/site (last commit 2026-11-23)

Repos and releases
- https://github.com/OpenBubbles/openbubbles-app (branch `rustpush`; releases: https://github.com/OpenBubbles/openbubbles-app/releases/tag/v1.15.0+205)
- Manifest: https://github.com/OpenBubbles/openbubbles-app/blob/rustpush/android/app/src/main/AndroidManifest.xml
- ExternalIntentReceiver: https://github.com/OpenBubbles/openbubbles-app/blob/rustpush/android/app/src/main/kotlin/com/bluebubbles/messaging/services/intents/ExternalIntentReceiver.kt
- https://github.com/OpenBubbles/rustpush (src/facetime.rs, src/avconference.rs, src/relay.rs, LICENSE, LICENSE.exceptions)
- https://github.com/OpenBubbles/OpenAbsinthe-Stub
- https://github.com/OpenBubbles/rtc
- https://github.com/OpenBubbles/relayserver/releases
- https://github.com/jakecrowley/relayserver/releases (src/relay.rs)
- https://github.com/JJTech0130/ValidationRelay/releases
- https://github.com/jakecrowley/ValidationRelay/releases
- https://github.com/mkitchingh/ValidationRelay-plus/releases and https://mkitchingh.github.io/ValidationRelay-plus/pnr.html
- https://github.com/OpenBubbles/Mac-Hardware-Info/releases (Mac Hardware Info/HwIdentifiers.swift; issue #2)
- https://github.com/opa334/TrollStore (README)
- https://github.com/staturnzz/amethyst/releases
- Flathub: https://flathub.org/apps/app.openbubbles.OpenBubbles; F-Droid: https://f-droid.org/en/packages/com.openbubbles.messaging/ (404)

Issues
- https://github.com/OpenBubbles/openbubbles-app/issues/278
- https://github.com/OpenBubbles/openbubbles-app/issues/281
- https://github.com/OpenBubbles/openbubbles-app/issues/290
- https://github.com/OpenBubbles/openbubbles-app/issues/293
- https://github.com/OpenBubbles/openbubbles-app/issues/294
- https://github.com/OpenBubbles/openbubbles-app/issues/299
- https://github.com/OpenBubbles/openbubbles-app/issues/275
- https://github.com/OpenBubbles/openbubbles-app/issues/296
- https://github.com/OpenBubbles/openbubbles-app/issues/15

Jailbreak and sideloading
- https://ios.cfw.guide/get-started/iPhone-X.html
- https://ios.cfw.guide/installing-amethyst/
- https://ios.cfw.guide/installing-unc0ver/
- https://ios.cfw.guide/installing-odyssey/
- https://jailbreaks.app/ (revoked as of 2026-11-28)
- https://faq.altstore.io/altstore-classic/how-to-install-altstore-windows
- https://support.apple.com/guide/devices-windows/mchl388b22c3/windows (Wi-Fi sync requires first USB connection)
- https://github.com/nab138/iloader (SideStore pairing)

Not reachable or not verified: Google Play listing (rendered empty); Apple ad hoc distribution doc (body not retrieved).
