# 0005: WacOS is a read-and-build reference submodule, not a code source

**Context.** This project turns the Windows desktop into a Mac-like environment with [WacOS](https://github.com/renzyxreal/WacOS) (originally published as renzyxx/WacOS), the same way this project makes the Fold feel like an iPhone. The goal is to study both side by side and find where the phone and PC can work together efficiently. WacOS is native Rust since build-63; its C++ edition in `src/` is frozen. It is released under the **WacOS Source-Available License**: reading, building and personal non-commercial use are allowed. Copying, adapting or redistributing any part of it (code, shaders, assets, config) in another project is **not** allowed without written permission.

**Decision.**
- Track WacOS as a shallow git submodule at `desktop/wacos`. This repo records only the URL and the commit, and redistributes nothing.
- Build it with `scripts/build-wacos.ps1`. The script outputs to the submodule's git-ignored `rust-teste/dist/WacOS-Local` and installs nothing.
- Use it for **ideas and interface study only**. Any phone↔PC feature we build is written from scratch, from public Windows/Android documentation. Credit observed behaviour ("inspired by"), the way WacOS itself credits Atoll.
- Do not run its `docs/debloat-*.ps1` or install scripts from the submodule. Installing WacOS stays the user's call, through the official release `WacOSSetup.exe`.

**Consequences.** Upstream bugs stay upstream. At 622cbba the `.gitignore` rule `bin/` hides `rust-teste/ferramentas/src/bin`, so the workspace does not build as published. Our wrapper excludes that crate (`wacos-ferramentas`, test tools only). Worth reporting upstream as an issue. Not re-checked against the current upstream.

**Revisit if.** The author grants permission to reuse code, or the license changes.

**Update 2026-12-03: local, personal modifications.** Integrations with the phone are developed as personal-use changes to WacOS: no pull requests and no GitHub fork, because the changes are not reviewed or tested for others. The license allows building and running WacOS for personal non-commercial use, and forbids redistribution and reuse in another project. So:
- Changes live only on a local branch (`local/fold`) inside the `desktop/wacos` checkout. They are **never pushed to a hosted remote**. A bare repo on the same PC may hold a backup copy (a local fork, set as the checkout's default push target, with push to `origin` disabled). This repo's gitlink stays on an upstream commit, so cloning this repo never carries modified WacOS code.
- WacOS code is still never copied into this repo's files, and modified builds are never shared.
- The installed WacOS auto-updates from GitHub. Before running a modified build, its updater has to be disabled for that install, or the patches rebased onto each release.

**Update 2026-12-10: upstream moved.** The `renzyxx/WacOS` repository no longer exists. The project is published at `renzyxreal/WacOS` under the same license, with a rewritten history, so old commit ids do not resolve there. The submodule now points at `renzyxreal/WacOS`. Local branches made against the old history were merged into one local branch and need rebasing onto the new upstream before newer upstream changes can be picked up.
