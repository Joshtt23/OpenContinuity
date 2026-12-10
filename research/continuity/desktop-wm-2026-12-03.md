# desktop-wm section: Dock follows the mouse, per-monitor Stage Manager (2026-12-03)

WacOS work is on the local-only branch `sec/desktop-wm`, in the worktree `cg-work/desktop-wm/wacos`.
Stage Manager review fixes are being made on `sec/desktop-wm-palco`, in `cg-work/desktop-wm/wacos-palco`.

Monitor layout used for every test fixture:
- D2: primary, 3440x1440, rect (0,0,3440,1440).
- D1: 1920x1080, above D2, rect (714,-1080,2634,0).
- D3: portrait 1440x2560, rect (-1440,-1111,0,1449).
- D4: portrait 1440x2560, rect (3440,-1109,4880,1451).

## D: Dock follows the mouse
Status: Builds and unit-tested. Needs a hardware test. Review fixes are in progress.

Settings > Desktop & Dock has a new toggle: "Move the Dock to the display where the pointer rests at its edge".
- Settings key: `dock_seguir_mouse`.
- Default: **on**, because this is the macOS default ("Displays have separate Spaces" is on by default on a Mac).
- The toggle has no effect when `dock_monitor=todos` or when only one monitor is connected.

### Design
- `shell/src/seguir.rs` holds the pure state machine. It is unit-tested against the exact layout above.
- Free edge: the Dock moves to that display after the pointer rests on its Dock edge (bottom, left or right) for 350 ms.
- Shared edge, for example D1's bottom edge, which touches D2:
  - A slow crossing pins the pointer at the edge, using the menu bar's sticky-edge technique from e9b9f57.
  - Resting there moves the Dock.
  - Pushing again lets the pointer pass through.
- On the Dock's own monitor, when the Dock is hidden (autohide, or fullscreen from bb38ba0), a shared edge also pins the pointer and reveals the Dock.
- `shell/src/dock_seguir.rs` is a child module of `dock.rs`. It provides:
  - the 40 ms tick;
  - the monitor override `SEGUE`, persisted by device name in `dock_monitor_seguir`;
  - the move animation: slide out, swap, slide in;
  - sizing from the target monitor's DPI;
  - re-applying fullscreen and the work area after a move.
- `mesa.rs` and `missioncontrol.rs` now subtract the Dock only on the monitor where it actually is.

## #14: Stage Manager per display
Status: Builds and unit-tested. Needs a hardware test. Review fixes are in progress.

### Root causes found in the code (Source-code verified)
- Only windows on the primary monitor were managed, through a single strip window.
- The strip was z-ordered just above the lowest desktop window. That put it under every maximised or fullscreen window, including RDP, and probably also under WacOS's per-monitor `SequoiaMesa` desktop windows. Fixing this is part of the review fixes.
- The left-edge reveal test `x <= 0` fired anywhere on D3 and never at a real edge. The result was 5 Hz z-order toggling.
- Parking picked spots nearest D3 or D4. With mixed DPI, that resized windows.

### Design
- `shell/src/palco_geo.rs` holds the pure geometry, the edge-reveal state machine and the stage model, with tests.
- `palco.rs` now keeps one stage, strip and model per monitor, keyed by device name.
  - A foreground change only affects its own monitor.
  - Dragging a window to another monitor counts as a move, not a close.
  - Monitors are rebuilt when they change.
  - Windows are parked near their own monitor, or near a monitor with the same DPI; otherwise they are minimised.
  - The crash journal now records the monitor.

## Verification
- Workspace build passes.
- `cargo test -p wacos-shell` passes 33/33: 19 for seguir and 14 for palco_geo.
- An independent review found blocking issues. Fixes are being applied (see the section report).
- Nothing has been run on screen.
