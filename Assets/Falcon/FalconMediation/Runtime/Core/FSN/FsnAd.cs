using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

#if UNITY_IOS
using AOT;
#endif

public enum FsnNativeAdType
{
    Native = 0,
    NativeFakeClose = 1,
    NativeCountdown = 2,
    Collapsible = 3
}

public enum FsnNativeAdRatio
{
    Any = 0,
    Landscape = 1,
    Portrait = 2,
    Square = 3
}

public enum FsnOverlayPosition
{
    TopRight = 0,
    TopLeft = 1,
    BottomLeft = 2,
    BottomRight = 3
}

public class FsnAd
{
#if UNITY_ANDROID
    private AndroidJavaObject androidFsnAd;

    private AndroidOnFsnNativeLoadListener _nativeLoadListenerProxy;
    private AndroidOnFsnNativeCompletedListener _nativeCompletedListenerProxy;
#endif

    private static readonly object _lock = new object();
    private static readonly Queue<Action> _executionQueue = new Queue<Action>();
    private static FsnMainThreadDispatcher _dispatcher;
    private static bool _isInitialized = false;

    private FsnNativeAdType _nativeType = FsnNativeAdType.Native;
    private FsnNativeAdRatio _nativeRatio = FsnNativeAdRatio.Any;
    private int _styleIndex = 2;
    private string _adUnitId = string.Empty;
    private int _countDownSec = 0;
    private long _delayForCountDown = 0;

    private bool _destroyed;
    public bool IsDestroyed => _destroyed;

    public int DebugStyleIndex => _styleIndex;
    public string DebugStyleName => GetStyleDebugName(_styleIndex);
    public FsnNativeAdType DebugNativeType => _nativeType;
    public FsnNativeAdRatio DebugNativeRatio => _nativeRatio;
    public string DebugAdUnitId => _adUnitId;

    public string GetDebugSummary()
    {
        return $"Type={_nativeType}, Ratio={_nativeRatio}, Style={_styleIndex}({GetStyleDebugName(_styleIndex)}), AdUnitId={_adUnitId}, CountDown={_countDownSec}, DelayCountdown={_delayForCountDown}";
    }

    private static string GetStyleDebugName(int styleIndex)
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

    private static string GetPositionDebugName(int position)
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

#if UNITY_IOS
    private static int _nextIOSRequestId = 0;
    private readonly int _iosRequestId;

    private static bool _iosCallbacksRegistered = false;

    private sealed class IOSNativeCallbacks
    {
        public Action<int, string> OnLoadingCompleted;
        public Action OnLoadingStarted;
        public Action<string, string, long, string> OnAdPaid;
        public Action<string> OnAdCompleted;

        public FsnNativeAdType NativeType;
        public FsnNativeAdRatio NativeRatio;
        public int StyleIndex;
        public string AdUnitId;

        public string DebugSummary =>
            $"Type={NativeType}, Ratio={NativeRatio}, Style={StyleIndex}({GetStyleDebugName(StyleIndex)}), AdUnitId={AdUnitId}";
    }

    private static readonly Dictionary<int, IOSNativeCallbacks> _iosCallbacksByRequestId =
        new Dictionary<int, IOSNativeCallbacks>();

    private static readonly IOSLoadingCompletedDelegate _iosLoadingCompletedDelegate = IOS_OnLoadingCompleted;
    private static readonly IOSLoadingStartedDelegate _iosLoadingStartedDelegate = IOS_OnLoadingStarted;
    private static readonly IOSAdPaidDelegate _iosAdPaidDelegate = IOS_OnAdPaid;
    private static readonly IOSAdCompletedDelegate _iosAdCompletedDelegate = IOS_OnAdCompleted;
#endif

    public FsnAd()
    {
        EnsureDispatcherExists();

#if UNITY_IOS
        lock (_lock)
        {
            _nextIOSRequestId++;
            _iosRequestId = _nextIOSRequestId;
        }

        EnsureIOSCallbacksRegistered();
#endif

#if UNITY_ANDROID
        if (Application.platform == RuntimePlatform.Android)
        {
            try
            {
                androidFsnAd = new AndroidJavaObject("falcon.modules.core.thirdparty.mediation.fsnads.FsnAd");
                FsnLog.Log("[FsnAd] AndroidJavaObject created successfully");
            }
            catch (Exception e)
            {
                FsnLog.CaughtError($"[FsnAd] Failed to create AndroidJavaObject: {e.Message}\n{e.StackTrace}");
            }
        }
#endif
    }

    private static void EnsureDispatcherExists()
    {
        if (_isInitialized && _dispatcher != null)
            return;

        _dispatcher = UnityEngine.Object.FindObjectOfType<FsnMainThreadDispatcher>();

        if (_dispatcher == null)
        {
            var go = new GameObject("FsnMainThreadDispatcher");
            _dispatcher = go.AddComponent<FsnMainThreadDispatcher>();
            UnityEngine.Object.DontDestroyOnLoad(go);
            FsnLog.Log("[FsnAd] FsnMainThreadDispatcher created");
        }

        _isInitialized = true;
    }

    public static void ExecuteOnMainThread(Action action)
    {
        if (action == null)
            return;

        lock (_lock)
        {
            _executionQueue.Enqueue(action);
        }
    }

    public static void ProcessQueue()
    {
        Action[] actionsToExecute;

        lock (_lock)
        {
            if (_executionQueue.Count == 0)
                return;

            actionsToExecute = _executionQueue.ToArray();
            _executionQueue.Clear();
        }

        foreach (var action in actionsToExecute)
        {
            try
            {
                action?.Invoke();
            }
            catch (Exception e)
            {
                FsnLog.CaughtError($"[FsnAd] Error executing action on main thread: {e.Message}\n{e.StackTrace}");
            }
        }
    }

#if UNITY_ANDROID
    private bool IsAndroidReady(string methodName, bool invokeFallbackCallback = false, Action fallbackCallback = null)
    {
        if (Application.platform != RuntimePlatform.Android)
            return false;

        if (_destroyed)
        {
            FsnLog.Warning($"[FsnAd] {methodName}() ignored - instance already destroyed");

            if (invokeFallbackCallback)
                ExecuteOnMainThread(() => fallbackCallback?.Invoke());

            return false;
        }

        if (androidFsnAd == null)
        {
            FsnLog.Error($"[FsnAd] {methodName}() failed - androidFsnAd is null");

            if (invokeFallbackCallback)
                ExecuteOnMainThread(() => fallbackCallback?.Invoke());

            return false;
        }

        return true;
    }

    private AndroidJavaObject GetCurrentActivity()
    {
        using AndroidJavaClass unityPlayerClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
        return unityPlayerClass.GetStatic<AndroidJavaObject>("currentActivity");
    }
#endif

#if UNITY_IOS
    [DllImport("__Internal")]
    private static extern void FsnAdIOS_InitNative(int requestId,int type,int ratio,string adUnitId,int countDownSec,long delayForCountDown);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_LoadNativeAd(int requestId,int ratio);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_LoadNativeAdWithFloor(int requestId,int ratio,string bidFloorCents);

    [DllImport("__Internal")]
    private static extern double FsnAdIOS_GetLoadedRevenue(int requestId);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_ShowNativeAd(int requestId,int layoutType,int overlayOpenStorePos,int overlayClosePos);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_HideNativeAd(int requestId);

    [DllImport("__Internal")]
    private static extern bool FsnAdIOS_IsNativeAdReady(int requestId);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_DestroyNative(int requestId);

    public delegate void IOSLoadingCompletedDelegate(int requestId, int errorCode, string errorMessage);
    public delegate void IOSLoadingStartedDelegate(int requestId);
    public delegate void IOSAdPaidDelegate(int requestId, string adSource, string adUnitId, long valueMicros, string currencyCode);
    public delegate void IOSAdCompletedDelegate(int requestId, string errorMessage);

    [DllImport("__Internal")]
    private static extern void FsnAdIOS_SetCallbacks(IOSLoadingCompletedDelegate onCompleted,IOSLoadingStartedDelegate onStarted,IOSAdPaidDelegate onPaid,IOSAdCompletedDelegate onAdCompleted);

    private static void EnsureIOSCallbacksRegistered()
    {
        if (_iosCallbacksRegistered)
            return;

        try
        {
            FsnAdIOS_SetCallbacks(_iosLoadingCompletedDelegate,_iosLoadingStartedDelegate,_iosAdPaidDelegate,_iosAdCompletedDelegate);
            _iosCallbacksRegistered = true;
            FsnLog.Log("[FsnAd] iOS native callbacks registered");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS SetCallbacks exception: {e.Message}\n{e.StackTrace}");
        }
    }

    private static IOSNativeCallbacks GetOrCreateIOSCallbacks(int requestId)
    {
        if (!_iosCallbacksByRequestId.TryGetValue(requestId, out var callbacks))
        {
            callbacks = new IOSNativeCallbacks();
            _iosCallbacksByRequestId[requestId] = callbacks;
        }

        return callbacks;
    }

    private static bool TryGetIOSCallbacks(int requestId, out IOSNativeCallbacks callbacks)
    {
        return _iosCallbacksByRequestId.TryGetValue(requestId, out callbacks);
    }

    private static void RemoveIOSCallbacks(int requestId)
    {
        if (_iosCallbacksByRequestId.ContainsKey(requestId))
        {
            _iosCallbacksByRequestId.Remove(requestId);
        }
    }
#endif

    public void InitNative(FsnNativeAdType type, FsnNativeAdRatio ratio, string adUnitId, int countDownSec,
        int styleIndex, long delayForCountDown)
    {
        _nativeType = type;
        _nativeRatio = ratio;
        _styleIndex = styleIndex;
        _adUnitId = adUnitId ?? string.Empty;
        _countDownSec = countDownSec;
        _delayForCountDown = delayForCountDown;

#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(InitNative)))
            return;

        try
        {
            androidFsnAd.Call("InitNative", (int)type, (int)ratio, adUnitId, countDownSec, delayForCountDown);
            FsnLog.Log($"[FsnAd][Init] Android InitNative called. {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] InitNative({type}) exception: {e.Message}\n{e.StackTrace}");
        }
#elif UNITY_IOS
        if (_destroyed) return;

        var callbacks = GetOrCreateIOSCallbacks(_iosRequestId);
        callbacks.NativeType = type;
        callbacks.NativeRatio = ratio;
        callbacks.StyleIndex = styleIndex;
        callbacks.AdUnitId = adUnitId ?? string.Empty;

        try
        {
            FsnAdIOS_InitNative(_iosRequestId,(int)type,(int)ratio,adUnitId ?? string.Empty,countDownSec,delayForCountDown);
            FsnLog.Log($"[FsnAd][Init] iOS InitNative called. RequestId={_iosRequestId}, {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS InitNative({type}) exception: {e.Message}\n{e.StackTrace}");
        }
#endif
    }

    public void SetNativeListener(Action<int, string> onLoadingCompleted, Action onLoadingStarted,
        Action<string, string, long, string> onAdPaid)
    {
#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(SetNativeListener)))
            return;

        try
        {
            _nativeLoadListenerProxy =
                new AndroidOnFsnNativeLoadListener(onLoadingCompleted, onLoadingStarted, onAdPaid);
            androidFsnAd.Call("SetNativeListener", _nativeLoadListenerProxy);
            FsnLog.Log("[FsnAd] SetNativeListener() Android called");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] SetNativeListener() exception: {e.Message}\n{e.StackTrace}");
        }
#elif UNITY_IOS
        if (_destroyed) return;

        EnsureIOSCallbacksRegistered();

        var callbacks = GetOrCreateIOSCallbacks(_iosRequestId);
        callbacks.OnLoadingCompleted = onLoadingCompleted;
        callbacks.OnLoadingStarted = onLoadingStarted;
        callbacks.OnAdPaid = onAdPaid;

        callbacks.NativeType = _nativeType;
        callbacks.NativeRatio = _nativeRatio;
        callbacks.StyleIndex = _styleIndex;
        callbacks.AdUnitId = _adUnitId;

        FsnLog.Log($"[FsnAd][Listener] iOS SetNativeListener called. RequestId={_iosRequestId}, {GetDebugSummary()}");
#endif
    }

    private const double _ImpressionsPerEcpm = 1000d;
    private const double _CentsPerUsd = 100d;
    private const double _MinBidFloorCents = 0.005d;

    public static string FormatBidFloorCents(double floorUsd)
    {
        if (double.IsNaN(floorUsd) || double.IsInfinity(floorUsd) || floorUsd <= 0d) return null;

        var cents = floorUsd * _ImpressionsPerEcpm * _CentsPerUsd;
        if (cents < _MinBidFloorCents) return null;

        return cents.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }

    public void LoadNativeAd(double floorUsd = 0d)
    {
        var floorCents = FormatBidFloorCents(floorUsd);

#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(LoadNativeAd)))
            return;

        try
        {
            using AndroidJavaObject unityActivity = GetCurrentActivity();

            if (floorCents == null)
            {
                androidFsnAd.Call("LoadNativeAd", unityActivity, (int)_nativeType, (int)_nativeRatio);
            }
            else
            {
                try
                {
                    androidFsnAd.Call("LoadNativeAd", unityActivity, (int)_nativeType, (int)_nativeRatio,
                        floorCents);
                }
                catch (Exception e)
                {
                    FsnLog.CaughtError($"[FsnAd] LoadNativeAd có floor không gọi được (aar cũ?) -> load KHÔNG floor. {e.Message}");
                    androidFsnAd.Call("LoadNativeAd", unityActivity, (int)_nativeType, (int)_nativeRatio);
                }
            }

            FsnLog.Log($"[FsnAd][Load] Android LoadNativeAd called. rusd={floorCents ?? "none"}, {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] LoadNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
        }
#elif UNITY_IOS
        if (_destroyed) return;

        try
        {
            if (floorCents == null) FsnAdIOS_LoadNativeAd(_iosRequestId, (int)_nativeRatio);
            else FsnAdIOS_LoadNativeAdWithFloor(_iosRequestId, (int)_nativeRatio, floorCents);

            FsnLog.Log($"[FsnAd][Load] iOS LoadNativeAd called. RequestId={_iosRequestId}, rusd={floorCents ?? "none"}, {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS LoadNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");

            int requestId = _iosRequestId;
            string message = e.Message;
            ExecuteOnMainThread(() =>
            {
                if (TryGetIOSCallbacks(requestId, out var callbacks))
                {
                    callbacks.OnLoadingCompleted?.Invoke(-1, message);
                    RemoveIOSCallbacks(requestId);
                }
            });
        }
#endif
    }

    public void ShowNativeAd(Action<string> onAdCompleted, int overlayPositionOpenStoreValue = 0,
        int overlayPositionCloseValue = 0, int[] closePositionWeights = null)
    {
#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(ShowNativeAd), true, () => onAdCompleted?.Invoke("")))
            return;

        try
        {
            using AndroidJavaObject unityActivity = GetCurrentActivity();
            _nativeCompletedListenerProxy = new AndroidOnFsnNativeCompletedListener(onAdCompleted);

            bool hasCloseWeights = closePositionWeights != null && closePositionWeights.Length == 4;

            FsnLog.Log($"[FsnAd][Layout] Android ShowNativeAd requested. {GetDebugSummary()}, OpenStorePos={overlayPositionOpenStoreValue}({GetPositionDebugName(overlayPositionOpenStoreValue)}), ClosePos={overlayPositionCloseValue}({GetPositionDebugName(overlayPositionCloseValue)}), CloseWeights=[{(hasCloseWeights ? string.Join(",", closePositionWeights) : "none")}]");

            if (hasCloseWeights)
            {
                androidFsnAd.Call("ShowNativeAd", unityActivity, (int)_nativeType, _styleIndex,
                    overlayPositionOpenStoreValue, overlayPositionCloseValue, closePositionWeights,
                    _nativeCompletedListenerProxy);
            }
            else
            {
                androidFsnAd.Call("ShowNativeAd", unityActivity, (int)_nativeType, _styleIndex,
                    overlayPositionOpenStoreValue, overlayPositionCloseValue, _nativeCompletedListenerProxy);
            }

            FsnLog.Log($"[FsnAd][Layout] Android ShowNativeAd bridge called. {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] ShowNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
            ExecuteOnMainThread(() => onAdCompleted?.Invoke(e.Message));
        }
#elif UNITY_IOS
        if (_destroyed)
        {
            FsnLog.Warning("[FsnAd] ShowNativeAd() ignored - instance already destroyed");
            ExecuteOnMainThread(() => onAdCompleted?.Invoke("destroyed"));
            return;
        }

        EnsureIOSCallbacksRegistered();

        var callbacks = GetOrCreateIOSCallbacks(_iosRequestId);
        callbacks.OnAdCompleted = onAdCompleted;

        callbacks.NativeType = _nativeType;
        callbacks.NativeRatio = _nativeRatio;
        callbacks.StyleIndex = _styleIndex;
        callbacks.AdUnitId = _adUnitId;

        FsnLog.Log($"[FsnAd][Layout] iOS ShowNativeAd requested. RequestId={_iosRequestId}, {GetDebugSummary()}, OpenStorePos={overlayPositionOpenStoreValue}({GetPositionDebugName(overlayPositionOpenStoreValue)}), ClosePos={overlayPositionCloseValue}({GetPositionDebugName(overlayPositionCloseValue)}), IsReady={IsNativeAdReady()}");

        try
        {
            FsnAdIOS_ShowNativeAd(_iosRequestId,_styleIndex,overlayPositionOpenStoreValue,overlayPositionCloseValue);
            FsnLog.Log($"[FsnAd][Layout] iOS ShowNativeAd bridge called. RequestId={_iosRequestId}, Style={_styleIndex}({DebugStyleName})");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS ShowNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
            RemoveIOSCallbacks(_iosRequestId);
            string message = e.Message;
            ExecuteOnMainThread(() => onAdCompleted?.Invoke(message));
        }
#endif
    }

    public void HideNativeAd()
    {
#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(HideNativeAd), true))
            return;

        try
        {
            using AndroidJavaObject unityActivity = GetCurrentActivity();
            androidFsnAd.Call("HideNativeAd", (int)_nativeType);
            FsnLog.Log("[FsnAd] HideNativeAd() Android called.");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] HideNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
        }
#elif UNITY_IOS
        if (_destroyed) return;

        try
        {
            FsnAdIOS_HideNativeAd(_iosRequestId);
            FsnLog.Log($"[FsnAd][Hide] iOS HideNativeAd called. RequestId={_iosRequestId}, {GetDebugSummary()}");
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS HideNativeAd({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
        }
#endif
    }

    public bool IsNativeAdReady()
    {
#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(IsNativeAdReady)))
            return false;

        try
        {
            return androidFsnAd.Call<bool>("IsNativeAdReady", (int)_nativeType);
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] IsNativeAdReady({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
            return false;
        }
#elif UNITY_IOS
        if (_destroyed) return false;

        try
        {
            return FsnAdIOS_IsNativeAdReady(_iosRequestId);
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS IsNativeAdReady({_nativeType}) exception: {e.Message}\n{e.StackTrace}");
            return false;
        }
#else
        return false;
#endif
    }

    public double GetLoadedRevenue()
    {
        double revenue = 0d;

#if UNITY_ANDROID
        if (!IsAndroidReady(nameof(GetLoadedRevenue)))
            return 0d;

        try
        {
            revenue = androidFsnAd.Call<double>("GetLoadedRevenue", (int)_nativeType);
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] GetLoadedRevenue({_nativeType}) exception (aar cũ?): {e.Message}");
            return 0d;
        }
#elif UNITY_IOS
        if (_destroyed) return 0d;

        try
        {
            revenue = FsnAdIOS_GetLoadedRevenue(_iosRequestId);
        }
        catch (Exception e)
        {
            FsnLog.CaughtError($"[FsnAd] iOS GetLoadedRevenue exception: {e.Message}");
            return 0d;
        }
#endif

        return double.IsNaN(revenue) || double.IsInfinity(revenue) || revenue < 0d ? 0d : revenue;
    }

    public void Destroy()
    {
        if (_destroyed) return;
        _destroyed = true;

#if UNITY_ANDROID
        if (Application.platform != RuntimePlatform.Android || androidFsnAd == null)
            return;

        try
        {
            androidFsnAd.Call("DestroyNativeAd");
        }
        catch (Exception e)
        {
            FsnLog.Warning($"[FsnAd] DestroyNativeAd không gọi được (aar cũ?): {e.Message}");
        }

        try
        {
            androidFsnAd.Dispose();
        }
        catch (Exception e)
        {
            FsnLog.Warning($"[FsnAd] Dispose AndroidJavaObject exception: {e.Message}");
        }

        androidFsnAd = null;
#elif UNITY_IOS
        try
        {
            FsnAdIOS_DestroyNative(_iosRequestId);
        }
        catch (Exception e)
        {
            FsnLog.Warning($"[FsnAd] iOS DestroyNative exception: {e.Message}");
        }

        if (TryGetIOSCallbacks(_iosRequestId, out var callbacks) && callbacks.OnAdCompleted == null)
        {
            RemoveIOSCallbacks(_iosRequestId);
        }
#endif
    }

#if UNITY_IOS
    [MonoPInvokeCallback(typeof(IOSLoadingCompletedDelegate))]
    private static void IOS_OnLoadingCompleted(int requestId, int errorCode, string errorMessage)
    {
        ExecuteOnMainThread(() =>
        {
            if (!TryGetIOSCallbacks(requestId, out var callbacks))
            {
                FsnLog.Warning($"[FsnAd] iOS OnLoadingCompleted ignored. Unknown RequestId={requestId}, ErrorCode={errorCode}, Msg={errorMessage}");
                return;
            }

            FsnLog.Log($"[FsnAd][iOSCallback] OnLoadingCompleted. RequestId={requestId}, ErrorCode={errorCode}, Msg={errorMessage}, {callbacks.DebugSummary}");

            callbacks.OnLoadingCompleted?.Invoke(errorCode, errorMessage);

            if (errorCode != 0 || !string.IsNullOrEmpty(errorMessage))
            {
                RemoveIOSCallbacks(requestId);
            }
        });
    }

    [MonoPInvokeCallback(typeof(IOSLoadingStartedDelegate))]
    private static void IOS_OnLoadingStarted(int requestId)
    {
        ExecuteOnMainThread(() =>
        {
            if (!TryGetIOSCallbacks(requestId, out var callbacks))
            {
                FsnLog.Warning($"[FsnAd] iOS OnLoadingStarted ignored. Unknown RequestId={requestId}");
                return;
            }

            FsnLog.Log($"[FsnAd][iOSCallback] OnLoadingStarted. RequestId={requestId}, {callbacks.DebugSummary}");

            callbacks.OnLoadingStarted?.Invoke();
        });
    }

    [MonoPInvokeCallback(typeof(IOSAdPaidDelegate))]
    private static void IOS_OnAdPaid(int requestId,string adSource,string adUnitId,long valueMicros,string currencyCode)
    {
        ExecuteOnMainThread(() =>
        {
            if (!TryGetIOSCallbacks(requestId, out var callbacks))
            {
                FsnLog.Warning($"[FsnAd] iOS OnAdPaid ignored. Unknown RequestId={requestId}");
                return;
            }

            FsnLog.Log($"[FsnAd][iOSCallback] OnAdPaid. RequestId={requestId}, Source={adSource}, Unit={adUnitId}, ValueMicros={valueMicros}, Currency={currencyCode}, {callbacks.DebugSummary}");

            callbacks.OnAdPaid?.Invoke(adSource, adUnitId, valueMicros, currencyCode);
        });
    }

    [MonoPInvokeCallback(typeof(IOSAdCompletedDelegate))]
    private static void IOS_OnAdCompleted(int requestId, string errorMessage)
    {
        ExecuteOnMainThread(() =>
        {
            if (!TryGetIOSCallbacks(requestId, out var callbacks))
            {
                FsnLog.Warning($"[FsnAd] iOS OnAdCompleted ignored. Unknown RequestId={requestId}, Msg={errorMessage}");
                return;
            }

            FsnLog.Log($"[FsnAd][iOSCallback] OnAdCompleted. RequestId={requestId}, Msg={errorMessage}, {callbacks.DebugSummary}");

            callbacks.OnAdCompleted?.Invoke(errorMessage);

            RemoveIOSCallbacks(requestId);
        });
    }
#endif

#if UNITY_ANDROID
    private sealed class AndroidOnFsnNativeLoadListener : AndroidJavaProxy
    {
        private readonly Action<int, string> onLoadingCompleted;
        private readonly Action onLoadingStarted;
        private readonly Action<string, string, long, string> onAdPaid;

        public AndroidOnFsnNativeLoadListener(
            Action<int, string> onLoadingCompleted,
            Action onLoadingStarted,
            Action<string, string, long, string> onAdPaid)
            : base("falcon.modules.core.thirdparty.mediation.fsnads.OnFsnNativeLoadListener")
        {
            this.onLoadingCompleted = onLoadingCompleted;
            this.onLoadingStarted = onLoadingStarted;
            this.onAdPaid = onAdPaid;
        }

        public void OnLoadingCompleted(int errorCode, string errorMessage)
        {
            ExecuteOnMainThread(() => { onLoadingCompleted?.Invoke(errorCode, errorMessage); });
        }

        public void OnLoadingStarted()
        {
            ExecuteOnMainThread(() => { onLoadingStarted?.Invoke(); });
        }

        public void OnAdPaid(string adSource, string adUnitId, long valueMicros, string currencyCode)
        {
            ExecuteOnMainThread(() => { onAdPaid?.Invoke(adSource, adUnitId, valueMicros, currencyCode); });
        }
    }

    private sealed class AndroidOnFsnNativeCompletedListener : AndroidJavaProxy
    {
        private readonly Action<string> onAdCompleted;

        public AndroidOnFsnNativeCompletedListener(Action<string> onAdCompleted)
            : base("falcon.modules.core.thirdparty.mediation.fsnads.OnFsnNativeCompletedListener")
        {
            this.onAdCompleted = onAdCompleted;
        }

        public void OnAdCompleted(string errorMessage)
        {
            ExecuteOnMainThread(() => { onAdCompleted?.Invoke(errorMessage); });
        }
    }
#endif
}

public class FsnMainThreadDispatcher : MonoBehaviour
{
    private void Awake()
    {
        FsnLog.Log("[FsnMainThreadDispatcher] Awake");
    }

    private void Update()
    {
        FsnAd.ProcessQueue();
    }

    private void OnDestroy()
    {
        FsnLog.Log("[FsnMainThreadDispatcher] OnDestroy");
    }
}
