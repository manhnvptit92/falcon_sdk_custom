using System;
using Falcon.Modules.Core.ThirdParty.Mediation.Runtime;
using UnityEngine;

public sealed class FsnRewardedCallbacks
{
    public Action OnRewardReceived { get; }
    public Action OnDisplayFailed { get; }
    public Action OnHidden { get; }

    public FsnRewardedCallbacks(
        Action onRewardReceived,
        Action onDisplayFailed,
        Action onHidden)
    {
        OnRewardReceived = onRewardReceived;
        OnDisplayFailed = onDisplayFailed;
        OnHidden = onHidden;
    }
}

public delegate void FsnShowRewardedDelegate(FsnRewardedCallbacks callbacks);

public sealed class FsnInterstitialCallbacks
{
    public Action OnHidden { get; }
    public Action OnDisplayFailed { get; }

    public FsnInterstitialCallbacks(
        Action onHidden,
        Action onDisplayFailed)
    {
        OnHidden = onHidden;
        OnDisplayFailed = onDisplayFailed;
    }
}

public delegate void FsnShowInterstitialDelegate(FsnInterstitialCallbacks callbacks);

public sealed class FsnRewardedNativeFlow
{
    private readonly FsnShowRewardedDelegate _showRewarded;
    private readonly Action<Action> _showNative;
    private readonly Action _onSuccess;
    private readonly Action _onFailed;

    private bool _rewardReceived;
    private bool _nativeStarted;
    private bool _finished;

    private bool _awaitingLateReward;
    private const float _LateRewardWaitSeconds = 1f;

    public FsnRewardedNativeFlow(
        FsnShowRewardedDelegate showRewarded,
        Action<Action> showNative,
        Action onSuccess,
        Action onFailed)
    {
        _showRewarded = showRewarded;
        _showNative = showNative;
        _onSuccess = onSuccess;
        _onFailed = onFailed;
    }

    public void Start()
    {
        _rewardReceived = false;
        _nativeStarted = false;
        _finished = false;
        _awaitingLateReward = false;

        var callbacks = new FsnRewardedCallbacks(
            onRewardReceived: OnRewardReceived,
            onDisplayFailed: OnDisplayFailed,
            onHidden: OnHidden
        );

        try
        {
            _showRewarded?.Invoke(callbacks);
        }
        catch (Exception e)
        {
            FsnLog.Exception(e);
            FinishFailed();
        }
    }

    public bool IsFinished => _finished;

    /// <summary>
    /// Watchdog dùng: ép kết thúc flow khi SDK không trả callback. Đã nhận thưởng thì SUCCESS, chưa thì FAILED.
    /// Callback muộn của SDK sau đó bị bỏ qua (do _finished).
    /// </summary>
    public void ForceFinish(string reason)
    {
        if (_finished) return;

        FsnLog.Warning($"[FSN][RewardFlow] Ép kết thúc flow. Reason={reason}, rewardReceived={_rewardReceived}");
        _awaitingLateReward = false;

        if (_rewardReceived) FinishSuccess();
        else FinishFailed();
    }

    private void OnRewardReceived()
    {
        if (_finished) return;

        FsnLog.Log("[FSN][RewardFlow] Reward received");

        _rewardReceived = true;

        if (_awaitingLateReward)
        {
            _awaitingLateReward = false;
            FsnLog.Log("[FSN][RewardFlow] Reward came after native done -> SUCCESS");
            FinishSuccess();
        }
    }

    private void OnDisplayFailed()
    {
        if (_finished) return;

        FsnLog.Log("[FSN][RewardFlow] Rewarded display failed");

        FinishFailed();
    }

    private void OnHidden()
    {
        if (_finished) return;

        FsnLog.Log($"[FSN][RewardFlow] Rewarded hidden. rewardReceived = {_rewardReceived}");

        // {
        //     FinishFailed();
        //     return;
        // }

        ShowNative();
    }

    private void ShowNative()
    {
        if (_finished) return;
        if (_nativeStarted) return;

        _nativeStarted = true;

        FsnLog.Log("[FSN][RewardFlow] Show native after rewarded");

        try
        {
            _showNative?.Invoke(OnNativeDone);
        }
        catch (Exception e)
        {
            FsnLog.Exception(e);
            FinishFailed();
        }
    }

    private void OnNativeDone()
    {
        if (_finished) return;

        FsnLog.Log("[FSN][RewardFlow] Native done");

        if (_rewardReceived)
        {
            FinishSuccess();
            return;
        }

        _awaitingLateReward = true;
        FsnLog.Log($"[FSN][RewardFlow] No reward yet -> wait up to {_LateRewardWaitSeconds}s for a late reward");

        try
        {
            FsnAdManager.Instance.StartCoroutine(WaitLateReward());
        }
        catch (Exception e)
        {
            FsnLog.Exception(e);
            _awaitingLateReward = false;
            FinishFailed();
        }
    }

    private System.Collections.IEnumerator WaitLateReward()
    {
        yield return new WaitForSecondsRealtime(_LateRewardWaitSeconds);

        if (!_awaitingLateReward) yield break;
        _awaitingLateReward = false;

        FsnLog.Log("[FSN][RewardFlow] Still no reward after waiting -> FAILED");
        FinishFailed();
    }

    private void FinishSuccess()
    {
        if (_finished) return;
        _finished = true;

        FsnLog.Log("[FSN][RewardFlow] Flow finished with SUCCESS");

        RunAfterHideOverlay(_onSuccess);
    }

    private void FinishFailed()
    {
        if (_finished) return;
        _finished = true;

        FsnLog.Log("[FSN][RewardFlow] Flow finished with FAILED");

        RunAfterHideOverlay(_onFailed);
    }

    private void RunAfterHideOverlay(Action callback)
    {
        void InvokeCallback()
        {
            try
            {
                callback?.Invoke();
            }
            catch (Exception e)
            {
                FsnLog.Exception(e);
            }
        }

        try
        {
            FsnAdManager.Instance.StartCoroutine(DelayHideOverlay(InvokeCallback));
        }
        catch (Exception e)
        {
            FsnLog.Exception(e);
            HideOverlaySafely();
            InvokeCallback();
        }
    }

    private static void HideOverlaySafely()
    {
        try
        {
            FsnAdOverlay.Instance.Hide();
        }
        catch (Exception e)
        {
            FsnLog.Exception(e);
        }
    }

    private System.Collections.IEnumerator DelayHideOverlay(Action callbackOnDone)
    {
        yield return new WaitForEndOfFrame();

        // yield return new WaitForSeconds(0.1f);

        HideOverlaySafely();

        callbackOnDone?.Invoke();
    }
}
