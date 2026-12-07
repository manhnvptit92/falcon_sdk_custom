using System;
using System.Collections.Generic;
using System.Globalization;
using Falcon.FalconCore.AbTestVer2.Repositories;
using Falcon.FalconCore.Scripts.FalconABTesting.Scripts.Model;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// Remote config = Falcon SDK (data4game dashboard, FalconCore config / A-B tests; RobotRacing user 2026-11-18: "chuyển hết dùng remote
	/// config của falcon, ko cần dùng firebase nữa"). Falcon caches the last download, so values apply right at launch; a new download
	/// raises <see cref="Updated"/>. Keys of Falcon's sheet "Firebase Remote Config" are constants below; any other key a game adds on the
	/// dashboard is read the same way (GetLong / GetBool / GetString / GetJson). Missing / wrong type -> the default you pass.
	/// Editor: network values are ignored (tests use <see cref="SetForTests"/>).
	/// </summary>
	public static class KitRemoteConfig
	{
		/// <summary>Number: interstitials only after the player PASSED this level ("set 5 -> after completing level 5").</summary>
		public const string InterAdShowAtLevel = "inter_ad_show_at_level";
		/// <summary>Seconds between interstitials: a number (all levels) or JSON {"level_start":0,"level_end":10,"time":60} / an array of them.</summary>
		public const string TimeDelayShowInter = "time_delay_show_inter";
		/// <summary>Levels between interstitials: a number or JSON {"level_start":0,"level_end":10,"space":2} / array. Use only one of the two.</summary>
		public const string SpaceLevelShowInter = "space_level_show_inter";
		/// <summary>Bool: adaptive banner (true) or 320x50.</summary>
		public const string AdaptiveBannerEnable = "adaptive_banner_enable";
		/// <summary>Number: level from which the pause button shows.</summary>
		public const string ShowButtonPause = "show_button_pause";
		/// <summary>Number: a new player keeps playing level after level up to this one without going back to the main screen. 0 = off.</summary>
		public const string LevelNotBackToMain = "level_not_back_to_main";
		/// <summary>Bool: offline -> "No internet" popup that blocks play.</summary>
		public const string NoInternetPopupEnable = "no_internet_popup_enable";
		/// <summary>Number: level at which the Rate Us / in-app review shows (0 = off).</summary>
		public const string ShowAppReviewAtLevel = "show_app_review_at_level";
		/// <summary>Bool (FalconKit's own key, default true): false = no FSN native at all (KitFsn), e.g. if Falcon asks to pause it.</summary>
		public const string FsnNativeEnable = "fsn_native_enable";

		/// <summary>Values were read from Falcon (cache or download).</summary>
		public static bool Activated { get; private set; }

		public static event Action Updated;

		private static Dictionary<string, object> _values = new Dictionary<string, object>();

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Activated = false;
			Updated = null;
			_values = new Dictionary<string, object>();
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
		private static void Boot()
		{
			if (Application.isEditor)
			{
				return;
			}
			Load("cache");
			FalconConfig.OnUpdateFromNet += (_, __) => Load("download");
		}

		private static void Load(string source)
		{
			try
			{
				Dictionary<string, object> configs = FConfigRepo.Configs;
				_values = configs != null ? new Dictionary<string, object>(configs) : new Dictionary<string, object>();
				Activated = true;
				Debug.Log($"[RemoteConfig] Falcon ({source}): {_values.Count} keys {Kit.Describe(_values)}");
			}
			catch (Exception e)
			{
				Debug.LogWarning("[RemoteConfig] Cannot read Falcon config: " + e.Message);
			}
			Kit.Safe(() => Updated?.Invoke(), "RemoteConfig.Updated");
		}

		/// <summary>Tests / Editor: replace all values (null = clear) and raise Updated.</summary>
		public static void SetForTests(IDictionary<string, object> values)
		{
			_values = values != null ? new Dictionary<string, object>(values) : new Dictionary<string, object>();
			Activated = values != null;
			Kit.Safe(() => Updated?.Invoke(), "RemoteConfig.Updated");
		}

		public static bool Has(string key) => TryGetText(key, out _);

		private static bool TryGetText(string key, out string text)
		{
			text = null;
			if (key == null || !_values.TryGetValue(key, out object raw) || raw == null)
			{
				return false;
			}
			text = (raw is JToken token ? token.ToString(Newtonsoft.Json.Formatting.None) : Convert.ToString(raw, CultureInfo.InvariantCulture))?.Trim();
			if (text != null && text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
			{
				text = text.Substring(1, text.Length - 2);
			}
			return !string.IsNullOrEmpty(text);
		}

		public static string GetString(string key, string fallback = "") => TryGetText(key, out string text) ? text : fallback;

		public static long GetLong(string key, long fallback = 0) =>
			TryGetText(key, out string text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? (long)Math.Round(v) : fallback;

		public static double GetDouble(string key, double fallback = 0) =>
			TryGetText(key, out string text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

		public static bool GetBool(string key, bool fallback = false)
		{
			if (!TryGetText(key, out string text))
			{
				return fallback;
			}
			switch (text.ToLowerInvariant())
			{
			case "true":
			case "1":
			case "yes":
			case "on":
				return true;
			case "false":
			case "0":
			case "no":
			case "off":
				return false;
			default:
				return fallback;
			}
		}

		/// <summary>Parsed JSON value (object / array), null when missing or not JSON.</summary>
		public static JToken GetJson(string key)
		{
			if (!TryGetText(key, out string text))
			{
				return null;
			}
			try
			{
				return JToken.Parse(text);
			}
			catch
			{
				return null;
			}
		}

		/// <summary>
		/// Level-range value of time_delay_show_inter ("time") / space_level_show_inter ("space"): a plain number = every level;
		/// JSON {"level_start":a,"level_end":b,"<field>":n} or an array of them -> the first range containing <paramref name="level"/>.
		/// Also accepts the sheet's text form "level: 0-10 / time: 60". null = not set / no range matches.
		/// </summary>
		public static double? RangeValue(string key, int level, string field)
		{
			if (!TryGetText(key, out string text))
			{
				return null;
			}
			return ParseRange(text, level, field);
		}

		public static double? ParseRange(string text, int level, string field)
		{
			if (string.IsNullOrWhiteSpace(text))
			{
				return null;
			}
			if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double plain))
			{
				return plain;
			}
			try
			{
				JToken token = JToken.Parse(text);
				IEnumerable<JToken> items = token is JArray array ? (IEnumerable<JToken>)array : new[] { token };
				foreach (JToken item in items)
				{
					if (!(item is JObject obj))
					{
						continue;
					}
					int start = obj.Value<int?>("level_start") ?? int.MinValue;
					int end = obj.Value<int?>("level_end") ?? int.MaxValue;
					double? value = obj.Value<double?>(field);
					if (value.HasValue && level >= start && level <= end)
					{
						return value;
					}
				}
				return null;
			}
			catch
			{
			}
			// "level: 0-10 / time: 60;"
			System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(text,
				@"level\s*:?\s*(\d+)\s*-\s*(\d+).*?" + field + @"\s*:?\s*([\d.]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			if (m.Success && int.TryParse(m.Groups[1].Value, out int a) && int.TryParse(m.Groups[2].Value, out int b) &&
				double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && level >= a && level <= b)
			{
				return v;
			}
			return null;
		}
	}

	/// <summary>
	/// Optional interstitial pacing from Falcon's remote config keys (for level-based games; a game with its own pacing ignores this):
	/// inter_ad_show_at_level, time_delay_show_inter (default KitPacing.DefaultCooldownSeconds), space_level_show_inter.
	/// Call <see cref="LevelEnded"/> at every level end, then <c>if (KitPacing.InterstitialAllowed(passedLevel, out _)) KitAds.ShowInterstitial(...)</c>.
	/// </summary>
	public static class KitPacing
	{
		/// <summary>Cooldown when time_delay_show_inter is not set (Falcon: 5-10 min of play / every 2-3 levels; RobotRacing uses 60 s).</summary>
		public static float DefaultCooldownSeconds = 60f;

		/// <summary>Interstitials only after this level when inter_ad_show_at_level is not set (0 = from the start).</summary>
		public static int DefaultShowAtLevel = 0;

		private static float _lastInterAt = -99999f;
		private static int _levelsSinceInter;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			_lastInterAt = -99999f;
			_levelsSinceInter = 0;
		}

		public static void LevelEnded() => _levelsSinceInter++;

		internal static void InterstitialShown()
		{
			_lastInterAt = Time.realtimeSinceStartup;
			_levelsSinceInter = 0;
		}

		public static bool InterstitialAllowed(int passedLevel, out string reason)
		{
			long showAt = KitRemoteConfig.GetLong(KitRemoteConfig.InterAdShowAtLevel, DefaultShowAtLevel);
			if (passedLevel < showAt)
			{
				reason = $"level {passedLevel} < inter_ad_show_at_level {showAt}";
				return false;
			}
			double? space = KitRemoteConfig.RangeValue(KitRemoteConfig.SpaceLevelShowInter, passedLevel, "space");
			if (space.HasValue)
			{
				if (_levelsSinceInter < space.Value)
				{
					reason = $"{_levelsSinceInter} levels since the last inter < space {space.Value}";
					return false;
				}
				reason = null;
				return true;
			}
			double cooldown = KitRemoteConfig.RangeValue(KitRemoteConfig.TimeDelayShowInter, passedLevel, "time") ?? DefaultCooldownSeconds;
			float since = Mathf.Min(Time.realtimeSinceStartup - _lastInterAt, Time.realtimeSinceStartup - KitAds.LastFullscreenClosedAt);
			if (since < cooldown)
			{
				reason = $"{since:0}s since the last fullscreen ad < {cooldown}s";
				return false;
			}
			reason = null;
			return true;
		}
	}
}
