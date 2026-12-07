using System;
using System.Collections.Generic;
using GoogleMobileAds.Api;
using GoogleMobileAds.Ump.Api;
using Falcon.Modules.Core.ThirdParty.Mediation.Runtime;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// Google Mobile Ads (GMA Unity 11.5.0, UPM com.google.ads.mobile) + Google UMP, the ads stack RobotRacing / IdleClicker ship with
	/// Falcon (AdMob mediation; adapters are UPM packages, no code per network). Game API:
	/// <list type="bullet">
	/// <item><see cref="ShowRewarded"/>(placement, done(bool rewarded)), <see cref="ShowInterstitial"/>(placement, closed) - the game decides
	///   WHEN (its own pacing or <see cref="KitPacing"/>); the kit loads / retries, tracks every step (Track.Ads*) and logs revenue.</item>
	/// <item><see cref="ShowBanner"/>(collapsible) / <see cref="HideBanner"/>, <see cref="ShowMrec"/>(placement, screen rect) / <see cref="HideMrec"/>.</item>
	/// <item>App open: automatic when the player returns after KitConfig.appOpenMinAwaySeconds (never on a cold start, Falcon 37 / 42);
	///   <see cref="AppOpenFilter"/> / <see cref="ResumeAppOpenHandler"/> let the game apply its own rules.</item>
	/// <item><see cref="AdsRemoved"/> (No Ads purchase): no interstitial / app open / banner / MREC; rewarded keeps working.</item>
	/// <item><see cref="SuppressNextAppOpen"/> before opening a store page / IAP dialog / external link.</item>
	/// </list>
	/// Editor / PC / KitConfig.adsEnabled = false: no SDK; rewarded and interstitial are "shown" at once (events printed, reward granted)
	/// so game flows and call sites can be tested.
	/// Mediation (<see cref="KitConfig.mediation"/>): AdMob = every format through GMA. MaxAndAdMob = a format with a MAX unit goes through
	/// AppLovin MAX (<see cref="IKitMaxAds"/>, assembly FalconKit.Max), the collapsible banner and formats without a MAX unit through GMA.
	/// The game API is the same in both modes.
	/// </summary>
	public static class KitAds
	{
		private static KitConfig Config => Kit.Config;

		/// <summary>Real ads: Android / iOS device with KitConfig.adsEnabled.</summary>
		public static bool UsesSdk => Kit.OnDevice && Config.adsEnabled;

		/// <summary>MobileAds.Initialize finished (after the CMP).</summary>
		public static bool Initialized { get; private set; }

		/// <summary>Raised once when MobileAds is initialised (ads start loading).</summary>
		public static event Action Ready;

		/// <summary>A fullscreen ad covers the game: the kit's interstitial / rewarded / app open, or an FSN native / FSN flow (KitFsn).</summary>
		public static bool FullscreenShowing => _adOnScreen || KitFsn.Busy;

		/// <summary>The kit's own interstitial / rewarded / app open is on screen (FSN natives not counted): FSN's flow watchdog reads it.</summary>
		internal static bool AdOnScreen => _adOnScreen;

		private static bool _adOnScreen;

		/// <summary>KitFsn: an FSN native / flow ended; the app open gap (appOpenMinGapSeconds) counts from here too.</summary>
		internal static void MarkFullscreenClosed() => LastFullscreenClosedAt = Time.realtimeSinceStartup;

		/// <summary>Realtime (Time.realtimeSinceStartup) when the last fullscreen ad closed.</summary>
		public static float LastFullscreenClosedAt { get; private set; } = -9999f;

		/// <summary>Extra game rule for the resume app open: return false to skip it this time (tutorial, IAP flow ...).</summary>
		public static Func<bool> AppOpenFilter;

		/// <summary>When set, a qualifying resume calls this instead of showing the app open itself (the game then calls
		/// <see cref="ShowAppOpen"/> through its own pacing layer).</summary>
		public static Action ResumeAppOpenHandler;

		private static bool _adsRemoved;

		/// <summary>MAX backend (FalconKit.Max registers it at load when the AppLovin MAX plugin is in the project).</summary>
		internal static IKitMaxAds Max;

		/// <summary>The AppLovin MAX plugin + FalconKit.Max are in this build.</summary>
		public static bool MaxAvailable => Max != null;

		/// <summary>MaxSdk.InitializeSdk finished (mediation MaxAndAdMob, after the CMP).</summary>
		public static bool MaxInitialized { get; private set; }

		private static bool _maxInitStarted, _maxBannerVisible;

		/// <summary>The MAX unit serving <paramref name="format"/> in this build, or null = GMA serves it.</summary>
		private static string MaxUnitFor(string format) => Max != null ? Config.MaxUnit(format) : null;

		/// <summary>No Ads purchased: interstitial / app open / banner / MREC off (rewarded stays). Set it at boot and after the purchase.</summary>
		public static bool AdsRemoved
		{
			get => _adsRemoved;
			set
			{
				_adsRemoved = value;
				if (value)
				{
					DestroyBanner();
					DestroyMaxBanner();
					HideMrec();
				}
			}
		}

		private static bool _consentStarted, _initStarted, _consentGathered, _suppressNextAppOpen;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Initialized = _adOnScreen = MaxInitialized = false;
			_maxInitStarted = _maxBannerVisible = false;
			LastFullscreenClosedAt = -9999f;
			Ready = null;
			AppOpenFilter = null;
			ResumeAppOpenHandler = null;
			_adsRemoved = _consentStarted = _initStarted = _consentGathered = _suppressNextAppOpen = false;
			_inter = null;
			_rewarded = null;
			_appOpen = null;
			_banner = null;
			_mrec = null;
			_interLoading = _rewardedLoading = _appOpenLoading = false;
			_bannerWanted = _bannerLoaded = _bannerVisible = _bannerRetryPending = false;
			_mrecWanted = _mrecLoaded = _mrecVisible = false;
			_lastCollapsibleAt = -9999f;
			Failures.Clear();
			_current = null;
		}

		private static void Log(string message) => Debug.Log("[Ads] " + message);

		// ───────────── consent + init ─────────────

		/// <summary>Kit.Start: UMP consent (form only where required), then MobileAds.Initialize if ads may be requested.</summary>
		internal static void StartConsentAndAds()
		{
			if (_consentStarted)
			{
				return;
			}
			_consentStarted = true;
			if (!UsesSdk)
			{
				Log(Kit.OnDevice ? "KitConfig.adsEnabled is off - no ad SDK, CMP counted as answered." : "Editor / PC - no ad SDK (mock ads).");
				return;
			}
			LogMediation();
			MobileAds.RaiseAdEventsOnUnityMainThread = true;
			List<string> testDevices = new List<string>(Config.admobTestDeviceIds ?? Array.Empty<string>());
			MobileAds.SetRequestConfiguration(new RequestConfiguration { TestDeviceIds = testDevices });
			ConsentRequestParameters parameters = new ConsentRequestParameters
			{
				ConsentDebugSettings = new ConsentDebugSettings
				{
					DebugGeography = Config.umpDebugAsEea ? DebugGeography.EEA : DebugGeography.Disabled,
					TestDeviceHashedIds = testDevices
				}
			};
			Log("UMP consent update (CMP first)");
			ConsentInformation.Update(parameters, updateError => Kit.Post(() =>
			{
				if (updateError != null)
				{
					Log("UMP update error: " + updateError.Message);
				}
				ConsentForm.LoadAndShowConsentFormIfRequired(formError => Kit.Post(() =>
				{
					if (formError != null)
					{
						Log("UMP form error: " + formError.Message);
					}
					_consentGathered = true;
					Log($"Consent {ConsentInformation.ConsentStatus}, privacy options {ConsentInformation.PrivacyOptionsRequirementStatus}, " +
						$"can request ads {ConsentInformation.CanRequestAds()}");
					KitConsent.MarkResolved();
					if (ConsentInformation.CanRequestAds())
					{
						InitializeSdk();
					}
				}));
			}));
		}

		private static void LogMediation()
		{
			if (!Config.MaxSelected)
			{
				Log("mediation AdMob");
				return;
			}
			if (Max == null)
			{
				Debug.LogError("[Ads] mediation MaxAndAdMob but the AppLovin MAX plugin / FalconKit.Max is not in this build (install.ps1 -Max) - " +
							   "every format goes through AdMob.");
				return;
			}
			if (!Config.MaxActiveInThisBuild)
			{
				Log($"mediation MaxAndAdMob, MAX {Max.SdkVersion}: TEST build without maxTestDeviceAdvertisingIds - MAX has no public test units, " +
					"so every format shows Google's AdMob TEST ads. Add the phones' GAIDs to test MAX itself.");
				return;
			}
			string units = string.Join(", ", Array.ConvertAll(KitConfig.MaxFormats, f => f + (MaxUnitFor(f) != null ? " MAX" : " AdMob")));
			Log($"mediation MaxAndAdMob, MAX {Max.SdkVersion}: {units}, collapsible banner AdMob" +
				(Config.useTestAdUnits ? $" (TEST build: MAX test devices {string.Join(",", Config.MaxTestDevices)})" : ""));
		}

		private static void InitializeSdk()
		{
			if (_initStarted)
			{
				return;
			}
			_initStarted = true;
			InitializeMax();
			MobileAds.Initialize(status => Kit.Post(() =>
			{
				Initialized = true;
				Log($"MobileAds initialized, ad units: {(Config.useTestAdUnits ? "Google TEST" : "real")}");
				Dictionary<string, AdapterStatus> map = status?.getAdapterStatusMap();
				if (map != null)
				{
					foreach (KeyValuePair<string, AdapterStatus> pair in map)
					{
						Log($"adapter {pair.Key}: {pair.Value?.InitializationState} ({pair.Value?.Latency} s) {pair.Value?.Description}");
					}
				}
				LoadInterstitial();
				LoadRewarded();
				LoadAppOpen();
				if (Config.openAdInspector && !Config.MaxActiveInThisBuild)
				{
					OpenAdInspector();
				}
				Kit.Safe(() => Ready?.Invoke(), "KitAds.Ready");
			}));
		}

		/// <summary>Settings "privacy options" button: show it only when this is true (UMP requires it in GDPR regions).</summary>
		public static bool PrivacyOptionsRequired =>
			UsesSdk && _consentGathered && ConsentInformation.PrivacyOptionsRequirementStatus == PrivacyOptionsRequirementStatus.Required;

		public static void ShowPrivacyOptions(Action done = null)
		{
			if (!UsesSdk)
			{
				done?.Invoke();
				return;
			}
			ConsentForm.ShowPrivacyOptionsForm(error => Kit.Post(() =>
			{
				if (error != null)
				{
					Log("Privacy options error: " + error.Message);
				}
				KitConsent.MarkResolved();
				if (ConsentInformation.CanRequestAds())
				{
					InitializeSdk();
				}
				done?.Invoke();
			}));
		}

		/// <summary>Mediation debugger: MAX's Mediation Debugger when MAX serves ads in this build, else AdMob's Ad Inspector (registered test
		/// devices only).</summary>
		public static void OpenAdInspector()
		{
			if (!UsesSdk)
			{
				return;
			}
			if (MaxInitialized && Config.ActiveMaxUnits.Length > 0)
			{
				Max.OpenMediationDebugger();
				return;
			}
			MobileAds.OpenAdInspector(error => Kit.Post(() =>
			{
				if (error != null)
				{
					Log("Ad Inspector error (device not a test device?): " + error.GetMessage());
				}
			}));
		}

		/// <summary>The next resume does not show an app open (call before IAP dialogs, store pages, external links, share sheets).</summary>
		public static void SuppressNextAppOpen() => _suppressNextAppOpen = true;

		// ───────────── retry ─────────────

		private static readonly Dictionary<string, int> Failures = new Dictionary<string, int>();

		private static void RetryLater(string slot, Action load)
		{
			Failures.TryGetValue(slot, out int count);
			count++;
			Failures[slot] = count;
			float delay = Mathf.Min(Config.retryMaxDelay, Config.retryBaseDelay * Mathf.Pow(2f, count - 1));
			Kit.After(delay, load);
		}

		private static void Succeeded(string slot) => Failures.Remove(slot);

		private static string ErrorText(AdError error) => error != null ? error.GetMessage() : "unknown";

		// ───────────── fullscreen show context ─────────────

		private sealed class ShowContext
		{
			public string Format;
			public string Placement;
			public Action<bool> Done;
			public bool Earned;
			public bool Finished;
			/// <summary>Set when it closed: the ad really showed (false = display failed).</summary>
			public bool Shown;
		}

		private static ShowContext _current;

		private static void BeginFullscreen(string format, string placement, Action<bool> done)
		{
			_adOnScreen = true;
			_current = new ShowContext { Format = format, Placement = placement, Done = done };
		}

		/// <summary>Closed / failed: one frame later (a reward callback may still be in the queue), resume the game once.</summary>
		private static void EndFullscreen(ShowContext context, bool shown)
		{
			if (context == null || context.Finished)
			{
				return;
			}
			Kit.Post(() => Kit.Post(() =>
			{
				if (context.Finished)
				{
					return;
				}
				context.Finished = true;
				context.Shown = shown;
				if (_current == context)
				{
					_current = null;
				}
				_adOnScreen = false;
				if (shown)
				{
					LastFullscreenClosedAt = Time.realtimeSinceStartup;
				}
				bool result = context.Format == "rewarded" ? context.Earned : shown;
				Kit.Safe(() => context.Done?.Invoke(result), context.Format + " callback");
			}));
		}

		// ───────────── interstitial ─────────────

		private static InterstitialAd _inter;
		private static bool _interLoading;

		public static bool IsInterstitialReady
		{
			get
			{
				if (!UsesSdk)
				{
					return true;
				}
				string max = MaxUnitFor(KitConfig.FormatInterstitial);
				return max != null ? MaxInitialized && Max.IsFullscreenReady(KitConfig.FormatInterstitial, max) : _inter != null && _inter.CanShowAd();
			}
		}

		private static void LoadInterstitial()
		{
			if (LoadOnMax(KitConfig.FormatInterstitial))
			{
				return;
			}
			string unit = Config.InterstitialUnit;
			if (!Initialized || _interLoading || _inter != null || string.IsNullOrEmpty(unit) || AdsRemoved)
			{
				return;
			}
			_interLoading = true;
			InterstitialAd.Load(unit, new AdRequest(), (ad, error) => Kit.Post(() =>
			{
				_interLoading = false;
				if (error != null || ad == null)
				{
					Track.AdLoadFailed("interstitial", error != null ? error.GetMessage() : "no ad");
					RetryLater("interstitial", LoadInterstitial);
					return;
				}
				Succeeded("interstitial");
				_inter = ad;
				ResponseInfo info = ad.GetResponseInfo();
				ad.OnAdPaid += value => Kit.Post(() => Paid("interstitial", unit, info, value));
				ad.OnAdClicked += () => Kit.Post(() => Track.AdClicked("interstitial", _current?.Placement));
				ad.OnAdFullScreenContentOpened += () => Kit.Post(() => Track.AdDisplayed("interstitial", _current?.Placement));
				ad.OnAdFullScreenContentClosed += () => Kit.Post(() => CloseInterstitial(ad, true));
				ad.OnAdFullScreenContentFailed += e => Kit.Post(() =>
				{
					Track.AdShowFailed("interstitial", _current?.Placement, ErrorText(e));
					CloseInterstitial(ad, false);
				});
				Track.AdLoaded("interstitial");
			}));
		}

		private static void CloseInterstitial(InterstitialAd ad, bool shown)
		{
			if (_inter == ad)
			{
				_inter = null;
			}
			ad.Destroy();
			EndFullscreen(_current, shown);
			LoadInterstitial();
		}

		/// <summary>
		/// Shows an interstitial now if one is loaded. Returns true when it started; <paramref name="onClosed"/> always runs exactly once
		/// (at once when nothing is shown). af_inters_show is sent when the SDK's show is called, af_inters_displayed when it opened.
		/// Pacing is the game's job (or <see cref="KitPacing.InterstitialAllowed"/>).
		/// </summary>
		public static bool ShowInterstitial(string placement, Action onClosed = null)
		{
			placement = string.IsNullOrEmpty(placement) ? "unknown" : placement;
			if (AdsRemoved || FullscreenShowing)
			{
				Kit.Safe(onClosed, "interstitial closed");
				return false;
			}
			if (!UsesSdk)
			{
				Track.AdShow("interstitial", placement);
				Track.AdDisplayed("interstitial", placement);
				KitPacing.InterstitialShown();
				Kit.Safe(onClosed, "interstitial closed");
				return true;
			}
			if (!IsInterstitialReady)
			{
				Track.AdNotReady("interstitial", placement);
				LoadInterstitial();
				Kit.Safe(onClosed, "interstitial closed");
				return false;
			}
			if (KitFsn.UseFor(FsnAdType.Interstitial))
			{
				// Falcon FSN: this interstitial, then the fullscreen native; onClosed after the native.
				KitFsn.RunInterstitial(closed => StartInterstitial(placement, closed), onClosed);
				return true;
			}
			StartInterstitial(placement, _ => onClosed?.Invoke());
			return true;
		}

		/// <summary>Shows the loaded interstitial now; <paramref name="closed"/>(shown) once after it closed / failed.</summary>
		private static void StartInterstitial(string placement, Action<bool> closed)
		{
			BeginFullscreen("interstitial", placement, closed);
			Track.AdShow("interstitial", placement);
			KitPacing.InterstitialShown();
			string max = MaxUnitFor(KitConfig.FormatInterstitial);
			if (max != null)
			{
				Max.ShowFullscreen(KitConfig.FormatInterstitial, max, placement);
			}
			else
			{
				_inter.Show();
			}
		}

		// ───────────── rewarded ─────────────

		private static RewardedAd _rewarded;
		private static bool _rewardedLoading;

		public static bool IsRewardedReady
		{
			get
			{
				if (!UsesSdk)
				{
					return true;
				}
				string max = MaxUnitFor(KitConfig.FormatRewarded);
				bool ready = max != null ? MaxInitialized && Max.IsFullscreenReady(KitConfig.FormatRewarded, max) : _rewarded != null && _rewarded.CanShowAd();
				if (!ready)
				{
					LoadRewarded();
				}
				return ready;
			}
		}

		private static void LoadRewarded()
		{
			if (LoadOnMax(KitConfig.FormatRewarded))
			{
				return;
			}
			string unit = Config.RewardedUnit;
			if (!Initialized || _rewardedLoading || _rewarded != null || string.IsNullOrEmpty(unit))
			{
				return;
			}
			_rewardedLoading = true;
			RewardedAd.Load(unit, new AdRequest(), (ad, error) => Kit.Post(() =>
			{
				_rewardedLoading = false;
				if (error != null || ad == null)
				{
					Track.AdLoadFailed("rewarded", error != null ? error.GetMessage() : "no ad");
					RetryLater("rewarded", LoadRewarded);
					return;
				}
				Succeeded("rewarded");
				_rewarded = ad;
				ResponseInfo info = ad.GetResponseInfo();
				ad.OnAdPaid += value => Kit.Post(() => Paid("rewarded", unit, info, value));
				ad.OnAdClicked += () => Kit.Post(() => Track.AdClicked("rewarded", _current?.Placement));
				ad.OnAdFullScreenContentOpened += () => Kit.Post(() => Track.AdDisplayed("rewarded", _current?.Placement));
				ad.OnAdFullScreenContentClosed += () => Kit.Post(() => CloseRewarded(ad, true));
				ad.OnAdFullScreenContentFailed += e => Kit.Post(() =>
				{
					Track.AdShowFailed("rewarded", _current?.Placement, ErrorText(e));
					CloseRewarded(ad, false);
				});
				Track.AdLoaded("rewarded");
			}));
		}

		private static void CloseRewarded(RewardedAd ad, bool shown)
		{
			if (_rewarded == ad)
			{
				_rewarded = null;
			}
			ad.Destroy();
			EndFullscreen(_current, shown);
			LoadRewarded();
		}

		/// <summary>
		/// Shows a rewarded ad. <paramref name="done"/>(true) = give the reward, (false) = not ready / closed early / failed; it runs exactly
		/// once, after the ad closed. Not ready -> done(false) at once (show the player a toast, e.g. "No ad available, try again").
		/// </summary>
		public static void ShowRewarded(string placement, Action<bool> done)
		{
			placement = string.IsNullOrEmpty(placement) ? "unknown" : placement;
			if (FullscreenShowing)
			{
				Kit.Safe(() => done?.Invoke(false), "rewarded callback");
				return;
			}
			if (!UsesSdk)
			{
				Track.AdShow("rewarded", placement);
				Track.AdDisplayed("rewarded", placement);
				Track.AdRewardEarned(placement);
				Kit.Safe(() => done?.Invoke(true), "rewarded callback");
				return;
			}
			if (!IsRewardedReady)
			{
				Track.AdNotReady("rewarded", placement);
				Kit.Safe(() => done?.Invoke(false), "rewarded callback");
				return;
			}
			if (!AdsRemoved && KitFsn.UseFor(FsnAdType.Rewarded))
			{
				// Falcon FSN: this rewarded, then the fullscreen native; done(reward) after the native. No Ads bought: no native.
				KitFsn.RunRewarded(closed => StartRewarded(placement, closed), done);
				return;
			}
			StartRewarded(placement, (shown, earned) => done?.Invoke(earned));
		}

		/// <summary>Shows the loaded rewarded now; <paramref name="closed"/>(shown, earned) once after it closed / failed.</summary>
		private static void StartRewarded(string placement, Action<bool, bool> closed)
		{
			BeginFullscreen("rewarded", placement, null);
			ShowContext context = _current;
			context.Done = earned => closed(context.Shown, earned);
			Track.AdShow("rewarded", placement);
			string max = MaxUnitFor(KitConfig.FormatRewarded);
			if (max != null)
			{
				Max.ShowFullscreen(KitConfig.FormatRewarded, max, placement); // reward: MaxRewardEarned
				return;
			}
			_rewarded.Show(reward => Kit.Post(() =>
			{
				if (!context.Earned)
				{
					context.Earned = true;
					Track.AdRewardEarned(context.Placement);
				}
			}));
		}

		// ───────────── app open (resume only) ─────────────

		private static AppOpenAd _appOpen;
		private static bool _appOpenLoading;
		private static DateTime _appOpenLoadedAt;

		/// <summary>An app open ad expires 4 h after it loaded (Google).</summary>
		public static bool IsAppOpenReady
		{
			get
			{
				if (!UsesSdk)
				{
					return false;
				}
				string max = MaxUnitFor(KitConfig.FormatAppOpen);
				return max != null
					? MaxInitialized && Max.IsFullscreenReady(KitConfig.FormatAppOpen, max)
					: _appOpen != null && _appOpen.CanShowAd() && (DateTime.UtcNow - _appOpenLoadedAt).TotalHours < 4;
			}
		}

		private static void LoadAppOpen()
		{
			if (LoadOnMax(KitConfig.FormatAppOpen))
			{
				return;
			}
			string unit = Config.AppOpenUnit;
			if (!Initialized || _appOpenLoading || IsAppOpenReady || string.IsNullOrEmpty(unit) || AdsRemoved)
			{
				return;
			}
			_appOpen?.Destroy();
			_appOpen = null;
			_appOpenLoading = true;
			AppOpenAd.Load(unit, new AdRequest(), (ad, error) => Kit.Post(() =>
			{
				_appOpenLoading = false;
				if (error != null || ad == null)
				{
					Track.AdLoadFailed("app_open", error != null ? error.GetMessage() : "no ad");
					RetryLater("app_open", LoadAppOpen);
					return;
				}
				Succeeded("app_open");
				_appOpen = ad;
				_appOpenLoadedAt = DateTime.UtcNow;
				ResponseInfo info = ad.GetResponseInfo();
				ad.OnAdPaid += value => Kit.Post(() => Paid("app_open", unit, info, value));
				ad.OnAdFullScreenContentOpened += () => Kit.Post(() => Track.AdDisplayed("app_open", _current?.Placement));
				ad.OnAdFullScreenContentClosed += () => Kit.Post(() => CloseAppOpen(ad, true));
				ad.OnAdFullScreenContentFailed += e => Kit.Post(() =>
				{
					Track.AdShowFailed("app_open", _current?.Placement, ErrorText(e));
					CloseAppOpen(ad, false);
				});
			}));
		}

		private static void CloseAppOpen(AppOpenAd ad, bool shown)
		{
			if (_appOpen == ad)
			{
				_appOpen = null;
			}
			ad.Destroy();
			EndFullscreen(_current, shown);
			LoadAppOpen();
		}

		/// <summary>Shows the app open ad if loaded (no pacing here). <paramref name="onClosed"/> runs once. Normally called by the kit on
		/// resume; a game with its own pacing calls it from <see cref="ResumeAppOpenHandler"/>.</summary>
		public static bool ShowAppOpen(string placement, Action onClosed = null)
		{
			if (!UsesSdk || AdsRemoved || FullscreenShowing || !IsAppOpenReady)
			{
				LoadAppOpen();
				if (UsesSdk && !AdsRemoved && !FullscreenShowing && KitFsn.TryShowAppOpen(onClosed))
				{
					return true; // Falcon FSN "aoa" native instead of the missing app open
				}
				Kit.Safe(onClosed, "app open closed");
				return false;
			}
			placement = string.IsNullOrEmpty(placement) ? "resume" : placement;
			BeginFullscreen("app_open", placement, _ => onClosed?.Invoke());
			string max = MaxUnitFor(KitConfig.FormatAppOpen);
			if (max != null)
			{
				Max.ShowFullscreen(KitConfig.FormatAppOpen, max, placement);
				return true;
			}
			AppOpenAd ad = _appOpen;
			ad.Show();
			return true;
		}

		/// <summary>KitRunner: the app came back after <paramref name="awaySeconds"/> in the background.</summary>
		internal static void OnResume(double awaySeconds)
		{
			if (!UsesSdk || !Initialized || !Config.appOpenOnResume)
			{
				return;
			}
			if (FullscreenShowing)
			{
				return; // the pause was our own fullscreen ad (or an FSN native)
			}
			if (KitFsn.BlocksAppOpen)
			{
				Log("app open skipped: an FSN native just closed.");
				return;
			}
			if (_suppressNextAppOpen)
			{
				_suppressNextAppOpen = false;
				Log("app open skipped: the player left on purpose (IAP / link / ad click).");
				return;
			}
			if (AdsRemoved || awaySeconds < Config.appOpenMinAwaySeconds ||
				Time.realtimeSinceStartup - LastFullscreenClosedAt < Config.appOpenMinGapSeconds)
			{
				return;
			}
			if (AppOpenFilter != null)
			{
				bool allowed = false;
				Kit.Safe(() => allowed = AppOpenFilter(), "AppOpenFilter");
				if (!allowed)
				{
					return;
				}
			}
			if (ResumeAppOpenHandler != null)
			{
				Kit.Safe(ResumeAppOpenHandler, "ResumeAppOpenHandler");
				return;
			}
			ShowAppOpen("resume");
		}

		// ───────────── banner (adaptive bottom, optional collapsible) ─────────────

		private static BannerView _banner;
		private static bool _bannerWanted, _bannerLoaded, _bannerVisible, _bannerRetryPending, _bannerCollapsible, _bannerAdaptive;
		private static float _lastCollapsibleAt = -9999f;

		/// <summary>Placement name reported with banner revenue.</summary>
		public static string BannerPlacement = "banner";

		/// <summary>
		/// Shows the bottom banner (adaptive unless remote config adaptive_banner_enable = false -> 320x50). <paramref name="collapsible"/>:
		/// ask for a collapsible banner (Falcon checklist 41: adaptive only, test id .../2014213617) at most once per
		/// KitConfig.collapsibleBannerInterval; otherwise the normal banner stays. Call again freely (cheap).
		/// </summary>
		public static void ShowBanner(bool collapsible = false)
		{
			_bannerWanted = true;
			if (!UsesSdk || AdsRemoved || !Initialized)
			{
				return;
			}
			bool adaptive = KitRemoteConfig.GetBool(KitRemoteConfig.AdaptiveBannerEnable, true);
			bool wantCollapsible = collapsible && adaptive && Time.realtimeSinceStartup - _lastCollapsibleAt >= Config.collapsibleBannerInterval &&
								   !string.IsNullOrEmpty(Config.CollapsibleBannerUnit);
			if (MaxUnitFor(KitConfig.FormatBanner) != null)
			{
				// MAX banner; a collapsible request (Falcon 41: AdMob only) puts an AdMob collapsible banner over it until the next plain
				// ShowBanner(), which goes back to the MAX banner. The MAX banner stays visible while the AdMob one loads.
				if (wantCollapsible)
				{
					CreateBanner(true, true);
				}
				else if (!collapsible && _banner != null)
				{
					DestroyBanner();
				}
				ApplyBannerVisibility();
				return;
			}
			if (_banner == null || adaptive != _bannerAdaptive || wantCollapsible)
			{
				CreateBanner(adaptive, wantCollapsible);
			}
			ApplyBannerVisibility();
		}

		public static void HideBanner()
		{
			_bannerWanted = false;
			ApplyBannerVisibility();
		}

		/// <summary>Screen pixels the banner covers (0 when hidden / not loaded) - move HUD elements up by this.</summary>
		public static float BannerHeightPixels =>
			_banner != null && _bannerLoaded && _bannerVisible ? _banner.GetHeightInPixels() :
			_maxBannerVisible && Max != null && Max.BannerLoaded ? Max.BannerHeightPixels : 0f;

		private static void CreateBanner(bool adaptive, bool collapsible)
		{
			string unit = collapsible ? Config.CollapsibleBannerUnit : Config.BannerUnit;
			if (string.IsNullOrEmpty(unit))
			{
				return;
			}
			DestroyBanner();
			_bannerAdaptive = adaptive;
			_bannerCollapsible = collapsible;
			AdSize size = adaptive ? AdSize.GetCurrentOrientationAnchoredAdaptiveBannerAdSizeWithWidth(AdSize.FullWidth) : AdSize.Banner;
			BannerView view = _banner = new BannerView(unit, size, AdPosition.Bottom);
			view.Hide(); // GMA's Android banner shows itself on load unless hidden first
			_bannerVisible = false;
			string format = collapsible ? "collapsible_banner" : "banner";
			view.OnAdPaid += value => Kit.Post(() =>
			{
				if (_banner == view)
				{
					Paid(format, unit, view.GetResponseInfo(), value, BannerPlacement);
				}
			});
			view.OnAdClicked += () => Kit.Post(() =>
			{
				SuppressNextAppOpen();
				Track.AdClicked(format, BannerPlacement);
			});
			view.OnBannerAdLoaded += () => Kit.Post(() =>
			{
				if (_banner != view)
				{
					return;
				}
				Succeeded("banner");
				_bannerLoaded = true;
				_bannerVisible = true; // a freshly loaded Android banner is visible; ApplyBannerVisibility hides it if not wanted
				ApplyBannerVisibility();
			});
			view.OnBannerAdLoadFailed += error => Kit.Post(() =>
			{
				if (_banner != view)
				{
					return;
				}
				Track.AdLoadFailed(format, ErrorText(error));
				if (collapsible && MaxUnitFor(KitConfig.FormatBanner) != null)
				{
					DestroyBanner(); // MAX mode: no collapsible this time, the MAX banner keeps the slot
					ApplyBannerVisibility();
					return;
				}
				if (!_bannerLoaded)
				{
					view.Hide();
					_bannerVisible = false;
				}
				_bannerRetryPending = true;
				RetryLater("banner", () =>
				{
					_bannerRetryPending = false;
					if (_banner == view)
					{
						view.LoadAd(new AdRequest());
					}
				});
			});
			AdRequest request = new AdRequest();
			if (collapsible)
			{
				request.Extras.Add("collapsible", "bottom");
				_lastCollapsibleAt = Time.realtimeSinceStartup;
			}
			view.LoadAd(request);
		}

		private static void DestroyBanner()
		{
			_bannerLoaded = _bannerVisible = false;
			_banner?.Destroy();
			_banner = null;
		}

		private static void DestroyMaxBanner()
		{
			if (Max != null && _maxBannerVisible)
			{
				Max.HideBanner();
			}
			_maxBannerVisible = false;
			Max?.DestroyBanner();
		}

		private static void ApplyBannerVisibility()
		{
			bool want = _bannerWanted && !AdsRemoved && !FullscreenShowing;
			string maxUnit = MaxUnitFor(KitConfig.FormatBanner);
			if (maxUnit != null && MaxInitialized && Initialized)
			{
				bool maxWant = want && !(_banner != null && _bannerLoaded); // an AdMob collapsible banner covers the slot
				if (maxWant && !_maxBannerVisible)
				{
					Max.ShowBanner(maxUnit, BannerPlacement, KitRemoteConfig.GetBool(KitRemoteConfig.AdaptiveBannerEnable, true));
					_maxBannerVisible = true;
				}
				else if (!maxWant && _maxBannerVisible)
				{
					Max.HideBanner();
					_maxBannerVisible = false;
				}
			}
			if (_banner == null || !_bannerLoaded)
			{
				return;
			}
			if (want && !_bannerVisible)
			{
				_banner.Show();
				_bannerVisible = true;
			}
			else if (!want && _bannerVisible)
			{
				_banner.Hide();
				_bannerVisible = false;
			}
		}

		// ───────────── MREC 300x250 ─────────────

		private static BannerView _mrec;
		private static bool _mrecWanted, _mrecLoaded, _mrecVisible;
		private static string _mrecPlacement = "mrec";

		/// <summary>
		/// MREC centred in <paramref name="screenRect"/> (Unity screen pixels, origin bottom-left, e.g. from RectTransformUtility). Returns
		/// true when it is visible now; the first call only loads it (call again when the popup is still open, or on every Update).
		/// </summary>
		public static bool ShowMrec(string placement, Rect screenRect)
		{
			string max = MaxUnitFor(KitConfig.FormatMrec);
			if (max != null)
			{
				if (!UsesSdk || !MaxInitialized || AdsRemoved)
				{
					return false;
				}
				_mrecWanted = true;
				_mrecPlacement = string.IsNullOrEmpty(placement) ? "mrec" : placement;
				return Max.ShowMrec(max, _mrecPlacement, screenRect.center, true);
			}
			if (!UsesSdk || !Initialized || AdsRemoved || string.IsNullOrEmpty(Config.MrecUnit))
			{
				return false;
			}
			_mrecWanted = true;
			_mrecPlacement = string.IsNullOrEmpty(placement) ? "mrec" : placement;
			float scale = Mathf.Max(0.5f, MobileAds.Utils.GetDeviceScale());
			int x = Mathf.Max(0, Mathf.RoundToInt(screenRect.center.x / scale - 150f));
			int y = Mathf.Max(0, Mathf.RoundToInt((Screen.height - screenRect.center.y) / scale - 125f));
			if (_mrec == null)
			{
				CreateMrec(x, y);
				return false;
			}
			_mrec.SetPosition(x, y);
			if (!_mrecLoaded)
			{
				return false;
			}
			if (!_mrecVisible)
			{
				_mrec.Show();
				_mrecVisible = true;
			}
			return true;
		}

		/// <summary>MREC loaded and ready to show (starts loading it when not yet created).</summary>
		public static bool IsMrecReady
		{
			get
			{
				string max = MaxUnitFor(KitConfig.FormatMrec);
				if (max != null)
				{
					if (!UsesSdk || !MaxInitialized || AdsRemoved)
					{
						return false;
					}
					if (!Max.MrecLoaded)
					{
						Max.ShowMrec(max, _mrecPlacement, new Vector2(Screen.width / 2f, Screen.height / 2f), false); // create hidden = load
					}
					return Max.MrecLoaded;
				}
				if (!UsesSdk || !Initialized || AdsRemoved || string.IsNullOrEmpty(Config.MrecUnit))
				{
					return false;
				}
				if (_mrec == null)
				{
					CreateMrec(0, 0);
				}
				return _mrecLoaded;
			}
		}

		/// <summary>Loads the MREC hidden so the first ShowMrec is instant (call after KitAds.Ready in games that use MREC).</summary>
		public static void PreloadMrec() => _ = IsMrecReady;

		private static void CreateMrec(int x, int y)
		{
			string unit = Config.MrecUnit;
			{
				BannerView view = _mrec = new BannerView(unit, AdSize.MediumRectangle, x, y);
				view.Hide();
				view.OnAdPaid += value => Kit.Post(() => Paid("mrec", unit, view.GetResponseInfo(), value, _mrecPlacement));
				view.OnAdClicked += () => Kit.Post(() =>
				{
					SuppressNextAppOpen();
					Track.AdClicked("mrec", _mrecPlacement);
				});
				view.OnBannerAdLoaded += () => Kit.Post(() =>
				{
					if (_mrec != view)
					{
						return;
					}
					Succeeded("mrec");
					_mrecLoaded = true;
					_mrecVisible = true;
					if (!_mrecWanted || AdsRemoved)
					{
						view.Hide();
						_mrecVisible = false;
					}
				});
				view.OnBannerAdLoadFailed += error => Kit.Post(() =>
				{
					if (_mrec != view)
					{
						return;
					}
					Track.AdLoadFailed("mrec", ErrorText(error));
					if (!_mrecLoaded)
					{
						view.Hide();
						_mrecVisible = false;
					}
					RetryLater("mrec", () =>
					{
						if (_mrec == view)
						{
							view.LoadAd(new AdRequest());
						}
					});
				});
				view.LoadAd(new AdRequest());
			}
		}

		public static void HideMrec()
		{
			_mrecWanted = false;
			Max?.HideMrec();
			if (_mrec != null && _mrecVisible)
			{
				_mrec.Hide();
				_mrecVisible = false;
			}
		}

		// ───────────── per frame + revenue ─────────────

		internal static void Tick()
		{
			if (!UsesSdk || !Initialized)
			{
				return;
			}
			if (_bannerWanted && _banner == null && !_bannerRetryPending && !AdsRemoved && MaxUnitFor(KitConfig.FormatBanner) == null)
			{
				ShowBanner();
			}
			ApplyBannerVisibility();
		}

		private static void Paid(string format, string unit, ResponseInfo info, AdValue value, string placement = null)
		{
			if (value == null)
			{
				return;
			}
			string source = null;
			try
			{
				source = info?.GetLoadedAdapterResponseInfo()?.AdSourceName;
			}
			catch (Exception e)
			{
				Log("ad source unknown: " + e.Message);
			}
			// AdMob reports micros (Falcon checklist 45: x 0.000001)
			Track.AdRevenue(format, unit, placement ?? _current?.Placement ?? format, string.IsNullOrEmpty(source) ? "AdMob" : source,
				value.Value / 1_000_000d, string.IsNullOrEmpty(value.CurrencyCode) ? "USD" : value.CurrencyCode, value.Precision.ToString(),
				Track.PlatformAdMob);
		}

		// ───────────── AppLovin MAX (mediation MaxAndAdMob) ─────────────

		private static void InitializeMax()
		{
			string[] units = Max != null ? Config.ActiveMaxUnits : Array.Empty<string>();
			if (_maxInitStarted || units.Length == 0)
			{
				return;
			}
			_maxInitStarted = true;
			Log($"MAX {Max.SdkVersion} initialize ({units.Length} units)");
			Max.Initialize(Config, units, ok =>
			{
				MaxInitialized = true;
				Log("MAX initialized" + (ok ? "" : " - NOT successfully (SDK key in AppLovinSettings? network?)"));
				LoadInterstitial();
				LoadRewarded();
				LoadAppOpen();
				ApplyBannerVisibility();
				if (Config.openAdInspector)
				{
					OpenAdInspector();
				}
			});
		}

		/// <summary>MAX serves <paramref name="format"/>: (re)load it there. True = GMA must not load it.</summary>
		private static bool LoadOnMax(string format)
		{
			string unit = MaxUnitFor(format);
			if (unit == null)
			{
				return false;
			}
			if (MaxInitialized && !(AdsRemoved && format != KitConfig.FormatRewarded))
			{
				Max.LoadFullscreen(format, unit);
			}
			return true;
		}

		private static void LoadMaxAgain(string format)
		{
			switch (format)
			{
			case KitConfig.FormatInterstitial:
				LoadInterstitial();
				break;
			case KitConfig.FormatRewarded:
				LoadRewarded();
				break;
			case KitConfig.FormatAppOpen:
				LoadAppOpen();
				break;
			}
		}

		internal static void MaxLoaded(string format)
		{
			Succeeded(format);
			Track.AdLoaded(format);
		}

		internal static void MaxLoadFailed(string format, string error)
		{
			Track.AdLoadFailed(format, error);
			if (format != KitConfig.FormatBanner && format != KitConfig.FormatMrec) // MAX views retry on their own
			{
				RetryLater(format, () => LoadMaxAgain(format));
			}
		}

		internal static void MaxDisplayed(string format) => Track.AdDisplayed(format, _current?.Placement);

		internal static void MaxDisplayFailed(string format, string error)
		{
			Track.AdShowFailed(format, _current?.Placement, error);
			if (_current != null && _current.Format == format)
			{
				EndFullscreen(_current, false);
			}
			LoadMaxAgain(format);
		}

		internal static void MaxHidden(string format)
		{
			if (_current != null && _current.Format == format)
			{
				EndFullscreen(_current, true);
			}
			LoadMaxAgain(format);
		}

		internal static void MaxClicked(string format)
		{
			if (format == KitConfig.FormatBanner || format == KitConfig.FormatMrec)
			{
				SuppressNextAppOpen();
				Track.AdClicked(format, format == KitConfig.FormatBanner ? BannerPlacement : _mrecPlacement);
				return;
			}
			Track.AdClicked(format, _current?.Placement);
		}

		internal static void MaxRewardEarned()
		{
			ShowContext context = _current;
			if (context != null && context.Format == KitConfig.FormatRewarded && !context.Earned)
			{
				context.Earned = true;
				Track.AdRewardEarned(context.Placement);
			}
		}

		/// <summary>MAX reports revenue in USD (not micros).</summary>
		internal static void MaxRevenue(string format, string unit, string network, double revenueUsd, string precision, string placement)
		{
			if (string.IsNullOrEmpty(placement))
			{
				placement = format == KitConfig.FormatBanner ? BannerPlacement : format == KitConfig.FormatMrec ? _mrecPlacement : _current?.Placement ?? format;
			}
			Track.AdRevenue(format, unit, placement, string.IsNullOrEmpty(network) ? "AppLovin" : network, revenueUsd, "USD", precision,
				Track.PlatformMax);
		}
	}
}
