# Native FaceTime integration: Telecom findings (2026-11-28)

Evidence: **Emulator tested** (Android 17 AOSP) via `apps/telecom-prototype` + `tests/telecom-prototype.ps1`.
Samsung behaviour is still **unverified**: see the research baseline `research/android-platform/native-integration-feasibility-2026-11.md` §4.

| Question | Stock Android 17 (emulator) | One UI 9 |
|---|---|---|
| Register managed CALL_PROVIDER account unrooted | Yes, no special permission | expected yes (AOSP Telecom) |
| User must enable it | Yes (shell can enable on test devices) | Settings → Calling accounts |
| Incoming call in system UI | Yes | expected yes (audio) |
| Outgoing via placeCall + account handle | Yes, ~6 s bind latency on cold service | ? |
| Third-party `VideoProvider` used by in-call UI | **Yes**: surfaces + camera requested | reported allowlist → likely **no** |
| Call log attribution | Yes (`subscription_component_name`) | ? |
| Permission gotcha | `READ_PHONE_NUMBERS` needed for `getPhoneAccount()` on 17 | same (AOSP) |

## Implications
- The **audio** path for "FaceTime as a calling account" works at the Telecom level. The remaining unknown is Samsung Phone's presentation.
- To cut outgoing latency, keep the service warm, e.g. a foreground service while OpenBubbles is connected. The cold bind took most of the ~6 s.
- If Samsung hides third-party video: present the call natively as audio with video state, and launch our own full-screen video activity from `onStateChanged(ACTIVE)`. That is the ADR-0004 fallback.
- Real media requires FaceTime signalling and SRTP (rustpush `facetime.rs`/`avconference.rs`, SSPL licence: check terms) or an OpenBubbles service interface (none public today).

## Next
1. Run `tests/telecom-prototype.ps1` on the Galaxy tablet (One UI) once paired, then on the Fold.
2. Tablet without telephony: confirm Samsung Phone exists and Telecom accepts managed accounts there.

## Samsung hardware result (2026-11-30): Tab S9 FE SM-X510, One UI 8.5, Android 16
**Samsung hardware tested: PASS** (`tests/results/telecom-tablet-20261130-230234.json`, screenshots `tests/results/screens/telecom-samsung-video-*.png`).
- In-call UI bound: `com.samsung.android.incallui/com.android.incallui.InCallServiceImpl` (Samsung's own).
- Incoming audio: ring → answer → active → end. Outgoing via `placeCall`: active in **1.4 s**.
- **Video: Samsung's in-call UI uses our third-party `VideoProvider`.** Camera caps requested, `onSetCamera 1` (front camera) and a preview surface *while ringing*; answered with `videoState=3`; display surface attached. Samsung shows its full video-call screen with Camera / Switch / Mute / Bluetooth / Effects controls.
- Call log rows attributed to our account.
- **This contradicts the earlier "video button is an allowlist (WhatsApp/Meet)" report**, at least for an incoming video call on One UI 8.5. Still to check on the Fold (One UI 9) and for *starting* a video call from Samsung Phone/Contacts.

Implication: a FaceTime backend that can feed camera frames into `VideoProvider` surfaces could appear as a genuine native Samsung video call. The remaining gap is the backend (OpenBubbles/rustpush media), not the Samsung UI.
