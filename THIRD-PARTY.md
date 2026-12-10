# Third-party projects

These are referenced or included as git submodules. They are **not** covered by this repository's MIT license.

| Path / name | Project | License | How this repo uses it |
|---|---|---|---|
| `desktop/wacos` (submodule) | [renzyxreal/WacOS](https://github.com/renzyxreal/WacOS): a macOS-style shell for Windows | WacOS Source-Available License: read, build and run for personal non-commercial use; **no reuse or redistribution** | Read-and-build reference only. No WacOS code is copied into this repo, and modified builds are never published. See [ADR-0005](docs/decisions/0005-wacos-reference-submodule.md) |
| `apps/wow-forever` (submodule) | [jaredgei/wow-forever-android](https://github.com/jaredgei/wow-forever-android) | GPL-3.0 | Studied and built locally for the foldable "laptop mode" research |
| Apollo, Artemis, Virtual Display Driver | Downloaded by the owner into `%USERPROFILE%\cg-untrusted\` | Their own (Apollo: GPL-3.0) | Installed by `desktop/second-display/*.ps1`; never committed |
| OpenBubbles, BlueBubbles, rustpush, pypush, FindMy.py and others | See [the repository audit](research/apple-interoperability/repository-audit-2026-12.md) | Various (AGPL, SSPL, none) | Read and documented only. SSPL or no-license code is never committed here |
