# Section island-media: Spotify Connect picker and Stripe MRR in WacOS (2026-12-03)

Everything here is in the local WacOS build only, on branch `sec/island-media` of the WacOS worktree, under `rust-teste\`. Nothing was pushed. Neither feature has been seen on screen yet.

## Shared helpers (new files in `comum`)

| File | What it does |
|---|---|
| `comum/src/segredos.rs` | Reads and writes `%LOCALAPPDATA%\CustomGalaxy\secrets\<name>.bin`. Same format as `scripts\set-secret.ps1`: DPAPI CurrentUser, no extra entropy, UTF-8 inside. Names are limited to `[a-z0-9-]`, writes are atomic, and an empty value deletes the secret. |
| `comum/src/json.rs` | A small, complete JSON reader. The workspace has no serde. |
| `comum/src/cg_http.rs` | A WinHTTP HTTPS request that returns status, body and `Retry-After`. Also form/URL encoding and base64 / base64url. |

## S: Spotify Connect picker and remote control

### Design
- **Sign-in.** Authorization Code with PKCE (S256). There is no client secret.
  - Redirect URI: `http://127.0.0.1:43827/callback`, a fixed port.
    - Spotify does not allow `localhost`. HTTP is allowed only for a loopback IP literal. (Documented: developer.spotify.com/documentation/web-api/concepts/redirect_uri)
    - Spotify does allow dynamic loopback ports. A fixed, registered port works under either reading of that rule.
  - Scopes: `user-read-playback-state user-modify-playback-state`.
  - The listener binds 127.0.0.1 only, times out after 5 minutes, and checks `state`. A request with the wrong state gets a 400 and the listener keeps waiting, so a web page that calls the loopback cannot abort the sign-in.
- **Secrets.**
  - The client ID is the `spotify-client-id` secret. The owner sets it with `set-secret.ps1` or in Settings > Spotify.
  - Tokens are the `spotify-tokens` secret (JSON with access, refresh and expiry).
  - The access token is refreshed when less than 60 s remain. If the refresh response has no new refresh token, the old one is kept.
  - A 400/401 on refresh deletes the tokens, so the owner has to sign in again.
  - Tokens, codes and the client ID are never logged.
- **API calls.**
  - Endpoints: `GET /me/player`, `GET /me/player/devices`, `PUT /me/player` (transfer with `play:false`, which keeps the current play/pause state, as AirPlay does), `PUT play|pause`, `POST next|previous`.
  - A 401 triggers one refresh and a retry.
  - A 429 waits for `Retry-After`, capped at 60 s. While it waits, media buttons use the normal local path.
  - 403 means Premium or permission is missing. 404 means no active device.
- **The shell side (`shell/src/spotify_connect.rs`).**
  - A worker thread keeps the player state (every 3 s) and the device list (every 10 s), but only while a music view is on screen.
  - The device is "this PC" when its type is `Computer` and its name equals the Windows host name. The setting `spotify_nome_pc` overrides the name.
  - `ou_local()` decides where play/pause/next/previous go:
    - Spotify not connected, another app is the source, or the recent state says it is playing on this PC: the existing GSMTC call, immediately.
    - Spotify is playing on another device: the Web API.
    - No recent state: the worker decides.
  - The picker is a `ctxmenu`:
    - Rows: a "Spotify Connect" header, one row per device (with an icon by type, a check on the active one, and restricted devices disabled), "Saída de Som do Windows…" (island only), and "Ajustes do Spotify…".
    - It opens at the click point. `ctxmenu` takes the DPI and work area from the monitor under that point, so it opens on the monitor where it was clicked.
    - From the island, the menu gets its own hidden owner window (class `ShellDonoDosMenus`, the same approach as the menu bar). The island is `WS_EX_NOACTIVATE`, and `ctxmenu` closes when its owner is not the foreground window.
- **Where it appears.**
  - Island, small expanded view: the existing AirPlay button opens the picker when Spotify is the source and connected. It turns blue (accent) when Spotify is playing on another device.
  - Island, large music view: the "TOCANDO NO …" pill shows the remote device's name and opens the picker.
  - Control Center: an AirPlay glyph in the corner of the Now Playing tile, in both the Sequoia and the Tahoe layout. It is blue when playing remotely. Play/next/prev in the Control Center go through `ou_local`.
- **Settings > Spotify** (`apps/ajustes/src/customgalaxy.rs`): Client ID (paste or replace, 32 hex characters), Conectar… / Desconectar, this PC's name in Spotify, the owner steps, and a link to the dashboard.

### Owner steps (Spotify for Developers, checked against the docs on 2026-12-03)
1. Go to https://developer.spotify.com/dashboard and click **Create app**.
2. Enter any name and description.
3. Set the Redirect URI to exactly `http://127.0.0.1:43827/callback`.
4. Tick **Web API**, accept the terms and save.
5. Copy the **Client ID**. Paste it in WacOS Settings > Spotify > Client ID, or run `scripts\set-secret.ps1 spotify-client-id`.
6. In Settings > Spotify, click **Conectar…** and authorize in the browser.

A development-mode app works only if the app owner has Premium. Accounts other than the owner (at most 5) must be added under User Management. The control endpoints need Premium. (Documented: the quota-modes page and the February 2026 migration guide.)

### Verification
- **Builds and unit-tested** (`cargo test -p wacos-comum`):
  - the RFC 7636 Appendix B PKCE vector
  - base64url
  - the authorize URL encoding
  - callback parsing (state mismatch, `access_denied`, favicon)
  - a loopback test of the listener with a fake browser, including a request with the wrong state that must not abort
  - the token JSON round trip, including a refresh without a new refresh token
  - device list and player state parsing (204, null id, restricted device)
  - the "this PC" rule
- **Self-test:** `WacOSShell.exe --teste-spotify-connect=<file>` passed (OK). It is offline and exits before any UI.
- **Needs hardware test.** Not verified against the live API:
  - the sign-in itself
  - the real responses
  - that WinHTTP sends `Content-Length: 0` on the empty-body PUT/POST
  - that Spotify on Windows lists this PC under its host name
- **Known gap:** the island only shows music when the Spotify desktop app has a GSMTC session. If Spotify is not running on the PC at all, nothing appears.

## #7: Stripe MRR on the PC

### Design
- **The calculation** (`comum/src/mrr.rs`) is a faithful port of the phone widget's `Mrr.kt`, `StripeClient.kt` and `Store.format`/`compact`:
  - only `active` and `past_due` subscriptions count
  - amounts are normalised to a month by interval and `interval_count`
  - `unit_amount` or `unit_amount_decimal`, with the legacy `plan`/`amount` as fallback
  - a null `quantity` counts as 1; metered usage counts as 0
  - graduated and volume tiers, where the first tier's flat fee always counts
  - prices whose tiers are missing from the list are fetched once each with `GET /v1/prices/{id}?expand[]=tiers`
  - coupons: `discounts[].coupon`, falling back to `discount.coupon`; `percent_off` is applied, then `amount_off` is subtracted, with a floor at 0
  - rounding: `Math.round` for the totals and HALF_EVEN in the display format
  - `payingAt`, `history` and `monthEnds` are ported too
- **The client** reads `status=all` with `expand[]=data.discounts`, paginated with `starting_after`, the same as the widget's worker.
  - It sends no `Stripe-Version` header, so it uses the account default, like the phone.
  - It accepts only an `rk_` key. Any other key is refused before a request is made.
  - Key-like words are masked in Stripe's error messages.
- **The key** is the `stripe-key` secret, already stored on the PC by `set-secret.ps1`. It is decrypted only for the request and never logged. Settings can replace it (password sheet, `rk_` only, with a message when an `sk_` key is refused) or remove it.
- **UI.**
  - A menu-bar text item, Mac status-item style, showing the primary currency, e.g. `$1,749`. It appears on every display's menu bar.
  - Clicking it refreshes (if the last read is more than 60 s old) and opens a menu with:
    - `MRR ≈ …`
    - the subscription count and how many items were skipped
    - the value at the end of last month and the change since
    - the last update time, or the error
    - Atualizar agora, Mostrar na Ilha, Abrir o Painel do Stripe, Ajustes do Stripe MRR…
  - The menu opens under the item, on the display that was clicked.
  - An island banner (`peek`, `shell/src/ilha_mrr.rs`) appears when a refresh changes the value (green if up, red if down) or on "Mostrar na Ilha". Clicking it opens the Stripe dashboard.
  - It refreshes every 30 minutes, retries after 5 minutes on an error, and refreshes when Settings changes `mrr_ver`.
  - Settings: `mrr_barra` and `mrr_ilha` (both default 1).

### Verification
- **Builds and unit-tested:**
  - every case in `MrrCalculatorTest.kt` ported with the same inputs and expected values (`monthly_and_yearly_are_normalised`, `trialing_and_canceled_are_excluded`, `quarterly_weekly_and_percent_coupon`, `per_unit_without_amount_is_skipped_not_guessed`, the three enterprise minimum/overage/metered cases, `tiered_without_tiers_is_skipped`, `history_follows_start_end_and_trial_dates`, `month_ends_are_twelve_with_now_last`, `format_whole_dollars`)
  - extra cases: tiers fetched separately with a volume price, a `decimal` amount and a fixed coupon; `rk_`-only keys; compact and currency formats
- **Self-test:** `WacOSShell.exe --teste-mrr=<file>` passed (OK). It is offline and uses no key.
- **Needs hardware test:** the live figure should match the phone widget (the README records $1,749 from 21 subscriptions on 2026-12-01). The key was deliberately never used during development.

## Review
- An independent review subagent read the spec and the diff and found 11 issues, among them:
  - the island menu closed immediately, because the island never becomes the foreground window
  - a 429 could freeze local media control
  - the WinHTTP timeouts were set too late to take effect
  - a request with the wrong state could abort the sign-in
  - island-only MRR never refreshed
  - the `Stripe-Version` header could make the PC's figure differ from the phone's
- All were fixed in WacOS commit `124c14d`. The `Content-Length: 0` question (#8) stays a hardware-test item.

## Hooks in shared files
All are marked `// CustomGalaxy (local):`.
- `comum/src/lib.rs`: 5 `pub mod` lines.
- `shell/src/main.rs`: `mod mrr; mod spotify_connect;` and the self-test flags `--teste-mrr=` and `--teste-spotify-connect=`.
- `shell/src/menubar.rs`:
  - `Kind::Mrr`
  - one block in `render_on`, before the tray icons, that calls `crate::mrr::texto()`
  - one click arm: `Kind::Mrr => crate::mrr::clique(&|itens| show_at(hit, itens))`
- `shell/src/ilha.rs`:
  - `click_hit`: the Play/Next/Prev arms go through `spotify_connect::ou_local`, and the Out arm opens the picker
  - `draw_home`: the colour of the AirPlay button
  - `draw_musica_grande`: the pill label and its hit, plus `spotify_connect::acompanha()`
  - `include!("ilha_mrr.rs")` at the end of the file
- `shell/src/central.rs`:
  - the `HitId::SpotifyConnect` variant
  - the glyph and hit in the Sequoia Now Playing tile and in the Tahoe `now_playing` closure
  - the Play/Next/Prev arms go through `ou_local`, plus the `SpotifyConnect` click arm
- `apps/ajustes`: `mod customgalaxy;` in `main.rs`, and two `it(...)` sidebar rows plus two `symbol_for` entries in `paginas3.rs`.
