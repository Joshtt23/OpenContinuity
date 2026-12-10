# Fold8 Ultra inner screen as an extended Windows display: research report

Date: 2026-12-03. Research only: nothing was installed, no settings were changed, no device was touched.
Labels: **Documented** (vendor or official docs), **Community** (third-party articles, READMEs, forums), **Unverified** (my inference, or a single weak source). Where a source is dated, the date is given. Product prices and support lists change often, so check them again before acting.

## TL;DR
- **A true extended display needs a virtual display driver on Windows.** That driver is an IddCx driver: user-mode (UMDF) and signed, and installing it needs admin rights. The only driver-free route is Windows' own Miracast "wireless display" stack sending to a Miracast *sink*. Samsung implements that sink as "Second Screen" on Galaxy Tabs and the Z TriFold, but **I found no evidence that it exists on the Fold8 / Fold8 Ultra**.
- **Cheapest practical path: Apollo (host, GPLv3, bundles the SudoVDA virtual display) + Artemis or Moonlight on the Fold.** It's free, uses NVENC on an NVIDIA RTX GPU, has single-digit to roughly 20 ms LAN latency, and creates a per-client virtual monitor at the client's native resolution. It needs **one admin install, which needs owner approval**.
- **Fallbacks:** spacedesk (free for personal use, closed source, installs its own driver) and SuperDisplay (paid, about $10-15, best for pen and S Pen pressure).
- **Building it into FoldLink/Companion is possible but optional.** That would mean a signed IDD such as VirtualDrivers VDD (MIT, SignPath-signed), plus capture, NVENC, a transport and MediaCodec. Weeks of work to match what Apollo/Moonlight already do.

## 0. Target panel
- Fold8 Ultra main (inner) display: 8.0", **2256 x 2504** (2504 x 2256 in landscape), 422 ppi, LTPO 120 Hz, HDR10+. **Community** (GSMArena review and comparison, Tesco Mobile spec page). Samsung's own spec pages list 8.0" and 120 Hz but no pixel count. **Documented** (size and refresh only).
  - https://www.gsmarena.com/samsung_galaxy_z_fold8_ultra-review-2985.php
  - https://www.samsung.com/ca/smartphones/galaxy-z-fold8-ultra/compare/
- The panel is almost square (about 10:9). Most virtual-display tools allow custom modes, so 2504x2256 or a half-scale 1252x1128 at 60/120 Hz are the modes to aim for. Encoders need even dimensions; both are even.
- SoC: Snapdragon 8 Elite Gen 5 for Galaxy (**Documented**, Samsung compare page). It decodes HEVC/AV1 in hardware. Exact low-latency decoder behaviour on the Fold is **Unverified**.

## 1. Windows IddCx (Indirect Display Driver) model
- **What it is (Documented).** IddCx is the class extension for "monitors that aren't connected to traditional GPU display outputs". Its listed scenarios are remote display streaming, virtual monitors and USB display dongles. An IDD is a **UMDF (user-mode) driver**, runs in **Session 0**, and gets "the desktop image to encode in a DirectX surface". It must not use GDI, windowing APIs, OpenGL or Vulkan. https://learn.microsoft.com/en-us/windows-hardware/drivers/display/indirect-display-driver-model-overview (updated 2025-11)
- **Lifecycle (Documented API, summarised).**
  1. `IddCxAdapterInitAsync` creates the indirect adapter.
  2. `IddCxMonitorCreate` + `IddCxMonitorArrival` hot-plug a monitor. You supply an EDID or a mode list through `EVT_IDD_CX_MONITOR_QUERY_TARGET_MODES` / `PARSE_MONITOR_DESCRIPTION`.
  3. `IddCxMonitorDeparture` unplugs it.
  4. On mode commit the OS calls `EVT_IDD_CX_MONITOR_ASSIGN_SWAPCHAIN`. The driver binds a D3D device (`IddCxSwapChainSetDevice`) and loops `IddCxSwapChainReleaseAndAcquireBuffer` to receive each composed desktop frame as an `ID3D11Texture2D`, plus dirty rects and metadata.

  Sample: https://github.com/microsoft/Windows-driver-samples/tree/main/video/IndirectDisplay ("how to connect a monitor, respond to a mode set, and receive frames").
- **Getting frames to a user process.** The IDD runs in WUDFHost in Session 0, so frames have to cross a process boundary. Options:
  - The driver encodes itself (as commercial IDDs do) and sends the bitstream over a socket.
  - The driver copies into a **shared D3D11 texture (NT handle) or shared memory**, and a user-mode app opens it via a named pipe/IOCTL handshake.
  - Simplest: ignore the swapchain and **capture the virtual monitor from user mode with Desktop Duplication or Windows.Graphics.Capture**, like any other monitor.

  Apollo/Sunshine and spacedesk-style tools largely take the last approach for generic drivers. **Unverified** for each specific product; the last approach is the standard pattern.
- **Signing (Documented, with caveats).**
  - 64-bit Windows refuses drivers from untrusted CAs.
  - Microsoft's attestation page says **user-mode drivers do not need a Microsoft signature on Windows 10+**. The same attestation process *can* be used, but it requires a Partner Center hardware account and an **EV code-signing certificate**, which costs hundreds of USD a year. https://learn.microsoft.com/windows-hardware/drivers/dashboard/code-signing-attestation
  - WHQL/WHCP is needed only for Windows Update distribution.
  - **Test-signing** (`bcdedit /set testsigning on`) needs Secure Boot off. **Not acceptable here.** https://learn.microsoft.com/windows-hardware/drivers/install/test-signing
  - Practical conclusion: **use an already-signed open-source IDD rather than signing your own**.
- **Install.** Install needs admin (pnputil/devcon/nefcon or the vendor installer) and creates a root-enumerated "display adapter" device. Removal goes through Device Manager or `pnputil /delete-driver`. These are PC changes, not phone changes, but they still need **owner approval**.

## 2. Signed open-source virtual display drivers
| Driver | Licence | Signing | Control | Notes |
|---|---|---|---|---|
| **Virtual Display Driver (VDD)**, VirtualDrivers / MikeTheTech, formerly IddSampleDriver | MIT | Signed with a certificate from **SignPath Foundation** (free OSS signing). That is not Microsoft attestation. **Documented** (README) | **Named pipe** for live commands + `C:\VirtualDisplayDriver\vdd_settings.xml`. **Documented** (README) | Install via the "Virtual Driver Control" app, winget `VirtualDrivers.Virtual-Display-Driver` (25.7.23 in winget, README mentions 26.12.2), or a driver ZIP. Admin needed. Custom resolutions, fractional refresh, EDID import, GPU selection. HDR 10/12-bit on Win11 23H2+. https://github.com/VirtualDrivers/Virtual-Display-Driver , https://signpath.org/projects/virtual-display-driver |
| **SudoVDA** (SudoMaker, used by Apollo) | MIT/CC0 (README) | **Not stated in README.** Ships inside Apollo's installer. Before installing, check with `signtool verify /pa /v` on the .cat. **Unverified** | Registry `HKLM\SOFTWARE\SudoMaker\SudoVDA` (maxMonitors 10, watchdog 3 s, GPU name, bit depth). Apollo drives it | 640x480 to 8K, 60-500 Hz. Full HDR only on Win11 24H2. https://github.com/SudoMaker/SudoVDA |
| **parsec-vdd** (nomi-san wrapper around Parsec's VDD) | MIT (wrapper) | Driver **signed** (built by Parsec). The wrapper EXE is unsigned and may trip AV. **Community** | IOCTLs; displays must be pinged or they unplug after about 1 s | Up to 4K/240 Hz, 5 custom modes via registry, no HDR. https://github.com/nomi-san/parsec-vdd |
| **usbmmidd_v2** (Amyuni) | Proprietary, licence unclear | Signed (per parsec-vdd comparison table). **Community** | `deviceinstaller64 enableidd 1/0` CLI. **Unverified** | Old, not IddCx-modern, no HDR, not for gaming. Not recommended. |

**Pick for a DIY build: VDD.** It has a permissive licence, an active project, signed binaries, a named-pipe API (good from .NET 8), and custom 2504x2256 modes.
**Pick for zero-code: SudoVDA via Apollo.**

## 3. Driver-free paths: what is and isn't possible
- **A true extended display from a plain user process: not possible.** Windows has no public user-mode API that adds a monitor to the desktop topology; that is exactly what IddCx exists for. (**Unverified as an absolute**, but no documented API exists, and every product surveyed ships a driver.)
- **Miracast (Win+K "Connect to a wireless display") is the one built-in exception.** Windows' own in-box stack can *extend* (Win+P > Extend) onto a Miracast sink with no third-party driver. The phone would have to be a sink.
  - Samsung **Second Screen** is exactly that: a Miracast sink, plus USB on One UI 7+ with Windows 11 24H2+.
  - Supported devices per SamMobile (updated 2026-10-28): Galaxy Tab S7 to S12, Tab Active and Tab A11+. Separately, the **Galaxy Z TriFold** got it (SamMobile, 2025-12-11).
  - **No source lists any Z Fold, including the Fold8/Fold8 Ultra.** Samsung's Fold8 material covers DeX output (phone as source), not sink. **Community/Documented by omission. Check on the device:** Settings > Connected devices > look for "Second screen". If it is present, it is the zero-install answer: free, with touch and S Pen.
  - Known limits on tablets: 60 Hz cap, and 30 Hz above about 1920x1200 over Wi-Fi Direct. https://sammobile.com/news/samsung-galaxy-tablet-second-screen-explained/ , https://www.sammobile.com/news/galaxy-z-trifold-second-screen-pc-productivity-feature , https://www.samsung.com/ca/support/mobile-devices/galaxy-tablet-use-the-second-screen-feature
  - Stock Android has no public Miracast-sink API, so a third-party sink app on a non-rooted phone is not realistic. **Unverified/Community.**
- **Mirror, not extend (no driver).**
  - **DXGI Desktop Duplication** (per-monitor, gives dirty rects and the cursor): https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api
  - **Windows.Graphics.Capture** (per-window or per-monitor, works from .NET via WinRT interop): https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/screen-capture
  - FoldLink could stream **one window or a region** (for example a 2504x2256 crop of a 4K monitor, or a single app window) to Companion today, with no admin. It is useful as a "remote window", but it is not a new monitor: windows can't be dragged onto it.

## 4. Streaming pipeline design (if built into FoldLink/Companion)
1. **Display:** VDD monitor at 2504x2256 (or 1252x1128 @2x scaling), 60 Hz first, then 120 Hz.
2. **Capture:** Desktop Duplication on that monitor. It is lowest overhead and gives dirty rects, so the encoder can idle when nothing changes. WGC is the alternative (it draws a yellow border unless `IsBorderRequired=false`, Win11). Keep frames on the GPU as D3D11 textures and convert BGRA to NV12 with a GPU shader or VideoProcessor.
3. **Encode:** NVENC on an NVIDIA RTX GPU, HEVC or H.264.
   - From .NET: either the **Media Foundation NVIDIA hardware MFT** (via Vortice.MediaFoundation / SharpDX-style interop, `CODECAPI_AVLowLatencyMode`) or **FFmpeg (`hevc_nvenc -preset p1 -tune ull -zerolatency 1 -bf 0`, infinite GOP + intra-refresh)** via FFmpeg.AutoGen. Intra-refresh avoids IDR bursts.
   - Target bitrate: 15-40 Mbps for a sharp desktop. **Community** practice (Sunshine/Moonlight defaults).
4. **Transport:**
   - The existing TLS WebSocket is TCP, so head-of-line blocking adds latency spikes on Wi-Fi loss. Acceptable for a v0 on a clean 5/6 GHz link.
   - Better: a separate **UDP channel**, either RTP-like with FEC as Moonlight does, or **WebRTC** (DTLS-SRTP, congestion control; SIPSorcery on .NET, libwebrtc on Android). Keep the WebSocket for control, pairing and input.
   - Keep the FoldLink TLS pairing as the trust root (for example, derive keys for SRTP/DTLS).
5. **Decode (Android, Documented):**
   - `MediaCodec` with `MediaFormat.KEY_LOW_LATENCY=1` (API 30+, only where `CodecCapabilities.FEATURE_LowLatency` is reported).
   - Render direct to a `SurfaceView` (not TextureView), `KEY_PRIORITY=0`, `KEY_OPERATING_RATE` high, and request a 120 Hz frame rate via `Surface.setFrameRate`.
   - https://source.android.com/docs/core/media/low-latency-media , https://developer.android.com/reference/android/media/MediaFormat#KEY_LOW_LATENCY
6. **Input back to the PC (Documented):**
   - Touch: `InitializeTouchInjection` + `InjectTouchInput` (multi-touch, Win8+).
   - Pen (S Pen pressure/tilt/hover/barrel): `CreateSyntheticPointerDevice(PT_PEN)` + `InjectSyntheticPointerInput` (Win10 1809+).
   - Keyboard: `SendInput`.
   - Coordinates must be mapped into the virtual monitor's desktop rect.
   - Injection into elevated windows needs the injector to run elevated or as a UIAccess process, an extra trust decision.
   - https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-injecttouchinput , https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-createsyntheticpointerdevice
7. **Latency expectations (Community):**
   - Moonlight/Sunshine on LAN: about 18-20 ms end-to-end in TechSpot tablet tests (https://www.techspot.com/article/2198-steam-remote-play-vs-moonlight/), with hardware decode a few ms.
   - spacedesk and Duet: "minimal" to noticeable lag on Wi-Fi, better wired (reviews; no rigorous numbers).
   - Samsung Second Screen: 60 Hz cap.
   - A DIY v0 over a TCP WebSocket would realistically be **30-60 ms** (**Unverified** estimate). A UDP/WebRTC version could approach Moonlight-class figures.

## 5. Comparison of existing apps
| App | Driver on PC? | Signed / trust | Price | Latency | Touch / pen | Fold8 / Android 17 | Notes |
|---|---|---|---|---|---|---|---|
| **Samsung Second Screen** | No (in-box Miracast) | Samsung + Microsoft | Free | 60 Hz cap, ~30 Hz at high res on Wi-Fi | Touch + S Pen pressure | **Not listed for any Fold. Tabs and TriFold only** | Check Settings on the Fold. Best if present. |
| **Apollo + Artemis/Moonlight** | Yes (SudoVDA, auto-created per stream) | OSS GPLv3 host; SudoVDA signing unconfirmed | Free | ~10-20 ms LAN (Moonlight class) | Touch (as mouse/touch modes); pen pressure limited/unverified | Android client; Fold support likely, **untested** | Per-client virtual monitor at native res/fps. Set "Always use Virtual Display", Win+P Extend. Never rotate the virtual display. |
| **spacedesk** (datronicsoft) | Yes (own driver) | Closed source; signed (community) | Free for personal use | Moderate on Wi-Fi, better wired | Single touch (a reviewer says no multi-touch) | Android viewer updated 2026-08 (APKMirror 2.1.38) | Easiest no-config install. https://www.spacedesk.net |
| **SuperDisplay** | Yes (Windows driver) | Closed source | ~$10-15 one-time, 3-day trial (prices conflict) | Good, USB or Wi-Fi | **Best pen support: S Pen pressure, Wintab** | Android app, Win10 1703+ | Good choice for drawing. https://superdisplay.app |
| **Duet Display / Duet Air** | Yes | Closed source | Subscription (~$25/yr Air; tiers vary) | Mixed reviews | Touch, pen | Android supported | Paid account; heavier trust footprint. |
| **Splashtop Wired XDisplay** | Yes | Closed source | Free/legacy | USB only | Touch | Lists Windows 7+ / Android 4.0+. **Looks unmaintained, Win11 unconfirmed** | Not recommended. |
| **Deskreen** | No (mirror only); needs VDD or a dummy plug to extend | OSS (AGPL), Electron + WebRTC | Free | WebRTC, ~100 ms class (**Unverified**) | View only | Any browser | Mirror/window share tool, not a monitor. |
| **Microsoft Phone Link** | No | Microsoft | Free | N/A | N/A | Supported phone | **No extended-display feature.** It mirrors the phone to the PC, the reverse direction. |
| **DIY FoldLink + VDD** | Yes (VDD, SignPath-signed) | Own code + MIT driver | Free | 30-60 ms v0, <20 ms possible | Full control (touch + S Pen via synthetic pointer) | Ours | Weeks of work; full integration with pairing. |

## 6. Recommendation and step-by-step plan
**Recommendation:** first check whether Second Screen exists on the Fold (zero install). If not, trial **Apollo + Artemis**, which is free, the lowest latency, and reversible. Only build a FoldLink display feature if there is a concrete need Apollo can't meet, such as tighter integration, S Pen pressure or a single trusted app.

Owner approval needed is marked **[OWNER]**.

1. **Fold check, read-only, no deploy needed.** Look for Settings > Connected devices > "Second screen". If present: on the PC, Win+K, choose the Fold, then Win+P > Extend. That needs no install, but connecting is a device action, so it needs **[OWNER]**. Record the result in `research/samsung-one-ui/` as Working on the Fold, or as Blocked.
2. **Pre-install vetting (no changes).**
   - Download the Apollo release and the Artemis APK into an isolated folder **outside the repo** (untrusted code rule).
   - Verify signatures: `signtool verify /pa /v` on SudoVDA's `.cat`/`.dll`, and check the Authenticode signer on the installer.
   - Read the installer script (NSIS) to see what it adds: a service, a firewall rule, and the SudoVDA driver.
   - Record the findings.
3. **[OWNER, admin] Install Apollo on the PC.**
   - Create a restore point first.
   - Install with the SudoVDA option. Apollo runs as a service and opens TCP 47984/47989/48010 and UDP 47998-48000 on the LAN. Restrict the firewall rules to the Private profile.
4. **[OWNER] Install Artemis (or Moonlight) on the Fold** from GitHub releases or Play. That is a normal app install (no root, no system changes), so the phone stays returnable. Pair it with the PIN in Apollo's web UI.
5. **Configure.**
   - Add an Apollo app entry with no command, tick "Always use Virtual Display", untick "Set Virtual Display as Default".
   - Client resolution 2504x2256 (or "native"), 60 then 120 fps, HEVC, 20-40 Mbps.
   - On Windows, Win+P > Extend and set the real monitor as primary.
   - Inner screen open, rotation locked.
6. **Measure.** Turn on the Moonlight/Artemis performance overlay and record decode, network and host latency on 5/6 GHz Wi-Fi. Test touch, keyboard and the S Pen as mouse. Label each item Samsung hardware tested / Working on the Fold.
7. **Rollback plan.** Uninstall Apollo, confirm SudoVDA is gone (`pnputil /enum-drivers`), and if the layout is broken, clear the `GraphicsDrivers\Configuration/Connectivity/ScaleFactors` caches (per the Apollo FAQ; that is a registry edit, so **[OWNER]**).
8. **Optional: SuperDisplay trial** for S Pen pressure art. A purchase if kept, so **[OWNER]**.
9. **Optional DIY track, a FoldLink "Display" feature**, in phases:
   - (a) No driver: WGC window/region streaming to Companion over the existing WebSocket (H.264 via MF/NVENC, MediaCodec low-latency). This proves the codec and input path.
   - (b) **[OWNER, admin]** Install VDD (winget or VDC) and drive it from FoldLink over its named pipe: add a 2504x2256 monitor on connect, remove it on disconnect.
   - (c) Move video to UDP/WebRTC.
   - (d) Touch and S Pen injection via synthetic pointer.

   Write an ADR in `docs/decisions/` before (b).

## Open questions / not verified
- Whether One UI 9 on the Fold8 Ultra ships "Second screen" at all. No source says yes; check on the device.
- The SudoVDA signer and whether Apollo's installer imports any certificate into the Trusted Publisher store. Check before installing.
- Whether the VDD installer needs any certificate import beyond the SignPath-signed catalog (an unofficial docs mirror mentions extracting certs from the .cat; that page is now 410 Gone).
- Whether the Fold's Snapdragon 8 Elite Gen 5 decoder reports `FEATURE_LowLatency`. Check with a MediaCodecList dump in Companion (app API, no system change).
- Sources older than 6 months: Duet pricing (2024), the SuperDisplay review (2025-01), Splashtop compatibility (legacy page), the Moonlight latency figures (TechSpot, undated / roughly 2021-2023). Treat these as indicative.

## Update 2026-12-03 (Samsung hardware tested): native Second Screen is Blocked on the Fold
- Smart View 8.2.28.17 on the Fold8 Ultra (One UI 9) ships `player.SecondScreenActivity`, but the app keeps it in `disabledComponents` (per-package component state); `persist.debug.wfd.enable=1`.
- `pm enable <component>` from adb shell: `SecurityException: Shell cannot change component state ... to 1`. The shell user can't change component state of non-debuggable system apps, so only Samsung (or root) can enable it. **Blocked** (root is off-limits). `deploy.ps1` journalled the attempt as not verified; nothing changed on the device.
- Next: Apollo + Artemis, after inspecting what the unsigned installer and the SudoVDA driver install and trust.
