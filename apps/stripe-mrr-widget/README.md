# stripe-mrr-widget

Lock-screen + home-screen widget showing approximate Stripe **MRR** (active + past_due subscriptions,
normalised to monthly, subscription-level coupons applied). Tiered prices: tiers fetched per price (Stripe refuses `data.items.data.price.tiers` - max 4 expansion levels); licensed -> exact graduated/volume cost at the quantity (enterprise "flat minimum covering N units + overage"); metered -> committed minimum. Verified 2026-12-01 against an independent Python calculation on live data: both $1,749 (21 subs, 0 skipped).

* Key: Stripe **restricted** key (`rk_…`) with **Subscriptions: Read**, **Coupons: Read** and **Products/Prices: Read** only. Entered in the
  app, stored in app-private prefs, excluded from backup/device-transfer. `sk_` keys are refused.
* Refresh: WorkManager every 30 min (network required) + tap widget to refresh.
* Unit tests: `gradlew testDebugUnitTest` (5 tests, MRR maths + formatting).

## Lock screen on One UI (finding, 2026-11-30, Tab S9 FE One UI 8.5)
Samsung's lock-screen widget picker only lists apps whose widget is reclassified to `widgetCategory=8192`.
Declaring Samsung's own provider attributes in the app namespace - `targetHost=6`, `widgetSize=11`,
`widgetStyle=2`, `monotone*Layout*` (copied from Voice Recorder's 2x1 lock widget) - made One UI classify this
third-party widget as 8192 and offer it in the lock-screen picker (1x1 / 2x1 / 2x2). Samsung tints it monotone.
Plain `widgetCategory="home_screen|keyguard"` alone is NOT enough (Google Calendar has category 3 and is not offered).

Build note: needs JDK 17 (`JAVA_HOME`); the Zulu 11 JRE pulled in by JADX's winget package set machine JAVA_HOME to 11.
