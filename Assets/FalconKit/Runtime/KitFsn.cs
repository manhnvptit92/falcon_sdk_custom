using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Falcon.Admob;
using Falcon.Modules.Core.ThirdParty.Mediation.Runtime;
using UnityEngine;

[assembly: InternalsVisibleTo("FalconKit.Tests")]

namespace FalconKit
{
	/// <summary>
	/// Falcon FSN V13 (fullscreen native, Assets/Falcon/FalconMediation/Runtime/Core/FSN) wired into <see cref="KitAds"/>. Nothing to call from
	/// the game: after MobileAds is ready the kit starts FSN, and
	/// <list type="bullet">
	/// <item><see cref="KitAds.ShowInterstitial"/> / <see cref="KitAds.ShowRewarded"/> run through <c>ShowInterstitialThenNative</c> /
	///   <c>ShowRewardedThenNative</c>: the kit's own ad first, then Falcon's native ladder (default unit + floor units). The game's callback
	///   (onClosed / done(reward)) comes once, after the native closed. No Ads purchased: rewarded without FSN.</item>
	/// <item>App open: when AdMob has no app open ready, the FSN "aoa" native is shown instead.</item>
	/// <item>The resume app open never follows an FSN native (its own Android activity pauses Unity).</item>
	/// </list>
	/// Ad units come ONLY from Falcon's remote config <c>moMulFsnAdsConfigsVer2</c> (FSN V13; the older V9 key <c>moMulFsnAdsConfigs</c> is
	/// ignored). Empty = FSN stays idle: there is no fallback to another native unit (a fallback to the game's plain native unit is what
	/// made Falcon see "only native-ID impressions, none on the FSN ids" in IdleClicker, 2026-12-07). TEST builds
	/// (<see cref="KitConfig.useTestAdUnits"/>) swap every unit for Google's test native unit and inject a test config when Falcon's is empty.
	/// "collapsible" is never requested (FalconKit has no FSN collapsible banner); "adBreak" only with <see cref="KitConfig.fsnAdBreak"/>
	/// (shown by <see cref="ShowAdBreak"/>). The "skip" (fake close) style is shown as "countdown".
	/// FSN logs its own revenue (Firebase ad_impression, AppsFlyer ad revenue, Falcon ad log).
	/// </summary>
	public static class KitFsn
	{
		public const string TestNativeUnitAndroid = "ca-app-pub-3940256099942544/2247696110";
		public const string TestNativeUnitIos = "ca-app-pub-3940256099942544/3986624511";

		/// <summary>InitFsnAd was called (device, ads on, KitConfig.fsnEnabled, remote fsn_native_enable).</summary>
		public static bool Started { get; private set; }

		/// <summary>The config FSN uses now (after <see cref="FilterConfig"/>), null = none.</summary>
		public static FsnAdsConfigsData Config { get; private set; }

		/// <summary>An FSN flow (kit ad + native) or an FSN native (aoa / adBreak) is running: the game is covered.</summary>
		public static bool Busy => _flowRunning || _nativeShowing;

		/// <summary>FSN is used for new ads now (started and not switched off remotely).</summary>
		public static bool Enabled => Started && KitAds.UsesSdk && KitRemoteConfig.GetBool(KitRemoteConfig.FsnNativeEnable, true);

		private static bool _flowRunning, _nativeShowing, _installed, _warnedEmpty, _conversionFed;

		private static KitConfig KitCfg => Kit.Config;

		private static void Log(string message) => Debug.Log("[FSN-Kit] " + message);

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Started = _flowRunning = _nativeShowing = _installed = _warnedEmpty = _conversionFed = false;
			Config = null;
		}

		/// <summary>Before FsnAdManager.AutoCreate (AfterSceneLoad) parses its first config.</summary>
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
		private static void Install()
		{
			if (_installed || !KitCfg.fsnEnabled)
			{
				return;
			}
			_installed = true;
			FsnAdManager.ConfigFilter = FilterConfig;
			AdmobMaxBridge.FullscreenShowingProvider = () => KitAds.AdOnScreen;
			KitAds.Ready += OnAdsReady;
		}

		private static void OnAdsReady()
		{
			if (Started || !KitCfg.fsnEnabled || !KitAds.UsesSdk)
			{
				return;
			}
			if (!KitRemoteConfig.GetBool(KitRemoteConfig.FsnNativeEnable, true))
			{
				Log("off by remote config fsn_native_enable = false (waits for a change)");
				KitRemoteConfig.Updated -= OnAdsReady;
				KitRemoteConfig.Updated += OnAdsReady;
				return;
			}
			KitRemoteConfig.Updated -= OnAdsReady;
			Started = true;
			Log("InitFsnAd (" + (KitCfg.useTestAdUnits ? "TEST native unit" : "Falcon's moMulFsnAdsConfigsVer2") + ")");
			FsnAdManager.Instance.InitFsnAd();
			Kit.Run(FeedConversionData());
		}

		// ───────────── config ─────────────

		/// <summary>FsnAdManager.ConfigFilter: every config FSN reads (cache at start, each Falcon update) passes here.</summary>
		internal static FsnAdsConfigsData FilterConfig(string json, FsnAdsConfigsData data)
		{
			KitConfig cfg = KitCfg;
			bool empty = !HasAnyUnit(data);
			string fromFalcon = empty ? "empty" : Describe(data);
			if (cfg.useTestAdUnits)
			{
				if (empty)
				{
					data = TestConfig();
				}
				else
				{
					UseTestUnits(data);
				}
			}
			else if (empty)
			{
				if (!_warnedEmpty)
				{
					_warnedEmpty = true;
					Debug.LogWarning($"[FSN-Kit] Falcon has no moMulFsnAdsConfigsVer2 for {Application.identifier} yet: FSN stays idle " +
									 "(no fallback unit). Ask Falcon to set the FSN V13 config for this package.");
				}
				if (data != null)
				{
					Config = data; // all types off
				}
				return data; // null = FSN keeps its previous config
			}
			foreach (FsnAdType type in new[] { FsnAdType.Interstitial, FsnAdType.Rewarded, FsnAdType.Aoa, FsnAdType.AdBreak, FsnAdType.Collapsible })
			{
				FsnAdUnitConfig unit = data.GetConfig(type);
				if (unit?.nativeStyleRatio != null && unit.nativeStyleRatio.skip > 0)
				{
					unit.nativeStyleRatio.countdown += unit.nativeStyleRatio.skip;
					unit.nativeStyleRatio.skip = 0;
				}
			}
			if (data.collapsible != null)
			{
				data.collapsible.isEnable = false;
			}
			if (data.adBreak != null && !cfg.fsnAdBreak)
			{
				data.adBreak.isEnable = false;
			}
			Config = data;
			Log("Falcon moMulFsnAdsConfigsVer2: " + fromFalcon + " -> used: " + Describe(data) + (cfg.useTestAdUnits ? " (Google TEST native unit)" : ""));
			return data;
		}

		private static bool HasAnyUnit(FsnAdsConfigsData data)
		{
			if (data == null)
			{
				return false;
			}
			foreach (FsnAdUnitConfig unit in new[] { data.interstitial, data.rewarded, data.aoa, data.adBreak, data.collapsible })
			{
				if (unit != null && unit.isEnable && unit.BuildLadder().Count > 0)
				{
					return true;
				}
			}
			return false;
		}

		private static string TestUnit => Application.platform == RuntimePlatform.IPhonePlayer ? TestNativeUnitIos : TestNativeUnitAndroid;

		private static void UseTestUnits(FsnAdsConfigsData data)
		{
			foreach (FsnAdUnitConfig unit in new[] { data.interstitial, data.rewarded, data.aoa, data.adBreak, data.collapsible })
			{
				if (unit != null && unit.adIds != null && unit.adIds.Count > 0)
				{
					unit.adIds = new List<string> { TestUnit };
					unit.adMultipliers = new List<string> { "0" };
				}
			}
		}

		/// <summary>Test builds when Falcon has no config: the values of Falcon's own V13 config (IdleClicker, 2026-12) with the test unit.</summary>
		private static FsnAdsConfigsData TestConfig() => new FsnAdsConfigsData
		{
			interstitial = TestUnitConfig(4, 1),
			rewarded = TestUnitConfig(4, 1),
			aoa = TestUnitConfig(3, 2),
			adBreak = TestUnitConfig(4, 2),
			collapsible = new FsnAdUnitConfig()
		};

		private static FsnAdUnitConfig TestUnitConfig(int closeAfter, long countdownDelay) => new FsnAdUnitConfig
		{
			adIds = new List<string> { TestUnit },
			adMultipliers = new List<string> { "0" },
			isEnable = true,
			timeShowCloseButton = closeAfter,
			delayTimeForCountdown = countdownDelay,
			closePositionRatio = new FsnPositionCloseRatio { topRight = 50, topLeft = 50 },
			openStorePositionRatio = new FsnPositionOpenStoreRatio { topRight = 50, topLeft = 50 },
			ratioTemplate = new FsnTemplateRatioConfig { style2 = 100 },
			nativeStyleRatio = new FsnNativeStyleRatio { openStore = 100 }
		};

		private static string Describe(FsnAdsConfigsData data)
		{
			var parts = new List<string>();
			foreach (FsnAdType type in new[] { FsnAdType.Interstitial, FsnAdType.Rewarded, FsnAdType.Aoa, FsnAdType.AdBreak, FsnAdType.Collapsible })
			{
				FsnAdUnitConfig unit = data.GetConfig(type);
				parts.Add($"{type} {(unit != null && unit.isEnable ? unit.BuildLadder().Count + " units" : "off")}");
			}
			return string.Join(", ", parts);
		}

		/// <summary>The current config turns <paramref name="type"/> on.</summary>
		private static bool TypeOn(FsnAdType type)
		{
			FsnAdUnitConfig unit = Config?.GetConfig(type);
			return unit != null && unit.isEnable;
		}

		/// <summary>KitAds: route this interstitial / rewarded through FSN.</summary>
		internal static bool UseFor(FsnAdType type) => Enabled && !Busy && TypeOn(type) && !FsnAdManager.Instance.IsFullscreenFlowActive;

		// ───────────── conversion data (campaign filter) ─────────────

		/// <summary>FSN's campaign filter (moMulEnableCampaignFilter) needs AppsFlyer's conversion data. Falcon's FalconAppsFlyerAndAdjust keeps it
		/// (also from the previous session) in a private field: hand it to FSN once it exists.</summary>
		private static IEnumerator FeedConversionData()
		{
			FieldInfo field = typeof(FalconAppsFlyerAndAdjust).GetField("_appsflyerConversionData", BindingFlags.NonPublic | BindingFlags.Static);
			if (field == null)
			{
				Debug.LogWarning("[FSN-Kit] FalconAppsFlyerAndAdjust._appsflyerConversionData not found: FSN gets no campaign id " +
								 "(only matters when Falcon turns on moMulEnableCampaignFilter).");
				yield break;
			}
			float until = Time.realtimeSinceStartup + 600f;
			while (!_conversionFed && Time.realtimeSinceStartup < until)
			{
				string data = null;
				try
				{
					data = field.GetValue(null) as string;
				}
				catch (Exception e)
				{
					Debug.LogException(e);
					yield break;
				}
				if (!string.IsNullOrEmpty(data))
				{
					_conversionFed = true;
					FsnAdManager.Instance.ProcessConversionDataFromAppsflyer(data);
					Log("AppsFlyer conversion data passed to FSN");
					yield break;
				}
				yield return new WaitForSecondsRealtime(2f);
			}
		}

		// ───────────── flows (called by KitAds) ─────────────

		/// <summary>The kit's interstitial, then the FSN native. <paramref name="start"/>(closed(shown)) shows the kit's interstitial now;
		/// <paramref name="onClosed"/> runs once at the very end.</summary>
		internal static void RunInterstitial(Action<Action<bool>> start, Action onClosed)
		{
			bool finished = false;
			BeginFlow();
			void Finish() => Kit.Post(() =>
			{
				if (finished)
				{
					return;
				}
				finished = true;
				EndFlow();
				Kit.Safe(onClosed, "interstitial closed");
			});
			try
			{
				FsnAdManager.Instance.ShowInterstitialThenNative(callbacks => start(shown =>
				{
					if (shown)
					{
						callbacks.OnHidden?.Invoke();
					}
					else
					{
						callbacks.OnDisplayFailed?.Invoke();
					}
				}), Finish, Finish);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				Finish();
			}
		}

		/// <summary>The kit's rewarded, then the FSN native. <paramref name="start"/>(closed(shown, earned)) shows the kit's rewarded now;
		/// <paramref name="done"/>(earned) runs once at the very end (the reward is kept even if FSN reports a failure afterwards).</summary>
		internal static void RunRewarded(Action<Action<bool, bool>> start, Action<bool> done)
		{
			bool finished = false, earned = false;
			BeginFlow();
			void Finish() => Kit.Post(() =>
			{
				if (finished)
				{
					return;
				}
				finished = true;
				EndFlow();
				Kit.Safe(() => done?.Invoke(earned), "rewarded callback");
			});
			try
			{
				FsnAdManager.Instance.ShowRewardedThenNative(callbacks => start((shown, rewarded) =>
				{
					if (rewarded)
					{
						earned = true;
						callbacks.OnRewardReceived?.Invoke();
					}
					if (shown)
					{
						callbacks.OnHidden?.Invoke();
					}
					else
					{
						callbacks.OnDisplayFailed?.Invoke();
					}
				}), Finish, Finish);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				Finish();
			}
		}

		/// <summary>App open fallback: the FSN "aoa" native when it is ready. False = nothing shown (onClosed not called).</summary>
		internal static bool TryShowAppOpen(Action onClosed) => TryShowNative(FsnAdType.Aoa, onClosed);

		/// <summary>Falcon's "adBreak" FSN native (needs KitConfig.fsnAdBreak), e.g. at a natural break between levels. Returns true when it
		/// started; <paramref name="onDone"/> always runs once (at once when nothing is shown). No Ads purchased: never shown.</summary>
		public static bool ShowAdBreak(Action onDone = null)
		{
			if (KitAds.AdsRemoved || KitAds.FullscreenShowing || !KitCfg.fsnAdBreak || !TryShowNative(FsnAdType.AdBreak, onDone))
			{
				Kit.Safe(onDone, "ad break done");
				return false;
			}
			return true;
		}

		/// <summary>FSN native of <paramref name="type"/> is loaded and could show now.</summary>
		public static bool IsReady(FsnAdType type) => Enabled && TypeOn(type) && FsnAdManager.Instance.IsNativeReady(type);

		private static bool TryShowNative(FsnAdType type, Action onDone)
		{
			if (!Enabled || Busy || !TypeOn(type) || FsnAdManager.Instance.IsFullscreenFlowActive || !FsnAdManager.Instance.IsNativeReady(type))
			{
				return false;
			}
			bool finished = false;
			_nativeShowing = true;
			AdFlowGuard.BeginAdFlow();
			void Finish() => Kit.Post(() =>
			{
				if (finished)
				{
					return;
				}
				finished = true;
				_nativeShowing = false;
				AdFlowGuard.EndAdFlow();
				KitAds.MarkFullscreenClosed();
				Kit.Safe(onDone, type + " native closed");
			});
			try
			{
				FsnAdManager.Instance.ShowTrackedNativeWithFallback(type, Finish);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				Finish();
			}
			return true;
		}

		private static void BeginFlow()
		{
			_flowRunning = true;
			AdFlowGuard.BeginAdFlow();
		}

		private static void EndFlow()
		{
			_flowRunning = false;
			AdFlowGuard.EndAdFlow();
			KitAds.MarkFullscreenClosed();
		}

		/// <summary>KitAds.OnResume: no app open right after an FSN native (its activity pauses / resumes Unity).</summary>
		internal static bool BlocksAppOpen => Busy || AdFlowGuard.ShouldSuppressAppOpen();
	}
}
