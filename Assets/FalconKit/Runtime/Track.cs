using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Falcon.FalconAnalytics.Scripts.Enum;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// The events of Falcon's spec in one place (checklist "Hướng Dẫn Tích Hợp" + tab "Firebase Remote Config" ▸ "Log các event quan trọng" +
	/// event sheet tabs "Firebase Events" / "MMP Events" / "User Properties" / "Firebase event2"). One game call fans out to Firebase,
	/// AppsFlyer and Falcon data4game as the spec wants:
	/// <list type="table">
	/// <item><term>LoadingStart / LoadingFinish</term><description>Firebase loading_start (automatic at Kit.Start), loading_finish (call when the loading screen ends).</description></item>
	/// <item><term>LevelStart(n)</term><description>Firebase level_start {level}, game_level_start {game_level}, level_start_N.</description></item>
	/// <item><term>LevelComplete(n)</term><description>Firebase level_complete {level, timeplayed}, game_level_complete, level_complete_N; AppsFlyer af_level_achieved
	/// {af_level, af_score}; Falcon Level log (Pass) + Funnel "level"; Complete Level 5..30 conversions.</description></item>
	/// <item><term>LevelFail(n)</term><description>Firebase level_fail {level, failcount}, game_level_fail; Falcon Level log (Fail); Level_Lose_N conversions.</description></item>
	/// <item><term>mode != null</term><description>side modes (boss, challenge, minigame): Firebase mode_start / mode_end + Falcon Level log with difficulty = mode,
	/// no level funnel / level_N / af_level_achieved.</description></item>
	/// <item><term>TutorialComplete</term><description>AppsFlyer af_tutorial_completion {af_success, af_tutorial_id} + Firebase tutorial_complete.</description></item>
	/// <item><term>Achievement</term><description>AppsFlyer af_achievement_unlocked {content_id, af_level}, once per id.</description></item>
	/// <item><term>Impression(x)</term><description>Firebase impression_x (popups / buttons / objects shown).</description></item>
	/// <item><term>Earn / Spend</term><description>Firebase earn_virtual_currency / spend_virtual_currency + Falcon Resource log.</description></item>
	/// <item><term>Purchase</term><description>Falcon In-app log + AppsFlyer af_purchase (only without the Purchase Connector) + conversions + paying_type.</description></item>
	/// <item><term>ads (KitAds calls these)</term><description>ad_interstitial_{placement} + af_inters_show, ad_inter_show + af_inters_displayed, ad_rewarded_{placement}
	/// + af_rewarded_show, ads_reward_show_success + af_rewarded_displayed, ads_reward_complete, load / fail / click events, ad_impression +
	/// AppsFlyer ad revenue, Falcon Ads log.</description></item>
	/// </list>
	/// Everything else of the game: <see cref="Event"/> (Firebase only, name cleaned). Event names are the spec's, verbatim.
	/// </summary>
	public static class Track
	{
		private const string Pref = "fk_tr_";

		private static bool _loadingStartSent, _loadingFinishSent;
		private static float _levelStartedAt = -1f;
		private static int _levelStartedLevel;
		private static string _levelStartedMode;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			_loadingStartSent = _loadingFinishSent = false;
			_levelStartedAt = -1f;
			_levelStartedLevel = 0;
			_levelStartedMode = null;
		}

		private static int LocalDay => (int)(DateTime.Now.Date - new DateTime(2020, 1, 1)).TotalDays;

		/// <summary>Days since the first launch with the kit (local calendar days, install day = 0).</summary>
		public static int DaysSinceInstall => Mathf.Max(0, LocalDay - PlayerPrefs.GetInt(Pref + "first_day", LocalDay));

		internal static void OnKitStart()
		{
			int today = LocalDay;
			if (!PlayerPrefs.HasKey(Pref + "first_day"))
			{
				PlayerPrefs.SetInt(Pref + "first_day", today);
			}
			if (PlayerPrefs.GetInt(Pref + "last_day", int.MinValue) != today)
			{
				PlayerPrefs.SetInt(Pref + "last_day", today);
				PlayerPrefs.SetInt(Pref + "days_played", PlayerPrefs.GetInt(Pref + "days_played", 0) + 1);
			}
			KitConversions.Session(DaysSinceInstall);
			LoadingStart();
			UpdateUserProperties();
		}

		// ───────────── names ─────────────

		/// <summary>Firebase-safe name: letters / digits / "_" (others -> "_"), starts with a letter, max 40 chars. Case is kept.</summary>
		public static string CleanName(string raw)
		{
			if (string.IsNullOrEmpty(raw))
			{
				return "unknown";
			}
			StringBuilder sb = new StringBuilder(raw.Length);
			foreach (char c in raw)
			{
				bool ok = (c < 128 && char.IsLetterOrDigit(c)) || c == '_';
				if (ok)
				{
					sb.Append(c);
				}
				else if (sb.Length > 0 && sb[sb.Length - 1] != '_')
				{
					sb.Append('_');
				}
			}
			string name = sb.ToString().Trim('_');
			if (name.Length == 0 || !char.IsLetter(name[0]))
			{
				name = "e_" + name;
			}
			return name.Length <= 40 ? name : name.Substring(0, 40);
		}

		/// <summary>"LuckySpinPopup" -> "lucky_spin_popup", "shop free gems" -> "shop_free_gems".</summary>
		public static string Snake(string raw)
		{
			if (string.IsNullOrEmpty(raw))
			{
				return "unknown";
			}
			StringBuilder sb = new StringBuilder(raw.Length + 8);
			for (int i = 0; i < raw.Length; i++)
			{
				char c = raw[i];
				if (char.IsUpper(c) && i > 0 && (char.IsLower(raw[i - 1]) || char.IsDigit(raw[i - 1])))
				{
					sb.Append('_');
				}
				sb.Append(char.ToLowerInvariant(c));
			}
			return CleanName(sb.ToString());
		}

		// ───────────── generic ─────────────

		/// <summary>Firebase event (name cleaned). keyValues = "key", value, "key", value ...</summary>
		public static void Event(string name, params object[] keyValues)
		{
			Dictionary<string, object> parameters = null;
			if (keyValues != null && keyValues.Length > 1)
			{
				parameters = new Dictionary<string, object>();
				for (int i = 0; i + 1 < keyValues.Length; i += 2)
				{
					string key = CleanName(Convert.ToString(keyValues[i], CultureInfo.InvariantCulture));
					parameters[key] = keyValues[i + 1] is System.Enum e ? e.ToString() : keyValues[i + 1];
				}
			}
			KitFirebase.LogEvent(CleanName(name), parameters);
		}

		public static void Event(string name, IReadOnlyDictionary<string, object> parameters) => KitFirebase.LogEvent(CleanName(name), parameters);

		public static void SetUserProperty(string name, string value) => KitFirebase.SetUserProperty(CleanName(name), value ?? "");

		private static void UpdateUserProperties()
		{
			SetUserProperty("retent_type", DaysSinceInstall.ToString(CultureInfo.InvariantCulture));
			SetUserProperty("days_played", PlayerPrefs.GetInt(Pref + "days_played", 1).ToString(CultureInfo.InvariantCulture));
			SetUserProperty("paying_type", PayingType(PlayerPrefs.GetFloat(Pref + "paid_usd", 0f)).ToString(CultureInfo.InvariantCulture));
			SetUserProperty("level", Kit.Level.ToString(CultureInfo.InvariantCulture));
			KitFirebase.SetCrashKey("level", Kit.Level.ToString(CultureInfo.InvariantCulture));
		}

		/// <summary>paying_type: the highest of 2 / 5 / 10 / 20 / 50 USD reached, else 0.</summary>
		public static int PayingType(float usd)
		{
			foreach (int step in new[] { 50, 20, 10, 5, 2 })
			{
				if (usd >= step)
				{
					return step;
				}
			}
			return 0;
		}

		// ───────────── loading ─────────────

		/// <summary>loading_start: sent automatically at Kit.Start (once per launch).</summary>
		public static void LoadingStart()
		{
			if (_loadingStartSent)
			{
				return;
			}
			_loadingStartSent = true;
			KitFirebase.LogEvent("loading_start");
		}

		/// <summary>loading_finish: call when the first loading screen is gone (once per launch).</summary>
		public static void LoadingFinish()
		{
			if (_loadingFinishSent)
			{
				return;
			}
			_loadingFinishSent = true;
			KitFirebase.LogEvent("loading_finish");
		}

		// ───────────── levels ─────────────

		private static string LevelText(int level) => level.ToString(CultureInfo.InvariantCulture);

		/// <summary>A level starts. <paramref name="mode"/> = null for the main level line; a name for side modes (boss, challenge, minigame).</summary>
		public static void LevelStart(int level, string mode = null)
		{
			_levelStartedAt = Time.realtimeSinceStartup;
			_levelStartedLevel = level;
			_levelStartedMode = mode;
			string n = LevelText(level);
			if (mode != null)
			{
				KitFirebase.LogEvent("mode_start", new Dictionary<string, object> { { "mode", CleanName(mode) }, { "level", (long)level } });
				return;
			}
			KitFirebase.LogEvent("level_start", new Dictionary<string, object> { { "level", (long)level } });
			KitFirebase.LogEvent("game_level_start", new Dictionary<string, object> { { "game_level", n } });
			if (level >= 1 && level <= Kit.Config.levelEventCap)
			{
				KitFirebase.LogEvent("level_start_" + n);
			}
		}

		private static TimeSpan LevelDuration(int level, string mode)
		{
			if (_levelStartedAt < 0f || _levelStartedLevel != level || _levelStartedMode != mode)
			{
				return TimeSpan.Zero;
			}
			return TimeSpan.FromSeconds(Mathf.Max(0f, Time.realtimeSinceStartup - _levelStartedAt));
		}

		/// <summary>A level was won / completed. <paramref name="score"/> -> af_score (rank, stars, points ...). <paramref name="difficulty"/> =
		/// Falcon Level log difficulty of a main-line level (default "normal"; side modes use the mode name).</summary>
		public static void LevelComplete(int level, long score = 0, string mode = null, string difficulty = null)
		{
			TimeSpan duration = LevelDuration(level, mode);
			_levelStartedAt = -1f;
			string n = LevelText(level);
			KitFalcon.LevelLog(level, mode ?? difficulty, true, duration);
			KitPacing.LevelEnded();
			if (mode != null)
			{
				KitFirebase.LogEvent("mode_end", new Dictionary<string, object>
				{
					{ "mode", CleanName(mode) }, { "level", (long)level }, { "result", "win" }, { "timeplayed", (long)duration.TotalSeconds }
				});
				return;
			}
			KitFirebase.LogEvent("level_complete", new Dictionary<string, object> { { "level", (long)level }, { "timeplayed", (long)duration.TotalSeconds } });
			KitFirebase.LogEvent("game_level_complete", new Dictionary<string, object> { { "game_level", n } });
			if (level >= 1 && level <= Kit.Config.levelEventCap)
			{
				KitFirebase.LogEvent("level_complete_" + n);
			}
			KitAppsFlyer.LogEvent("af_level_achieved", new Dictionary<string, string>
			{
				{ "af_level", n }, { "af_score", score.ToString(CultureInfo.InvariantCulture) }
			});
			if (level >= 1)
			{
				KitFalcon.FunnelLog("level", "level_" + n, level - 1);
			}
			KitConversions.LevelCompleted(level);
			UpdateUserProperties();
		}

		/// <summary>A level was lost (not when the player quits half way).</summary>
		public static void LevelFail(int level, string mode = null, string difficulty = null)
		{
			TimeSpan duration = LevelDuration(level, mode);
			_levelStartedAt = -1f;
			KitFalcon.LevelLog(level, mode ?? difficulty, false, duration);
			KitPacing.LevelEnded();
			if (mode != null)
			{
				KitFirebase.LogEvent("mode_end", new Dictionary<string, object>
				{
					{ "mode", CleanName(mode) }, { "level", (long)level }, { "result", "lose" }, { "timeplayed", (long)duration.TotalSeconds }
				});
				return;
			}
			string key = Pref + "fail_" + LevelText(level);
			int fails = PlayerPrefs.GetInt(key, 0) + 1;
			PlayerPrefs.SetInt(key, fails);
			KitFirebase.LogEvent("level_fail", new Dictionary<string, object> { { "level", (long)level }, { "failcount", (long)fails } });
			KitFirebase.LogEvent("game_level_fail", new Dictionary<string, object> { { "game_level", LevelText(level) } });
			KitConversions.LevelLost(level);
		}

		public static void TutorialComplete(string tutorialId = "1")
		{
			string id = string.IsNullOrEmpty(tutorialId) ? "1" : tutorialId;
			string key = Pref + "tut_" + CleanName(id);
			if (PlayerPrefs.GetInt(key, 0) == 1)
			{
				return;
			}
			PlayerPrefs.SetInt(key, 1);
			KitAppsFlyer.LogEvent("af_tutorial_completion", new Dictionary<string, string> { { "af_success", "true" }, { "af_tutorial_id", id } });
			KitFirebase.LogEvent("tutorial_complete", new Dictionary<string, object> { { "tutorial_id", id } });
		}

		/// <summary>af_achievement_unlocked {content_id, af_level}, once per <paramref name="contentId"/> (e.g. "boss_3", "world_2_unlocked").</summary>
		public static void Achievement(string contentId)
		{
			if (string.IsNullOrEmpty(contentId))
			{
				return;
			}
			string key = Pref + "ach_" + CleanName(contentId);
			if (PlayerPrefs.GetInt(key, 0) == 1)
			{
				return;
			}
			PlayerPrefs.SetInt(key, 1);
			KitAppsFlyer.LogEvent("af_achievement_unlocked", new Dictionary<string, string>
			{
				{ "content_id", contentId }, { "af_level", LevelText(Kit.Level) }
			});
		}

		/// <summary>impression_{what}: a popup / button / object the player saw (spec examples: impression_Popup_Shop, impression_Booster_A).</summary>
		public static void Impression(string what) => KitFirebase.LogEvent(CleanName("impression_" + what));

		// ───────────── economy ─────────────

		public static void Earn(string currency, long amount, string source, string itemType = "reward")
		{
			KitFirebase.LogEvent("earn_virtual_currency", new Dictionary<string, object>
			{
				{ "virtual_currency_name", currency ?? "" }, { "value", amount }, { "source", source ?? "" }
			});
			KitFalcon.ResourceLog(true, itemType, currency, source, amount);
		}

		public static void Spend(string currency, long amount, string item, string itemType = "item")
		{
			KitFirebase.LogEvent("spend_virtual_currency", new Dictionary<string, object>
			{
				{ "virtual_currency_name", currency ?? "" }, { "value", amount }, { "item_name", item ?? "" }
			});
			KitFalcon.ResourceLog(false, itemType, currency, item, amount);
		}

		// ───────────── in-app purchases ─────────────

		private static readonly Regex GooglePlayOrder = new Regex(@"GPA\.\d{4}-\d{4}-\d{4}-\d{5}(?:\.\.\d+)?");
		private static readonly Regex PurchaseTokenPattern = new Regex(@"purchaseToken\\*""\s*:\s*\\*""([^""\\]+)");

		/// <summary>Google Play order id ("GPA.xxxx-xxxx-xxxx-xxxxx") inside a Unity IAP receipt, null if none (test purchases have none).</summary>
		public static string GooglePlayOrderId(string receipt)
		{
			if (string.IsNullOrEmpty(receipt))
			{
				return null;
			}
			Match m = GooglePlayOrder.Match(receipt);
			return m.Success ? m.Value : null;
		}

		/// <summary>Google Play purchase token inside a Unity IAP receipt (escaped JSON in "Payload"), null if none.</summary>
		public static string GooglePlayPurchaseToken(string receipt)
		{
			if (string.IsNullOrEmpty(receipt))
			{
				return null;
			}
			Match m = PurchaseTokenPattern.Match(receipt);
			return m.Success ? m.Groups[1].Value : null;
		}

		/// <summary>The player opened the store dialog for a product.</summary>
		public static void PurchaseStart(string productId, string where = null)
		{
			KitAds.SuppressNextAppOpen();
			KitFirebase.LogEvent("iap_start", new Dictionary<string, object> { { "product_id", productId ?? "" }, { "placement", where ?? "" } });
		}

		/// <summary>
		/// A real-money purchase was delivered (call once per transaction, after ConfirmPendingPurchase / on OnPurchasePending success).
		/// <paramref name="localizedPrice"/> + <paramref name="currency"/> = Unity IAP product.metadata.localizedPrice / isoCurrencyCode;
		/// <paramref name="receipt"/> = product.receipt (order id + token are read from it); <paramref name="usdPrice"/> = catalog USD price
		/// for LTV / paying_type when the store currency is not USD (0 = unknown).
		/// </summary>
		public static void Purchase(string productId, decimal localizedPrice, string currency, string receipt = null, string transactionId = null,
			string where = null, decimal usdPrice = 0m)
		{
			string cur = string.IsNullOrEmpty(currency) ? "USD" : currency;
			string orderId = GooglePlayOrderId(receipt) ?? transactionId ?? "";
			string token = GooglePlayPurchaseToken(receipt) ?? transactionId;
			KitFalcon.InAppLog(productId, localizedPrice, cur, where, orderId, token);
			string countKey = Pref + "iap_count_" + CleanName(productId);
			int quantity = PlayerPrefs.GetInt(countKey, 0) + 1;
			PlayerPrefs.SetInt(countKey, quantity);
			string net = Kit.Num(decimal.Round(localizedPrice * (decimal)Kit.Config.iapNetRevenueShare, 4));
			KitAppsFlyer.LogPurchase(new Dictionary<string, string>
			{
				{ "af_content_id", productId ?? "" },
				{ "af_currency_code", cur },
				{ "af_quantity", quantity.ToString(CultureInfo.InvariantCulture) },
				{ "af_purchase_price", net },
				{ "af_order_id", orderId },
				{ "af_revenue", net },
				{ "af_currency", cur }
			});
			decimal usd = cur == "USD" ? localizedPrice : usdPrice;
			if (usd > 0m)
			{
				PlayerPrefs.SetFloat(Pref + "paid_usd", PlayerPrefs.GetFloat(Pref + "paid_usd", 0f) + (float)usd);
			}
			KitConversions.Purchase(productId, usd, Kit.Level);
			UpdateUserProperties();
		}

		// ───────────── ads (called by KitAds) ─────────────

		private static Dictionary<string, string> AfLevel() => new Dictionary<string, string> { { "af_level", LevelText(Kit.Level) } };

		private static Dictionary<string, object> Placement(string placement, string reason = null)
		{
			Dictionary<string, object> p = new Dictionary<string, object> { { "placement", placement ?? "" } };
			if (reason != null)
			{
				p["reason"] = reason.Length > 90 ? reason.Substring(0, 90) : reason;
			}
			return p;
		}

		/// <summary>The SDK's show is being called (ad is ready).</summary>
		internal static void AdShow(string format, string placement)
		{
			if (format == "interstitial")
			{
				KitFirebase.LogEvent(CleanName("ad_interstitial_" + placement));
				KitAppsFlyer.LogEvent("af_inters_show", AfLevel());
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent(CleanName("ad_rewarded_" + placement));
				KitAppsFlyer.LogEvent("af_rewarded_show", AfLevel());
			}
		}

		internal static void AdDisplayed(string format, string placement)
		{
			switch (format)
			{
			case "interstitial":
				KitFirebase.LogEvent("ad_inter_show", Placement(placement));
				KitAppsFlyer.LogEvent("af_inters_displayed", AfLevel());
				KitFalcon.AdLog(AdType.Interstitial, placement);
				KitConversions.InterstitialDisplayed();
				break;
			case "rewarded":
				KitFirebase.LogEvent("ads_reward_show_success", Placement(placement));
				KitAppsFlyer.LogEvent("af_rewarded_displayed", AfLevel());
				KitConversions.RewardedDisplayed();
				break;
			case "app_open":
				KitFirebase.LogEvent("ad_app_open_show", Placement(placement));
				KitFalcon.AdLog(AdType.AppOpen, placement);
				break;
			}
		}

		internal static void AdRewardEarned(string placement)
		{
			KitFirebase.LogEvent("ads_reward_complete", Placement(placement));
			KitFalcon.AdLog(AdType.Reward, placement);
			KitConversions.RewardedCompleted();
		}

		/// <summary>The game wanted to show but nothing was loaded (no af_*_show is sent: the SDK show was not called).</summary>
		internal static void AdNotReady(string format, string placement)
		{
			if (format == "interstitial")
			{
				KitFirebase.LogEvent("ad_inter_show_fail", Placement(placement, "not_ready"));
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent("ads_reward_show_fail", Placement(placement, "not_ready"));
			}
		}

		internal static void AdShowFailed(string format, string placement, string error)
		{
			if (format == "interstitial")
			{
				KitFirebase.LogEvent("ad_inter_show_fail", Placement(placement, error));
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent("ads_reward_show_fail", Placement(placement, error));
			}
			else
			{
				Debug.Log($"[Ads] {format} @{placement} failed to show: {error}");
			}
		}

		internal static void AdLoaded(string format)
		{
			if (format == "interstitial")
			{
				KitFirebase.LogEvent("ad_inter_load_success");
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent("ads_reward_load");
			}
		}

		internal static void AdLoadFailed(string format, string error)
		{
			Debug.Log($"[Ads] {format} load failed: {error}");
			if (format == "interstitial")
			{
				KitFirebase.LogEvent("ad_inter_load_fail", Placement("", error));
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent("ads_reward_load_fail", Placement("", error));
			}
		}

		internal static void AdClicked(string format, string placement)
		{
			if (format == "interstitial")
			{
				KitFirebase.LogEvent("ad_inter_click", Placement(placement));
			}
			else if (format == "rewarded")
			{
				KitFirebase.LogEvent("ads_reward_click", Placement(placement));
			}
		}

		/// <summary>ad_impression ad_platform of the GMA path.</summary>
		internal const string PlatformAdMob = "AdMob";

		/// <summary>ad_impression ad_platform of the AppLovin MAX path (Falcon's own MAX add-on FalconMediationMax sends "MAX").</summary>
		internal const string PlatformMax = "MAX";

		/// <summary>One paid impression: Firebase ad_impression (checklist 39 / 45) + AppsFlyer ad revenue + day-1 LTV conversions.
		/// <paramref name="value"/> in <paramref name="currency"/> units (AdMob micros already divided).</summary>
		internal static void AdRevenue(string format, string adUnit, string placement, string source, double value, string currency, string precision,
			string platform = PlatformAdMob)
		{
			KitFirebase.LogEvent("ad_impression", new Dictionary<string, object>
			{
				{ "ad_platform", platform },
				{ "ad_source", source ?? "" },
				{ "ad_unit_name", adUnit ?? "" },
				{ "ad_format", format ?? "" },
				{ "placement", placement ?? "" },
				{ "value", value },
				{ "currency", currency ?? "USD" }
			});
			KitAppsFlyer.LogAdRevenue(source, value, currency, platform == PlatformMax, new Dictionary<string, string>
			{
				{ "ad_unit", adUnit ?? "" },
				{ "ad_type", format ?? "" },
				{ "placement", placement ?? "" },
				{ "revenue_precision", precision ?? "" }
			});
			KitConversions.AdRevenue(value, currency);
		}
	}
}
