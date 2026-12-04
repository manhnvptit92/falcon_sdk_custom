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
- Game đã lắp mẫu: Break An Egg (`Assets/_Game/Scripts/Game/Services/Falcon/FalconBridge.cs`).
