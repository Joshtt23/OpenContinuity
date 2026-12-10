# Test plan: OpenBubbles email baseline (Project B, step 1)

**Goal:** find out whether OpenBubbles gives you real iMessage and FaceTime on the Galaxy using your Apple **email** (not your phone number), before building anything on top of it.

**You need:** the Android phone, a Mac that supports OpenBubbles Mac registration, a **spare Apple Account** (account.apple.com), and an iPhone on a different Apple Account to message and call.
**Not touched:** your real Apple Account, iCloud photos, Advanced Data Protection.

## Setup (about 20 minutes)
1. Install OpenBubbles from the Play Store on the Fold.
2. On the MacBook, follow OpenBubbles' "Mac hardware info" step (openbubbles.app/quickstart). It only reads hardware identifiers; nothing is installed permanently.
3. Sign into OpenBubbles on the Fold with the **spare** Apple Account.
4. The MacBook can be closed afterwards.

## Tests: record ✅/❌ and notes
| # | Test | Pass means |
|---|---|---|
| 1 | iPhone → spare email: text | Arrives on Fold, blue on iPhone |
| 2 | Fold → iPhone: text | Blue bubble on iPhone, "Delivered" |
| 3 | Photo both ways | Full quality, not compressed to SMS size |
| 4 | Video both ways (≥30 s) | Plays at good quality |
| 5 | GIF both ways | Animates |
| 6 | Group chat (3 people incl. an iPhone) | Everyone sees everyone |
| 7 | FaceTime **audio** iPhone → Fold | Rings on Fold, two-way audio |
| 8 | FaceTime **audio** Fold → iPhone | Rings on iPhone, two-way audio |
| 9 | FaceTime **video** both directions | Video both ways for 2+ min |
| 10 | Fold idle 1 hour, screen off, then message it | Arrives without opening the app |
| 11 | Switch Wi-Fi → mobile data mid-conversation | Messages keep flowing |
| 12 | Reboot Fold, then message it | Arrives after reboot |
| 13 | Normal SMS/RCS to a non-iPhone contact | Still works in Google Messages |

## Decision
- **Most pass (esp. 1–4, 7–9, 10):** OpenBubbles is a viable backend → consider phone-number registration (step 4) and the native FaceTime work (step 5).
- **Messaging passes, FaceTime fails:** keep iMessage via OpenBubbles; FaceTime stays on links / old iPhone for now.
- **Unreliable (10–12 fail):** don't build on it yet; stay on RCS + FaceTime links.

Results go in `research/imessage/openbubbles-email-results-<date>.md`.
