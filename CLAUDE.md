# FalconKit — Falcon publisher SDK stack for Unity games (read fully before touching ads / tracking)

Reusable copy of what RobotRacing (falcon_sdk) and IdleClicker (falcon_sdk) built by hand: CMP → AdMob → AppsFlyer (via Falcon) →
Firebase → Falcon data4game logs + remote config, wired the way Falcon's checklist ("Hướng Dẫn Tích Hợp" 11.11.25) and event sheet
want. Game code calls `KitAds` / `Track` / `KitRemoteConfig`; the kit fans out to every SDK.
Reference integration: `D:/UnityProject/BreakAnEgg/Assets/_Game/Scripts/Game/Services/Falcon/FalconBridge.cs` (adapter onto a
game's own ads / analytics interfaces). Kit version `Kit.Version` = 1.2.1 (FSN, Falcon's code untouched). Android first; iOS paths compile but are untested.

**Ads are TEST by default (user 2026-12-02: "để ID test, các phiên khác import vào có ads test luôn, sau thay ID là được").** After
install + setup a game shows Google's test ads at once (sample AdMob app id + test units, `useTestAdUnits` on) — no ids needed to
start. Keep it that way until the user hands over Falcon's ids; never invent ids. Swapping in the real ids = ONE setup run with all of
them (see "Per-game ids"); test builds keep test units afterwards, only `KitBuild.StoreBuildScope()` switches to the real ones, and an
AAB that would still carry test ads fails at build time (`KitBuildGuard`).

## Contents (versions are pinned — do not "upgrade" casually)
| Part | Version | Where |
|---|---|---|
| Falcon Core + Analytics | 3.2.2 + 3.1.10, own asmdefs (`Falcon`, `Falcon.Editor`), Force Update language asset fixed | `Assets/Falcon` |
| Falcon AppsFlyer add-on | `FalconAppsFlyerAndAdjust` (Appsflyer-10-09-2025 package) | `Assets/Falcon/FalconAnalytics/Scripts` |
| AppsFlyer Unity | **6.18.1** (rule: ≥ 6.17.9, **never 7.x** — breaks Falcon's bridge; never a UPM git package) + Purchase Connector 2.2.0 | `Assets/AppsFlyer` |
| Google Mobile Ads + UMP | 11.5.0 (OpenUPM) | manifest |
| EDM4U | 1.2.189 (OpenUPM) | manifest |
| Firebase app / analytics / crashlytics / messaging | 13.12.0 tgz | `Packages/*.tgz` |
| Play common / core / review | 1.9.2 / 1.8.5 / 1.8.3 tgz | `Packages/*.tgz` |
| AdMob mediation adapters (AdMob mode, installed by default, `-NoAdapters` skips) | applovin 8.7.7, bidmachine 1.5.3, bigo 3.1.0, dtexchange 3.7.0, inmobi 5.4.1, ironsource 4.9.0, liftoffmonetize 5.7.10, metaaudiencenetwork 3.20.1, mintegral 2.2.7, moloco 3.11.0, pangle 7.3.0, unity 3.22.0 | manifest |
| AppLovin MAX (optional `-Max`) | `com.applovin.mediation.ads` **8.7.1** (Android SDK 13.7.1; Falcon 33 wants 13.0.0+) + Google / Google Ad Manager adapters 25.5.0.0, AppLovin's UPM registry | manifest |
| MAX adapters (`-Max`, installed by default, `-NoAdapters` skips; Android) | ironsource 9.8.0, fyber (DT Exchange) 8.5.1, inmobi 11.5.1, vungle (Liftoff) 7.8.1, facebook (Meta) 6.22.1, mintegral 17.2.21, bytedance (Pangle) 8.4.0.6, unityads 4.22.0, bidmachine 3.8.0.1, moloco 4.15.0, bigoads 6.2.0 (= the studio's 11 networks, user 2026-12-04; Falcon 34 also lists Smaato / Verve / Yandex: not installed) | manifest |
| Falcon FSN (fullscreen native) | **V13** (Falcon's package on Drive `1vLl5J5FdwMHK5apoeok7amXVchB0nXDs`, doc `1QVHfbESY41pTfwMS7GRy08aB0cAeRatpU9gW_sa2-Y8`): FSN core + `AdFlowGuard` only; `AdmobMaxBridge_FalconKit.cs` replaces Falcon's MAX / MetaAdmob bridge; every file from Falcon is byte-identical to the package | `Assets/Falcon/FalconMediation` |
| Kit code | runtime `FalconKit`, editor `FalconKit.Editor`, tests `FalconKit.Tests`, MAX backend `FalconKit.Max` (compiles only when `com.applovin.mediation.ads` >= 8.0 is installed — asmdef versionDefine — or `FALCONKIT_MAX` is defined) | `Assets/FalconKit` |

Remote config is Falcon's (data4game), not Firebase's (RobotRacing user 2026-11-18). No LevelPlay / Adjust here.

## Mediation: two modes (user 2026-12-04: "1 là MAX + AdMob, 2 là chỉ AdMob mediation") — agreed with Falcon per game
`FalconKitConfig.mediation`; the game API (`KitAds.*`) is the same in both, only the setup differs. RobotRacing + IdleClicker are AdMob.
| | `AdMob` (default) | `MaxAndAdMob` |
|---|---|---|
| install | `install.ps1` (+ 11 AdMob adapters + AppLovin) | `install.ps1 -Max` (+ 11 MAX adapters; removes AdMob mediation adapters: same network SDKs twice) |
| interstitial / rewarded / banner / MREC / app open | AdMob units | MAX units (`-maxInterstitial -maxRewarded -maxBanner -maxMrec -maxAppOpen`, 16 hex); a format with an EMPTY MAX unit falls back to its AdMob unit |
| collapsible banner (Falcon 41) | AdMob | AdMob: `ShowBanner(collapsible: true)` puts an AdMob collapsible banner over the MAX one until the next plain `ShowBanner()`; a failed load = MAX banner stays |
| app open (Falcon 37) | AdMob | AppLovin's; leave the AdMob `appOpenAndroid` EMPTY ("đã dùng AOA của Applovin thì ko dùng AOA của Admob nữa") |
| revenue | `ad_impression` ad_platform `AdMob` (micros × 0.000001), AF `MediationNetwork.GoogleAdMob` | ad_platform `MAX` (as Falcon's own FalconMediationMax add-on), USD as is, AF `MediationNetwork.ApplovinMax` |
| debugger (`KitAds.OpenAdInspector`) | AdMob Ad Inspector | MAX Mediation Debugger; Creative Debugger on in test builds (Falcon 36) |
| TEST builds | Google test units | MAX has NO public test units: MAX is used only when `maxTestDeviceAdvertisingIds` (`-maxTestDevices gaid,…`) lists the testers' GAIDs (they get MAX test ads); otherwise every format shows Google's AdMob test ads |
Order: UMP (CMP) first, then MobileAds + MaxSdk.InitializeSdk in parallel (MAX networks read the TCF string UMP stored; MAX's own consent
flow stays off). MAX user id = Falcon DeviceId. SDK key lives in `Assets/MaxSdk/Resources/AppLovinSettings.asset` (Integration Manager;
`MaxSdk.SetSdkKey` is deprecated in 8.x) and KitSetup copies the AdMob app id there too (MAX's Google adapter writes it into the manifest
as well, same value as GMA's). Not done yet: see "Falcon checklist: still to do" (APS, iOS, device test).

## Install into a game (Unity closed; works on PC 2 too — PowerShell only)
```
git clone https://github.com/manhnvptit92/falcon_sdk_custom.git D:/UnityProject/falcon_sdk_custom   (or git pull; PUBLIC repo, needs git-lfs)
powershell -NoProfile -ExecutionPolicy Bypass -File D:/UnityProject/falcon_sdk_custom/install.ps1 -Project D:/X [-Max] [-NoAdapters] [-Update]
unity-run -ProjectPath D:/X -BuildTarget Android -ExecuteMethod FalconKit.EditorTools.KitSetup.ApplyFromCommandLine    (no ids = test ads; Falcon's AppsFlyer dev key ships in the kit)
unity-run -ProjectPath D:/X -Tests EditMode -Filter FalconKit.Tests          (18 tests, must pass)
```
- `install.ps1`: copies `Assets/Falcon|AppsFlyer|FalconKit` (+ .meta = same GUIDs everywhere) and the tgz, adds deps + OpenUPM
  scoped registry to `Packages/manifest.json`, `USE_APPSFLYER` to Android / iPhone / Standalone defines (without it the Falcon assembly
  does not compile and Unity cannot even run the setup), `*.tgz` to LFS if the repo uses LFS. Warns about stub / duplicate
  `AppsFlyer*.dll`, `Firebase*.dll`, `GoogleMobileAds*.dll`, `Google.Play.*.dll` (decompiled rebuilds ship dummies: delete them) and
  old `Assets/GoogleMobileAds|Firebase|ExternalDependencyManager` copies. `-Update` keeps `AppsFlyerSettings.asset` and the game's
  themed `FalconPopupForceUpdate.prefab`.
- `KitSetup` (also menu Tools ▸ FalconKit ▸ Apply Setup): creates `Assets/FalconKit_Game/Resources/FalconKitConfig.asset`, AdMob app id
  into GoogleMobileAdsSettings (Google's sample id until Falcon's is passed — GMA crashes at launch with none), Gradle templates
  (`Assets/Plugins/Android/mainTemplate.gradle`, `gradleTemplate.properties`, `settingsTemplate.gradle`; Unity 2022 also gets the R8 /
  androidx.browser fixes), EDM4U resolve, `-afDevKey` (optional) into AppsFlyerSettings.asset. Checks google-services.json package, Unity splash logo. Idempotent.
  MAX: `-mediation max|admob` (a NEW config picks max by itself when the MAX plugin is installed), `-maxSdkKey`, `-max<Format>` units,
  `-maxTestDevices`; errors when MaxAndAdMob lacks the plugin / FalconKit.Max or AdMob adapters sit next to MAX.
- Lab project to try kit changes in both modes (not a game): `D:/UnityBuildCache/falconkit_lab` (Unity 6000.3.16f1, kit installed with
  `-Max` + adapters, FAKE MAX key / units). Re-run install.ps1 `-Update` there, then setup + tests; delete it freely.
- Back up `Packages/manifest.json`, `packages-lock.json`, `ProjectSettings/ProjectSettings.asset` into the project's `_Backup` first.

## Per-game ids — ask the user (they come from Falcon); never invent them
| Id | Where | Without it |
|---|---|---|
| AdMob app id `ca-app-pub-…~…` | `-admobAppId` of KitSetup → GoogleMobileAdsSettings | Google sample id (test ads) |
| AdMob units `ca-app-pub-…/…`: inter, rewarded, banner, app open, mrec | `-interstitial -rewarded -banner -appOpen -mrec` of KitSetup → `FalconKitConfig.asset` (`*Android`) | Google test units; store build refuses missing inter / rewarded / banner, empty app open / mrec = that format off |
| MAX SDK key (MaxAndAdMob) | `-maxSdkKey` of KitSetup → `Assets/MaxSdk/Resources/AppLovinSettings.asset`. Falcon's AppLovin account key (sheet row 33), same for all Falcon games. **Never commit it here** (public repo) | MAX cannot start (warning); store build refuses |
| MAX units (MaxAndAdMob) `16 hex` | `-maxInterstitial -maxRewarded -maxBanner -maxMrec -maxAppOpen` → `FalconKitConfig.asset` (`max*Android`) | that format through AdMob |
| AppsFlyer dev key | Ships in the kit: `Assets/AppsFlyer/Resources/AppsFlyerSettings.asset` = Falcon's account key (sheet "Hướng Dẫn Tích Hợp" row 5), same for all Falcon games. Committed in the public repo ON PURPOSE (user 2026-12-04, it is in every APK anyway). `-afDevKey` of KitSetup only replaces it | AppsFlyer off (warning); store build refuses |
| `google-services.json` | `Assets/` (package must match) | Firebase off |
| Package name, game on data4game dashboard (checklist 50, done by Falcon / user by hand) | Player settings | Falcon logs answer "Package not exist" |
| `purchasePackages` (product ids for Purchase_InApp_Package A–F) | `FalconKitConfig.asset` | those conversion events not sent |
Privacy policy for store / UMP message: `https://falcongames.com.vn/policy/en/privacy-policy.html`.

Swap in the real ids (Unity closed; app id has `~`, units have `/` — KitSetup rejects a mix-up), then commit the config + settings:
```
unity-run -ProjectPath D:/X -BuildTarget Android -ExecuteMethod FalconKit.EditorTools.KitSetup.ApplyFromCommandLine -Extra '-admobAppId ca-app-pub-…~… -interstitial ca-app-pub-…/… -rewarded ca-app-pub-…/… -banner ca-app-pub-…/… -appOpen ca-app-pub-…/… -mrec ca-app-pub-…/…'
```
Log must show `[FalconKit] AdMob app id ca-app-pub-…` + one `[FalconKit] -<format> unit …` line per id. Test APKs still use Google's
test units after this (never click real own ads); the store AAB build wraps `KitBuild.StoreBuildScope()`.
MAX game: same call + `-mediation max -maxSdkKey <key> -maxInterstitial … -maxRewarded … -maxBanner … -maxMrec … -maxAppOpen …`
(+ `-banner ca-app-pub-…/…` of AdMob for the collapsible banner; no AdMob `-appOpen`). Log: `[FalconKit] MAX SDK key set`,
`[FalconKit] MAX: interstitial MAX, rewarded MAX, …`.

## What the game must call (everything else is automatic)
| Game moment | Call |
|---|---|
| Boot (first scene) | `Kit.LevelProvider = () => <current progress level, 1-based>;` (Kit.Start runs itself after the first scene; `autoStart` off → call `Kit.Start()`) |
| First loading screen gone | `Track.LoadingFinish()` (`loading_start` is automatic) |
| Level start / win / lose | `Track.LevelStart(n)`, `Track.LevelComplete(n, score)`, `Track.LevelFail(n)`; side modes (boss, challenge, minigame) pass `mode: "boss"` |
| First tutorial done | `Track.TutorialComplete("1")` |
| Milestone (boss, world, chapter) | `Track.Achievement("boss_3")` (once per id) |
| Popup / button / object shown | `Track.Impression("Popup_Shop")` → `impression_Popup_Shop` |
| Soft currency in / out | `Track.Earn("Gem", 50, "daily_reward")`, `Track.Spend("Gem", 30, "skin_12")` |
| IAP button pressed | `Track.PurchaseStart(productId, where)` (also suppresses the resume app open) |
| IAP delivered (once per transaction) | `Track.Purchase(productId, product.metadata.localizedPrice, isoCurrencyCode, product.receipt, transactionID, where, usdCatalogPrice)` |
| No Ads bought / loaded at boot | `KitAds.AdsRemoved = true` (rewarded keeps working) |
| Show rewarded | `KitAds.ShowRewarded("x2_coins", ok => { if (ok) Give(); else Toast("No ad available"); })` — check `KitAds.IsRewardedReady` to grey the button |
| Show interstitial | game pacing or `if (KitPacing.InterstitialAllowed(passedLevel, out _)) KitAds.ShowInterstitial("win", Continue);` — onClosed always runs once |
| Banner | `KitAds.ShowBanner(collapsible: true/false)`, `KitAds.HideBanner()`, move HUD up by `KitAds.BannerHeightPixels` |
| MREC 300×250 (loading, settings popup) | `KitAds.ShowMrec("settings", screenRect)` each frame / on open, `KitAds.HideMrec()` |
| Opening store page / external link | `KitAds.SuppressNextAppOpen()` |
| Settings "Privacy" button | visible only if `KitAds.PrivacyOptionsRequired`; click → `KitAds.ShowPrivacyOptions()` |
| Rate Us (game-themed popup) | `if (KitReview.ShouldOffer(level)) { show popup; KitReview.MarkOffered(); }` 5★ → `KitReview.Request()`; `KitReview.LogRating(stars)` |
| No-internet popup (game-themed) | if `KitNetwork.PopupEnabled`: `KitNetwork.CheckOnline(ok => …)` every 5–15 s, block play while false |
| Any other game event | `Track.Event("name", "key", value, …)` (Firebase only, name cleaned) |
| Remote config value | `KitRemoteConfig.GetLong/GetBool/GetString/GetJson(key, default)`, `KitRemoteConfig.Updated += …` |

Placements: short snake_case names of WHERE (`win`, `lose`, `x2_coins`, `revive`, `popup_shop`) — they become event names.
A game that already has its own ads / analytics facade: write an adapter like BreakAnEgg's `FalconBridge` instead of editing call sites.

## Events the kit sends (names verbatim from Falcon's sheets — never rename / "fix" spelling)
- Firebase: `loading_start`, `loading_finish`, `level_start` {level}, `level_complete` {level, timeplayed}, `level_fail` {level, failcount},
  `game_level_start|complete|fail` {game_level}, `level_start_N` / `level_complete_N` (N ≤ `levelEventCap` 200), `mode_start` / `mode_end`,
  `tutorial_complete`, `impression_*`, `earn_virtual_currency` / `spend_virtual_currency`, `iap_start`, `app_review` {rating};
  ads: `ad_interstitial_{placement}`, `ad_inter_show` {placement}, `ad_inter_load_success|load_fail|show_fail|click`,
  `ad_rewarded_{placement}`, `ads_reward_load|load_fail|show_success|show_fail|click|complete`, `ad_app_open_show`, `ad_impression`
  {ad_platform AdMob, ad_source, ad_unit_name, ad_format, placement, value, currency}; user properties `retent_type`, `days_played`,
  `paying_type`, `level`; conversions tab "Firebase event2" (`KitConversions`: Ad_Views_Reward_5…, inters_5…, LTV_D1_*, IAP_D1_*,
  Retention_D1/D2/D7, Complete_Level_5…30, Level_Lose_N + `Leve_Lose_20` typo kept, Purchase_InApp_Package_A–F, Complete_Level_Truoc_khi_nap_tien).
- AppsFlyer: `af_inters_show` / `af_rewarded_show` (when the SDK's show is called — ad ready), `af_inters_displayed` /
  `af_rewarded_displayed` (opened), all {af_level}; `af_level_achieved` {af_level, af_score}; `af_tutorial_completion`;
  `af_achievement_unlocked` {content_id, af_level}; `af_purchase` {af_content_id, af_currency_code, af_quantity, af_purchase_price =
  local × 0.63, af_order_id = GPA order, af_revenue, af_currency} only when the Purchase Connector is NOT active; ad revenue
  `logAdRevenue` (MediationNetwork.GoogleAdMob, network = winning source). customer_user_id = Falcon DeviceId.
- Falcon data4game: Level log (Pass/Fail, difficulty, duration), Funnel "level" (step = level − 1, in order, once), Ads log
  (Interstitial on display, Reward on reward, AppOpen), In-app log (order id + purchase token from the receipt), Resource log,
  Session log ("main" per foreground session; adapters may add per-mode sessions). Editor never uploads.
- Not ready ≠ show: when nothing is loaded the kit sends `ad_inter_show_fail` / `ads_reward_show_fail` {reason not_ready} and NO
  af_*_show (RobotRacing sent af_inters_show before the ready check → publisher saw show ≫ displayed, 2026-11-11).

## Rules that cost weeks before (RobotRacing 2026-10-14 → 10-27, `C:/Users/Admin/.claude/notes/falcon-sdk-appsflyer.md`)
- AppsFlyer ONLY through Falcon's bridge: `FalconAppsFlyerAndAdjust.StartSDK()` (KitAppsFlyer does it). Never `AppsFlyer.startSDK()`
  yourself, never a second AppsFlyer init, never AppsFlyer 7.x / UPM git. `USE_APPSFLYER` on every target.
- CMP first (user rule): UMP → then AppsFlyer, Firebase Analytics / Messaging (manifest flags off until then: `KitAndroidManifest`),
  MobileAds.Initialize. Crashlytics may start before, but NEVER before `FirebaseApp.DefaultInstance` exists: one early Crashlytics call
  (even `SetCustomKey`) breaks its type initializer and turns ALL Firebase off ("Crashlytics initialization failed", "app measurement
  is disabled"; Pet Escape 2026-12-04, fixed in 1.1.2: `KitFirebase.SetCrashKey` holds keys until the app exists). Game code must use
  `KitFirebase.SetCrashKey`, never `Firebase.Crashlytics` directly.
- setCustomerUserId(Falcon DeviceId) after init, before start (Falcon's own call is a no-op).
- Revenue: AdMob micros × 0.000001, numbers with `.` (Kit.Num, InvariantCulture).
- App open only on resume (≥ `appOpenMinAwaySeconds` 120 s away, ≥ 60 s after the last fullscreen ad), never cold start (Falcon 37/42).
- Test builds = Google test units (`useTestAdUnits` true by default). Store builds: wrap the build in
  `using (FalconKit.EditorTools.KitBuild.StoreBuildScope()) { … }` (real units, AF debug off, Purchase Connector live; throws on
  missing units / sample app id). `KitBuildGuard` logs `[FalconKit] build: … ad units, AdMob app id …` on every Android build and fails
  an AAB that would carry test ads (env `FALCONKIT_ALLOW_TEST_ADS=1` only for a deliberate internal-track test AAB). Build players
  only when the user asks.
- Force Update popup (FalconCore, remote keys `f_core_popupUpdate_minVersion_android` / `targetVersion_android`): the shipped prefab is
  Falcon's default; Falcon requires it re-skinned in the game theme (`Assets/Falcon/FalconCore/ForceUpdate/Resources/FalconPopupForceUpdate.prefab`,
  keep the script + fields; root Canvas sortingOrder 32000; close / DontDestroyOnLoad act on `transform.root`). Do it with a preview
  first (visual change rule).
- Splash: only Falcon's logo or none (checklist 57).
- Web / console side is the user's / Falcon's: data4game dashboard entry, AdMob GDPR message (UMP "no form configured" error = none
  published), AdMob ↔ Firebase link, ROI360 (service account + RTDN, sheet "Tích hợp ROI 360 AF"), mediation groups + app-ads.txt.
- Pangle creatives can crash with `hardwareAccelerated=false` on Unity's activity (RobotRacing) — watch logcat if Pangle is on.
- PlayerPrefs keys used by the kit start with `fk_`.

## Verify (say "editor only" vs "device" when reporting)
- Editor: `[FalconKit] 1.2.1 start`, every event printed as `[Firebase] …` / `[AppsFlyer] …` / `[Falcon] …`; ads are mocks (rewarded
  grants, interstitial "shows" instantly) so call sites can be exercised in PlayMode tests.
- Device / emulator logcat (`-s Unity`), in order: `[Consent] CMP done` → `[Ads] MobileAds initialized` + one `adapter …` line per network
  → `[AppsFlyer] Started via Falcon - AppsFlyer ID …, SDK 6.18.1` → Falcon `------conversionData : {"af_status":"Organic"…}` (= server
  accepted app + dev key; 404 = app unknown to Falcon's AppsFlyer) → `[Firebase] Analytics / Messaging on after the CMP` →
  `[RemoteConfig] Falcon (cache|download)`. Emulator recipe + `appsflyer-data.xml sentSuccessfully` check: falcon-sdk-appsflyer.md.
- MaxAndAdMob on a device: `[Ads] mediation MaxAndAdMob, MAX 8.7.1: interstitial MAX, …` (or the "TEST build without
  maxTestDeviceAdvertisingIds" line = Google test ads everywhere) → `[Ads] MAX 8.7.1 initialize (n units)` → `[Ads] MAX initialized`
  (+ AppLovin's own `AppLovinSdk` logcat tag, verbose in test builds); `ad_impression` with ad_platform MAX. Mediation Debugger
  (`KitAds.OpenAdInspector`) lists every adapter as integrated. Not yet run on a device (2026-12-04: editor + lab compile / tests only).
- Static: APK `assets/bin/Data/Managed/Metadata/global-metadata.dat` contains `FalconAppsFlyerAndAdjust`; dex has
  `com/appsflyer/unity/AppsFlyerAndroidWrapper`, no `AppsFlyerRPCBridge` (7.x); manifest has `firebase_analytics_collection_enabled=false`.

## Falcon's original documents (shared by Falcon, open to anyone with the link)
- **Integration checklist** (sheet): https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit — tabs
  (append `#gid=…`): "Hướng Dẫn Tích Hợp" `196627907` (THE checklist, numbered items + one guide link per item), "Yêu Cầu Resource"
  `253462635`, "Firebase Remote Config" `603846270`, "Định dạng quảng cáo" `916165339`, "Push Notication" `1339461970`,
  "Hướng dẫn cấu hình IAP lên Data4game" `1149473105`, "Tích hợp ROI 360 AF" `1129398418`, "Tích hợp gadsme + Odeeo" `571557550`,
  "Change Log" `174434969`, "Quy Trình Làm Việc" `1570653168`, "Intergrate Process_EN" `1886852753`.
- **Event spec** (sheet): https://docs.google.com/spreadsheets/d/1irhRmzlWOuxYDBF2N8FbgLjWwFQotDteV6_ik4e9YDA/edit — tabs "Firebase
  Events" `0`, "MMP Events" `1353709563`, "User Properties" `1335514141`, "Notification" `1188675572`, "App Review rating"
  `1578399632`, "Firebase event2" `285996286` (conversions).
- **Falcon SDK docs** (GitBook): https://falcon-game-studio.gitbook.io/falcon-bigdata-1/ — add the game to the dashboard
  `…/v/vietnamese/huong-dan-chung/huong-dan-them-game`, get the fkey `…/general-guide/how-to-get-fkey`, log revenue to Firebase + MMP
  `…/vietnamese/huong-dan-chung/huong-dan-log-revenue-len-firebase-app`, Analytics log functions
  `…/vietnamese/falcon-analytics/1.-cac-ham-log-co-ban`, Core setup + Force Update `…/v/vietnamese/sdk-2.2.x-ban-moi/i.-falcon-core/`.
- **Creatives**: resources + cheat APK requirements https://docs.google.com/document/d/11OQC80SM379MQe0Am75b2B3o8nFG0gPE9ZSuGh_Teik/edit,
  Unity code for playable ads https://docs.google.com/document/d/1bMR4x9rpAS7FnLnQBCXxCWQYewORgc1pf3i_MnmN-Vs/edit.
- Local export (2026-10-15, may be older than the live sheet): `D:/UnityBuildCache/falcon_doc2/` (`checklist/sheet03.txt` = "Hướng Dẫn
  Tích Hợp" as text, `checklist.xlsx` keeps every per-item guide link). The sheet also holds Falcon's AppsFlyer dev key (row 5)
  and MAX SDK key (row 33).

## FSN — Falcon fullscreen native after inter / rewarded (`KitFsn`, 1.2.0, 2026-12-07; 1.2.1, 2026-12-24)
Automatic, nothing for the game to call. After MobileAds is ready the kit calls `FsnAdManager.InitFsnAd()`; then
`KitAds.ShowInterstitial` / `ShowRewarded` run through `ShowInterstitialThenNative` / `ShowRewardedThenNative` (the kit's ad, then
Falcon's native ladder: default unit, floors = default revenue × multiplier). The game's onClosed / done(reward) comes ONCE, after the
native closed. `ShowAppOpen` shows the FSN "aoa" native when no app open is loaded. The resume app open never follows an FSN native
(`KitFsn.BlocksAppOpen`, `AdFlowGuard`, `LastFullscreenClosedAt`); `KitAds.FullscreenShowing` is true during the whole FSN flow.
No Ads bought: no FSN (rewarded runs plain). FSN logs its own revenue (Firebase `ad_impression`, AppsFlyer, Falcon ad log).
- **Falcon's FSN code + remote config are never changed** (user 2026-12-23 "ko được sửa FSN của falcon"). 1.2.0 patched `FsnAdManager.cs`
  (`ConfigFilter`: "skip" style → countdown, collapsible / adBreak off, test units); removed in 1.2.1. Now Falcon's config runs as set,
  "skip" (fake close) included: a policy worry = tell the user / Falcon, never code around it. Do not re-add a hook.
- **Units come ONLY from Falcon's remote config `moMulFsnAdsConfigsVer2`** (V13 JSON: interstitial / rewarded / collapsible / aoa /
  adBreak, each `adIds` + `adMultipliers` ("0" = default) + close / store / style ratios). The V9 key `moMulFsnAdsConfigs` is dead.
  Empty for a package = FSN idle + a warning `[FSN-Kit] Falcon has no moMulFsnAdsConfigsVer2` → ask Falcon to set it for that package.
  **Never add a fallback unit** (e.g. the game's plain native unit): IdleClicker did that with V9 and Falcon reported "no impressions on
  the FSN ids, only on the native id" (2026-12-07).
- Test builds (`useTestAdUnits`): FSN is NOT started (it only has Falcon's real units), the kit's own Google test ads show alone; log
  `[FSN-Kit] TEST build: FSN not started`. FSN can only be checked in a build with the real units (`KitBuild.StoreBuildScope()`), on a
  phone registered as an AdMob test device; never click real own ads.
- `KitFsn` only reads the config (`KitFsn.Config`, tests `KitFsnTests`). It never shows "collapsible", and "adBreak" only with
  `KitConfig.fsnAdBreak` + `KitFsn.ShowAdBreak(onDone)`; FSN still loads both when Falcon turns them on (impressions stay 0) → ask
  Falcon to turn off what the game does not show.
- Switches: `KitConfig.fsnEnabled` (default on), remote `fsn_native_enable` (default true). Campaign filter
  (`moMulEnableCampaignFilter`): the kit hands AppsFlyer's conversion data (FalconAppsFlyerAndAdjust's private field) to FSN.
- Updating FSN from Falcon: copy only `Runtime/Core/FSN` + `MetaAdmob/AdFlowGuard.cs` (never their `AdmobMaxBridge.cs` / MetaAdmob /
  Max folders: duplicate class), as they are, then check `ReadConfigJson` still reads `moMulFsnAdsConfigsVer2`. Original V13
  `FsnAdManager.cs`: SHA-256 `0e6911b9a5053e406e21bccd0dded7c13fe23d3f88580fd446186a7505e53469` (package:
  `D:/UnityProject/IdleClicker/_Reference/apk/fsn_v13/fsn_v13.unitypackage`).
- Device check (logcat): `[FSN-Kit] Falcon moMulFsnAdsConfigsVer2: Interstitial 3 units, …` (store config only), FSN's own `FNS` lines
  (`InitFsnAd`, ladder loads, `Sẵn sàng hiển thị Native Layout`), then after an interstitial the native shows and `ad_impression`
  with the FSN unit id is logged. Falcon checks impressions per FSN id on their side.

## Falcon checklist: still to do (audited 2026-12-04)
Against the "Hướng Dẫn Tích Hợp" tab (update 11.11.25) + the other tabs (links above); numbers = its "No." column. Re-check against
Falcon's live sheet before starting an item: Falcon edits it (see its "Change Log" tab).
Done in the kit (Android): 2–4 Firebase + user id, 5–7 AppsFlyer + ad revenue API + Purchase Connector, 8 revenue with `.`, 12 customer
user id, 33/36–39 MAX, 40/41/44/45 AdMob, 46 CMP (Android), 51–52 Falcon Core / Analytics, the 8 keys of the "Firebase Remote Config" tab,
the event sheets.

Kit work left (code):
| # | Item | To build | Needs from Falcon / user | Falcon's guide link |
|---|---|---|---|---|
| 35 | APS (Amazon Publisher Services) for MAX banner + MREC | APS Unity SDK + MAX adapter `amazonadmarketplace`; in `KitMax` request APS bids before each banner / MREC load and pass them to MAX | APS app id + slot ids | https://docs.google.com/document/d/1dwBm98yf6yhRL8CA2PO8cp8Jk9kw_EPble7qNUi_iWs/edit |
| 43 | Native ads | GMA native (`NativeOverlayAd` templates) + `KitAds.ShowNative/HideNative`, events + revenue like MREC; MAX native in MaxAndAdMob | native unit ids; where each game shows it | https://developers.google.com/admob/unity/native |
| 8 | Google License Verification Library (LVL) for AppsFlyer | Falcon links AppsFlyer's article: an LVL check whose signed response goes to AppsFlyer (install validation / fraud protection), not a piracy block | whatever AppsFlyer's article asks (Play licence key) | https://support.appsflyer.com/hc/en-us/articles/17329535522961-Implement-Google-License-Verification-Library-LVL |
| tab "Push Notication" | Local reminders: daily reward, comeback after a long break, timed event, sale | `com.unity.mobile.notifications` scheduler in the kit, texts + times per game (FCM remote push is already in) | texts per game | checklist tab `#gid=1339461970`; event sheet tab "Notification" `#gid=1188675572` |
| 34 | Smaato, Verve, Yandex MAX adapters | Left out on purpose (user 2026-12-04, studio list = 11 networks); add to `install.ps1` only if Falcon asks | — | checklist row 34 |
| — | MAX on a device | Test APK (only when the user asks) with real MAX key + units + tester GAIDs; Mediation Debugger must list every adapter; `ad_impression` ad_platform MAX in DebugView | MAX SDK key, MAX units, tester GAIDs | https://dash.applovin.com/documentation/mediation/unity/getting-started/integration |
| iOS | Whole iOS side (kit is Android-first) | 9 copied postback, 11 AppsFlyer init → ATT → start, 16/47 ATT before SDK init, 48 notification popup after ATT, 49 order CMP → ATT → notification, 46 UMP texts in the Unity project, 54 three icons in Xcode, 55 SKAdNetwork ids of ALL networks in Info.plist, iOS MAX / AdMob adapters | an iOS game | AppsFlyer iOS https://dev.appsflyer.com/hc/docs/integrate-ios-sdk; popup order https://developers.applovin.com/en/max/ios/overview/terms-and-privacy-policy-flow/; SKAdNetwork https://developers.is.com/ironsource-mobile/unity/managing-skadnetwork-ids/; 48 / 54 / 55 examples: Drive files linked in the checklist rows |

Not in the kit, only if Falcon picks it for a game: Adjust (13–23), LevelPlay mediation (24–32, incl. Ad Quality SDK 28), Gadsme /
Odeeo (tab 12). AdMob App Open (42): Falcon writes "only if mediation is LevelPlay"; the AdMob-only mode still uses it (RobotRacing,
agreed with Falcon). Confirm per game.

Per game (game session / user / Falcon, not kit code): 1 Firebase access for Falcon's emails; 10/23/30 SDK integration test (MKT);
50 game on the data4game dashboard (GitBook page above); 53 Force Update popup re-skinned to the game (preview first); 56 memory / ANR
optimisation (Falcon links https://www.youtube.com/watch?v=I9wB4Cvgz5g); 57 splash = Falcon logo or none (KitSetup warns; logo files
https://drive.google.com/drive/folders/1NHNR9DaL4bNDYYL6po9MNFSrnQ7vVkuf); 58–59 creatives (Creatives docs above + tab "Yêu Cầu Resource": APK cheat, resources; Unity code
for playable ads); 60–62 store (final APK to Falcon MKT first, never upload before MKT confirms; rollout rule; full store listing);
63–65 tracking (MKT); Firebase DebugView check + custom definitions ("Firebase Remote Config" 25–26); IAP setup on Data (tab 10);
ROI360 (tab 11); "Ad Break" (tab "Định dạng quảng cáo") = an interstitial behind a short countdown, game UI around `KitAds.ShowInterstitial`.

## Changing the kit
Edit here (`D:/UnityProject/falcon_sdk_custom`), copy into the game with `install.ps1 -Update`, compile + run `FalconKit.Tests` in that
game, then commit + push to BOTH remotes: `git push github main && git push origin main` (`github` = PUBLIC repo the company's PCs
clone, 2026-12-04: never commit ids / keys here, except the AppsFlyer dev key the user chose to ship; GitLab `origin` = private
mirror, force-pushed to the cleaned history 2026-12-04 at the user's request, so both have the same commits). New files under
`Assets/FalconKit` need their `.meta` copied back from the game after Unity imported them (fixed GUIDs across games).
