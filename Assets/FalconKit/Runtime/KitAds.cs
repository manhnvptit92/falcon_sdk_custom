using System;
using System.Collections.Generic;
using GoogleMobileAds.Api;
using GoogleMobileAds.Ump.Api;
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

		/// <summary>A fullscreen ad (interstitial / rewarded / app open) covers the game.</summary>
		public static bool FullscreenShowing { get; private set; }

		/// <summary>Realtime (Time.realtimeSinceStartup) when the last fullscreen ad closed.</summary>
		public static float LastFullscreenClosedAt { get; private set; } = -9999f;

		/// <summary>Extra game rule for the resume app open: return false to skip it this time (tutorial, IAP flow ...).</summary>
		public static Func<bool> AppOpenFilter;

		/// <summary>When set, a qualifying resume calls this instead of showing the app open itself (the game then calls
		/// <see cref="ShowAppOpen"/> through its own pacing layer).</summary>
		public static Action ResumeAppOpenHandler;

		private static bool _adsRemoved;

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
					HideMrec();
				}
			}
		}

		private static bool _consentStarted, _initStarted, _consentGathered, _suppressNextAppOpen;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Initialized = FullscreenShowing = false;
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

		private static void InitializeSdk()
		{
			if (_initStarted)
			{
				return;
			}
			_initStarted = true;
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
				if (Config.openAdInspector)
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

		/// <summary>AdMob Ad Inspector (registered test devices only; Falcon's "mediation debugger").</summary>
		public static void OpenAdInspector()
		{
			if (!UsesSdk)
			{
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
		}

		private static ShowContext _current;

		private static void BeginFullscreen(string format, string placement, Action<bool> done)
		{
			FullscreenShowing = true;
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
				if (_current == context)
				{
					_current = null;
				}
				FullscreenShowing = false;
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

		public static bool IsInterstitialReady => !UsesSdk || (_inter != null && _inter.CanShowAd());

		private static void LoadInterstitial()
		{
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
			if (_inter == null || !_inter.CanShowAd())
			{
				Track.AdNotReady("interstitial", placement);
				LoadInterstitial();
				Kit.Safe(onClosed, "interstitial closed");
				return false;
			}
			BeginFullscreen("interstitial", placement, _ => onClosed?.Invoke());
			Track.AdShow("interstitial", placement);
			KitPacing.InterstitialShown();
			_inter.Show();
			return true;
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
				bool ready = _rewarded != null && _rewarded.CanShowAd();
				if (!ready)
				{
					LoadRewarded();
				}
				return ready;
			}
		}

		private static void LoadRewarded()
		{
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
			if (_rewarded == null || !_rewarded.CanShowAd())
			{
				Track.AdNotReady("rewarded", placement);
				LoadRewarded();
				Kit.Safe(() => done?.Invoke(false), "rewarded callback");
				return;
			}
			BeginFullscreen("rewarded", placement, done);
			ShowContext context = _current;
			Track.AdShow("rewarded", placement);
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
		public static bool IsAppOpenReady =>
			UsesSdk && _appOpen != null && _appOpen.CanShowAd() && (DateTime.UtcNow - _appOpenLoadedAt).TotalHours < 4;

		private static void LoadAppOpen()
		{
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
				Kit.Safe(onClosed, "app open closed");
				return false;
			}
			BeginFullscreen("app_open", string.IsNullOrEmpty(placement) ? "resume" : placement, _ => onClosed?.Invoke());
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
				return; // the pause was our own fullscreen ad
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
		public static float BannerHeightPixels => _banner != null && _bannerLoaded && _bannerVisible ? _banner.GetHeightInPixels() : 0f;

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

		private static void ApplyBannerVisibility()
		{
			if (_banner == null || !_bannerLoaded)
			{
				return;
			}
			bool want = _bannerWanted && !AdsRemoved && !FullscreenShowing;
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
			if (_bannerWanted && _banner == null && !_bannerRetryPending && !AdsRemoved)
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
				value.Value / 1_000_000d, string.IsNullOrEmpty(value.CurrencyCode) ? "USD" : value.CurrencyCode, value.Precision.ToString());
		}
	}
}
