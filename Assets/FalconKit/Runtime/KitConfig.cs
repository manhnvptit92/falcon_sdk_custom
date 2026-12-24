using System.Linq;
using UnityEngine;

namespace FalconKit
{
	/// <summary>Who serves the ads. Falcon's sheet: the mediation is agreed per game before the integration.</summary>
	public enum KitMediation
	{
		/// <summary>Every format through Google AdMob mediation (GMA SDK; network adapters: install.ps1 -Adapters).</summary>
		AdMob = 0,

		/// <summary>AppLovin MAX (install.ps1 -Max) for interstitial / rewarded / banner / MREC / app open (Falcon checklist 33-39);
		/// AdMob (GMA) only for the collapsible banner (Falcon 41) and for a format whose MAX unit is empty.</summary>
		MaxAndAdMob = 1
	}

	/// <summary>
	/// Ids + switches of the Falcon publisher stack, one asset per game: Assets/FalconKit_Game/Resources/FalconKitConfig.asset
	/// (created by Tools ▸ FalconKit ▸ Apply Setup; kept outside Assets/FalconKit so a kit update never overwrites it).
	/// Other ids live where their SDK reads them: AdMob app id in GoogleMobileAdsSettings (written by the setup), AppsFlyer dev key in
	/// Assets/AppsFlyer/Resources/AppsFlyerSettings.asset (read by Falcon's FalconAppsFlyerAndAdjust), Firebase in Assets/google-services.json.
	/// An empty ad unit switches that format off; the game still runs.
	/// </summary>
	[CreateAssetMenu(menuName = "FalconKit/Config", fileName = "FalconKitConfig")]
	public class KitConfig : ScriptableObject
	{
		public const string ResourcePath = "FalconKitConfig";

		// Google's sample units (Android). Test / cheat builds must use these: live units must not be shown / clicked on own devices.
		public const string TestInterstitial = "ca-app-pub-3940256099942544/1033173712";
		public const string TestRewarded = "ca-app-pub-3940256099942544/5224354917";
		public const string TestBanner = "ca-app-pub-3940256099942544/9214589741";
		public const string TestCollapsibleBanner = "ca-app-pub-3940256099942544/2014213617";
		public const string TestAppOpen = "ca-app-pub-3940256099942544/9257395921";
		public const string TestMrec = "ca-app-pub-3940256099942544/6300978111";

		[Header("AdMob ad units (Android, real ids from Falcon). Empty = format off")]
		public string interstitialAndroid = "";
		public string rewardedAndroid = "";
		[Tooltip("Anchored adaptive banner at the bottom (also used for collapsible requests).")]
		public string bannerAndroid = "";
		[Tooltip("Shown only when the player comes back to the game, never on a cold start (Falcon checklist 37 / 42).")]
		public string appOpenAndroid = "";
		[Tooltip("300x250 MREC (Falcon checklist 44): loading screens, popups with room (settings ...).")]
		public string mrecAndroid = "";
		[Tooltip("On = Google's TEST units instead of the real ones above (test / cheat APKs). The store build turns it off (KitBuild.ApplyStoreBuild).")]
		public bool useTestAdUnits = true;

		public string InterstitialUnit => useTestAdUnits ? TestInterstitial : interstitialAndroid;
		public string RewardedUnit => useTestAdUnits ? TestRewarded : rewardedAndroid;
		public string BannerUnit => useTestAdUnits ? TestBanner : bannerAndroid;
		public string CollapsibleBannerUnit => useTestAdUnits ? TestCollapsibleBanner : bannerAndroid;
		public string AppOpenUnit => useTestAdUnits ? TestAppOpen : appOpenAndroid;
		public string MrecUnit => useTestAdUnits ? TestMrec : mrecAndroid;

		[Header("Mediation (agreed with Falcon per game)")]
		[Tooltip("AdMob = every format through AdMob mediation. MaxAndAdMob = AppLovin MAX for interstitial / rewarded / banner / MREC / app open, AdMob only for the collapsible banner and formats without a MAX unit (needs install.ps1 -Max).")]
		public KitMediation mediation = KitMediation.AdMob;

		[Header("AppLovin MAX ad units (Android, 16 hex chars; mediation = MaxAndAdMob). Empty = that format through AdMob")]
		public string maxInterstitialAndroid = "";
		public string maxRewardedAndroid = "";
		[Tooltip("Bottom banner (adaptive). ShowBanner(collapsible: true) still asks AdMob for the collapsible banner (bannerAndroid above).")]
		public string maxBannerAndroid = "";
		public string maxMrecAndroid = "";
		[Tooltip("AppLovin app open, resume only (Falcon 37: with MAX use AppLovin's app open and leave appOpenAndroid of AdMob empty).")]
		public string maxAppOpenAndroid = "";
		[Tooltip("Google advertising ids (GAID) of the test phones. MAX has no public test units: a TEST build uses MAX only when this list is not empty (these phones get MAX test ads); otherwise every format shows Google's AdMob test ads.")]
		public string[] maxTestDeviceAdvertisingIds = new string[0];
		[Tooltip("MAX Creative Debugger: shake the phone while an ad shows (Falcon 36). The store build turns it off.")]
		public bool maxCreativeDebugger = true;

		public const string FormatInterstitial = "interstitial";
		public const string FormatRewarded = "rewarded";
		public const string FormatBanner = "banner";
		public const string FormatMrec = "mrec";
		public const string FormatAppOpen = "app_open";
		public static readonly string[] MaxFormats = { FormatInterstitial, FormatRewarded, FormatBanner, FormatMrec, FormatAppOpen };

		public bool MaxSelected => mediation == KitMediation.MaxAndAdMob;

		public bool HasMaxTestDevices => MaxTestDevices.Length > 0;

		public string[] MaxTestDevices => (maxTestDeviceAdvertisingIds ?? new string[0]).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToArray();

		/// <summary>MAX may serve in this build: store build (real units), or a test build with MAX test devices.</summary>
		public bool MaxActiveInThisBuild => MaxSelected && (!useTestAdUnits || HasMaxTestDevices);

		/// <summary>The MAX unit typed in for <paramref name="format"/> (whatever the build).</summary>
		public string MaxUnitField(string format)
		{
			switch (format)
			{
			case FormatInterstitial: return maxInterstitialAndroid;
			case FormatRewarded: return maxRewardedAndroid;
			case FormatBanner: return maxBannerAndroid;
			case FormatMrec: return maxMrecAndroid;
			case FormatAppOpen: return maxAppOpenAndroid;
			default: return null;
			}
		}

		/// <summary>The MAX unit that serves <paramref name="format"/> in this build, or null = AdMob serves it.</summary>
		public string MaxUnit(string format)
		{
			if (!MaxActiveInThisBuild)
			{
				return null;
			}
			string unit = MaxUnitField(format)?.Trim();
			return string.IsNullOrEmpty(unit) ? null : unit;
		}

		/// <summary>MAX units used in this build (MaxSdk.InitializeSdk pre-loads their adapters).</summary>
		public string[] ActiveMaxUnits => MaxFormats.Select(MaxUnit).Where(u => u != null).Distinct().ToArray();

		[Header("Ads")]
		[Tooltip("Off = no ad SDK calls at all (rewarded reports 'not ready'). The CMP then counts as answered so tracking still starts.")]
		public bool adsEnabled = true;
		[Tooltip("Start the stack (UMP -> AdMob -> AppsFlyer / Firebase) by itself after the first scene loads. Off = call Kit.Start() yourself.")]
		public bool autoStart = true;
		[Tooltip("Open AdMob's Ad Inspector after init (registered test devices only).")]
		public bool openAdInspector;
		[Tooltip("Hashed test device ids (logcat: \"Use RequestConfiguration.Builder().setTestDeviceIds\").")]
		public string[] admobTestDeviceIds = new string[0];
		[Tooltip("UMP test: behave as if the device were in the EEA (GDPR form shows). Test devices only.")]
		public bool umpDebugAsEea;
		[Tooltip("Seconds before the first retry after a failed load; doubles up to retryMaxDelay.")]
		public float retryBaseDelay = 4f;
		public float retryMaxDelay = 64f;
		[Tooltip("App open when the player returns after at least appOpenMinAwaySeconds in the background.")]
		public bool appOpenOnResume = true;
		public float appOpenMinAwaySeconds = 120f;
		[Tooltip("No app open within this many seconds after any fullscreen ad closed.")]
		public float appOpenMinGapSeconds = 60f;
		[Tooltip("ShowBanner(collapsible: true) really asks for a collapsible banner at most once per this many seconds (Falcon: every 3-5 min).")]
		public float collapsibleBannerInterval = 180f;

		[Header("FSN (Falcon fullscreen native, V13)")]
		[Tooltip("A fullscreen native after every interstitial / rewarded, and as the app open when AdMob has none (KitFsn). Ad units come ONLY " +
				 "from Falcon's remote config moMulFsnAdsConfigsVer2: empty = FSN stays idle, never another unit. Test builds never start " +
				 "FSN (it only has Falcon's real units). Remote kill switch: fsn_native_enable.")]
		public bool fsnEnabled = true;
		[Tooltip("The game shows Falcon's 'adBreak' FSN native with KitFsn.ShowAdBreak (off = never shown; Falcon's config decides whether FSN loads it).")]
		public bool fsnAdBreak;

		[Header("Tracking")]
		public bool firebaseEnabled = true;
		[Tooltip("AppsFlyer SDK debug log (logcat). The store build turns it off.")]
		public bool appsFlyerDebug = true;
		[Tooltip("AppsFlyer Purchase Connector (ROI360, Falcon checklist 7): AppsFlyer validates Google Play purchases and sends af_purchase itself; the game's own af_purchase is then dropped. Off = manual af_purchase.")]
		public bool purchaseConnectorEnabled = true;
		[Tooltip("Purchase Connector sandbox (test purchases). The store build turns it off.")]
		public bool purchaseConnectorSandbox = true;
		[Tooltip("Editor / PC: print every event to the Console (nothing is sent).")]
		public bool logEventsInEditor = true;
		[Tooltip("level_start_N / level_complete_N are sent up to this level (Firebase allows 500 distinct event names).")]
		public int levelEventCap = 200;
		[Tooltip("af_purchase price / revenue = local price x this (Falcon 'MMP Events': x 0.63).")]
		public float iapNetRevenueShare = 0.63f;
		[Tooltip("Product ids of Falcon's conversion events Purchase_InApp_Package A..F (Firebase event2), in that order.")]
		public string[] purchasePackages = new string[0];

		private static KitConfig _cached;

		public static KitConfig Load()
		{
			if (_cached != null)
			{
				return _cached;
			}
			_cached = Resources.Load<KitConfig>(ResourcePath);
			if (_cached == null)
			{
				Debug.LogWarning("[FalconKit] Resources/" + ResourcePath + ".asset missing (Tools > FalconKit > Apply Setup) - defaults used.");
				_cached = CreateInstance<KitConfig>();
			}
			return _cached;
		}

		/// <summary>Tests: use this config instead of the asset (null = reload the asset).</summary>
		public static void OverrideForTests(KitConfig config)
		{
			_cached = config;
		}
	}
}
