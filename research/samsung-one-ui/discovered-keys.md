# Samsung keys checked on hardware

Device: Galaxy Tab S9 FE SM-X510, Android 16, One UI 8.5, build X510XXSGEZI3, 2026-11-30.

| Key | Namespace | Values | Result |
|---|---|---|---|
| `navigation_bar_gesture_while_hidden` | global | 0 = buttons, 1 = hide buttons | **Partial.** ADB write hides the buttons and shows the handle, but gestures do not work (swipe up only reveals the taskbar): `navigation_mode` stays 0 and the gestural overlay stays off. Full recipe below |
| `lift_to_wake` | system | 1 = on | **Works.** ADB write, owner confirmed. AOSP `doze_pulse_on_pick_up` has no effect on One UI |
| `navigation_bar_gesture_hint` | global | 1 = show handle | present, default 1 |
| `navigation_bar_gesture_detail_type` | global | 1 = default | present, default 1 (other values still to diff) |
| `display_battery_percentage` | system | 1 = show | present (replaces AOSP `status_bar_show_battery_percent`) |
| `refresh_rate_mode` | secure | 1 = adaptive (default here) | present |
| `mcf_continuity` | system | 1 = on | present |
| `function_key_config_longpress_type` | global | 2 = app/agent (`_value=aiAgentApp/aiAgentApp`, `_selected_item=long_press_ai_agent_app`, `_intent` JSON) | observed only; One UI 8.5 has an "AI agent app" side-key option |
| `function_key_config_doublepress*` | global | `=1` enabled, `_type=0`, `_selected_item=key_camera`, `_selected_actions` JSON | observed only; change via UI, then diff |
| `display_night_theme` / `ui_night_mode` | system / secure | 1 / 2 = dark | observed (tablet is always dark) |
| Haptics | n/a | n/a | not testable: `cmd vibrator_manager list` → "No vibrator found" |

## Swipe-gesture recipe (diff of Samsung's Settings toggle)
Settings → Display → Navigation bar → Buttons → Swipe gestures changed:
- overlay `com.android.internal.systemui.navbar.gestural`: disabled → **enabled** (Samsung's `sec_gestural*` overlays stay off)
- `secure navigation_mode`: 0 → **2** (follows the overlay)
- `global navigation_bar_gesture_while_hidden`: → 1
- `secure back_gesture_inset_scale_left/right`: unset → 1.0
- `global bottom_gesture_inset_scale`: → 1.0; `secure accessibility_button_mode`: 0 → 2
- side effects: `global task_bar_current_size` 84 → 26, `secure edge_handle_size_percent` adjusted

The `ios-inspired` profile now runs `cmd overlay enable-exclusive --category com.android.internal.systemui.navbar.gestural` (command `gesture-navigation`). **Verified over ADB (2026-11-30):** with the tablet set to Buttons in Settings, `deploy.ps1 -Profile tablet-trial` produced `navigation_mode=2` and the gestural overlay enabled (same end state as the Settings toggle). `navigation_mode` updates ~1 s after the overlay switch.

## Lessons
- Writing a Samsung key and reading it back proves nothing; check the device actually behaves differently.
- Prefer the diff method (flip in Samsung's UI, capture settings **and** overlays) over forum key lists.
