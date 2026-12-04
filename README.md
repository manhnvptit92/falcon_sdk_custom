# falcon_sdk_custom (FalconKit)

Bộ SDK của publisher Falcon đóng gói sẵn cho game Unity: UMP (CMP) → AdMob → AppsFlyer (qua Falcon) → Firebase → log Falcon data4game
và remote config. Có sẵn các event theo tài liệu Falcon.

- Lấy về máy (repo public, cần git-lfs): `git clone https://github.com/manhnvptit92/falcon_sdk_custom.git D:/UnityProject/falcon_sdk_custom`
- Hướng dẫn đầy đủ (dành cho Claude): [CLAUDE.md](CLAUDE.md)
- Cài vào game: `powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Project D:/UnityProject/<Game>` rồi chạy
  `FalconKit.EditorTools.KitSetup.ApplyFromCommandLine` (xem CLAUDE.md).
- Repo KHÔNG chứa AppsFlyer dev key: lấy key ở dòng 5 sheet "Hướng Dẫn Tích Hợp" của Falcon, truyền `-afDevKey <key>` khi chạy setup.
- Mặc định là quảng cáo TEST của Google (cài xong có ads test ngay). Có ID thật của Falcon thì chạy lại setup với
  `-admobAppId … -interstitial … -rewarded … -banner … -appOpen … -mrec …` (xem CLAUDE.md). Build AAB mà còn ID test sẽ bị chặn.
- Game đã lắp mẫu: Break An Egg (`Assets/_Game/Scripts/Game/Services/Falcon/FalconBridge.cs`).
