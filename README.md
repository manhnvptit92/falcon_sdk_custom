# falcon_sdk_custom (FalconKit)

Bộ SDK của publisher Falcon đóng gói sẵn cho game Unity: UMP (CMP) → AdMob → AppsFlyer (qua Falcon) → Firebase → log Falcon data4game
và remote config. Có sẵn các event theo tài liệu Falcon.

- Lấy về máy (repo public, cần git-lfs): `git clone https://github.com/manhnvptit92/falcon_sdk_custom.git D:/UnityProject/falcon_sdk_custom`
- Hướng dẫn đầy đủ (dành cho Claude): [CLAUDE.md](CLAUDE.md)
- Cài vào game: `powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Project D:/UnityProject/<Game>` rồi chạy
  `FalconKit.EditorTools.KitSetup.ApplyFromCommandLine` (xem CLAUDE.md).
- AppsFlyer dev key của Falcon có sẵn trong kit (dòng 5 sheet "Hướng Dẫn Tích Hợp", mọi game Falcon dùng chung). `-afDevKey <key>` chỉ dùng khi cần đổi key.
- Cài sẵn adapter của 11 mạng: BidMachine, DT Exchange, InMobi, ironSource Ads, Liftoff Monetize, Meta, Mintegral, Moloco, Pangle,
  Unity Ads, Bigo (APK nặng thêm ~45 MB). Không muốn thì thêm `-NoAdapters`.
- Mặc định là quảng cáo TEST của Google (cài xong có ads test ngay). Có ID thật của Falcon thì chạy lại setup với
  `-admobAppId … -interstitial … -rewarded … -banner … -appOpen … -mrec …` (xem CLAUDE.md). Build AAB mà còn ID test sẽ bị chặn.
- **Chọn 1 trong 2 kiểu quảng cáo** (thống nhất với Falcon trước khi tích hợp):
  1. **Chỉ AdMob mediation** (mặc định): `install.ps1 -Project <game>` (11 mạng trên + AppLovin làm adapter của AdMob).
  2. **MAX + AdMob**: `install.ps1 -Project <game> -Max` (11 mạng trên làm adapter của MAX). Khi đó MAX lo inter / rewarded / banner / MREC / app open, còn AdMob
     chỉ lo collapsible banner. Chạy setup thêm `-mediation max -maxSdkKey <key> -maxInterstitial … -maxRewarded … -maxBanner …
     -maxMrec … -maxAppOpen …`. SDK key MAX lấy ở dòng 33 sheet "Hướng Dẫn Tích Hợp", unit MAX là chuỗi 16 ký tự hex. MAX không có
     unit test: bản test chỉ dùng MAX khi có `-maxTestDevices <GAID máy test>`, nếu không thì hiện quảng cáo test của Google.
  Code trong game giống hệt nhau ở cả 2 kiểu (`KitAds.ShowRewarded`, `KitAds.ShowInterstitial`, `KitAds.ShowBanner` …).
- **FSN (native full màn hình của Falcon, bản V13)** chạy tự động từ 1.2.0: sau mỗi interstitial / rewarded hiện thêm 1 native full
  màn hình, và dùng native "aoa" khi chưa có app open. Ad unit CHỈ lấy từ remote config `moMulFsnAdsConfigsVer2` mà Falcon cài cho
  từng package; Falcon chưa cài thì FSN đứng im (không bao giờ dùng unit native khác thay). Code FSN và config của Falcon được giữ nguyên bản (từ 1.2.1), kit không sửa gì. Bản test không chạy FSN (FSN chỉ có ad unit thật).
- Game đã lắp mẫu: Break An Egg (`Assets/_Game/Scripts/Game/Services/Falcon/FalconBridge.cs`).

## Tài liệu gốc của Falcon
- Checklist tích hợp (mỗi mục có link hướng dẫn riêng): [sheet, tab "Hướng Dẫn Tích Hợp"](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=196627907).
  Cùng file có các tab:
  - [Yêu Cầu Resource](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=253462635)
  - [Firebase Remote Config](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=603846270)
  - [Định dạng quảng cáo](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=916165339)
  - [Push Notication](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=1339461970)
  - [IAP lên Data4game](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=1149473105)
  - [ROI 360 AF](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=1129398418)
  - [Change Log](https://docs.google.com/spreadsheets/d/1kfKfFBi6lND3r4GvkgWnLkqsUDNbyjqaLRJSfUJLNRQ/edit#gid=174434969)
- Danh sách event: [sheet event](https://docs.google.com/spreadsheets/d/1irhRmzlWOuxYDBF2N8FbgLjWwFQotDteV6_ik4e9YDA/edit). Gồm Firebase Events,
  [MMP Events](https://docs.google.com/spreadsheets/d/1irhRmzlWOuxYDBF2N8FbgLjWwFQotDteV6_ik4e9YDA/edit#gid=1353709563), User Properties,
  Notification, App Review rating và [Firebase event2](https://docs.google.com/spreadsheets/d/1irhRmzlWOuxYDBF2N8FbgLjWwFQotDteV6_ik4e9YDA/edit#gid=285996286).
- Tài liệu Falcon SDK (Core, Analytics, Force Update, thêm game vào dashboard, log revenue): https://falcon-game-studio.gitbook.io/falcon-bigdata-1/
- Creatives: [yêu cầu resource + APK cheat](https://docs.google.com/document/d/11OQC80SM379MQe0Am75b2B3o8nFG0gPE9ZSuGh_Teik/edit),
  [yêu cầu code Unity cho playable ads](https://docs.google.com/document/d/1bMR4x9rpAS7FnLnQBCXxCWQYewORgc1pf3i_MnmN-Vs/edit).
- Falcon có thể sửa sheet bất cứ lúc nào: trước khi làm một mục, xem lại sheet gốc và tab Change Log.

## Việc còn phải làm theo tài liệu Falcon (sheet "Hướng Dẫn Tích Hợp", kiểm tra 04/12/2026)
Chi tiết từng mục (số thứ tự theo sheet): [CLAUDE.md](CLAUDE.md), phần "Falcon checklist: still to do".
- **Kit chưa có:**
  - APS (Amazon) cho banner và MREC của MAX (mục 35, [hướng dẫn](https://docs.google.com/document/d/1dwBm98yf6yhRL8CA2PO8cp8Jk9kw_EPble7qNUi_iWs/edit)).
    Cần APS app id và slot id từ Falcon.
  - Quảng cáo Native (mục 43, [hướng dẫn](https://developers.google.com/admob/unity/native)).
  - Google LVL cho AppsFlyer (mục 8, [hướng dẫn](https://support.appsflyer.com/hc/en-us/articles/17329535522961-Implement-Google-License-Verification-Library-LVL)).
    Dùng để AppsFlyer xác thực lượt cài, không phải để chặn bản lậu.
  - Thông báo nhắc người chơi quay lại theo sheet "Push Notication" (phần thưởng hằng ngày, lâu không vào game, sự kiện, giảm giá).
  - Chưa chạy thử MAX trên máy thật.
  - Chưa làm phần iOS (ATT, SKAdNetwork trong Info.plist, copied postback, popup thông báo, icon Xcode).
- **Cố ý không cài:** adapter MAX của Smaato, Verve, Yandex (mục 34). Chỉ thêm nếu Falcon yêu cầu.
- **Không có trong kit**, chỉ làm khi Falcon chọn cho game: Adjust, LevelPlay, Gadsme / Odeeo.
- **Mỗi game tự làm:** cấp quyền Firebase cho Falcon, thêm game vào dashboard data4game, đổi giao diện popup Force Update theo game,
  splash chỉ có logo Falcon, tối ưu bộ nhớ, tài nguyên quảng cáo (APK cheat, code playable), gửi APK cho MKT Falcon duyệt trước khi
  lên store, kiểm tra event trên DebugView.
