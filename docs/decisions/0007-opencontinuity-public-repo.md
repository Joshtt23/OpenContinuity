# 0007: OpenContinuity: one public, general repo; personal material stays local

**Context.** Work had grown across a private CustomGalaxy repo (phone setup, FoldLink/Companion, desktop tooling, research) and a separate private AppleBridge repo (Apple-interoperability docs). The goal is one central place for research and tooling that anyone can clone on any Windows PC and build from, and that reads as general research rather than one person's device diary.

**Decision.**
- The repo is **OpenContinuity**, published publicly under the MIT license with a fresh history. The earlier private histories are not published.
- AppleBridge's docs are merged into `docs/apple-bridge/` and `research/apple-interoperability/`, generalized: no owner hardware inventory, accounts or security posture.
- Owner-specific material lives in `personal/` (git-ignored): device inventories, dated personal plans and status logs, branding wallpapers, raw test evidence, owner-only agent rules (`personal/AGENTS.md`).
- Scope: Windows 11 and Android. No macOS, iOS or Linux tooling. Apple appears only as the other side of interoperability research.
- Everything is labelled educational and research use only ([DISCLAIMER.md](../../DISCLAIMER.md)).
- **Runtime names keep the `CustomGalaxy` prefix**: named pipes (`CustomGalaxy.FoldLink.*`), `%LOCALAPPDATA%\CustomGalaxy`, `%LOCALAPPDATA%\Programs\CustomGalaxy`, registry verbs, firewall rules, scheduled tasks, the Companion app's Gradle project name and package (`dev.galaxypersonal.companion`). Renaming them would break installed components and paired phones for no user-visible gain.

**Consequences.** Docs must be written for a general reader. Test evidence is published only as redacted, dated summaries. Features that exist only as local WacOS modifications are listed in STATUS but their code is not published (ADR-0005).

**Revisit if.** A runtime rename is needed anyway (for example a packaged release); then add a migration step to the installers that moves `%LOCALAPPDATA%\CustomGalaxy` and re-registers verbs.

**Update 2026-12-10: renamed.** The repo was first published as `CustomOperator` and renamed to **OpenContinuity** the same day, a clearer name that avoids third-party trademarks. GitHub redirects the old URL. Runtime names are unaffected (see above).
