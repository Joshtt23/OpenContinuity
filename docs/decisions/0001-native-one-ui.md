# 0001: Keep One UI Home; no launcher replacement

**Context.** The owner wants iOS familiarity but also Samsung features: foldable taskbar, multi-window, DeX, Good Lock, continuity. Third-party "iOS launchers" break gesture integration and recents, and they degrade the foldable features.

**Decision.** Keep One UI Home. Get the iOS feel from documented settings (animation scales, lock screen, gestures) and from Good Lock (Home Up animation tuning, QuickStar, LockStar, NavStar). Changes that are UI-only are listed as `manual` steps or done through UI automation.

**Consequences.** Some iOS behaviours stay approximate. Good Lock settings are not in the settings provider, so they are recorded as manual steps plus a Home Up backup file. A launcher swap needs a new ADR and owner approval.
