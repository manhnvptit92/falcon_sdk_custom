using System;
using System.Collections.Generic;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// AppLovin MAX backend of <see cref="KitAds"/> (mediation <see cref="KitMediation.MaxAndAdMob"/>; Falcon checklist 33-39). Assembly
	/// FalconKit.Max compiles only when com.applovin.mediation.ads >= 8.0 is installed (install.ps1 -Max) or FALCONKIT_MAX is defined, and
	/// registers itself at load. SDK key: AppLovinSettings (Integration Manager, written by KitSetup -maxSdkKey) - MaxSdk.SetSdkKey is
	/// deprecated. Consent: initialised after Google UMP (KitAds), the networks read the IAB TCF string UMP stored. User id = Falcon DeviceId
	/// (as Falcon's FalconMediationMax). All MAX callbacks are forwarded through Kit.Post to the KitAds.Max* hooks.
	/// </summary>
	internal sealed class KitMax : IKitMaxAds
	{
#if UNITY_EDITOR
		[UnityEditor.InitializeOnLoadMethod] // EditMode tests / KitSetup see the backend too
#endif
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
		private static void Register()
		{
			if (!(KitAds.Max is KitMax))
			{
				KitAds.Max = new KitMax();
			}
		}

		private readonly HashSet<string> _loading = new HashSet<string>();
		private bool _initStarted, _hooked;
		private string _bannerUnit, _mrecUnit;
		private bool _bannerAdaptive, _bannerLoaded, _mrecLoaded, _mrecVisible;

		public string SdkVersion => MaxSdk.Version;

		private static float Density => Mathf.Max(0.5f, MaxSdkUtils.GetScreenDensity());

		public void Initialize(KitConfig config, string[] adUnits, Action<bool> done)
		{
			if (_initStarted)
			{
				return;
			}
			_initStarted = true;
			MaxSdkBase.InvokeEventsOnUnityMainThread = true;
			Hook();
			MaxSdk.SetVerboseLogging(config.useTestAdUnits);
			MaxSdk.SetCreativeDebuggerEnabled(config.maxCreativeDebugger);
			if (config.useTestAdUnits && config.HasMaxTestDevices)
			{
				MaxSdk.SetTestDeviceAdvertisingIdentifiers(config.MaxTestDevices);
			}
			string userId = KitFalcon.DeviceId;
			if (!string.IsNullOrEmpty(userId))
			{
				MaxSdk.SetUserId(userId);
			}
			MaxSdkCallbacks.OnSdkInitializedEvent += sdk => Kit.Post(() => done?.Invoke(sdk != null && sdk.IsSuccessfullyInitialized));
			MaxSdk.InitializeSdk(adUnits);
		}

		// ───────────── fullscreen ─────────────

		public void LoadFullscreen(string format, string unit)
		{
			if (_loading.Contains(format) || IsFullscreenReady(format, unit))
			{
				return;
			}
			_loading.Add(format);
			switch (format)
			{
			case KitConfig.FormatInterstitial:
				MaxSdk.LoadInterstitial(unit);
				break;
			case KitConfig.FormatRewarded:
				MaxSdk.LoadRewardedAd(unit);
				break;
			case KitConfig.FormatAppOpen:
				MaxSdk.LoadAppOpenAd(unit);
				break;
			default:
				_loading.Remove(format);
				break;
			}
		}

		public bool IsFullscreenReady(string format, string unit)
		{
			switch (format)
			{
			case KitConfig.FormatInterstitial: return MaxSdk.IsInterstitialReady(unit);
			case KitConfig.FormatRewarded: return MaxSdk.IsRewardedAdReady(unit);
			case KitConfig.FormatAppOpen: return MaxSdk.IsAppOpenAdReady(unit);
			default: return false;
			}
		}

		public void ShowFullscreen(string format, string unit, string placement)
		{
			switch (format)
			{
			case KitConfig.FormatInterstitial:
				MaxSdk.ShowInterstitial(unit, placement);
				break;
			case KitConfig.FormatRewarded:
				MaxSdk.ShowRewardedAd(unit, placement);
				break;
			case KitConfig.FormatAppOpen:
				MaxSdk.ShowAppOpenAd(unit, placement);
				break;
			}
		}

		// ───────────── banner ─────────────

		public bool BannerLoaded => _bannerUnit != null && _bannerLoaded;

		/// <summary>Adaptive height (dp) x density; 50 dp when not adaptive.</summary>
		public float BannerHeightPixels => BannerLoaded ? (_bannerAdaptive ? MaxSdkUtils.GetAdaptiveBannerHeight() : 50f) * Density : 0f;

		public void ShowBanner(string unit, string placement, bool adaptive)
		{
			if (_bannerUnit != null && (_bannerUnit != unit || _bannerAdaptive != adaptive))
			{
				DestroyBanner();
			}
			if (_bannerUnit == null)
			{
				_bannerUnit = unit;
				_bannerAdaptive = adaptive;
				_bannerLoaded = false;
				MaxSdk.CreateBanner(unit, new MaxSdkBase.AdViewConfiguration(MaxSdkBase.AdViewPosition.BottomCenter) { IsAdaptive = adaptive });
				MaxSdk.SetBannerPlacement(unit, placement);
			}
			MaxSdk.ShowBanner(unit);
		}

		public void HideBanner()
		{
			if (_bannerUnit != null)
			{
				MaxSdk.HideBanner(_bannerUnit);
			}
		}

		public void DestroyBanner()
		{
			if (_bannerUnit != null)
			{
				MaxSdk.DestroyBanner(_bannerUnit);
			}
			_bannerUnit = null;
			_bannerLoaded = false;
		}

		// ───────────── MREC ─────────────

		public bool MrecLoaded => _mrecUnit != null && _mrecLoaded;

		public bool ShowMrec(string unit, string placement, Vector2 centerScreenPixels, bool show)
		{
			// MAX places views in dp relative to the top-left corner of the safe area
			Rect safe = Screen.safeArea;
			float scale = Density;
			float x = Mathf.Max(0f, (centerScreenPixels.x - safe.xMin) / scale - 150f);
			float y = Mathf.Max(0f, (safe.yMax - centerScreenPixels.y) / scale - 125f);
			if (_mrecUnit != null && _mrecUnit != unit)
			{
				DestroyMrec();
			}
			if (_mrecUnit == null)
			{
				_mrecUnit = unit;
				_mrecLoaded = _mrecVisible = false;
				MaxSdk.CreateMRec(unit, new MaxSdkBase.AdViewConfiguration(x, y));
			}
			else
			{
				MaxSdk.UpdateMRecPosition(unit, x, y);
			}
			MaxSdk.SetMRecPlacement(unit, placement);
			if (show && _mrecLoaded && !_mrecVisible)
			{
				MaxSdk.ShowMRec(unit);
				_mrecVisible = true;
			}
			return _mrecVisible;
		}

		public void HideMrec()
		{
			if (_mrecUnit != null && _mrecVisible)
			{
				MaxSdk.HideMRec(_mrecUnit);
			}
			_mrecVisible = false;
		}

		public void DestroyMrec()
		{
			if (_mrecUnit != null)
			{
				MaxSdk.DestroyMRec(_mrecUnit);
			}
			_mrecUnit = null;
			_mrecLoaded = _mrecVisible = false;
		}

		public void OpenMediationDebugger()
		{
			MaxSdk.ShowMediationDebugger();
		}

		// ───────────── callbacks -> KitAds ─────────────

		private static string Error(MaxSdkBase.ErrorInfo error) => error == null ? "unknown" : $"{error.Code} {error.Message}";

		private void Revenue(string format, string unit, MaxSdkBase.AdInfo info)
		{
			if (info == null)
			{
				return;
			}
			string network = info.NetworkName, precision = info.RevenuePrecision, placement = info.Placement;
			double revenue = info.Revenue;
			if (revenue < 0)
			{
				return; // -1 = MAX could not determine the revenue
			}
			Kit.Post(() => KitAds.MaxRevenue(format, unit, network, revenue, precision, placement));
		}

		private void Loaded(string format)
		{
			Kit.Post(() =>
			{
				_loading.Remove(format);
				KitAds.MaxLoaded(format);
			});
		}

		private void LoadFailed(string format, MaxSdkBase.ErrorInfo error)
		{
			string text = Error(error);
			Kit.Post(() =>
			{
				_loading.Remove(format);
				KitAds.MaxLoadFailed(format, text);
			});
		}

		private void Hook()
		{
			if (_hooked)
			{
				return;
			}
			_hooked = true;
			const string inter = KitConfig.FormatInterstitial, rewarded = KitConfig.FormatRewarded, appOpen = KitConfig.FormatAppOpen;

			MaxSdkCallbacks.Interstitial.OnAdLoadedEvent += (unit, info) => Loaded(inter);
			MaxSdkCallbacks.Interstitial.OnAdLoadFailedEvent += (unit, error) => LoadFailed(inter, error);
			MaxSdkCallbacks.Interstitial.OnAdDisplayedEvent += (unit, info) => Kit.Post(() => KitAds.MaxDisplayed(inter));
			MaxSdkCallbacks.Interstitial.OnAdDisplayFailedEvent += (unit, error, info) =>
			{
				string text = Error(error);
				Kit.Post(() => KitAds.MaxDisplayFailed(inter, text));
			};
			MaxSdkCallbacks.Interstitial.OnAdHiddenEvent += (unit, info) => Kit.Post(() => KitAds.MaxHidden(inter));
			MaxSdkCallbacks.Interstitial.OnAdClickedEvent += (unit, info) => Kit.Post(() => KitAds.MaxClicked(inter));
			MaxSdkCallbacks.Interstitial.OnAdRevenuePaidEvent += (unit, info) => Revenue(inter, unit, info);

			MaxSdkCallbacks.Rewarded.OnAdLoadedEvent += (unit, info) => Loaded(rewarded);
			MaxSdkCallbacks.Rewarded.OnAdLoadFailedEvent += (unit, error) => LoadFailed(rewarded, error);
			MaxSdkCallbacks.Rewarded.OnAdDisplayedEvent += (unit, info) => Kit.Post(() => KitAds.MaxDisplayed(rewarded));
			MaxSdkCallbacks.Rewarded.OnAdDisplayFailedEvent += (unit, error, info) =>
			{
				string text = Error(error);
				Kit.Post(() => KitAds.MaxDisplayFailed(rewarded, text));
			};
			MaxSdkCallbacks.Rewarded.OnAdReceivedRewardEvent += (unit, reward, info) => Kit.Post(KitAds.MaxRewardEarned);
			MaxSdkCallbacks.Rewarded.OnAdHiddenEvent += (unit, info) => Kit.Post(() => KitAds.MaxHidden(rewarded));
			MaxSdkCallbacks.Rewarded.OnAdClickedEvent += (unit, info) => Kit.Post(() => KitAds.MaxClicked(rewarded));
			MaxSdkCallbacks.Rewarded.OnAdRevenuePaidEvent += (unit, info) => Revenue(rewarded, unit, info);

			MaxSdkCallbacks.AppOpen.OnAdLoadedEvent += (unit, info) => Loaded(appOpen);
			MaxSdkCallbacks.AppOpen.OnAdLoadFailedEvent += (unit, error) => LoadFailed(appOpen, error);
			MaxSdkCallbacks.AppOpen.OnAdDisplayedEvent += (unit, info) => Kit.Post(() => KitAds.MaxDisplayed(appOpen));
			MaxSdkCallbacks.AppOpen.OnAdDisplayFailedEvent += (unit, error, info) =>
			{
				string text = Error(error);
				Kit.Post(() => KitAds.MaxDisplayFailed(appOpen, text));
			};
			MaxSdkCallbacks.AppOpen.OnAdHiddenEvent += (unit, info) => Kit.Post(() => KitAds.MaxHidden(appOpen));
			MaxSdkCallbacks.AppOpen.OnAdClickedEvent += (unit, info) => Kit.Post(() => KitAds.MaxClicked(appOpen));
			MaxSdkCallbacks.AppOpen.OnAdRevenuePaidEvent += (unit, info) => Revenue(appOpen, unit, info);

			MaxSdkCallbacks.Banner.OnAdLoadedEvent += (unit, info) => Kit.Post(() =>
			{
				if (unit == _bannerUnit)
				{
					_bannerLoaded = true;
				}
			});
			MaxSdkCallbacks.Banner.OnAdLoadFailedEvent += (unit, error) =>
			{
				string text = Error(error);
				Kit.Post(() => KitAds.MaxLoadFailed(KitConfig.FormatBanner, text));
			};
			MaxSdkCallbacks.Banner.OnAdClickedEvent += (unit, info) => Kit.Post(() => KitAds.MaxClicked(KitConfig.FormatBanner));
			MaxSdkCallbacks.Banner.OnAdRevenuePaidEvent += (unit, info) => Revenue(KitConfig.FormatBanner, unit, info);

			MaxSdkCallbacks.MRec.OnAdLoadedEvent += (unit, info) => Kit.Post(() =>
			{
				if (unit == _mrecUnit)
				{
					_mrecLoaded = true;
				}
			});
			MaxSdkCallbacks.MRec.OnAdLoadFailedEvent += (unit, error) =>
			{
				string text = Error(error);
				Kit.Post(() => KitAds.MaxLoadFailed(KitConfig.FormatMrec, text));
			};
			MaxSdkCallbacks.MRec.OnAdClickedEvent += (unit, info) => Kit.Post(() => KitAds.MaxClicked(KitConfig.FormatMrec));
			MaxSdkCallbacks.MRec.OnAdRevenuePaidEvent += (unit, info) => Revenue(KitConfig.FormatMrec, unit, info);
		}
	}
}
