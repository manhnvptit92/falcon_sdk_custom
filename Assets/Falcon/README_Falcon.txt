Falcon SDK trong FalconKit (gitlab manhnvptit9.2/falcon_sdk_custom) - FalconCore 3.2.2 + FalconAnalytics 3.1.10 từ
https://bitbucket.org/falcongame/falcon-unity-sdk (Assets/Falcon/Release) + gói AppsFlyer của Falcon (Appsflyer-10-09-2025:
FalconAppsFlyerAndAdjust + AppsFlyerSettings). Gói gốc không có asmdef: đã thêm Falcon.asmdef (tham chiếu "AppsFlyer"),
FalconCore/Editor/Falcon.Editor.asmdef, FalconAnalytics/Editor/Falcon.Editor.asmref. Không nhập JsonDotNet201 (dùng
com.unity.nuget.newtonsoft-json). Cần define USE_APPSFLYER trên mọi platform (install.ps1 thêm sẵn).

Sửa lỗi gói 3.2.2: FalconPopupForceUpdateLanguage.asset trỏ sai script (guid 754f966f... không tồn tại) -> UpdateUI văng
NullReferenceException; đã đổi m_Script sang guid của FalconPopupForceUpdateLanguage.cs (6d099382...). Nhập lại gói thì sửa lại.

Force Update: FalconPopupForceUpdate.prefab là mẫu mặc định của Falcon. Falcon yêu cầu dựng lại theo theme game (giữ script
FalconPopupForceUpdate và các trường). install.ps1 -Update không ghi đè prefab này.
Code tích hợp: Assets/FalconKit (xem CLAUDE.md của kit).
