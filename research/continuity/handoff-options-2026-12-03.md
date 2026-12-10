# What can realistically hand off between Windows 11 and the Fold (2026-12-03)

Context: items #15 Send to Fold and H DIY Handoff (FoldLink + Companion, `docs/protocol/foldlink.md` "file.", "handoff.").
Labels per AGENTS.md. "Builds+unit-tested" = our code compiles and its pure logic / loopback is tested; nothing in this
note is "Working on the Fold" yet.

## Ours (this branch)
| hand-off | how | label |
|---|---|---|
| Browser tab PC -> Fold | Ctrl+Alt+H / tray "Continue on Fold": UI Automation reads the Edge/Chrome/Firefox address bar, `handoff.url` | Builds+unit-tested; address-bar read verified read-only on this PC (Edge, 21-32 ms); Needs hardware test (phone side) |
| Link Fold -> PC | share sheet "Continue on PC" -> default browser | Builds+unit-tested; Needs hardware test |
| Text Fold -> PC clipboard | share sheet -> `handoff.text` | Builds+unit-tested; Needs hardware test |
| Files both ways | CGF1 transfer engine (16 GB cap, sha256, cancel) | PC engine loopback-tested (320 MB, cancel, corruption, link loss); phone engine Builds+unit-tested; Needs hardware test |
| YouTube at a timestamp | falls out of the URL hand-off: YouTube's share/URL carries `t=`; Chrome's address bar does not, so PC -> Fold opens at 0:00 unless the URL has `t=` | Experimental |
| Maps place / directions | a shared `maps.app.goo.gl` / `google.com/maps` link opens in Google Maps on the Fold (ACTION_VIEW, app links) | Documented (Android app links); Needs hardware test |

## Built into the platforms (no code from us)
| hand-off | mechanism | label |
|---|---|---|
| Clipboard both ways | Link to Windows / Phone Link cross-device copy & paste (Samsung) | Working on the Fold (STATUS.md) |
| Apps "Resume" on PC (Spotify, M365 docs, OneDrive, a browser) | Windows 11 Cross-Device Resume via Link to Windows; rolled out gradually since KB5058499 (May 2025), broader in Jan/Feb 2026 | Documented; Blocked here so far ("Resume never fires", STATUS.md) |
| Chrome tabs | "Send to your devices" / Recent tabs (same Google account) | Documented |
| Edge tabs | "Send tab to your devices" (same Microsoft account) | Documented |
| Maps from PC | Google Maps on the web: "Send to your phone" | Documented |
| Music | Spotify Connect (pick device) | Documented; the Spotify device picker is another section's item |
| Phone calls on the PC | Phone Link calling (Bluetooth HFP); audio can move between PC and phone during a call | Documented; not tried in this section |
| Files | Quick Share for Windows (Google/Samsung), Phone Link "Send to PC/phone", Phone Link file drag-and-drop | Documented |
| Photos | Phone Link recent photos; our Import from Fold / photo backup | Working on the Fold (Import from Fold) |
| Webcam | Phone Link "use as connected camera" | Working on the Fold (Import from Fold's Take Photo uses it) |
| Mobile hotspot | Phone Link instant hotspot (Samsung) | Documented |
| Samsung Internet / Samsung Notes continuity | One UI "Continue apps on other devices": Galaxy devices and Galaxy Book PCs only | Blocked on a non-Galaxy-Book PC (Documented limitation) |
| Messages | Google Messages for web (RCS) | Documented |

## Not realistic / not worth it
- Arbitrary app state (scroll position, drafts) for third-party apps: needs each app's cooperation (Cross-Device Resume
  is exactly that, app by app). Blocked for a DIY bridge.
- Reading the current Chrome tab on the phone (Fold -> PC "what am I looking at"): no API; the share sheet is the way.
- Media session hand-off (pause here, resume there at the same position) for apps other than Spotify: possible only
  as "open this URL with a timestamp" for sites that support one (YouTube). Experimental.

Sources: [Microsoft: Cross-device Resume](https://support.microsoft.com/en-us/windows/apps/phonelink/cross-device-resume-feature),
[Android Authority](https://www.androidauthority.com/windows-11-cross-device-resume-preview-channel-3636114),
[TechRepublic, Feb 2026 update](https://www.techrepublic.com/article/news-windows-11-february-2026-update-cross-device-resume/),
[Android: background activity starts](https://developer.android.com/guide/components/activities/background-starts)
(SYSTEM_ALERT_WINDOW is a listed exception, used by the Fold side of "Continue on Fold").

## Accepted risk: the share target is a confused deputy (review, 2026-12-03)
"Continue on PC" is an exported share target, so any app on the Fold can launch it and make the PC open an http(s)
link (or put text on the clipboard). Mitigations: only http/https without user-info; the PC opens at most one link
per 3 s automatically, later ones become a toast with an Open button; text is never shown in the toast and is kept out
of Clipboard History and cloud sync. Remaining risk accepted: a malicious phone app can still open one web page on the
PC every few seconds. Direct opening of links on the Fold (PC -> phone) is Experimental; the heads-up notification
is always posted as the fallback.
