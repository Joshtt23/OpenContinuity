# 0006: Fold ↔ PC continuity runs on our own companion pair over the home Wi-Fi

**Context.** The owner approved a Mac/iPhone-style continuity list (ROADMAP workstream 2). What Windows and Samsung give us has been tested on this PC with the Fold:
- **Works:** Link to Windows files (CrossDevice folder), connected camera, clipboard, notifications and media.
- **Missing or unreachable:** full-quality camera, a preview on the phone, front/rear flip, pause (Spotify Connect ignores it), Resume (never fires), presence, find-my, desk mode and second screen.
- **No public API:** Phone Link features can't be toggled from code, and Microsoft's Continuity SDK needs Microsoft's approval.
- **Android limits:** background apps can't read the clipboard or the foreground app, and can't launch activities from the background.

**Decision.** Build a pair that only we control:
- **Phone: CustomGalaxy Companion** (Kotlin, `apps/companion`), with:
  - a `connectedDevice` foreground service that holds the link while on the home Wi-Fi;
  - CameraX for full-resolution capture and the preview stream;
  - a NotificationListenerService for media sessions and calls;
  - a "Continue on PC" / "Send to PC" share target.
- **PC: FoldLink** (.NET 8, next to FoldImport): a tray item, which WacOS shows in its menu bar, plus the PC end of the link. It reuses FoldImport for imports.
- **Transport:** WebSocket over TLS on the LAN. The PC shows a QR code holding host:port, a certificate fingerprint and a one-time token. The phone pins the certificate and keeps a device key. Discovery by mDNS (`_customgalaxy._tcp`). LAN only; no cloud, no relay.
- **Every feature is a message type** on that link (status, ring, camera.*, media.*, handoff.*, file.*). New features don't need new plumbing.
- **Keep using Microsoft wherever it already works** (clipboard, files, notifications, calls). The companion only fills the gaps.

**Consequences.**
- **Owner approvals:** installing our APK on the Fold is an app install, not a settings change, but the owner approves it. The app asks for camera, notification access and local-network permissions.
- **Battery:** the service runs only while the phone is on the paired Wi-Fi. Battery impact is measured during the Dec 3–17 evaluation.
- **Security:** unlocking the PC from the phone (#5) gets its own security review before any code, because it creates a sign-in path.
- **Licensing:** written from public Android/Windows docs. No WacOS code. WacOS changes for #1/#2/#8/#14 stay in the local-only build (ADR-0005).

**Revisit if.** Microsoft opens Phone Link/Continuity APIs, Resume starts working, or Galaxy Connect supports AMD PCs.
