# DeX on the Fold's inner screen ("laptop mode"): 2026-12-02

Trigger: a pasted AI summary proposed "InnerDesk" (AGPL, GitHub) as the foundation for a Fold laptop mode,
plus SkyNetEmu "explicitly tested on the Galaxy Z Fold8 Ultra".

## Verification
| Claim | Result | Level |
|---|---|---|
| InnerDesk exists (DeX on inner screen, trackpad, fold detection, AGPL) | **Not found.** GitHub search returns only unrelated ticketing/iOS repos; web search finds no such app | Unverified (likely hallucinated) |
| SkyNetEmu runs Windows games, tested on Fold8 Ultra | **Not found** in any search | Unverified (likely hallucinated) |
| An app runs DeX on the Fold 8 inner screen without root | **Gadesk** (`tech.nobutec.gadesk.free`, Play Store). Engadget 2026-09-19 | Doc (press) |
| Earlier sideload variant | "DeX Inner Tester" (APK, same developer, Nobu), Android Authority | Doc (press, page not readable: 403) |

## Gadesk: how it works (per Engadget)
- Pairs **itself** as a wireless-debugging (ADB) client ("DeXprobe" appears under paired devices) and uses that
  shell access to make the phone believe an external display is connected; an **accessibility service** overlays
  that DeX display on the inner screen.
- Virtual trackpad (copy/paste/zoom, opacity), 2-/3-finger tap gestures. Portrait or landscape.
- No root. Auto Blocker must be off (it turns wireless debugging off; matches our Tab S9 FE finding).
- Free: 15-min sessions + ads; one-time $20 unlock.
- Not stated: Fold8 **Ultra**/One UI 9 support, fold-posture detection, keyboard layout, resolution/DPI, source/license.

## Risk notes
- Closed source; granting it ADB pairing gives it **shell-level** access whenever wireless debugging is on.
  Revoke via Developer options → Wireless debugging → paired devices → DeXprobe → Forget, and uninstall.
- Does not touch bootloader/Knox. Fully reversible.

## Status
2026-12-02: Play listing opened on the Fold; install + pairing pending owner. Evidence level for the Fold: **Exp**.

## Owner goal (2026-12-02): Blizzard + Steam, above all **WoW Forever** on the phone
WoW is the exception to "Windows games on ARM are hard": Blizzard ships a **Windows ARM64 client**, so it runs
under Wine + DXVK + Turnip with **no x86 translation**.

| Project | Notes | Level |
|---|---|---|
| jaredgei/wow-forever-android | GPL-3.0, GameNative fork, v2.4.8, 335★, pushed 2026-12-02. Package `app.wowforever`. Release APKs carry GitHub build attestations. Bundles Turnip v32 for Adreno 8xx; "Z Fold series supported"; Adreno 850 **not** supported (#103, open) | Src (README) |
| YoruDev-Ryland/WoWForeverywhere | GPL-3.0, v1.4.1, 120★, pushed 2026-12-02. Adds addon manager (CurseForge/WoWInterface/GitHub), pre-download, Lossless Scaling frame gen | Src (README) |

Fold facts (read-only ADB): GPU **Adreno 840**, SoC SM8850, 140 GB free on /data. The RedMagic 11 Pro (Adreno 840) is reported in-world. Fold: **untested**.

Risks: sideloaded APK (verify attestation and read the source first); "All files access"; the saved-password mode writes `login.txt` in plain text to shared storage briefly → prefer **Battle.net browser sign-in**; the app presents a fake Windows PC identity to Battle.net (unofficial, Blizzard ToS stance unknown; BLZ51914400 disconnects reported); 60–80 GB of game data.
