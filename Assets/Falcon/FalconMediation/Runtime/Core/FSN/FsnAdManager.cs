using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using AppsFlyerSDK;
using Falcon.FalconAnalytics.Scripts.Models.Messages.PreDefines;
using Falcon.FalconCore.Scripts;
using Falcon.FalconCore.Scripts.FalconABTesting.Scripts.Model;
using Firebase.Analytics;
using UnityEngine;
using FalconAdType = Falcon.FalconAnalytics.Scripts.Enum.AdType;

namespace Falcon.Modules.Core.ThirdParty.Mediation.Runtime
{
    public class FsnAdManager : MonoBehaviour
    {
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void FsnAdIOS_ForceDismissVisibleNativeContainers();
#endif
        private static FsnAdManager _instance;
        private FsnAdsConfigsData _fsnAdsConfigsData;
        private bool _getConfigFromServer;
        private string _campaignID;
        private bool _enableFsn;

        private bool _conversionDataReceived;
        private bool _conversionDataCheckStarted;
        private const float _CONVERSION_DATA_WARN_SECONDS = 30f;

        private const string _CampaignID = "falcon.module.core.thirdparty.mediation.appsflyer_campaign_id";
        private const string _CampaignIdAppsflyer = "campaign_id";

        public static string AppsflyerInstallTime;
        public static string AppsflyerMediaSource;

        public static string AppsflyerAfStatus;
        public event Action<FsnAdType> OnNativeAdHidden;
        public event Action<FsnAdType> OnNativeAdReady;
        public event Action<FsnAdType> OnNativeAdLoadFailed;
        public event Action<FsnAdType, string, string, long, string> OnNativeAdPaid;
        public static FsnAdManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    var go = new GameObject { name = "FsnAdManager" };
                    _instance = go.AddComponent<FsnAdManager>();
                    DontDestroyOnLoad(go);

                    FalconMain.OnInitComplete += OnFalconInitComplete;
                    if (FalconMain.InitComplete) FlushPendingAdLogs();

                    _instance._fsnAdsConfigsData = ParseConfig(ReadConfigJson()) ?? new FsnAdsConfigsData();

                    FalconConfig.OnUpdateFromNet += (sender, args) =>
                    {
                        try
                        {
                            if (_instance == null) return;

                            var parsed = ParseConfig(ReadConfigJson());
                            if (parsed != null) _instance._fsnAdsConfigsData = parsed;
                            _instance._getConfigFromServer = true;
                        }
                        catch (Exception e)
                        {
                            LogException(e);
                        }
                    };
                }

                return _instance;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoCreate()
        {
            _ = Instance;
        }

        private static string ReadConfigJson()
        {
            try
            {
                return FalconConfig.Instance<FsnAdsConfig>()?.moMulFsnAdsConfigsVer2;
            }
            catch (Exception e)
            {
                LogException(e);
                return null;
            }
        }

        // ---- FalconKit patch (KitFsn, 2026-12-07; re-apply after an FSN update, see FalconKit CLAUDE.md "FSN") ----
        // Every config read (Falcon's moMulFsnAdsConfigsVer2, also an empty one) goes through ConfigFilter: test builds use
        // Google's test native unit, the "skip" (fake close) style is never used. There is NO fallback to another native unit:
        // without Falcon's config FSN stays idle (a fallback unit was why Falcon saw no FSN impressions in IdleClicker).
        public static Func<string, FsnAdsConfigsData, FsnAdsConfigsData> ConfigFilter;

        private static FsnAdsConfigsData ParseConfig(string json)
        {
            var data = ParseConfigRaw(json);
            if (ConfigFilter == null) return data;
            try
            {
                return ConfigFilter(json, data);
            }
            catch (Exception e)
            {
                LogException(e);
                return data;
            }
        }
        // ---- end FalconKit patch ----

        private static FsnAdsConfigsData ParseConfigRaw(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                return JsonUtility.FromJson<FsnAdsConfigsData>(json);
            }
            catch (Exception e)
            {
                Log(LogType.Warning, $"{_Tag}[FSN] moMulFsnAdsConfigsVer2 không parse được: {e.Message}");
                return null;
            }
        }

        private static void SafeInvoke(Action action)
        {
            if (action == null) return;

            try
            {
                action();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        // KHÔNG gate: log exception luôn in kể cả bản release.
        internal static void LogException(Exception exception) => FsnLog.Exception(exception);

        [System.Diagnostics.Conditional("ENABLE_DEBUG_LOG")]
        internal static void Log(LogType logType, object message)
        {
            switch (logType)
            {
                case LogType.Exception:
                    if (message is Exception exception) FsnLog.Exception(exception);
                    else FsnLog.Error(message);
                    break;
                case LogType.Warning:
                    FsnLog.Warning(message);
                    break;
                case LogType.Error:
                case LogType.Assert:
                    FsnLog.Error(message);
                    break;
                default:
                    FsnLog.Log(message);
                    break;
            }
        }

        private void OnNativeAdHiddenSafe(FsnAdType adType) => SafeInvoke(() => OnNativeAdHidden?.Invoke(adType));

        private void OnNativeAdReadySafe(FsnAdType adType) => SafeInvoke(() => OnNativeAdReady?.Invoke(adType));

        private void OnNativeAdLoadFailedSafe(FsnAdType adType) =>
            SafeInvoke(() => OnNativeAdLoadFailed?.Invoke(adType));

        private bool TryGetPreparedAd(FsnAdType adType, out PreparedAdInfo info)
        {
            if (_preparedAds.TryGetValue(adType, out info) && info != null) return true;

            Log(LogType.Warning, $"{_Tag}[FSN] Không có PreparedAdInfo cho AdType={adType}.");
            return false;
        }

        private const string _Tag = "FNS";
        private const float _TIME_OUT = 7f;
        private float _startTime;

        private int _fsnNativePauseDepth;
        private float _fsnSavedTimeScale = 1f;
        private bool _fsnSavedAudioPause;

        private bool _fsnNativePausedDuringApplicationBackground;
        private Coroutine _fsnNativeResumeRecoveryCoroutine;

        private const int _NATIVE_SHOWN_OVERLAY_HOLD_MIN_FRAMES = 5;
        private const float _NATIVE_SHOWN_OVERLAY_HOLD_SECONDS = 1f;
        private int _nativeShownOverlayHoldMinFrames = _NATIVE_SHOWN_OVERLAY_HOLD_MIN_FRAMES;
        private float _nativeShownOverlayHoldSeconds = _NATIVE_SHOWN_OVERLAY_HOLD_SECONDS;
        private Coroutine _hideOverlayAfterNativeShownCoroutine;

        private const float _IOS_NATIVE_TRANSITION_OVERLAY_BASE_TIMEOUT_SECONDS = 3f;

        private float IosNativeTransitionOverlayTimeoutSeconds =>
            _IOS_NATIVE_TRANSITION_OVERLAY_BASE_TIMEOUT_SECONDS +
            Mathf.Max(0f, _nativeShownOverlayHoldSeconds);

        private Coroutine _iosNativeTransitionOverlayFailsafeCoroutine;
        private int _iosNativeTransitionOverlayToken;
        private bool _iosNativeTransitionOverlayPending;

        private class PreparedAdInfo
        {
            public FsnAd adInstance;

            public readonly List<LadderSlot> slots = new List<LadderSlot>();

            public int cycleSequence;
            public Coroutine floorCoroutine;

            public float shownMultiplier;
            public double shownRevenue;

            public FsnAd showingAdInstance;

            public int showSequence;

            public Action lifecycleNativeFinishedCallback;
            public int lifecycleShowingSequence;
            public bool lifecycleForceCompleted;

            public int loadSequence;

            public bool isLoading;

            public bool isReady;

            public string currentAdUnitId;
            public int styleIndex;
            public string layoutDebugName;
            public FsnNativeAdType nativeType;
            public FsnNativeAdRatio nativeRatio;
            public int openStorePosition;
            public int closePosition;

            public string GetDebugSummary()
            {
                return
                    $"AdUnitId={currentAdUnitId}, x{shownMultiplier:0.##}, Revenue=${shownRevenue:F6}, NativeType={nativeType}, Ratio={nativeRatio}, Style={styleIndex}({layoutDebugName}), OpenStoreUI={openStorePosition}, CloseUI={closePosition}, DefaultLoading={isLoading}, IsReady={isReady}";
            }
        }

        private class LadderSlot
        {
            public string adUnitId;
            public float multiplier;
            public bool IsDefault => multiplier <= 0f;

            public FsnAd ad;
            public bool isLoading;
            public int loadSequence;
            public double revenue;
            public double floorUsd;

            public int styleIndex;
            public string layoutDebugName;
            public FsnNativeAdType nativeType;
            public FsnNativeAdRatio nativeRatio;
            public int openStorePosition;
            public int closePosition;

            public string GetDebugSummary()
            {
                var state = isLoading ? "loading" : (ad != null ? $"ad revenue=${revenue:F6}" : "rỗng");
                return $"x{multiplier:0.##} floor=${floorUsd:F6} [{state}] ID={adUnitId} Style={styleIndex}";
            }
        }

        private readonly Dictionary<FsnAdType, PreparedAdInfo> _preparedAds =
            new Dictionary<FsnAdType, PreparedAdInfo>()
            {
                { FsnAdType.Interstitial, new PreparedAdInfo() },
                { FsnAdType.Rewarded, new PreparedAdInfo() },
                { FsnAdType.Aoa, new PreparedAdInfo() },
                { FsnAdType.AdBreak, new PreparedAdInfo() },
                { FsnAdType.Collapsible, new PreparedAdInfo() }
            };

        public void InitFsnAd()
        {
            Log(LogType.Log, $"{_Tag}[FSN] ========== InitFsnAd START ==========");
#if !UNITY_EDITOR && (UNITY_ANDROID || UNITY_IOS)
            StartCoroutine(WaitFromServer());

            if (!_conversionDataCheckStarted)
            {
                _conversionDataCheckStarted = true;
                StartCoroutine(WarnIfConversionDataMissing());
            }

            IEnumerator WaitFromServer()
            {
                _startTime = Time.time;
                yield return new WaitUntil(() => _getConfigFromServer || Time.time - _startTime >= _TIME_OUT);
                Log(LogType.Log, _getConfigFromServer ? "_getConfigFromServer = true" : "TIMEOUT GET FROM SERVER = true");
                _getConfigFromServer = true;
                CheckAfterGetFromServer();
            }
#else
            Log(LogType.Log, $"{_Tag}[FSN] Platform: NOT ANDROID or IOS - Skipping FSN init");
#endif
            Log(LogType.Log, $"{_Tag}[FSN] ========== InitFsnAd END ==========");
        }

        private void OnApplicationPause(bool pauseStatus)
        {
#if UNITY_ANDROID || UNITY_IOS
            if (pauseStatus)
            {
                if (_fsnNativePauseDepth > 0)
                {
                    _fsnNativePausedDuringApplicationBackground = true;
                    Log(LogType.Log, $"{_Tag}[FSN][Lifecycle] App paused while FSN Native is pausing gameplay. Will recover on resume. PauseDepth={_fsnNativePauseDepth}");
                }

                return;
            }

#if UNITY_IOS && !UNITY_EDITOR
            ForceHidePendingIosTransitionOverlayOnResume("OnApplicationPause(false)");
#endif
            RecoverFsnNativePauseAfterApplicationResume("OnApplicationPause(false)");
#endif
        }

        private void OnApplicationFocus(bool hasFocus)
        {
#if UNITY_ANDROID || UNITY_IOS
            if (hasFocus)
            {
#if UNITY_IOS && !UNITY_EDITOR
                ForceHidePendingIosTransitionOverlayOnResume("OnApplicationFocus(true)");
#endif
                RecoverFsnNativePauseAfterApplicationResume("OnApplicationFocus(true)");
            }
#endif
        }

        private void CheckAfterGetFromServer()
        {
            if (!_getConfigFromServer) return;

            try
            {
                _campaignID = PlayerPrefs.GetString(_CampaignID, "");
                var fsnConfig = FalconConfig.Instance<FsnAdsConfig>();
                var isEnableFilter = fsnConfig != null && fsnConfig.moMulEnableCampaignFilter;
                if (!isEnableFilter)
                {
                    _enableFsn = true;
                    CallPrepare();
                }
                else if (!string.IsNullOrEmpty(_campaignID))
                {
                    var moMulListCampaignIdsConfigs = fsnConfig.moMulListCampaignIdsConfigs ?? string.Empty;
                    var list = moMulListCampaignIdsConfigs.Split(';').ToList();

                    if (list.Contains(_campaignID))
                    {
                        _enableFsn = true;
                        CallPrepare();
                    }
                }
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private bool _isPrepareAll;

        private void CallPrepare()
        {
            if (_isPrepareAll)
            {
                return;
            }

            _isPrepareAll = true;
            PrepareNextAd(FsnAdType.Interstitial);
            PrepareNextAd(FsnAdType.Rewarded);
            PrepareNextAd(FsnAdType.Collapsible);
            PrepareNextAd(FsnAdType.Aoa);
            PrepareNextAd(FsnAdType.AdBreak);
        }

        private IEnumerator WarnIfConversionDataMissing()
        {
            yield return new WaitForSecondsRealtime(_CONVERSION_DATA_WARN_SECONDS);

            if (_conversionDataReceived) yield break;

            bool isFilterEnabled = false;
            try
            {
                isFilterEnabled = FalconConfig.Instance<FsnAdsConfig>()?.moMulEnableCampaignFilter ?? false;
            }
            catch (Exception e)
            {
                LogException(e);
            }

            if (!isFilterEnabled) yield break;

            FsnLog.Warning(
                $"{_Tag}[FSN][Integration] Sau {_CONVERSION_DATA_WARN_SECONDS:0}s chưa nhận được conversion data " +
                "AppsFlyer trong khi moMulEnableCampaignFilter đang bật -> FSN sẽ không chạy nếu không có campaign_id. " +
                "Kiểm tra: (1) AppsFlyer object bật getConversionData; (2) onConversionDataSuccess có gọi " +
                "GameObject.Find(\"FsnAdManager\").SendMessage(\"ProcessConversionDataFromAppsflyer\", conversionData). " +
                $"CampaignId đang lưu = \"{_campaignID}\", EnableFsn = {_enableFsn}.");
        }

        public void ProcessConversionDataFromAppsflyer(string conversionData)
        {
            _conversionDataReceived = true;

            try
            {
                if (string.IsNullOrEmpty(conversionData)) return;

                Dictionary<string, object> conversionDataDictionary =
                    AppsFlyer.CallbackStringToDictionary(conversionData);
                if (conversionDataDictionary == null) return;

                if (TryGetConversionValue(conversionDataDictionary, "install_time", out var installTime))
                {
                    AppsflyerInstallTime = installTime;
                }

                if (TryGetConversionValue(conversionDataDictionary, "media_source", out var mediaSource))
                {
                    AppsflyerMediaSource = mediaSource;
                }

                if (TryGetConversionValue(conversionDataDictionary, "af_status", out var afStatus))
                {
                    AppsflyerAfStatus = afStatus;
                }

                if (TryGetConversionValue(conversionDataDictionary, _CampaignIdAppsflyer, out var campaignId))
                {
                    SetCampaignIdFromAppsflyer(campaignId);
                }
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private static bool TryGetConversionValue(Dictionary<string, object> data, string key, out string value)
        {
            value = null;
            if (!data.TryGetValue(key, out var raw) || raw == null) return false;

            value = raw.ToString();
            return true;
        }

        public void SetCampaignIdFromAppsflyer(string campaignId)
        {
            _conversionDataReceived = true;
            _campaignID = campaignId;
            PlayerPrefs.SetString(_CampaignID, _campaignID);
            CheckAfterGetFromServer();
        }

        private const float _FLOOR_REQUEST_INTERVAL_SECONDS = 0.1f;

        private void PrepareNextAd(FsnAdType adType)
        {
            if (_fsnAdsConfigsData == null || !_enableFsn) return;
            var config = _fsnAdsConfigsData.GetConfig(adType);
            if (config == null || !config.isEnable)
            {
                Log(LogType.Warning, $"{_Tag}[FSN] AdType {adType} bị tắt hoặc chưa có config.");
                return;
            }

            var entries = config.BuildLadder();
            if (entries.Count == 0 || !entries[0].IsDefault)
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN] AdType {adType}: adIds/adMultipliers không có ad unit nào multiplier = 0 (default). Bỏ qua.");
                return;
            }

            if (!TryGetPreparedAd(adType, out var info)) return;

            if (info.showingAdInstance != null)
            {
                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Bỏ qua PrepareNextAd vì vẫn còn ad đang hiển thị. {info.GetDebugSummary()}");
                return;
            }

            SyncLadderSlots(adType, info, entries);

            var defaultSlot = info.slots[0];

            if (defaultSlot.isLoading)
            {
                Log(LogType.Log, $"{_Tag}[FSN][{adType}] Bỏ qua PrepareNextAd vì ad DEFAULT đang load. {DescribeLadder(info)}");
                return;
            }

            if (defaultSlot.ad != null && defaultSlot.ad.IsNativeAdReady())
            {
                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Bỏ qua PrepareNextAd vì ad DEFAULT vẫn còn (chưa show). {DescribeLadder(info)}");
                return;
            }

            int cycle = ++info.cycleSequence;
            StopFloorCoroutine(info);

            Log(LogType.Log, $"{_Tag}[FSN][{adType}] ===== Lượt #{cycle}: load ad DEFAULT (multiplier 0, không floor) =====");
            LoadLadderSlot(adType, info, config, defaultSlot, 0d, cycle);
        }

        private void SyncLadderSlots(FsnAdType adType, PreparedAdInfo info, List<FsnLadderEntry> entries)
        {
            var oldSlots = new List<LadderSlot>(info.slots);
            var newSlots = new List<LadderSlot>(entries.Count);

            foreach (var entry in entries)
            {
                var reused = oldSlots.FirstOrDefault(s =>
                    s.adUnitId == entry.adUnitId && Mathf.Approximately(s.multiplier, entry.multiplier));

                if (reused != null)
                {
                    oldSlots.Remove(reused);
                    newSlots.Add(reused);
                }
                else
                {
                    newSlots.Add(new LadderSlot { adUnitId = entry.adUnitId, multiplier = entry.multiplier });
                }
            }

            if (oldSlots.Count > 0)
            {
                Log(LogType.Log, $"{_Tag}[FSN][{adType}] Config đổi -> bỏ {oldSlots.Count} slot không còn trong config.");

                foreach (var dropped in oldSlots)
                {
                    DestroyFsnAd(dropped.ad);
                    dropped.ad = null;
                }
            }

            info.slots.Clear();
            info.slots.AddRange(newSlots);
        }

        private void RollSlotLayout(FsnAdType adType, FsnAdUnitConfig config, LadderSlot slot)
        {
            List<int> styleWeights = new List<int>
            {
                config.ratioTemplate.style0, config.ratioTemplate.style1, config.ratioTemplate.style2,
                config.ratioTemplate.style3
            };
            slot.styleIndex = GetRandomWeightedIndex(styleWeights);
            slot.layoutDebugName = GetStyleDebugName(slot.styleIndex);

            List<int> openStoreWeights = new List<int>
            {
                config.openStorePositionRatio.topRight, config.openStorePositionRatio.topLeft,
                config.openStorePositionRatio.bottomLeft,
                config.openStorePositionRatio.bottomRight
            };
            slot.openStorePosition = GetRandomWeightedIndex(openStoreWeights);

            List<int> nativeStyleWeights = new List<int>
            {
                config.nativeStyleRatio.openStore, config.nativeStyleRatio.skip,
                config.nativeStyleRatio.countdown
            };
            FsnNativeAdType rolledNativeType = (FsnNativeAdType)GetRandomWeightedIndex(nativeStyleWeights);

            List<int> closeWeights = GetClosePositionWeights(config);

            bool shouldPreventOpenStoreCloseOverlap =
                adType != FsnAdType.Collapsible
                && (rolledNativeType == FsnNativeAdType.Native
                    || rolledNativeType == FsnNativeAdType.NativeFakeClose);

            slot.closePosition = shouldPreventOpenStoreCloseOverlap
                ? GetRandomWeightedIndexExcluding(closeWeights, slot.openStorePosition)
                : GetRandomWeightedIndex(closeWeights);

            slot.nativeType = adType == FsnAdType.Collapsible
                ? FsnNativeAdType.Collapsible
                : rolledNativeType;
            slot.nativeRatio = (FsnNativeAdRatio)config.ratioAds;
        }

        private void LoadLadderSlot(FsnAdType adType, PreparedAdInfo info, FsnAdUnitConfig config,
            LadderSlot slot, double floorUsd, int cycle)
        {
            if (string.IsNullOrWhiteSpace(slot.adUnitId))
            {
                Log(LogType.Warning, $"{_Tag}[FSN] AdUnitID của {adType} bị rỗng.");
                return;
            }

            RollSlotLayout(adType, config, slot);

            string placementName = adType switch
            {
                FsnAdType.Interstitial => "fsn_interstitial",
                FsnAdType.Rewarded => "fsn_rewarded",
                FsnAdType.Collapsible => "fsn_collapsible",
                FsnAdType.Aoa => "fsn_aoa",
                FsnAdType.AdBreak => "fsn_adBreak",
                _ => "fsn_rewarded"
            };

            int loadSequence = ++slot.loadSequence;
            slot.isLoading = true;
            slot.revenue = 0d;
            slot.floorUsd = floorUsd;
            if (slot.IsDefault) info.isLoading = true;

            string adIdOfThisRequest = slot.adUnitId;

            try
            {
                DestroyFsnAd(slot.ad);
                slot.ad = new FsnAd();
                slot.ad.InitNative(slot.nativeType, slot.nativeRatio, slot.adUnitId,
                    config.timeShowCloseButton, slot.styleIndex, config.delayTimeForCountdown);

                slot.ad.SetNativeListener(
                    onLoadingCompleted: (errorCode, errorMsg) =>
                        OnLadderSlotLoadCompleted(adType, slot, loadSequence, cycle, errorCode, errorMsg),
                    onLoadingStarted: () =>
                    {
                        Log(LogType.Log,
                            $"{_Tag}[FSN][{adType}] Khởi động Load Native. ID={adIdOfThisRequest}, x{slot.multiplier:0.##}, floor=${floorUsd:F6}, LoadSeq={loadSequence}, Style={slot.styleIndex}({slot.layoutDebugName})");
                    },
                    onAdPaid: (src, id, val, cur) =>
                    {
                        Log(LogType.Log,
                            $"{_Tag}[FSN][{adType}][Paid] Source={src}, ID={id}, ValueMicros={val}, Currency={cur}, Placement={placementName}");

                        try
                        {
                            LogAll(fsnType: adType, adFormat: "native", adSource: src, adUnitId: id, valueMicros: val,
                                currencyCode: cur, placement: placementName);
                        }
                        catch (Exception e)
                        {
                            LogException(e);
                        }

                        SafeInvoke(() => OnNativeAdPaid?.Invoke(adType, src, id, val, cur));
                    }
                );

                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Đang Load Native. {slot.GetDebugSummary()}, LoadSeq={loadSequence}, Cycle={cycle}");
                slot.ad.LoadNativeAd(floorUsd);
            }
            catch (Exception e)
            {
                LogException(e);

                if (slot.loadSequence == loadSequence)
                {
                    slot.isLoading = false;
                    DestroyFsnAd(slot.ad);
                    slot.ad = null;
                    if (slot.IsDefault) info.isLoading = false;
                }

                if (slot.IsDefault) OnNativeAdLoadFailedSafe(adType);
            }
        }

        private void OnLadderSlotLoadCompleted(FsnAdType adType, LadderSlot slot, int respondedLoadSequence,
            int cycle, int errorCode, string errorMessage)
        {
            if (!TryGetPreparedAd(adType, out var info)) return;

            if (slot.loadSequence != respondedLoadSequence || !info.slots.Contains(slot))
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][{adType}] Từ chối callback muộn. ID={slot.adUnitId}, CallbackLoadSeq={respondedLoadSequence}, CurrentLoadSeq={slot.loadSequence}");
                return;
            }

            slot.isLoading = false;
            if (slot.IsDefault) info.isLoading = false;

            if (errorCode == 0)
            {
                slot.revenue = slot.ad != null ? slot.ad.GetLoadedRevenue() : 0d;

                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Tải quảng cáo THÀNH CÔNG. {slot.GetDebugSummary()}, LoadSeq={respondedLoadSequence}");
                OnNativeAdReadySafe(adType);

                if (slot.IsDefault) StartFloorLoads(adType, info, slot, cycle);
                return;
            }

            if (string.IsNullOrWhiteSpace(errorMessage))
            {
                errorMessage = "Native load failed without an error message";
            }

            DestroyFsnAd(slot.ad);
            slot.ad = null;
            slot.revenue = 0d;

            Log(LogType.Warning,
                $"{_Tag}[FSN][{adType}] Tải thất bại ID [{slot.adUnitId}] x{slot.multiplier:0.##} floor=${slot.floorUsd:F6}! LoadSeq={respondedLoadSequence}, Code: {errorCode} | Msg: {errorMessage}");

            if (slot.IsDefault) OnNativeAdLoadFailedSafe(adType);
        }

        private void StartFloorLoads(FsnAdType adType, PreparedAdInfo info, LadderSlot defaultSlot, int cycle)
        {
            if (cycle != info.cycleSequence) return;

            if (info.slots.Count <= 1) return;

            if (defaultSlot.revenue <= 0d)
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][{adType}] Ad DEFAULT load xong nhưng KHÔNG đọc được revenue -> không có giá sàn, bỏ qua các ad floor lượt #{cycle}.");
                return;
            }

            StopFloorCoroutine(info);
            info.floorCoroutine = StartCoroutine(LoadFloorSlotsCoroutine(adType, info, defaultSlot.revenue, cycle));
        }

        private IEnumerator LoadFloorSlotsCoroutine(FsnAdType adType, PreparedAdInfo info, double baseRevenue,
            int cycle)
        {
            var floorSlots = info.slots.Where(s => !s.IsDefault).ToList();
            bool firstRequest = true;

            Log(LogType.Log,
                $"{_Tag}[FSN][{adType}] Lượt #{cycle}: revenue default=${baseRevenue:F6} -> xin {floorSlots.Count} ad floor.");

            foreach (var slot in floorSlots)
            {
                if (cycle != info.cycleSequence || !_enableFsn) break;

                if (slot.isLoading || (slot.ad != null && slot.ad.IsNativeAdReady()))
                {
                    Log(LogType.Log,
                        $"{_Tag}[FSN][{adType}] Bỏ qua floor x{slot.multiplier:0.##} ({slot.adUnitId}): đang load hoặc còn ad chưa show.");
                    continue;
                }

                if (!firstRequest)
                {
                    yield return new WaitForSecondsRealtime(_FLOOR_REQUEST_INTERVAL_SECONDS);

                    if (cycle != info.cycleSequence || !_enableFsn) break;
                    if (!info.slots.Contains(slot)) continue;
                }

                firstRequest = false;

                var config = _fsnAdsConfigsData?.GetConfig(adType);
                if (config == null) break;

                try
                {
                    LoadLadderSlot(adType, info, config, slot, baseRevenue * slot.multiplier, cycle);
                }
                catch (Exception e)
                {
                    LogException(e);
                }
            }

            if (cycle == info.cycleSequence) info.floorCoroutine = null;
        }

        private void StopFloorCoroutine(PreparedAdInfo info)
        {
            if (info.floorCoroutine == null) return;

            StopCoroutine(info.floorCoroutine);
            info.floorCoroutine = null;
        }

        private static LadderSlot FindBestReadySlot(PreparedAdInfo info)
        {
            LadderSlot best = null;

            foreach (var slot in info.slots)
            {
                if (slot.isLoading || slot.ad == null || !slot.ad.IsNativeAdReady()) continue;

                if (best == null || slot.revenue > best.revenue ||
                    (slot.revenue == best.revenue && slot.multiplier > best.multiplier))
                {
                    best = slot;
                }
            }

            return best;
        }

        private void PromoteBestReadySlot(FsnAdType adType, PreparedAdInfo info)
        {
            if (info.adInstance != null && info.adInstance.IsNativeAdReady()) return;

            var best = FindBestReadySlot(info);
            if (best == null) return;

            if (info.adInstance != null && !ReferenceEquals(info.adInstance, info.showingAdInstance))
            {
                DestroyFsnAd(info.adInstance);
            }

            info.adInstance = best.ad;
            info.currentAdUnitId = best.adUnitId;
            info.styleIndex = best.styleIndex;
            info.layoutDebugName = best.layoutDebugName;
            info.nativeType = best.nativeType;
            info.nativeRatio = best.nativeRatio;
            info.openStorePosition = best.openStorePosition;
            info.closePosition = best.closePosition;
            info.shownMultiplier = best.multiplier;
            info.shownRevenue = best.revenue;

            best.ad = null;

            Log(LogType.Log,
                $"{_Tag}[FSN][{adType}] Chọn ad đắt nhất để show: x{best.multiplier:0.##} revenue=${best.revenue:F6} ID={best.adUnitId}. Ladder: {DescribeLadder(info)}");
        }

        private static void DestroyFsnAd(FsnAd ad)
        {
            if (ad == null) return;

            try
            {
                ad.Destroy();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private static string DescribeLadder(PreparedAdInfo info)
        {
            if (info.slots.Count == 0) return "(rỗng)";
            return string.Join(" | ", info.slots.Select(s => s.GetDebugSummary()));
        }

        private string GetStyleDebugName(int styleIndex)
        {
            return styleIndex switch
            {
                0 => "Style1-FullMediaDark",
                1 => "Style2-TopMediaWhite",
                2 => "Style3-FullscreenVideoBottomInfo",
                3 => "Style4-CenteredPopup",
                _ => "Unknown-FallbackStyle3"
            };
        }

        private string GetPositionDebugName(int position)
        {
            return position switch
            {
                0 => "TopRight",
                1 => "TopLeft",
                2 => "BottomLeft",
                3 => "BottomRight",
                _ => "Unknown"
            };
        }

        private int GetRandomWeightedIndex(List<int> weights)
        {
            int totalWeight = 0;
            for (int i = 0; i < weights.Count; i++)
            {
                totalWeight += Mathf.Max(0, weights[i]);
            }

            if (totalWeight <= 0) return 0;

            int randomValue = UnityEngine.Random.Range(0, totalWeight);
            int currentSum = 0;

            for (int i = 0; i < weights.Count; i++)
            {
                currentSum += Mathf.Max(0, weights[i]);
                if (randomValue < currentSum)
                {
                    return i;
                }
            }

            return 0;
        }

        private static List<int> GetClosePositionWeights(FsnAdUnitConfig config)
        {
            return new List<int>
            {
                config.closePositionRatio.topRight, config.closePositionRatio.topLeft,
                config.closePositionRatio.bottomLeft, config.closePositionRatio.bottomRight
            };
        }

        private int GetRandomWeightedIndexExcluding(List<int> weights, int excludedIndex)
        {
            if (weights == null || weights.Count == 0)
            {
                return 0;
            }

            if (excludedIndex < 0 || excludedIndex >= weights.Count)
            {
                return GetRandomWeightedIndex(weights);
            }

            int totalWeight = 0;
            for (int i = 0; i < weights.Count; i++)
            {
                if (i == excludedIndex)
                {
                    continue;
                }

                totalWeight += Mathf.Max(0, weights[i]);
            }

            if (totalWeight > 0)
            {
                int randomValue = UnityEngine.Random.Range(0, totalWeight);
                int currentSum = 0;

                for (int i = 0; i < weights.Count; i++)
                {
                    if (i == excludedIndex)
                    {
                        continue;
                    }

                    currentSum += Mathf.Max(0, weights[i]);
                    if (randomValue < currentSum)
                    {
                        return i;
                    }
                }
            }

            for (int i = 0; i < weights.Count; i++)
            {
                if (i != excludedIndex)
                {
                    return i;
                }
            }

            return 0;
        }

        public bool IsNativeReady(FsnAdType type)
        {
            if (!TryGetPreparedAd(type, out var info)) return false;

            bool isReady = (info.adInstance != null && info.adInstance.IsNativeAdReady())
                           || FindBestReadySlot(info) != null;
            info.isReady = isReady;
            return isReady;
        }

        public void ShowTrackedNativeWithFallback(FsnAdType type, Action onDone)
        {
            ShowTrackedNativeByType(type, onDone);
        }

        private void ShowTrackedNativeByType(FsnAdType adType, Action onDone)
        {
#if UNITY_ANDROID || UNITY_IOS
            if (!TryGetPreparedAd(adType, out var info))
            {
                SafeInvoke(onDone);
                return;
            }

            if (info.showingAdInstance != null)
            {
                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Bỏ qua ShowTrackedNative vì ad đang hiển thị. {info.GetDebugSummary()}");
                SafeInvoke(onDone);
                return;
            }

            PromoteBestReadySlot(adType, info);

            bool hasReadyAd = info.adInstance != null && info.adInstance.IsNativeAdReady();
            info.isReady = hasReadyAd;

            if (hasReadyAd)
            {
                Log(LogType.Log,
                    $"{_Tag}[FSN][{adType}] Sẵn sàng hiển thị Native Layout. {info.GetDebugSummary()}, OpenStorePosName={GetPositionDebugName(info.openStorePosition)}, ClosePosName={GetPositionDebugName(info.closePosition)}");

                Action nativeFinishedCallback = onDone;
                onDone = null;

                bool shouldPauseUnityGameplay = adType != FsnAdType.Collapsible;

                FsnAd showingAdInstance = info.adInstance;
                info.showingAdInstance = showingAdInstance;
                info.isReady = false;
                info.isLoading = false;

                int showSequence = ++info.showSequence;
                bool completionHandled = false;

                info.lifecycleNativeFinishedCallback = adType != FsnAdType.Collapsible ? nativeFinishedCallback : null;
                info.lifecycleShowingSequence = showSequence;
                info.lifecycleForceCompleted = false;

                if (shouldPauseUnityGameplay)
                {
                    PauseUnityGameplayForFsnNative();
                }

                try
                {
                    Log(LogType.Log,
                        $"{_Tag}[FSN][{adType}] Gọi ShowNativeAd với layout: {info.GetDebugSummary()}. Instance={showingAdInstance.GetDebugSummary()}");
                    ValidatePositionsBeforeShow(adType, info);

                    FsnAdUnitConfig showConfig = _fsnAdsConfigsData?.GetConfig(adType);
                    int[] closePositionWeights = showConfig != null
                        ? GetClosePositionWeights(showConfig).ToArray()
                        : null;

                    showingAdInstance.ShowNativeAd(errorMessage =>
                    {
                        if (completionHandled)
                        {
                            Log(LogType.Log, $"{_Tag}[FSN][{adType}] Bỏ qua callback đóng bị lặp. Seq={showSequence}");
                            return;
                        }

                        if (info.showSequence != showSequence)
                        {
                            Log(LogType.Log, $"{_Tag}[FSN][{adType}] Bỏ qua callback đóng của lượt show cũ. CallbackSeq={showSequence}, CurrentSeq={info.showSequence}");
                            return;
                        }

                        if (info.lifecycleForceCompleted && info.lifecycleShowingSequence == showSequence)
                        {
                            completionHandled = true;
                            Log(LogType.Log, $"{_Tag}[FSN][{adType}] Bỏ qua callback native muộn vì lifecycle recovery đã xử lý. Seq={showSequence}");
                            return;
                        }

                        completionHandled = true;
                        bool shouldNotifyHidden = false;

                        try
                        {
                            if (adType == FsnAdType.Collapsible)
                            {
                                if (info.showSequence != showSequence)
                                {
                                    Log(LogType.Log,
                                        $"{_Tag}[FSN][Collapsible] Bỏ qua callback đóng của lượt show cũ. CallbackSeq={showSequence}, CurrentSeq={info.showSequence}");
                                    return;
                                }
                            }

                            if (string.IsNullOrEmpty(errorMessage))
                            {
                                Log(LogType.Log, $"{_Tag}[FSN][{adType}] Quảng cáo đã kết thúc và đóng thành công.");
                            }
                            else
                            {
                                Log(LogType.Warning,
                                    $"{_Tag}[FSN][{adType}] Quảng cáo kết thúc với thông báo: {errorMessage}");

#if UNITY_IOS && !UNITY_EDITOR
                                ForceHideFsnOverlayNow(
                                    $"{adType}-native-show-error-{errorMessage}",
                                    cleanupIosNativeContainers: true
                                );
#endif
                            }

                            if (ReferenceEquals(info.showingAdInstance, showingAdInstance))
                            {
                                info.showingAdInstance = null;
                            }

                            if (ReferenceEquals(info.adInstance, showingAdInstance))
                            {
                                info.adInstance = null;
                            }

                            info.isReady = false;
                            info.isLoading = false;

                            DestroyFsnAd(showingAdInstance);

                            Log(LogType.Log, $"{_Tag}[FSN][{adType}] Bắt đầu nạp ad kế tiếp sau khi ad đã đóng. Seq={showSequence}");
                            PrepareNextAd(adType);

                            shouldNotifyHidden = true;
                        }
                        finally
                        {
                            if (info.lifecycleShowingSequence == showSequence)
                            {
                                info.lifecycleNativeFinishedCallback = null;
                                info.lifecycleForceCompleted = false;
                                info.lifecycleShowingSequence = 0;
                            }

                            if (shouldPauseUnityGameplay)
                            {
                                ResumeUnityGameplayAfterFsnNative();
                            }

                            if (shouldNotifyHidden)
                            {
                                OnNativeAdHiddenSafe(adType);
                            }

                            if (adType != FsnAdType.Collapsible)
                            {
                                SafeInvoke(nativeFinishedCallback);
                            }
                        }
                    }, info.openStorePosition, info.closePosition, closePositionWeights);

                    if (adType != FsnAdType.Collapsible)
                    {
                        ScheduleHideOverlayAfterNativeShown(adType);

                        StartNativeShowCompletionWatchdog(adType, showSequence, showingAdInstance);
                    }
                    else
                    {
                        SafeInvoke(nativeFinishedCallback);

                        if (ReferenceEquals(info.adInstance, showingAdInstance))
                        {
                            info.adInstance = null;
                        }
                    }
                }
                catch (Exception e)
                {
                    LogException(e);

#if UNITY_IOS && !UNITY_EDITOR
                    ForceHideFsnOverlayNow(
                        $"{adType}-show-exception",
                        cleanupIosNativeContainers: true
                    );
#endif

                    if (ReferenceEquals(info.showingAdInstance, showingAdInstance))
                    {
                        info.showingAdInstance = null;
                    }

                    if (ReferenceEquals(info.adInstance, showingAdInstance))
                    {
                        info.adInstance = null;
                    }

                    info.isReady = false;
                    info.isLoading = false;

                    DestroyFsnAd(showingAdInstance);

                    if (info.lifecycleShowingSequence == showSequence)
                    {
                        info.lifecycleNativeFinishedCallback = null;
                        info.lifecycleForceCompleted = false;
                        info.lifecycleShowingSequence = 0;
                    }

                    if (shouldPauseUnityGameplay)
                    {
                        ResumeUnityGameplayAfterFsnNative();
                    }

                    if (!completionHandled)
                    {
                        completionHandled = true;
                        SafeInvoke(nativeFinishedCallback);
                    }

                    SafeInvoke(() => PrepareNextAd(adType));
                }
            }
            else
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][{adType}] Không có ad sẵn sàng để hiển thị. IsLoading={info.isLoading}, HasInstance={info.adInstance != null}. Không gọi Hide/Show xuống native.");

#if UNITY_IOS && !UNITY_EDITOR
                ForceHideFsnOverlayNow(
                    $"{adType}-show-no-ready",
                    cleanupIosNativeContainers: true
                );
#endif

                SafeInvoke(onDone);
                info.isReady = false;

                if (!info.isLoading)
                {
                    PrepareNextAd(adType);
                }
                else
                {
                    Log(LogType.Log, $"{_Tag}[FSN][{adType}] Giữ nguyên request đang load, chờ OnNativeAdReady.");
                }
            }
#else
            onDone?.Invoke();
#endif
        }

        public void SetNativeShownOverlayHold(int minFrames, float seconds)
        {
            _nativeShownOverlayHoldMinFrames = Mathf.Max(0, minFrames);
            _nativeShownOverlayHoldSeconds = Mathf.Max(0f, seconds);

            Log(LogType.Log,
                $"{_Tag}[FSN][Overlay] Cập nhật thời gian giữ overlay đen. " +
                $"MinFrames={_nativeShownOverlayHoldMinFrames}, Seconds={_nativeShownOverlayHoldSeconds}");
        }

        private void ScheduleHideOverlayAfterNativeShown(FsnAdType adType)
        {
            StopScheduledOverlayHide($"reschedule-{adType}");

            _hideOverlayAfterNativeShownCoroutine =
                StartCoroutine(HideOverlayAfterNativeShownCoroutine(adType));

            Log(LogType.Log,
                $"{_Tag}[FSN][{adType}][Overlay] Hẹn tắt overlay đen sau khi FSN hiện. " +
                $"MinFrames={_nativeShownOverlayHoldMinFrames}, HoldSeconds={_nativeShownOverlayHoldSeconds}");
        }

        private void StopScheduledOverlayHide(string reason)
        {
            if (_hideOverlayAfterNativeShownCoroutine == null)
            {
                return;
            }

            StopCoroutine(_hideOverlayAfterNativeShownCoroutine);
            _hideOverlayAfterNativeShownCoroutine = null;

            Log(LogType.Log, $"{_Tag}[FSN][Overlay] Huỷ lịch tắt overlay đen. Reason={reason}");
        }

        private IEnumerator HideOverlayAfterNativeShownCoroutine(FsnAdType adType)
        {
            for (int i = 0; i < _nativeShownOverlayHoldMinFrames; i++)
            {
#if UNITY_IOS && !UNITY_EDITOR
                yield return null;
#else
                yield return new WaitForEndOfFrame();
#endif
            }

            float holdSeconds = Mathf.Max(0f, _nativeShownOverlayHoldSeconds);
            if (holdSeconds > 0f)
            {
                yield return new WaitForSecondsRealtime(holdSeconds);
            }

            _hideOverlayAfterNativeShownCoroutine = null;

            Log(LogType.Log,
                $"{_Tag}[FSN][{adType}][Overlay] Tắt overlay đen sau khi FSN đã hiện. " +
                $"MinFrames={_nativeShownOverlayHoldMinFrames}, HoldSeconds={holdSeconds}");

            ForceHideFsnOverlayNow(
                "native-view-added",
                cleanupIosNativeContainers: false
            );

#if UNITY_IOS && !UNITY_EDITOR
            CancelIosNativeTransitionOverlayFailsafe("native-view-added");
#endif
        }

        private const float _NATIVE_SHOW_COMPLETION_TIMEOUT_SECONDS = 60f;
        private const float _NATIVE_SHOW_HIDE_GRACE_SECONDS = 2f;

        private float _nativeShowCompletionTimeoutSeconds = _NATIVE_SHOW_COMPLETION_TIMEOUT_SECONDS;

        public void SetNativeShowCompletionTimeout(float seconds)
        {
            _nativeShowCompletionTimeoutSeconds = seconds;

            Log(LogType.Log,
                $"{_Tag}[FSN][Watchdog] Cập nhật timeout chờ callback đóng Native. Seconds={seconds}");
        }

        private void StartNativeShowCompletionWatchdog(FsnAdType adType, int showSequence, FsnAd instance)
        {
            if (_nativeShowCompletionTimeoutSeconds <= 0f)
            {
                return;
            }

            StartCoroutine(NativeShowCompletionWatchdogCoroutine(adType, showSequence, instance));
        }

        private bool IsNativeShowStillPending(FsnAdType adType, int showSequence, FsnAd instance)
        {
            if (!_preparedAds.TryGetValue(adType, out var info))
            {
                return false;
            }

            return info.showSequence == showSequence &&
                   ReferenceEquals(info.showingAdInstance, instance);
        }

        private IEnumerator NativeShowCompletionWatchdogCoroutine(
            FsnAdType adType, int showSequence, FsnAd instance)
        {
            yield return new WaitForSecondsRealtime(_nativeShowCompletionTimeoutSeconds);

            if (!IsNativeShowStillPending(adType, showSequence, instance))
            {
                yield break;
            }

            Log(LogType.Error,
                $"{_Tag}[FSN][{adType}][Watchdog] Quá {_nativeShowCompletionTimeoutSeconds}s chưa nhận " +
                $"callback đóng của lượt show Seq={showSequence}. Thử HideNativeAd để gỡ native đang kẹt. " +
                $"Target={instance?.GetDebugSummary()}");

            try
            {
                HideTrackedNative(adType);
            }
            catch (Exception e)
            {
                LogException(e);
            }

            yield return new WaitForSecondsRealtime(_NATIVE_SHOW_HIDE_GRACE_SECONDS);

            if (!IsNativeShowStillPending(adType, showSequence, instance))
            {
                yield break;
            }

            Log(LogType.Error,
                $"{_Tag}[FSN][{adType}][Watchdog] HideNativeAd vẫn không gỡ được (không có callback đóng). " +
                $"Tự giải phóng state C# và hoàn tất flow để game không kẹt. Seq={showSequence}");

            try
            {
                ForceCompleteStuckNativeShow(adType, showSequence, instance);
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private void ForceCompleteStuckNativeShow(FsnAdType adType, int showSequence, FsnAd instance)
        {
            if (!_preparedAds.TryGetValue(adType, out var info))
            {
                return;
            }

            Action callback = info.lifecycleShowingSequence == showSequence
                ? info.lifecycleNativeFinishedCallback
                : null;

            if (ReferenceEquals(info.showingAdInstance, instance))
            {
                info.showingAdInstance = null;
            }

            if (ReferenceEquals(info.adInstance, instance))
            {
                info.adInstance = null;
            }

            info.isReady = false;
            info.isLoading = false;

            info.lifecycleNativeFinishedCallback = null;
            info.lifecycleForceCompleted = true;
            info.lifecycleShowingSequence = showSequence;

            ResumeUnityGameplayAfterFsnNative();

            ForceHideFsnOverlayNow(
                $"watchdog-stuck-{adType}",
                cleanupIosNativeContainers: true
            );

            SafeInvoke(() => PrepareNextAd(adType));
            OnNativeAdHiddenSafe(adType);
            SafeInvoke(callback);
        }

        private void ShowFsnOverlaySafely(string reason)
        {
            try
            {
                FsnAdOverlay.isAdOnScreen ??= IsAnyAdOnScreen;
                FsnAdOverlay.Instance.Show();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private void ForceHideFsnOverlayNow(
            string reason,
            bool cleanupIosNativeContainers)
        {
            StopScheduledOverlayHide(reason);

#if UNITY_IOS && !UNITY_EDITOR
            if (cleanupIosNativeContainers)
            {
                try
                {
                    FsnAdIOS_ForceDismissVisibleNativeContainers();
                }
                catch (Exception e)
                {
                    Log(LogType.Warning,
                        $"{_Tag}[FSN][iOS NativeCleanup] Failed. " +
                        $"Reason={reason}, Error={e.Message}");
                }
            }
#endif

            try
            {
                FsnAdOverlay.Instance.Hide();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private void BeginIosNativeTransitionOverlayFailsafe(string reason)
        {
#if UNITY_IOS && !UNITY_EDITOR
            _iosNativeTransitionOverlayToken++;
            int token = _iosNativeTransitionOverlayToken;

            if (_iosNativeTransitionOverlayFailsafeCoroutine != null)
            {
                StopCoroutine(_iosNativeTransitionOverlayFailsafeCoroutine);
                _iosNativeTransitionOverlayFailsafeCoroutine = null;
            }

            _iosNativeTransitionOverlayPending = true;
            _iosNativeTransitionOverlayFailsafeCoroutine =
                StartCoroutine(IosNativeTransitionOverlayFailsafeCoroutine(token, reason));

            Log(LogType.Log,
                $"{_Tag}[FSN][iOS OverlayFailsafe] Armed. Token={token}, " +
                $"Timeout={IosNativeTransitionOverlayTimeoutSeconds}s, Reason={reason}");
#endif
        }

        private IEnumerator IosNativeTransitionOverlayFailsafeCoroutine(int token, string reason)
        {
            yield return new WaitForSecondsRealtime(
                IosNativeTransitionOverlayTimeoutSeconds
            );

#if UNITY_IOS && !UNITY_EDITOR
            if (!_iosNativeTransitionOverlayPending ||
                token != _iosNativeTransitionOverlayToken)
            {
                yield break;
            }

            _iosNativeTransitionOverlayPending = false;
            _iosNativeTransitionOverlayFailsafeCoroutine = null;

            Log(LogType.Warning,
                $"{_Tag}[FSN][iOS OverlayFailsafe] Timeout reached. " +
                $"Force hide overlay. Token={token}, Reason={reason}");

            ForceHideFsnOverlayNow(
                $"ios-timeout-{reason}",
                cleanupIosNativeContainers: false
            );
#endif
        }

        private void CancelIosNativeTransitionOverlayFailsafe(string reason)
        {
#if UNITY_IOS && !UNITY_EDITOR
            _iosNativeTransitionOverlayPending = false;
            _iosNativeTransitionOverlayToken++;

            if (_iosNativeTransitionOverlayFailsafeCoroutine != null)
            {
                StopCoroutine(_iosNativeTransitionOverlayFailsafeCoroutine);
                _iosNativeTransitionOverlayFailsafeCoroutine = null;
            }

            Log(LogType.Log,
                $"{_Tag}[FSN][iOS OverlayFailsafe] Cancelled. Reason={reason}");
#endif
        }

        private void ForceHidePendingIosTransitionOverlayOnResume(string reason)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (!_iosNativeTransitionOverlayPending)
            {
                return;
            }

            _iosNativeTransitionOverlayPending = false;
            _iosNativeTransitionOverlayToken++;

            if (_iosNativeTransitionOverlayFailsafeCoroutine != null)
            {
                StopCoroutine(_iosNativeTransitionOverlayFailsafeCoroutine);
                _iosNativeTransitionOverlayFailsafeCoroutine = null;
            }

            Log(LogType.Warning,
                $"{_Tag}[FSN][iOS OverlayFailsafe] App resumed while native " +
                $"transition overlay was pending. Force hide. Reason={reason}");

            ForceHideFsnOverlayNow(
                $"ios-resume-{reason}",
                cleanupIosNativeContainers: false
            );
#endif
        }

        private void PauseUnityGameplayForFsnNative()
        {
            if (_fsnNativePauseDepth == 0)
            {
                _fsnSavedTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
                _fsnSavedAudioPause = AudioListener.pause;

                //Time.timeScale = 0f;
                //AudioListener.pause = true;

                Log(LogType.Log, $"{_Tag}[FSN] Unity gameplay paused for FSN Native Ad.");
            }

            _fsnNativePauseDepth++;
        }

        private void ResumeUnityGameplayAfterFsnNative()
        {
            if (_fsnNativePauseDepth <= 0)
            {
                return;
            }

            _fsnNativePauseDepth--;

            if (_fsnNativePauseDepth == 0)
            {
                //Time.timeScale = _fsnSavedTimeScale;
                //AudioListener.pause = _fsnSavedAudioPause;
                _fsnNativePausedDuringApplicationBackground = false;

                Log(LogType.Log, $"{_Tag}[FSN] Unity gameplay resumed after FSN Native Ad.");
            }
        }

        private void RecoverFsnNativePauseAfterApplicationResume(string reason)
        {
            if (!_fsnNativePausedDuringApplicationBackground && _fsnNativePauseDepth <= 0)
            {
                return;
            }

            if (_fsnNativeResumeRecoveryCoroutine != null)
            {
                StopCoroutine(_fsnNativeResumeRecoveryCoroutine);
            }

            _fsnNativeResumeRecoveryCoroutine = StartCoroutine(RecoverFsnNativePauseAfterApplicationResumeCoroutine(reason));
        }

        private IEnumerator RecoverFsnNativePauseAfterApplicationResumeCoroutine(string reason)
        {
            yield return null;
            yield return null;
            yield return new WaitForEndOfFrame();

            if (!_fsnNativePausedDuringApplicationBackground && _fsnNativePauseDepth <= 0)
            {
                _fsnNativeResumeRecoveryCoroutine = null;
                yield break;
            }

            Log(LogType.Warning,
                $"{_Tag}[FSN][Lifecycle] Resume while FSN Native may still be showing. Reason={reason}, PauseDepth={_fsnNativePauseDepth}, TimeScale={Time.timeScale}");

            if (HasShowingNonCollapsibleNativeAd())
            {
                KeepUnityGameplayPausedForShowingFsnNative(reason);

                if (_nativeShowCompletionTimeoutSeconds > 0f)
                {
                    Log(LogType.Log,
                        $"{_Tag}[FSN][Lifecycle] Native still showing after resume. Wait for close callback, watchdog will handle if stuck. Reason={reason}");
                }
                else
                {
                    yield return new WaitForSecondsRealtime(0.5f);

                    if (HasShowingNonCollapsibleNativeAd())
                    {
                        Log(LogType.Warning,
                            $"{_Tag}[FSN][Lifecycle] Native still marked as showing after resume, no native callback and watchdog disabled. Force clear C# state and resume. Reason={reason}");

                        ForceCompleteLostNativeStateAfterResume(reason);
                    }
                }

                _fsnNativePausedDuringApplicationBackground = false;
                _fsnNativeResumeRecoveryCoroutine = null;
                yield break;
            }

            Log(LogType.Warning,
                $"{_Tag}[FSN][Lifecycle] No showing FSN Native found after resume. Force resume gameplay only. Reason={reason}");

            ForceResumeUnityGameplayAfterFsnNative(reason);

            try
            {
                ForceHideFsnOverlayNow(
                    $"lifecycle-{reason}",
                    cleanupIosNativeContainers: true
                );
            }
            catch (Exception e)
            {
                Log(LogType.Warning, $"{_Tag}[FSN][Lifecycle] Hide overlay failed during force resume: {e.Message}");
            }

            _fsnNativePausedDuringApplicationBackground = false;
            _fsnNativeResumeRecoveryCoroutine = null;
        }

        private void ValidatePositionsBeforeShow(FsnAdType adType, PreparedAdInfo info)
        {
            if (adType == FsnAdType.Collapsible ||
                (info.nativeType != FsnNativeAdType.Native && info.nativeType != FsnNativeAdType.NativeFakeClose) ||
                info.openStorePosition != info.closePosition)
            {
                return;
            }

            FsnAdUnitConfig config = _fsnAdsConfigsData?.GetConfig(adType);

            if (config == null)
            {
                info.closePosition = info.openStorePosition ^ 1;
                return;
            }

            var closeWeights = GetClosePositionWeights(config);

            int oldClosePosition = info.closePosition;

            info.closePosition = GetRandomWeightedIndexExcluding(
                closeWeights,
                info.openStorePosition
            );

            Log(LogType.Warning,
                $"{_Tag}[FSN][{adType}] Close position overlapped OpenStore before Show. " +
                $"OpenStore={info.openStorePosition}" +
                $"({GetPositionDebugName(info.openStorePosition)}), " +
                $"OldClose={oldClosePosition}" +
                $"({GetPositionDebugName(oldClosePosition)}), " +
                $"NewClose={info.closePosition}" +
                $"({GetPositionDebugName(info.closePosition)})"
            );
        }

        private bool HasShowingNonCollapsibleNativeAd()
        {
            foreach (var pair in _preparedAds)
            {
                FsnAdType adType = pair.Key;

                if (adType == FsnAdType.Collapsible)
                {
                    continue;
                }

                PreparedAdInfo info = pair.Value;
                if (info.showingAdInstance != null)
                {
                    return true;
                }
            }

            return false;
        }

        private void KeepUnityGameplayPausedForShowingFsnNative(string reason)
        {
            if (_fsnNativePauseDepth <= 0)
            {
                _fsnNativePauseDepth = 1;
            }

            //Time.timeScale = 0f;
            //AudioListener.pause = true;

            Log(LogType.Warning,
                $"{_Tag}[FSN][Lifecycle] Keep Unity gameplay paused because FSN Native is still showing. Reason={reason}, PauseDepth={_fsnNativePauseDepth}, TimeScale={Time.timeScale}");
        }

        private void ForceResumeUnityGameplayAfterFsnNative(string reason)
        {
            bool wasPausedByFsnNative = _fsnNativePauseDepth > 0 || Mathf.Approximately(Time.timeScale, 0f);

            if (!wasPausedByFsnNative)
            {
                return;
            }

            _fsnNativePauseDepth = 0;

            //Time.timeScale = _fsnSavedTimeScale > 0f ? _fsnSavedTimeScale : 1f;
            //AudioListener.pause = _fsnSavedAudioPause;

            Log(LogType.Warning, $"{_Tag}[FSN][Lifecycle] Force resume Unity gameplay after FSN Native. Reason={reason}, RestoredTimeScale={Time.timeScale}, RestoredAudioPause={AudioListener.pause}");
        }

        public void HideTrackedNative(FsnAdType type)
        {
            if (!_preparedAds.TryGetValue(type, out var info))
            {
                return;
            }

            FsnAd targetAd = info.showingAdInstance;

            if (targetAd == null)
            {
                Log(LogType.Log,
                    $"{_Tag}[FSN][{type}] HideTrackedNative ignored vì không có ad đang hiển thị. {info.GetDebugSummary()}");
                return;
            }

            Log(LogType.Log,
                $"{_Tag}[FSN][{type}] HideTrackedNative target đang hiển thị. Prepared={info.GetDebugSummary()}, Target={targetAd.GetDebugSummary()}");

            try
            {
                targetAd.HideNativeAd();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private void LogToFirebase(string adFormat, string adSource, string adUnitId, long valueMicros,
            string currencyCode)
        {
            double revenue = valueMicros / 1_000_000.0;
            Parameter[] parameters =
            {
                new Parameter("ad_platform", "AdMob"),
                new Parameter("ad_source", adSource ?? ""),
                new Parameter("ad_unit_id", adUnitId ?? ""),
                new Parameter("ad_format", adFormat),
                new Parameter("currency", currencyCode ?? ""),
                new Parameter("value", revenue)
            };
            FirebaseAnalytics.LogEvent("ad_impression", parameters);
        }

        private void LogToAppsFlyer(string adFormat, string adSource, string adUnitId, long valueMicros,
            string currencyCode, string placement = "")
        {
            double revenue = valueMicros / 1_000_000.0;
            var additionalParams = new Dictionary<string, string>
            {
                { AdRevenueScheme.AD_UNIT, adUnitId ?? "" },
                { AdRevenueScheme.AD_TYPE, adFormat ?? "" },
                { AdRevenueScheme.PLACEMENT, placement ?? "" }
            };
            var revenueData = new AFAdRevenueData(adSource ?? "admob", MediationNetwork.GoogleAdMob,
                currencyCode ?? "USD", revenue);
            AppsFlyer.logAdRevenue(revenueData, additionalParams);
        }

        private void LogAll(FsnAdType fsnType, string adFormat, string adSource, string adUnitId, long valueMicros,
            string currencyCode, string placement = "")
        {
            try
            {
                LogToFirebase(adFormat, adSource, adUnitId, valueMicros, currencyCode);
            }
            catch (Exception e)
            {
                LogException(e);
            }

            try
            {
                LogToAppsFlyer(adFormat, adSource, adUnitId, valueMicros, currencyCode, placement);
            }
            catch (Exception e)
            {
                LogException(e);
            }

            try
            {
                LogToBigData(fsnType, adSource, valueMicros, placement);
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private const string _BIGDATA_MEDIATION = "Admob";
        private const string _BIGDATA_UNKNOWN = "unknown";
        private const int _MAX_PENDING_AD_LOGS = 500;
        private static readonly List<PendingAdLog> _pendingAdLogs = new List<PendingAdLog>();

        private struct PendingAdLog
        {
            public FalconAdType type;
            public string where;
            public string precision;
            public string country;
            public double revenue;
            public string network;
            public string mediation;
            public int level;
        }

        private static void LogToBigData(FsnAdType fsnType, string adSource, long valueMicros, string placement)
        {
            FalconAdType adType = fsnType switch
            {
                FsnAdType.Interstitial => FalconAdType.Interstitial,
                FsnAdType.AdBreak => FalconAdType.Interstitial,
                FsnAdType.Rewarded => FalconAdType.Reward,
                FsnAdType.Aoa => FalconAdType.AppOpen,
                FsnAdType.Collapsible => FalconAdType.Banner,
                _ => FalconAdType.Interstitial
            };

            var pending = new PendingAdLog
            {
                type = adType,
                where = string.IsNullOrEmpty(placement) ? adType.ToString() : placement,
                precision = _BIGDATA_UNKNOWN,
                country = _BIGDATA_UNKNOWN,
                revenue = valueMicros / 1_000_000.0,
                network = string.IsNullOrEmpty(adSource) ? "AdMob" : adSource,
                mediation = _BIGDATA_MEDIATION,
                level = 0
            };

            if (FalconMain.InitComplete) SendAdLog(pending);
            else BufferAdLog(pending);
        }

        private static void SendAdLog(PendingAdLog log)
        {
            try
            {
                new FAdLog(log.type, log.where, log.precision, log.country,
                        log.revenue, log.network, log.mediation, log.level)
                    .Send();
            }
            catch (Exception e)
            {
                LogException(e);
            }
        }

        private static void BufferAdLog(PendingAdLog log)
        {
            if (_pendingAdLogs.Count >= _MAX_PENDING_AD_LOGS) _pendingAdLogs.RemoveAt(0);
            _pendingAdLogs.Add(log);
        }

        private static void OnFalconInitComplete(object sender, EventArgs e) => FlushPendingAdLogs();

        private static void FlushPendingAdLogs()
        {
            if (_pendingAdLogs.Count == 0) return;
            foreach (var log in _pendingAdLogs) SendAdLog(log);
            _pendingAdLogs.Clear();
        }

        #region show đơn giản (MAX + Meta AdMob + FSN native)

        // Tính cả interstitial nếu bật show chéo (AdmobMaxBridge.crossShowInterstitialForRewarded).
        public bool IsRewardedReady() => Falcon.Admob.AdmobMaxBridge.IsRewardedOrCrossReady();

        public bool IsInterstitialReady() => Falcon.Admob.AdmobMaxBridge.IsInterstitialReady();

        public void ShowRewarded(string where, Action onSuccess, Action onFailed = null)
        {
            if (!IsRewardedReady())
            {
                Log(LogType.Warning, $"{_Tag}[FSN][Rewarded] ShowRewarded('{where}') nhưng không có ad nào sẵn sàng.");
                onFailed?.Invoke();
                return;
            }

            Falcon.Admob.AdFlowGuard.BeginAdFlow();

            ShowRewardedThenNative(
                showRewarded: callbacks =>
                {
                    var shown = Falcon.Admob.AdmobMaxBridge.ShowRewarded(where,
                        onReward: callbacks.OnRewardReceived,
                        onHidden: callbacks.OnHidden,
                        onFailed: callbacks.OnDisplayFailed);

                    if (!shown) callbacks.OnDisplayFailed?.Invoke();
                },
                onSuccess: () =>
                {
                    Falcon.Admob.AdFlowGuard.EndAdFlow();
                    onSuccess?.Invoke();
                },
                onFailed: () =>
                {
                    Falcon.Admob.AdFlowGuard.EndAdFlow();
                    onFailed?.Invoke();
                });
        }

        public void ShowInterstitial(string where, Action onSuccess, Action onFailed = null)
        {
            if (!IsInterstitialReady())
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][Interstitial] ShowInterstitial('{where}') nhưng không có ad nào sẵn sàng.");
                onFailed?.Invoke();
                return;
            }

            Falcon.Admob.AdFlowGuard.BeginAdFlow();

            ShowInterstitialThenNative(
                showInterstitial: callbacks =>
                {
                    var shown = Falcon.Admob.AdmobMaxBridge.ShowInterstitial(where,
                        onHidden: callbacks.OnHidden,
                        onFailed: callbacks.OnDisplayFailed);

                    if (!shown) callbacks.OnDisplayFailed?.Invoke();
                },
                onSuccess: () =>
                {
                    Falcon.Admob.AdFlowGuard.EndAdFlow();
                    onSuccess?.Invoke();
                },
                onFailed: () =>
                {
                    Falcon.Admob.AdFlowGuard.EndAdFlow();
                    onFailed?.Invoke();
                });
        }

        #endregion

        #region watchdog chống kẹt overlay đen

        // Không có ad nào trên màn hình (chưa hiện / đã đóng) mà flow vẫn chưa xong sau ngần này giây
        // -> coi như SDK không trả callback: tắt overlay đen, kết thúc flow để game chạy tiếp.
        private const float _FLOW_IDLE_TIMEOUT_SECONDS = 8f;

        // Ad (MAX/AdMob/FSN native) báo đang hiển thị liên tục quá lâu -> coi như kẹt (mất callback đóng).
        private const float _FLOW_AD_ON_SCREEN_MAX_SECONDS = 120f;

        private bool _fullscreenFlowActive;
        private int _flowWatchdogToken;

        /// <summary>Đang có một lượt show rewarded/interstitial (+ native) chưa kết thúc.</summary>
        public bool IsFullscreenFlowActive => _fullscreenFlowActive;

        /// <summary>Đang có ad full-screen MAX/AdMob hoặc FSN native (trừ collapsible) trên màn hình.</summary>
        private bool IsAnyAdOnScreen()
        {
            try
            {
                if (Falcon.Admob.AdmobMaxBridge.IsFullscreenAdShowing) return true;

                foreach (var pair in _preparedAds)
                {
                    if (pair.Key == FsnAdType.Collapsible) continue;
                    if (pair.Value != null && pair.Value.showingAdInstance != null) return true;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            return false;
        }

        private int BeginFullscreenFlow(string tag, Action forceFinish)
        {
            _fullscreenFlowActive = true;
            int token = ++_flowWatchdogToken;
            StartCoroutine(FullscreenFlowWatchdog(tag, token, forceFinish));
            return token;
        }

        private void EndFullscreenFlow(int token)
        {
            if (token == 0 || token != _flowWatchdogToken) return;

            _flowWatchdogToken++; // vô hiệu coroutine watchdog của lượt này
            _fullscreenFlowActive = false;
        }

        private IEnumerator FullscreenFlowWatchdog(string tag, int token, Action forceFinish)
        {
            float idleSeconds = 0f;
            float onScreenSeconds = 0f;

            while (true)
            {
                yield return null;
                if (token != _flowWatchdogToken) yield break;

                // Kẹp dt: frame đầu sau khi app quay lại foreground có unscaledDeltaTime rất lớn.
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.25f);
                string reason;

                if (IsAnyAdOnScreen())
                {
                    idleSeconds = 0f;
                    onScreenSeconds += dt;
                    if (onScreenSeconds < _FLOW_AD_ON_SCREEN_MAX_SECONDS) continue;
                    reason = $"ad-on-screen>{_FLOW_AD_ON_SCREEN_MAX_SECONDS}s";
                }
                else
                {
                    onScreenSeconds = 0f;
                    idleSeconds += dt;
                    if (idleSeconds < _FLOW_IDLE_TIMEOUT_SECONDS) continue;
                    reason = $"no-callback>{_FLOW_IDLE_TIMEOUT_SECONDS}s";
                }

                Log(LogType.Error,
                    $"{_Tag}[FSN][{tag}][Watchdog] Flow kẹt ({reason}) -> tắt overlay đen + ép kết thúc flow để game không bị treo.");

                _flowWatchdogToken++;
                _fullscreenFlowActive = false;

                ForceHideFsnOverlayNow($"{tag}-watchdog-{reason}", cleanupIosNativeContainers: true);
                SafeInvoke(forceFinish);
                yield break;
            }
        }

        #endregion

        public void ShowRewardedThenNative(FsnShowRewardedDelegate showRewarded, Action onSuccess,
            Action onFailed = null)
        {
            if (_fullscreenFlowActive)
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][Rewarded] Đang có lượt show khác chưa xong -> từ chối lượt này (tránh show chồng).");
                onFailed?.Invoke();
                return;
            }

            bool isRewardedReceived = false;
            bool blackOverlayShown = false;
            int flowToken = 0;

            void ShowBlackOverlayBeforeMax()
            {
                if (blackOverlayShown)
                {
                    return;
                }

#if UNITY_IOS && !UNITY_EDITOR
                CancelIosNativeTransitionOverlayFailsafe("rewarded-max-start");
#endif
                blackOverlayShown = true;
                ShowFsnOverlaySafely("rewarded-before-max");

                Log(LogType.Log,
                    $"{_Tag}[FSN][Rewarded] Hiện overlay đen trước khi show MAX để che toàn bộ chuyển cảnh MAX -> Native.");
            }

            void HideBlackOverlay(
                string reason,
                bool cleanupIosNativeContainers = false)
            {
                blackOverlayShown = false;
#if UNITY_IOS && !UNITY_EDITOR
                CancelIosNativeTransitionOverlayFailsafe($"rewarded-hide-{reason}");
#endif
                ForceHideFsnOverlayNow(
                    $"rewarded-{reason}",
                    cleanupIosNativeContainers
                );

                Log(LogType.Log, $"{_Tag}[FSN][Rewarded] Ẩn overlay đen. Reason={reason}");
            }

            if (showRewarded == null)
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][Rewarded] showRewarded delegate is null. Không thể hiển thị MAX.");
                HideBlackOverlay("showRewarded-null", cleanupIosNativeContainers: true);
                onFailed?.Invoke();
                return;
            }

            var flow = new FsnRewardedNativeFlow(
                showRewarded: callbacks =>
                {
                    var wrappedCallbacks = new FsnRewardedCallbacks(
                        onRewardReceived: () =>
                        {
                            isRewardedReceived = true;
                            callbacks.OnRewardReceived();
                        },
                        onHidden: () => { callbacks.OnHidden(); },
                        onDisplayFailed: () => { callbacks.OnDisplayFailed(); }
                    );

                    showRewarded.Invoke(wrappedCallbacks);
                },
                showNative: onNativeDone =>
                {
#if UNITY_IOS && !UNITY_EDITOR
                    BeginIosNativeTransitionOverlayFailsafe(
                        "rewarded-max-hidden-to-native"
                    );
#endif
                    bool nativeStepCompleted = false;

                    void FinishNativeStep()
                    {
                        if (nativeStepCompleted)
                        {
                            return;
                        }

                        nativeStepCompleted = true;
                        HideBlackOverlay("native-step-finished");
                        onNativeDone?.Invoke();
                    }

                    try
                    {
                        bool nativeReady = IsNativeReady(FsnAdType.Rewarded);

                        if (!nativeReady)
                        {
                            Log(LogType.Warning,
                                $"{_Tag}[FSN][Rewarded] MAX đã đóng nhưng Native chưa ready. " +
                                "Ẩn overlay ngay và bỏ qua lượt Native này.");

                            HideBlackOverlay("native-not-ready-after-max", cleanupIosNativeContainers: true);

                            ShowTrackedNativeWithFallback(
                                FsnAdType.Rewarded,
                                onDone: FinishNativeStep);
                            return;
                        }

                        ShowTrackedNativeWithFallback(
                            FsnAdType.Rewarded,
                            onDone: FinishNativeStep);
                    }
                    catch (Exception e)
                    {
                        LogException(e);
                        FinishNativeStep();
                    }
                },
                onSuccess: () =>
                {
                    EndFullscreenFlow(flowToken);
                    HideBlackOverlay("rewarded-flow-success");

                    if (isRewardedReceived)
                    {
                        onSuccess?.Invoke();
                    }
                    else
                    {
                        onFailed?.Invoke();
                    }
                },
                onFailed: () =>
                {
                    EndFullscreenFlow(flowToken);
                    HideBlackOverlay("rewarded-flow-failed", cleanupIosNativeContainers: true);
                    onFailed?.Invoke();
                }
            );

            try
            {
                // Bật watchdog TRƯỚC flow.Start(): Start có thể kết thúc đồng bộ (vd không có ad).
                flowToken = BeginFullscreenFlow("Rewarded", () => flow.ForceFinish("watchdog"));
                ShowBlackOverlayBeforeMax();
                flow.Start();
            }
            catch (Exception e)
            {
                LogException(e);
                // Kết thúc qua flow để callback game chỉ chạy đúng 1 lần (onFailed wrapper tự tắt overlay + watchdog).
                flow.ForceFinish("exception");
            }
        }

        public void ShowInterstitialThenNative(FsnShowInterstitialDelegate showInterstitial, Action onSuccess,
            Action onFailed = null)
        {
            if (_fullscreenFlowActive)
            {
                Log(LogType.Warning,
                    $"{_Tag}[FSN][Interstitial] Đang có lượt show khác chưa xong -> từ chối lượt này (tránh show chồng).");
                onFailed?.Invoke();
                return;
            }

            bool nativeStarted = false;
            bool finished = false;
            bool blackOverlayShown = false;
            int flowToken = 0;

            void ShowBlackOverlayBeforeMax()
            {
                if (blackOverlayShown)
                {
                    return;
                }

#if UNITY_IOS && !UNITY_EDITOR
                CancelIosNativeTransitionOverlayFailsafe("interstitial-max-start");
#endif
                blackOverlayShown = true;
                ShowFsnOverlaySafely("interstitial-before-max");

                Log(LogType.Log,
                    $"{_Tag}[FSN][Interstitial] Hiện overlay đen trước khi show MAX để che toàn bộ chuyển cảnh MAX -> Native.");
            }

            void HideBlackOverlay(
                string reason,
                bool cleanupIosNativeContainers = false)
            {
                blackOverlayShown = false;
#if UNITY_IOS && !UNITY_EDITOR
                CancelIosNativeTransitionOverlayFailsafe($"interstitial-hide-{reason}");
#endif
                ForceHideFsnOverlayNow(
                    $"interstitial-{reason}",
                    cleanupIosNativeContainers
                );

                Log(LogType.Log,
                    $"{_Tag}[FSN][Interstitial] Ẩn overlay đen. " +
                    $"Reason={reason}, CleanupNative={cleanupIosNativeContainers}");
            }

            void FinishSuccess()
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                EndFullscreenFlow(flowToken);
                HideBlackOverlay("flow-success");
                onSuccess?.Invoke();
            }

            void FinishFailed()
            {
                if (finished)
                {
                    return;
                }

                finished = true;
                EndFullscreenFlow(flowToken);
                HideBlackOverlay("flow-failed", cleanupIosNativeContainers: true);
                onFailed?.Invoke();
            }

            void OnHidden()
            {
                if (finished || nativeStarted)
                {
                    return;
                }

                nativeStarted = true;

#if UNITY_IOS && !UNITY_EDITOR
                BeginIosNativeTransitionOverlayFailsafe(
                    "interstitial-max-hidden-to-native"
                );
#endif

                try
                {
                    bool nativeReady = IsNativeReady(FsnAdType.Interstitial);

                    if (!nativeReady)
                    {
                        Log(LogType.Warning,
                            $"{_Tag}[FSN][Interstitial] MAX đã đóng nhưng Native chưa ready. " +
                            "Ẩn overlay ngay và bỏ qua lượt Native này.");

                        HideBlackOverlay("native-not-ready-after-max", cleanupIosNativeContainers: true);

                        ShowTrackedNativeWithFallback(
                            FsnAdType.Interstitial,
                            onDone: FinishSuccess);
                        return;
                    }

                    ShowTrackedNativeWithFallback(
                        FsnAdType.Interstitial,
                        onDone: FinishSuccess);
                }
                catch (Exception e)
                {
                    LogException(e);
                    FinishFailed();
                }
            }

            void OnDisplayFailed()
            {
                if (finished)
                {
                    return;
                }

                FinishFailed();
            }

            var callbacks = new FsnInterstitialCallbacks(
                onHidden: OnHidden,
                onDisplayFailed: OnDisplayFailed);

            try
            {
                if (showInterstitial == null)
                {
                    Log(LogType.Warning,
                        $"{_Tag}[FSN][Interstitial] showInterstitial delegate is null. Không thể hiển thị MAX.");
                    FinishFailed();
                    return;
                }

                // Bật watchdog TRƯỚC khi show: show có thể kết thúc đồng bộ (vd không có ad).
                flowToken = BeginFullscreenFlow("Interstitial", FinishFailed);
                ShowBlackOverlayBeforeMax();
                showInterstitial.Invoke(callbacks);
            }
            catch (Exception e)
            {
                LogException(e);
                FinishFailed();
            }
        }

        private void ForceCompleteLostNativeStateAfterResume(string reason)
        {
            foreach (var pair in _preparedAds.ToList())
            {
                FsnAdType adType = pair.Key;

                if (adType == FsnAdType.Collapsible)
                {
                    continue;
                }

                PreparedAdInfo info = pair.Value;
                FsnAd showingAdInstance = info.showingAdInstance;

                if (showingAdInstance == null)
                {
                    continue;
                }

                Log(LogType.Warning,
                    $"{_Tag}[FSN][{adType}][Lifecycle] Native view seems lost after resume. Clear C# state only, do NOT call HideNativeAd. Reason={reason}, Prepared={info.GetDebugSummary()}, Target={showingAdInstance.GetDebugSummary()}");

                Action callback = info.lifecycleNativeFinishedCallback;

                if (ReferenceEquals(info.showingAdInstance, showingAdInstance))
                {
                    info.showingAdInstance = null;
                }

                if (ReferenceEquals(info.adInstance, showingAdInstance))
                {
                    info.adInstance = null;
                }

                info.lifecycleNativeFinishedCallback = null;
                info.lifecycleForceCompleted = true;

                info.isReady = false;
                info.isLoading = false;

                SafeInvoke(() => PrepareNextAd(adType));
                OnNativeAdHiddenSafe(adType);
                SafeInvoke(callback);
            }

            ForceResumeUnityGameplayAfterFsnNative(reason);
        }
    }

    public class FsnAdsConfig : FalconConfig
    {
        public string moMulFsnAdsConfigsVer2;

        public string moMulFsnAdsConfigs;
        public string moMulListCampaignIdsConfigs;
        public bool moMulEnableCampaignFilter;
    }

    [Serializable]
    public class FsnAdsConfigsData
    {
        public FsnAdUnitConfig interstitial = new FsnAdUnitConfig();
        public FsnAdUnitConfig rewarded = new FsnAdUnitConfig();
        public FsnAdUnitConfig collapsible = new FsnAdUnitConfig();
        public FsnAdUnitConfig aoa = new FsnAdUnitConfig();
        public FsnAdUnitConfig adBreak = new FsnAdUnitConfig();

        public FsnAdUnitConfig GetConfig(FsnAdType type)
        {
            return type switch
            {
                FsnAdType.Interstitial => interstitial,
                FsnAdType.Rewarded => rewarded,
                FsnAdType.Collapsible => collapsible,
                FsnAdType.Aoa => aoa,
                FsnAdType.AdBreak => adBreak,
                _ => rewarded
            };
        }
    }

    public readonly struct FsnLadderEntry
    {
        public readonly string adUnitId;
        public readonly float multiplier;

        public FsnLadderEntry(string adUnitId, float multiplier)
        {
            this.adUnitId = adUnitId;
            this.multiplier = multiplier;
        }

        public bool IsDefault => multiplier <= 0f;
    }

    [Serializable]
    public class FsnAdUnitConfig
    {
        public List<string> adIds = new List<string>();
        public List<string> adMultipliers = new List<string>();
        public bool isEnable;
        public int timeShowCloseButton;
        public int styleOpenStore;
        public int ratioAds;
        public long delayTimeForCountdown;
        public FsnTemplateRatioConfig ratioTemplate = new FsnTemplateRatioConfig();
        public FsnPositionOpenStoreRatio openStorePositionRatio = new FsnPositionOpenStoreRatio();
        public FsnPositionCloseRatio closePositionRatio = new FsnPositionCloseRatio();
        public FsnNativeStyleRatio nativeStyleRatio = new FsnNativeStyleRatio();

        public List<FsnLadderEntry> BuildLadder()
        {
            var result = new List<FsnLadderEntry>();
            if (adIds == null) return result;

            FsnLadderEntry? defaultEntry = null;
            var floors = new List<FsnLadderEntry>();

            for (int i = 0; i < adIds.Count; i++)
            {
                var adUnitId = adIds[i]?.Trim();
                if (string.IsNullOrEmpty(adUnitId)) continue;

                if (adMultipliers == null || i >= adMultipliers.Count ||
                    !float.TryParse(adMultipliers[i]?.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var multiplier) ||
                    float.IsNaN(multiplier) || float.IsInfinity(multiplier) || multiplier < 0f)
                {
                    FsnAdManager.Log(LogType.Warning, $"[FSN] Bỏ adId '{adUnitId}' (index {i}): thiếu/sai adMultipliers.");
                    continue;
                }

                var entry = new FsnLadderEntry(adUnitId, multiplier);
                if (entry.IsDefault)
                {
                    if (defaultEntry == null) defaultEntry = entry;
                }
                else
                {
                    floors.Add(entry);
                }
            }

            if (defaultEntry != null) result.Add(defaultEntry.Value);
            result.AddRange(floors);
            return result;
        }
    }

    [Serializable]
    public class FsnPositionOpenStoreRatio
    {
        public int topRight;
        public int topLeft;
        public int bottomLeft;
        public int bottomRight;
    }

    [Serializable]
    public class FsnPositionCloseRatio
    {
        public int topRight;
        public int topLeft;
        public int bottomLeft;
        public int bottomRight;
    }

    [Serializable]
    public class FsnNativeStyleRatio
    {
        public int openStore;
        public int skip;
        public int countdown;
    }

    [Serializable]
    public class FsnTemplateRatioConfig
    {
        public int style0;
        public int style1;
        public int style2;
        public int style3;
    }

    public enum FsnAdType
    {
        Interstitial,
        Rewarded,
        Collapsible,
        Aoa,
        AdBreak
    }
}
