using System;

namespace Falcon.Admob
{
	/// <summary>
	/// FalconKit stand-in for FSN V13's <c>AdmobMaxBridge</c> (Falcon's real one needs AppLovin MAX and its "MetaAdmob" bidding layer,
	/// which FalconKit does not use). FsnAdManager references it only for:
	/// <list type="bullet">
	/// <item>its own MAX helpers <c>FsnAdManager.ShowRewarded / ShowInterstitial / IsRewardedReady / IsInterstitialReady</c> - unused:
	/// FalconKit shows its interstitial / rewarded itself and calls <c>ShowRewardedThenNative / ShowInterstitialThenNative</c>
	/// (KitFsn), so these always answer "not ready / not shown";</item>
	/// <item><see cref="IsFullscreenAdShowing"/> - the flow watchdog ends a flow after 8 s without an ad on screen, so it must see the
	/// game's real interstitial / rewarded: the glue sets <see cref="FullscreenShowingProvider"/> (FalconKit: KitFsn -> <c>KitAds.AdOnScreen</c>;
	/// IdleClicker falcon_sdk: FsnNative -> <c>AdsManager.FsnAdMobAdOnScreen</c>). Without it every flow is cut after 8 s.</item>
	/// </list>
	/// Also used outside FalconKit (games with their own AdMob code, e.g. IdleClicker): keep the file name and GUID.
	/// Importing Falcon's own MetaAdmob/AdmobMaxBridge.cs next to this file = duplicate class (compile error): keep only one.
	/// </summary>
	public static class AdmobMaxBridge
	{
		/// <summary>Set by the FSN glue: true while the game's own interstitial / rewarded (first half of an FSN flow) is on screen.</summary>
		public static Func<bool> FullscreenShowingProvider;

		public static bool crossShowInterstitialForRewarded = false;

		public static bool IsFullscreenAdShowing
		{
			get
			{
				try
				{
					return FullscreenShowingProvider != null && FullscreenShowingProvider();
				}
				catch (Exception)
				{
					return false;
				}
			}
		}

		public static bool IsInterstitialReady() => false;

		public static bool IsRewardedOrCrossReady() => false;

		public static bool ShowInterstitial(string where, Action onHidden, Action onFailed) => false;

		public static bool ShowRewarded(string where, Action onReward, Action onHidden, Action onFailed) => false;
	}
}
