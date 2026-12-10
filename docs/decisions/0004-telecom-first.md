# 0004: Native integration starts with a managed ConnectionService

**Context.** A managed `PhoneAccount` with `CAPABILITY_CALL_PROVIDER` can be registered by an ordinary app with no special permission. The user enables it under Calling accounts. Samsung Phone lists such accounts for audio calls. Samsung's in-call video button is reported to be an allowlist (WhatsApp, Google Meet).

**Decision.** Build `apps/telecom-prototype` first: a dummy managed ConnectionService with no Apple connectivity. Validate registration, account picker, incoming and outgoing calls, lock screen, call log, audio and Bluetooth routing, first on the emulator, then on the tablet and the Fold. FaceTime **audio** is the target for native UI. For video, keep native call presentation and open our own video activity.

**Consequences.** Real FaceTime media depends on OpenBubbles or rustpush. rustpush is under the SSPL with an OpenBubbles-only exception, so check the licence before reusing its code. The prototype is still useful on its own: it proves out the Samsung Phone integration surface.

**Update 2026-11-30.** On Samsung hardware (Tab S9 FE, One UI 8.5), Samsung's in-call UI rendered our managed account's video call through `VideoProvider`. The 'own video screen' fallback may be unnecessary. Re-check on the Fold (One UI 9).
