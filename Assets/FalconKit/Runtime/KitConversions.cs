using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// Firebase conversion events of Falcon's event spec, tab "Firebase event2" (marketing picks them as Google Ads conversions), ported from
	/// RobotRacing (ConversionEvents.cs). Names are kept verbatim (case, "Reward" vs "Rewards", the typo "Leve_Lose_20"); only characters
	/// Firebase rejects become "_" (<see cref="FirebaseName"/>: "LTV D1 &gt; $0.05" -> "LTV_D1_0_05"). Each milestone is sent once
	/// (Purchase_InApp_Package_X: every purchase). Called by Track; nothing to call from game code.
	/// "Day 1" = the first 24 h after the first launch with this kit.
	/// </summary>
	public static class KitConversions
	{
		private const string Prefix = "fk_cv_";

		private static readonly (int count, string name)[] RewardViews =
		{
			(5, "Ad_Views_Reward_5"), (10, "Ad_Views_Reward_10"), (15, "Ad_Views_Reward_15"),
			(25, "Ad_Views_Rewards_25"), (30, "Ad_Views_Rewards_30"), (35, "Ad_Views_Rewards_35")
		};

		private static readonly (int count, string name)[] RewardCompletes = Steps("Ad_Complete_Reward_", 5, 35);
		private static readonly (int count, string name)[] InterViews = Steps("inters_", 5, 35);
		private static readonly (int count, string name)[] AdViews = Steps("Rewards_And_Inters_", 5, 30);

		private static readonly (decimal usd, string name)[] LtvSteps =
		{
			(0.05m, "LTV D1 > $0.05"), (0.1m, "LTV D1 > 0.1"), (0.2m, "LTV D1 > 0.2"), (0.3m, "LTV D1 > 0.3"), (0.4m, "LTV D1 > 0.4"),
			(0.5m, "LTV D1 > 0.5"), (0.6m, "LTV D1 > 0.6"), (0.7m, "LTV D1 > 0.7"), (0.8m, "LTV D1 > 0.8"), (0.9m, "LTV D1 > 0.9"),
			(0.10m, "LTV D1 > 0.10"),
			(1m, "LTV D1 > $ 1"), (2m, "LTV D1 > $ 2"), (3m, "LTV D1 > $ 3"), (4m, "LTV D1 > $ 4"), (5m, "LTV D1 > $ 5")
		};

		private static readonly (decimal usd, string name)[] IapSteps =
		{
			(1.5m, "IAP D1 > 1.5"), (2m, "IAP D1 > 2"), (3m, "IAP D1 > 3"), (5m, "IAP D1 > 5")
		};

		private static readonly (int day, string name)[] RetentionDays = { (1, "Retention D1"), (2, "Retention D2"), (7, "Retention D7") };

		private static readonly (int level, string name)[] CompleteLevels =
		{
			(5, "Complete Level 5"), (10, "Complete Level 10"), (15, "Complete Level 15"),
			(20, "Complete Level 20"), (25, "Complete Level 25"), (30, "Complete Level 30")
		};

		private static readonly (int level, string name)[] LoseLevels =
		{
			(5, "Level_Lose_5"), (10, "Level_Lose_10"), (15, "Level_Lose_15"), (20, "Leve_Lose_20"), (25, "Level_Lose_25"), (30, "Level_Lose_30")
		};

		private static readonly string[] PackageNames =
		{
			"Purchase_InApp_Package A", "Purchase_InApp_Package B", "Purchase_InApp_Package C",
			"Purchase_InApp_Package D", "Purchase_InApp_Package E", "Purchase_InApp_Package F"
		};

		private const string LevelBeforePayName = "Complete Level Truoc khi nap tien";

		/// <summary>Tests: Firebase name just sent.</summary>
		public static event Action<string> Sent;

		/// <summary>Every name of the sheet (verbatim).</summary>
		public static IEnumerable<string> DocumentNames
		{
			get
			{
				foreach (var s in RewardViews) yield return s.name;
				foreach (var s in RewardCompletes) yield return s.name;
				foreach (var s in InterViews) yield return s.name;
				foreach (var s in AdViews) yield return s.name;
				foreach (var s in LtvSteps) yield return s.name;
				foreach (var s in IapSteps) yield return s.name;
				foreach (var s in RetentionDays) yield return s.name;
				foreach (var s in CompleteLevels) yield return s.name;
				foreach (var s in LoseLevels) yield return s.name;
				foreach (string s in PackageNames) yield return s;
				yield return LevelBeforePayName;
			}
		}

		private static (int, string)[] Steps(string prefix, int from, int to)
		{
			List<(int, string)> list = new List<(int, string)>();
			for (int n = from; n <= to; n += 5)
			{
				list.Add((n, prefix + n.ToString(CultureInfo.InvariantCulture)));
			}
			return list.ToArray();
		}

		/// <summary>Sheet name -> Firebase name: letters / digits / "_" kept, every run of other characters becomes one "_", trailing "_" dropped.</summary>
		public static string FirebaseName(string documentName)
		{
			StringBuilder sb = new StringBuilder();
			bool gap = false;
			foreach (char c in documentName)
			{
				if ((char.IsLetterOrDigit(c) && c < 128) || c == '_')
				{
					if (gap && sb.Length > 0 && sb[sb.Length - 1] != '_')
					{
						sb.Append('_');
					}
					gap = false;
					sb.Append(c);
				}
				else
				{
					gap = true;
				}
			}
			string name = sb.ToString().TrimEnd('_');
			return name.Length <= 40 ? name : name.Substring(0, 40);
		}

		private static long StartTicks
		{
			get
			{
				if (long.TryParse(PlayerPrefs.GetString(Prefix + "start", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
				{
					return ticks;
				}
				ticks = DateTime.UtcNow.Ticks;
				PlayerPrefs.SetString(Prefix + "start", ticks.ToString(CultureInfo.InvariantCulture));
				return ticks;
			}
		}

		public static bool InDayOne
		{
			get
			{
				long start = StartTicks;
				return start > 0 && DateTime.UtcNow.Ticks - start < TimeSpan.TicksPerDay;
			}
		}

		/// <summary>Launch: start the day-1 window, Retention Dn (n = local days since install).</summary>
		internal static void Session(int daysSinceInstall)
		{
			_ = StartTicks;
			foreach (var (day, name) in RetentionDays)
			{
				if (daysSinceInstall == day)
				{
					SendOnce(name);
				}
			}
		}

		internal static void RewardedDisplayed()
		{
			if (!InDayOne)
			{
				return;
			}
			CountSteps("rv", RewardViews);
			CountSteps("ads", AdViews);
		}

		internal static void RewardedCompleted()
		{
			if (InDayOne)
			{
				CountSteps("rc", RewardCompletes);
			}
		}

		internal static void InterstitialDisplayed()
		{
			if (!InDayOne)
			{
				return;
			}
			CountSteps("int", InterViews);
			CountSteps("ads", AdViews);
		}

		/// <summary>Ad revenue of one impression (USD only).</summary>
		internal static void AdRevenue(double value, string currency)
		{
			if (!InDayOne || value <= 0 || (!string.IsNullOrEmpty(currency) && currency != "USD"))
			{
				return;
			}
			AddRevenue("ltv", (decimal)value, LtvSteps);
		}

		/// <summary>Real-money purchase: package A-F (KitConfig.purchasePackages), first payment (level before it), LTV / IAP day 1.</summary>
		internal static void Purchase(string productId, decimal usd, int passedLevel)
		{
			string[] packages = Kit.Config.purchasePackages ?? new string[0];
			for (int i = 0; i < packages.Length && i < PackageNames.Length; i++)
			{
				if (!string.IsNullOrEmpty(packages[i]) && packages[i] == productId)
				{
					Send(PackageNames[i]);
				}
			}
			if (PlayerPrefs.GetInt(Prefix + "paid", 0) == 0)
			{
				PlayerPrefs.SetInt(Prefix + "paid", 1);
				Send(LevelBeforePayName, new Dictionary<string, object> { { "level", (long)passedLevel } });
			}
			if (!InDayOne || usd <= 0)
			{
				return;
			}
			AddRevenue("ltv", usd, LtvSteps);
			AddRevenue("iap", usd, IapSteps);
		}

		internal static void LevelCompleted(int level)
		{
			foreach (var (n, name) in CompleteLevels)
			{
				if (level == n)
				{
					SendOnce(name);
				}
			}
		}

		internal static void LevelLost(int level)
		{
			foreach (var (n, name) in LoseLevels)
			{
				if (level == n)
				{
					SendOnce(name);
				}
			}
		}

		private static void CountSteps(string counter, (int count, string name)[] steps)
		{
			int value = PlayerPrefs.GetInt(Prefix + counter, 0) + 1;
			PlayerPrefs.SetInt(Prefix + counter, value);
			foreach (var (count, name) in steps)
			{
				if (value >= count)
				{
					SendOnce(name);
				}
			}
		}

		private static void AddRevenue(string counter, decimal usd, (decimal usd, string name)[] steps)
		{
			decimal total = ReadDecimal(Prefix + counter) + usd;
			PlayerPrefs.SetString(Prefix + counter, total.ToString(CultureInfo.InvariantCulture));
			foreach (var (threshold, name) in steps)
			{
				if (total > threshold)
				{
					SendOnce(name);
				}
			}
		}

		private static decimal ReadDecimal(string key) =>
			decimal.TryParse(PlayerPrefs.GetString(key, "0"), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v) ? v : 0m;

		private static void SendOnce(string documentName)
		{
			string key = Prefix + "sent_" + FirebaseName(documentName);
			if (PlayerPrefs.GetInt(key, 0) == 1)
			{
				return;
			}
			PlayerPrefs.SetInt(key, 1);
			Send(documentName);
		}

		private static void Send(string documentName, IReadOnlyDictionary<string, object> parameters = null)
		{
			string name = FirebaseName(documentName);
			KitFirebase.LogEvent(name, parameters);
			Sent?.Invoke(name);
		}

		/// <summary>Tests: clear counters / sent flags, day 1 starts now.</summary>
		public static void ResetForTests()
		{
			foreach (string key in new[] { "rv", "rc", "int", "ads", "ltv", "iap", "paid" })
			{
				PlayerPrefs.DeleteKey(Prefix + key);
			}
			foreach (string name in DocumentNames)
			{
				PlayerPrefs.DeleteKey(Prefix + "sent_" + FirebaseName(name));
			}
			PlayerPrefs.SetString(Prefix + "start", DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
		}
	}
}
