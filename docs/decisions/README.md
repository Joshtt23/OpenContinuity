# Architecture decision records

| # | Decision | Status |
|---|---|---|
| [0001](0001-native-one-ui.md) | Keep One UI Home; reach the iOS feel through settings + Good Lock, no launcher swap | Accepted |
| [0002](0002-journaled-adb-config.md) | Configuration = confidence-gated JSON profiles applied over ADB with journaling | Accepted |
| [0003](0003-native-messages-blocked.md) | Native iMessage inside Google Messages is not a product goal on unrooted hardware | Accepted (revisit if OpenBubbles/Google change) |
| [0004](0004-telecom-first.md) | Native-integration work starts with a managed ConnectionService (FaceTime audio) | Accepted |
| [0005](0005-wacos-reference-submodule.md) | WacOS (Mac-like Windows shell) tracked as a read-and-build reference submodule; no code reuse (source-available license) | Accepted (updated 2026-12-10: upstream moved) |
| [0006](0006-fold-pc-companion.md) | Fold-PC continuity on our own companion pair (Android app + PC tray) over LAN WebSocket/TLS with QR pairing; Microsoft features kept where they work | Accepted |
| [0007](0007-customoperator-public-repo.md) | One public, general repo (CustomOperator, MIT); personal material in git-ignored `personal/`; runtime names keep `CustomGalaxy` | Accepted |
