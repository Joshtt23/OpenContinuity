# iOS-inspired setup (manual / Good Lock parts)

The `ios-inspired` profile covers what ADB can set. This guide covers the rest. Do the A/B testing **side by side with the iPhone**: feel matters more than any number.

| iOS behaviour | One UI way | How |
|---|---|---|
| Swipe-up home, swipe-up-hold recents | Navigation bar → Swipe gestures | profile (Samsung key, `community`) or Settings → Display → Navigation bar |
| Edge-swipe back | Swipe gestures "More options" → swipe from sides and bottom | manual until the key is verified |
| Home indicator pill | Gesture hint on | profile |
| Fluid app-open/close animation | Good Lock → Home Up → Gesture settings → **Home gesture** and **App open** (simple slider or advanced sliders) | manual. Start from defaults, change one slider at a time, save a Home Up backup after each good state |
| Faster overall feel | Animation scales 0.75 (try 0.5) | profile |
| Notification Center vs Control Center | Separate panels (swipe left half = notifications, right half = quick settings) | manual (Quick panel edit) |
| Control Center layout | Good Lock → QuickStar (layout, hide carrier, clock position) | manual |
| Lock screen clock/widgets | Settings → Lock screen and AOD (One UI 9 lock screen editor), LockStar for extras | manual |
| App Library | Apps screen A-Z + "Add new apps to Home screen" off | manual |
| Icon look | Theme Park → icon packs / rounded shapes; keep it subtle so native Samsung icons stay legible | manual |
| Keyboard | Samsung Keyboard: haptics on, sound off; Keys Cafe for layout tweaks | manual |
| Battery % | Always on in One UI 8.5+ | profile (no-op) |
| Dark mode automatic | `cmd uimode night auto` (sunset to sunrise) | profile |

## Home Up: real menus (Tab S9 FE, One UI 8.5, 2026-11-30)
Good Lock → Home Up. Each section is a card with an on/off switch and won't open while it's off.
Sections: Home screen · Back up and restore · Task changer · **Gesture settings** · Taskbar · Edge panel.

**Gesture settings** (Samsung's note: animation tuning only works with *swipe from sides and bottom* gestures):
- **Home gesture animation tuning**: presets *Classic* (default) · *Elegance* · *Dynamic* · *Sweet*; or *Simple tuning* slider (Emotionally ↔ Fast); or *Advanced tuning* → Detailed settings.
- **App open animation tuning**: *Simple tuning* speed slider (default 50) or *Advanced tuning*.
- Blur animation tuning; Home gesture vibration; Switch to previous apps with gestures; Allow bottom gestures in full screen; Bottom gesture sensitivity.

Plan: pick the preset that feels closest to iPhone, side by side, then fine-tune with Simple/Advanced. Record the final choice here. Home Up has a Smart Switch backup component (`HomeStarSmartSwitchBNR`), so its settings may carry over to the Fold via Smart Switch (untested); otherwise use Back up and restore.

Community animation guide (Reddit, One UI 8): treat it as **unverified input** for Home Up values. Record what you settle on in `profiles/ios-inspired.json` → `manual` notes so it can be redone.
Reference screenshots of the iPhone you are matching (home screen, Control Center, lock screen) help. Keep them in `personal/` (git-ignored); they show your apps and accounts.

## Findings from applying this on a Tab S9 FE (One UI 8.5) and a Z Fold8 Ultra (One UI 9), 2026-11/12
- **Wallpaper from ADB:** launching Samsung's `SetAsWallPaperActivity` from `adb shell` closes immediately (the shell can't grant a URI). Go through Gallery → More options → Set as wallpaper. `scripts/apply-look.ps1` automates that path.
- **Wallpaper size:** size tablet wallpapers to the panel (2304x1440 on the Tab S9 FE) or Samsung zooms them. `scripts/tools/make_logo_wallpaper.py` makes a logo-on-black pair (sharp lock, blurred home). The Fold's cover screen has its own wallpaper target, set by hand while folded.
- **Icons:** Theme Park → Icon → Create new → Shape = rounded square (4th option) → save → Apply. Google apps keep white backgrounds, as on iOS.
- **Lock screen widgets:** the Samsung lock-screen widget picker lists only Samsung apps; Samsung's own lock widgets carry `widgetCategory` bit 8192. On One UI 9, third-party lock widgets are **Blocked (source-verified)**: AODService accepts only system apps, platform-signed apps or a hard-coded package+certificate allowlist. See [research/samsung-one-ui/lockscreen-widget-allowlist-2026-12-02.md](../research/samsung-one-ui/lockscreen-widget-allowlist-2026-12-02.md).
- **Widget sizing on the cover screen:** a widget with `minWidth` 180dp is forced to 3x2 on the Fold's 4-column cover grid; 110dp gives 2x2.
- **Samsung Calendar list widget** repeats long recurring events every day; Google Calendar's schedule widget does not.
- **Home Up on the Fold:** Finder access (swipe-down search), DIY Home screen and grid options are not offered in Home Up's Home screen section (likely hidden while cover-screen mirroring is on).
- **Smart Switch** keeps iPhone folder positions and leaves gaps where iPhone widgets were.
- **Automating layouts:** `input draganddrop` onto an icon or folder swaps them instead of merging. Add apps through the folder's "Add apps to folder" picker, and back up the layout (Home Up → Back up and restore) before rearranging.
