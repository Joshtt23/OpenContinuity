# Research index

Dated lab notes. Each file labels its claims (Documented / Source-verified / Community report / Emulator tested / Samsung hardware tested / Experimental / Blocked). A finding holds for the device, firmware and date it records. Newer files win, and a file that has gone stale says so at the top. Educational and research use only ([Disclaimer](../DISCLAIMER.md)).

| Area | Start here | Open questions |
|---|---|---|
| [`samsung-one-ui/`](samsung-one-ui/) | [config-portability-2026-11.md](samsung-one-ui/config-portability-2026-11.md), [discovered-keys.md](samsung-one-ui/discovered-keys.md) | Validate every `community`/`unverified` key with the diff method on One UI 9. Keys for Link to Windows, Call & text on other devices, notification pop-up style. Where Home Up stores its backup |
| [`continuity/`](continuity/) | [continuity-2026-12-03.md](continuity/continuity-2026-12-03.md), [wacos-baseline-2026-12-02.md](continuity/wacos-baseline-2026-12-02.md) | Link to Windows feature matrix on One UI 9 + Windows 11. Quick Share ↔ AirDrop interop. Multi Control with a non-Galaxy-Book PC |
| [`android-platform/`](android-platform/) | [native-integration-feasibility-2026-11.md](android-platform/native-integration-feasibility-2026-11.md) | Samsung Contacts custom MIME rows on One UI 9 |
| [`facetime/`](facetime/) | [native-telecom-findings-2026-11.md](facetime/native-telecom-findings-2026-11.md) | Map rustpush FaceTime signalling and media onto Android Telecom + Camera2 (read only; SSPL) |
| [`apple-interoperability/`](apple-interoperability/) | [repository-audit-2026-12.md](apple-interoperability/repository-audit-2026-12.md), [validation-data-2026-12.md](apple-interoperability/validation-data-2026-12.md), [openbubbles-status-2026-11.md](apple-interoperability/openbubbles-status-2026-11.md) | See the [AppleBridge plan](../docs/apple-bridge/PLAN.md) |
| [`imessage/`](imessage/), [`find-my/`](find-my/), [`rcs/`](rcs/) | Placeholders; current notes live in `apple-interoperability/` and `android-platform/` | Phone-number registration test matrix. Find My People receive. RCS session persistence with libgm |
| [`ai-assistants/`](ai-assistants/) | [assistant-integration-2026-11.md](ai-assistants/assistant-integration-2026-11.md) | Whether `cmd role add-role-holder ASSISTANT` works from shell on One UI 9. Exported entry points in assistant apps |

Notes in `continuity/` that describe WacOS integrations refer to local, unpublished modifications of WacOS. They describe behaviour and design only; no WacOS code is reproduced.
