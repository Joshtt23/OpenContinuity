# AI Agents on Android Assistant Entry Points — Galaxy Z Fold8 Ultra (Nov 2026)

Researched 2026-11-28 against live web sources. Nothing was downloaded, installed or run on a device.

**Confidence labels**
- **Documented**: stated in the vendor's own docs or help center (OpenAI, Anthropic, Samsung, Google/AOSP developer docs).
- **Source-verified**: read directly in AOSP source code.
- **Community report**: press hands-on tests, forums, GitHub issues, third-party blogs.
- **Unverified**: inference, or a single weak source. Test it on the device before relying on it.

---

## 0. Do these products exist?

| Item | Finding | Label |
|---|---|---|
| Galaxy Z Fold8 Ultra | Exists and is on sale. Ships with **One UI 9**, uses Snapdragon 8 Elite Gen 5 for Galaxy, and has no S Pen support. | Documented (samsung.com) |
| ChatGPT "Dots" | Exist. A dot is an "always-on agent in ChatGPT" with its own cloud computer, connected apps and ChatGPT memory. Included with Pro. You get one personal dot (the per-person limit is stated explicitly for Business Standard and Enterprise). Its handle is `@yourname-dot`, or `@yourname-<agentname>` once you name it, so a dot named "Jarvis" fits the product. Launched around late Sept/Oct 2026, and Enterprise default-on from 2026-11-18. | Documented (help.openai.com "Getting started with your dot") |
| "Claude Duet" | Exists. A **research preview** announced 2026-10-21. It is a proactive personal agent in a **separate app** on iOS and Android, plus claude.ai, running on Opus 5.5. It reaches you through push notifications and you talk to it by voice or text in one ongoing thread. Access is via a **waitlist, US only, for Pro, Max and Ultra plans**. | Documented (claude.com/blog/claude-duet) |
| Claude Duet on a **Team** plan | Not included. The announcement names Pro, Max and Ultra only, and press coverage says Team and Enterprise are "expected later". **A Claude Team seat most likely does not get Duet today.** | Documented (by omission) + Community report |

---

## 1. ChatGPT as the default digital assistant

- **Can it be set?** Yes. ChatGPT appears under Settings > Apps > **Choose default apps** > Digital assistant app on Samsung. The option started in beta v1.2025.070 (March 2025) and is now a standard choice. — *Community report* (9to5Google, Android Authority, Android Police Nov 2026 hands-on on One UI). OpenAI's help center has no article on it. *Not documented by OpenAI.*
- **Side key long-press**: once ChatGPT is the digital assistant, set Settings > Advanced features > Side button > Long press > **Digital assistant app** and the side key launches it. — Samsung's side-button options are *Documented*. The ChatGPT launch on a Galaxy is a *Community report* (Android Police, 2026-11-06).
- **Mode**: it opens **voice mode in a floating overlay/bubble** and keeps listening until you close it. Some answers appear only as audio. It has no screen context, does nothing on the lock screen apart from the activation sound, and has no hotword ("Hey Google" still goes to Gemini). — *Community report*.
- **Other entry points**: a Quick Settings tile opens the same voice overlay (*Community report*, from 2024–25 betas). A long press on the in-app mic starts voice (*Community report*). A 4x2 home-screen widget with text, image, voice and conversation-mode buttons was reported in 2024, and a Sept 2026 forum request asks for a customisable one (*Community report*). Its current state is unverified.

## 2. Claude as the default digital assistant

- **Can it be set?** Apparently yes. Android Police (2026-11-06) set Claude as the digital assistant on a Samsung Galaxy and invoked it with the side key. A GitHub issue (anthropics/claude-code#41696, Android 16, Pixel 10 Pro Fold) says the official Claude app "also can't stay as the default assistant after updates", which implies it qualifies for the role. — *Community report*. **Anthropic's help center does not document it**, and one guide says Claude cannot be the default assistant. So this is *not documented*.
- **Behavior when invoked**: the session keeps listening, so it behaves like voice mode. It can set alarms and timers and add calendar events (after granting permission). It has no screen context, does not work from the lock screen, and cannot open apps, send texts, make calls or toggle the flashlight or DND. Testers saw a "Voice mode unavailable" error after repeated use. — *Community report*.
- **Known bug**: Android can clear the assistant role after an app reinstall or update, which makes Gemini the default again. Re-check the setting after each Claude update. The issue's workaround uses `adb shell settings put secure assistant <pkg>/<activity>` and `... voice_interaction_service <pkg>/<service>`, with placeholder component names. The Claude app's real component names were **not found**. — *Community report*.
- **Widget**: there is an official Android widget with Chat, Camera and **Microphone (starts a new chat with voice *dictation*, not full voice mode)** buttons. — *Documented* (support.claude.com 10534883).
- **Voice mode**: available on mobile apps on all plans. On Android, alarms and timers work in voice mode, but drafting messages and calendar events do not. — *Documented*.
- **App shortcuts / Quick Settings tile / `claude://` deep links**: **not found** in any Anthropic documentation. iOS has documented App Intents and Shortcuts ("Ask Claude"), but no Android equivalent is documented. Android integrations use outbound share and intents only. — *Documented (absence)*. Whether the app has a `claude://` scheme is *Unverified*. Check it on the device with `adb shell dumpsys package com.anthropic.claude` (inspection only).

## 3. ChatGPT Dots: reachability

| Channel | Finding | Label |
|---|---|---|
| ChatGPT Android app | The **Dot tab** (or Dots in the sidebar) opens your dot. You can message it from mobile, but setup happens on desktop or web. Dots don't work on mobile web. | Documented |
| Voice call to the dot | Open the dot's conversation in the mobile app and tap the **phone button**. You **cannot dial a phone number for the dot**, and the dot cannot call you. | Documented |
| Texting (iMessage/RCS) | **Beta for a limited number of Pro users in the US, Canada and Mexico.** Connect your phone under the dot's profile > Texting, then text from iMessage or **RCS**. **SMS is not supported**, and group texts are not supported. On a Galaxy, Google Messages with RCS is the route. | Documented |
| Slack | You can connect Slack from ChatGPT desktop. | Documented |
| Teams | Mentioned only by third parties. | Community report |
| Email | The dot can use your connected personal email. It has no address of its own. | Documented |
| 1-800-CHATGPT | This is plain ChatGPT, not your dot. WhatsApp was deprecated on 2026-01-15. | Documented |
| Android app shortcut / widget / deep link straight to the dot or to a dot call | **Not found.** The only documented URL is `chatgpt.com/dots`, a web page that may open the app through Android App Links (*Unverified*). No custom scheme or intent is documented. | Documented (absence) / Unverified |
| API that reaches a dot | **Not found.** The OpenAI API docs have no dots endpoint. The plain Responses/Assistants API does not reach your dot. | Documented (absence) |

**Best programmatic path to "Jarvis"**: if you get the texting beta, sending an RCS message to the dot's number from Tasker or Google Messages is the only scriptable channel. Tasker can send SMS natively, but RCS automation is limited, so it is *Unverified*. Slack is the other option: Tasker or an HTTP client posts to Slack and the dot responds there (*Unverified* that the dot reacts to messages posted through the API).

## 4. Claude Duet: reachability

- Separate Duet app on Android. Notifications, voice or text in one thread. — *Documented*.
- Assistant role, widgets, app shortcuts, deep links, SMS/RCS, phone number, API: **none found** in the announcement, press coverage (Android Authority, Beebom, iClarified) or the support center. — *Documented (absence)*.
- Duet cannot be reached from the Claude API or Claude Code. Your remote MCP servers can only reach Duet as connectors, if Duet accepts custom connectors, which is *Unverified*. Duet is said to use Claude Marketplace connectors.
- **Team plan**: likely not eligible (see §0).

## 5. Samsung side key

- **Double press** options (Settings > Advanced features > Side button): Camera (default, including selfie), Samsung Wallet, Flashlight, Magnifier, Voice Recorder, Samsung Notes voice note, Samsung Capture AI select, Modes and Routines (Sleep), and **Apps (any installed app)**. Some apps offer a gear icon to choose a specific in-app function. — *Documented* (Samsung support, One UI 7+). Whether ChatGPT or Claude expose a gear sub-function is *Unverified*.
- **Long press**: Gemini (default since One UI 7), Power menu, Bixby, or **another digital assistant app**. With an assistant chosen, power off moves to the Quick panel or Side + Volume Down. — *Documented*.
- **adb keys**: reported `settings put system` keys are `function_key_config_doublepress`, `function_key_config_doublepress_type` and `function_key_config_doublepress_value` (component), and `function_key_config_longpress_type`. — *Community report / Unverified*. Samsung does not document them and they may differ on One UI 9. The assistant itself uses the standard AOSP role (`adb shell cmd role add-role-holder android.app.role.ASSISTANT <pkg>` is the AOSP shell interface, *Unverified on One UI 9*), or the `secure assistant` and `voice_interaction_service` settings (*Community report*).
- **Good Lock RegiStar**: adds **back tap** (double and triple tap) and a "Side key press and hold action" that can launch apps, screenshots, the flashlight, routines and more. Changelog 1.0.73 mentions launching features from the side key, back tap or a firm screen press. — *Community report* (GSMArena, Android Police, Samsung Community, APKMirror changelog). Whether RegiStar can fire an **app shortcut or arbitrary intent**, rather than just an app, is *Unverified*. The workaround is to have RegiStar launch a Tasker task or Routine shortcut, or a Modes and Routines routine.

## 6. Galaxy AI and Gemini with a third-party assistant

- Changing the digital assistant **only changes which app opens on the assistant gesture**. Gemini stays installed and "Hey Google" still opens Gemini. — *Community report*.
- **Circle to Search**: in 2024 it required Google to be the default assistant. Google later changed it to work without that (seen in Android 15 QPR1). The Nov 2026 Android Police test on a Galaxy says Circle to Search "still works" with ChatGPT as assistant. — *Community report*. Samsung's own troubleshooting mentions the Digital assistant app setting and "Analyze on-screen images". If Circle to Search breaks, toggle that setting.
- **Interpreter, Live Translate, Writing Assist, Photo Assist**: these are Samsung system and app features (Quick Panel, Phone app, keyboard and toolbar, Gallery). They don't depend on the assistant role. — *Unverified (inference)*. No source says they turn off when ChatGPT or Claude is the assistant. Live Translate needs the Samsung Phone app plus a Samsung Account (*Documented*).
- **Gemini Live / Now Bar**: Gemini can still be launched from its app or the Now Bar. — *Unverified*.

## 7. Custom sideloaded assistant (`VoiceInteractionService`, `ROLE_ASSISTANT`)

- `RoleManager.ROLE_ASSISTANT` = `android.app.role.ASSISTANT` (API 29+). — *Documented*.
- AOSP `roles.xml`: the role is `exclusive`, **`requestable="false"`** (an app **cannot** prompt for it with `createRequestRoleIntent`, so the user must pick it in Settings), `showNone="true"`, and falls back to the default holder. Holders receive SMS permissions, READ_CALL_LOG, SYSTEM_ALERT_WINDOW app-op, EXECUTE_APP_ACTION (34+) and MANAGE_CONTENT_SUGGESTIONS (35+), among others. — *Source-verified*.
- `AssistantRoleBehavior` qualifies a package in either of two ways:
  1. A `VoiceInteractionService` protected by `BIND_VOICE_INTERACTION`, whose meta-data XML declares `sessionService`, `recognitionService` **and `supportsAssist="true"`**. This path is skipped on low-RAM devices.
  2. **Or** any **exported activity handling `Intent.ACTION_ASSIST`**. This is the simple path, and it is enough to appear in the list and receive the side-key long press.

  Profiles (Work profile/Secure Folder) can't hold the role. Being sideloaded doesn't change eligibility. — *Source-verified*.
- **Limits**: only a full VoiceInteractionService gets the Assist API screenshot and structure (screen context), lock-screen sessions and hotword APIs. Hotword (`AlwaysOnHotwordDetector`) needs privileged or preinstalled permissions, so it is not available to a sideloaded app. — *Unverified* (well-known platform behavior, not re-checked this session). Android 15+ "restricted settings" apply to sideloaded apps requesting accessibility or notification access, not the assistant role (*Unverified*). Google's **developer-verification** rollout for sideloading starts in BR/ID/SG/TH, with a global rollout in 2027. ADB installs bypass it. — *Community report*. No Android 17-specific assistant-role changes were found. Role loss on reinstall is reported (see §2).
- One UI 9's Android base version was not confirmed in sources (likely Android 17, *Unverified*).

## 8. Tasker / Modes and Routines

- **Modes and Routines**: Then actions include Open app and app pairs, but there is **no documented action to start ChatGPT or Claude voice mode**. — *Documented (absence)*.
- **Tasker**: it can launch any app, send any intent and run app shortcuts (standard Tasker features). A ChatGPT voice activity, `com.openai.chatgpt/com.openai.voice.VoiceModeActivity`, is cited by one droidwin.com article for lock-screen launch, but that page could not be fetched. — *Unverified*. It may not be exported, and if not it cannot be started without root or ADB.
- **Claude**: no documented intent, scheme or shortcut for voice mode. The widget mic button does dictation only. — *Documented (absence)*.
- **Reliable approach**: make the app the **digital assistant**, then have Tasker send `android.intent.action.VOICE_COMMAND` or `ACTION_ASSIST`. This opens the role holder's voice session (*Unverified* for each app, but it uses standard Android intents). For non-default apps, Tasker's "Launch App" plus AutoInput taps are a fallback (*Community report pattern*).

---

## Recommended button mapping (Z Fold8 Ultra)

| Trigger | Action | Status |
|---|---|---|
| **Side key long press** | Digital assistant app = **ChatGPT**, which opens voice overlay with ChatGPT memory. The dot itself is not reachable this way. | Samsung setting Documented. ChatGPT behavior Community report |
| **Side key double press** | Apps > **Claude**. Opens the app, then tap voice. | Documented (Apps option). Claude gear sub-function Unverified |
| **RegiStar back tap ×2** | Open **ChatGPT**. Navigating to the Dot tab is manual, and you tap the phone button for a voice call with Jarvis. | RegiStar app launch Community report. Direct-to-dot launch **not possible (no deep link found)** |
| **RegiStar back tap ×3** | Open **Claude Duet** app, if you get access. Note that Team plan likely does not get it. | Unverified |
| **Home screen** | Claude widget (mic = dictation) plus a ChatGPT Quick Settings tile for the voice overlay. | Claude widget Documented. ChatGPT tile Community report |
| **Circle to Search** | Leave on nav handle long press. Re-test after switching assistant. | Community report |
| **Gemini** | Still available via "Hey Google" or its app, so Galaxy AI features keep working. | Community report / Unverified |
| **Remote MCP servers** | Reach them through Claude app connectors (custom remote MCP connectors are configured on claude.ai), or SSH and Claude Code from a terminal app. They are not reachable through any assistant gesture. | Unverified for mobile custom-connector use, not re-checked this session |

Alternative: swap long press and double press to make Claude the voice-first assistant (alarms and timers work). Re-check the role after each Claude update because of the reset bug.

---

## Sources

- OpenAI — Getting started with your dot: https://help.openai.com/en/articles/20001530-getting-started-with-your-dot
- OpenAI — Pricing and billing for dots in Enterprise: https://help.openai.com/en/articles/20001641-pricing-and-billing-for-dots-in-chatgpt-enterprise
- OpenAI — 1-800-ChatGPT: https://help-lb.openai.com/en/articles/10193193-1-800-chatgpt-calling-and-messaging-chatgpt-with-your-phone
- OpenAI webhooks (no dots events): https://developers.openai.com/api/docs/guides/webhooks
- DataCamp — OpenAI Dots: https://www.datacamp.com/blog/openai-dots
- Tom's Guide — ChatGPT Dots: https://www.tomsguide.com/ai/openai-gave-chatgpt-a-virtual-computer-to-run-errands-for-you
- Anthropic — Introducing Claude Duet: https://claude.com/blog/claude-duet
- Android Authority — Claude Duet: https://www.androidauthority.com/claude-duet-android-app-launch-capabilities-features-3726465/
- Beebom — Claude Duet explained: https://gadgets.beebom.com/guides/claude-duet-app-explained
- Anthropic — Use Claude with Android apps: https://support.claude.com/en/articles/11869629-use-claude-with-android-apps
- Anthropic — Claude widget on Android: https://support.claude.com/en/articles/10534883-using-the-claude-widget-on-android
- Anthropic — Voice mode on mobile: https://support.claude.com/en/articles/11101966-using-voice-mode-on-claude-mobile-apps
- Anthropic — iOS App Intents: https://support.claude.com/en/articles/10263469-using-claude-app-intents-and-shortcuts-on-ios
- GitHub anthropics/claude-code#41696: https://github.com/anthropics/claude-code/issues/41696
- Android Police — ChatGPT and Claude as Android assistant (2026-11-06): https://www.androidpolice.com/tried-chatgpt-claude-as-android-assistant-heres-how-they-compare-to-gemini/
- itechify — Android default assistant (2026-11-26): https://itechify.com/2026/11/26/android-default-assistant-chatgpt-claude-vs-gemini/
- 9to5Google — ChatGPT default assistant: https://9to5google.com/2025/03/14/chatgpt-default-assistant-android/
- Android Authority — ChatGPT default assistant: https://www.androidauthority.com/chatgpt-default-assistant-on-android-3535089
- Android Central — ChatGPT Quick Settings toggle: https://www.androidcentral.com/apps-software/chatgpt-app-quick-settings-toggle-beta-update
- Samsung — Customise the Side button: https://www.samsung.com/uk/support/mobile-devices/how-to-customise-the-side-button-with-new-features-on-your-galaxy-phone-and-tablet/
- Samsung — Galaxy Z Fold8 Ultra: https://www.samsung.com/us/smartphones/galaxy-z-fold8-ultra/
- Samsung — Screen Search troubleshooting: https://www.samsung.com/ae/support/mobile-devices/fix-screen-search-isnt-available-issue-on-galaxy-s25-series/
- Samsung — Galaxy AI on One UI 8: https://news.samsung.com/us/how-to-use-the-latest-galaxy-ai-features-on-one-ui-8
- Android Authority — Circle to Search without assistant: https://www.androidauthority.com/circle-to-search-without-assistant-3478836
- 9to5Google — Circle to Search default app (2024): https://9to5google.com/2024/02/20/google-circle-to-search-android-default-app/
- GSMArena — RegiStar back tap: https://www.gsmarena.com/samsungs_registar_module_lets_you_add_a_back_tap_gesture_rearrange_settings_menu-news-56453.php
- APKMirror — RegiStar 1.0.73 changelog: https://www.apkmirror.com/?p=14520953
- Samsung Community — side key any app: https://us.community.samsung.com/t5/Samsung-Apps-and-Services/Allow-any-app-to-be-opened-by-holding-side-key/m-p/2682979
- AOSP roles.xml: https://android.googlesource.com/platform/packages/modules/Permission/+/refs/heads/main/PermissionController/res/xml/roles.xml
- AOSP AssistantRoleBehavior.java: https://android.googlesource.com/platform/packages/modules/Permission/+/refs/heads/main/PermissionController/role-controller/java/com/android/role/controller/behavior/AssistantRoleBehavior.java
- Android RoleManager reference: https://developer.android.com/reference/android/app/role/RoleManager
- Android Authority — sideloading verification: https://androidauthority.com/how-to-bypass-android-developer-verification-sideloading-rules-3718002
- SamMobile — One UI 8 Modes and Routines: https://www.sammobile.com/news/one-ui-8-modes-routines-powerful-calendar-clock-samsung-notes/
- droidwin — ChatGPT voice mode from lock screen (could not be fetched, HTTP 403): https://droidwin.com/how-to-launch-chatgpts-voice-mode-from-device-lock-screen/
