# telecom-prototype

A dummy **managed** `ConnectionService` (ADR-0004). It has no Apple connectivity. It shows how the system dialer presents a third-party calling account, ahead of FaceTime-via-OpenBubbles work.

| Piece | File |
|---|---|
| `PhoneAccount` registration (CALL_PROVIDER + VIDEO_CALLING, schemes `tel` and `facetime-proto`) | `Accounts.kt` |
| ConnectionService, Connection (simulated answer after 2 s), stub `VideoProvider` | `ProtoConnectionService.kt` |
| Control panel, scriptable over adb (`--es cmd register/incoming/incoming-video/outgoing/outgoing-video/unregister`) | `MainActivity.kt` |

Build: `.\gradlew.bat assembleDebug` (AGP 9.0.1, Gradle 9.1, compileSdk `release(37){minorApiLevel=0}`, minSdk 31, JDK 17).
Test: `..\..\tests\telecom-prototype.ps1 [-Serial <dev>] [-Cleanup]`.

## Results

### Emulator, Android 17 (CE2A.260420.051.A2), AOSP Dialer: **PASS** (2026-11-28)
- The account registers with no special permission. It must be enabled: shell `telecom set-phone-account-enabled` on the emulator; on a real phone, Settings → Calling accounts.
- Incoming audio rings in the system in-call UI, answers with KEYCODE_CALL, ends with KEYCODE_ENDCALL. All transitions were logged.
- Outgoing audio via `placeCall` with our handle: Telecom binds the service lazily. Dialing to active took **5.8 s** from a clean state, most of it bind time.
- Video: the incoming answer arrives with `videoState=3`. The AOSP in-call UI **binds our VideoProvider** (display surface, preview surface, `onSetCamera`, camera-capabilities request). On stock Android, third-party video in the native UI is plumbed end to end.
- The call log records rows with `subscription_component_name` = our service (incoming, outgoing, rejected).
- **Android 17 change:** `TelecomManager.getPhoneAccount()` enforces `READ_PHONE_NUMBERS` even for the caller's own account (`TelecomServiceImpl.canGetPhoneAccount`). Without it, the app crashed after each command.
- **Emulator caveat:** after the app process crashed during a call, Telecom kept a stale `ConnectionServiceWrapper` and silently ignored later calls until the emulator state was reset. Real devices may behave the same way, so the production service must never crash mid-call.
- Screenshots of the in-call screen come back black (secure surface). Use UI Automator dumps for evidence instead.

### Samsung tablet / Fold: **not yet run**
Open questions this test answers on One UI 9:
1. Does Samsung Phone list the account under "Make calls with" / the long-press account chooser?
2. Does Samsung's in-call UI render managed third-party calls (expected yes for audio)?
3. Does it bind the `VideoProvider`, or hide video (expected: allowlist, WhatsApp/Meet only)?
4. Does Samsung's call log show our account label and icon?
5. Bluetooth (Soundcore) routing and lock-screen answer.
