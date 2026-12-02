using System;
using UnityEngine;

namespace FalconKit
{
	/// <summary>Consent signals for analytics / attribution (Google consent mode v2).</summary>
	public readonly struct ConsentSignals
	{
		/// <summary>Player in a GDPR region (EEA, UK ...): IABTCF_gdprApplies = 1.</summary>
		public readonly bool GdprApplies;
		public readonly bool AdStorage;
		public readonly bool AnalyticsStorage;
		public readonly bool AdUserData;
		public readonly bool AdPersonalization;

		public ConsentSignals(bool gdprApplies, bool adStorage, bool analyticsStorage, bool adUserData, bool adPersonalization)
		{
			GdprApplies = gdprApplies;
			AdStorage = adStorage;
			AnalyticsStorage = analyticsStorage;
			AdUserData = adUserData;
			AdPersonalization = adPersonalization;
		}

		public static ConsentSignals AllGranted => new ConsentSignals(false, true, true, true, true);
		public static ConsentSignals AllDenied => new ConsentSignals(true, false, false, false, false);

		public override string ToString() =>
			$"gdpr={GdprApplies} ad_storage={AdStorage} analytics_storage={AnalyticsStorage} ad_user_data={AdUserData} ad_personalization={AdPersonalization}";
	}

	/// <summary>
	/// "CMP first" (user rule + Falcon checklist 46 / 49): Google UMP (KitAds.StartConsentAndAds) asks for consent where needed, then
	/// <see cref="MarkResolved"/>; AppsFlyer (via Falcon's bridge) and Firebase Analytics / Messaging start only after that.
	/// UMP stores the answer as IAB TCF v2.2 strings in the default SharedPreferences: AppsFlyer reads them itself
	/// (enableTCFDataCollection), Firebase gets consent mode from <see cref="Current"/> (ad_storage = purpose 1, ad_user_data = 1 + 7,
	/// ad_personalization = 3 + 4, analytics_storage = 1). Outside GDPR everything is granted.
	/// Editor / PC / ads off (KitConfig.adsEnabled = false): resolved at once.
	/// </summary>
	public static class KitConsent
	{
		private static bool _resolved;

		public static bool Resolved => _resolved || !Kit.OnDevice || !Kit.Config.adsEnabled;

		/// <summary>The first answer is in, or the player changed it later (privacy options form).</summary>
		public static event Action Changed;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			_resolved = false;
			Changed = null;
		}

		public static void MarkResolved()
		{
			bool first = !_resolved;
			_resolved = true;
			Debug.Log($"[Consent] {(first ? "CMP done" : "privacy choices updated")}: {Current}");
			try
			{
				Changed?.Invoke();
			}
			catch (Exception e)
			{
				Debug.LogException(e);
			}
		}

		/// <summary>Runs <paramref name="action"/> now if the CMP is done, else once right after it.</summary>
		public static void WhenResolved(Action action)
		{
			if (Resolved)
			{
				Kit.Safe(action, "consent callback");
				return;
			}
			void Handler()
			{
				if (!Resolved)
				{
					return;
				}
				Changed -= Handler;
				Kit.Safe(action, "consent callback");
			}
			Changed += Handler;
		}

		/// <summary>Not resolved yet -> all denied; resolved -> from the stored TCF strings.</summary>
		public static ConsentSignals Current => Resolved ? FromTcf(ReadInt("IABTCF_gdprApplies", -1), ReadString("IABTCF_PurposeConsents")) : ConsentSignals.AllDenied;

		/// <summary>TCF -> consent mode. gdprApplies != 1 (outside GDPR / no string) -> all granted.</summary>
		public static ConsentSignals FromTcf(int gdprApplies, string purposeConsents)
		{
			if (gdprApplies != 1)
			{
				return ConsentSignals.AllGranted;
			}
			bool Purpose(int n) => purposeConsents != null && purposeConsents.Length >= n && purposeConsents[n - 1] == '1';
			return new ConsentSignals(true, Purpose(1), Purpose(1), Purpose(1) && Purpose(7), Purpose(3) && Purpose(4));
		}

		private static int ReadInt(string key, int fallback)
		{
#if UNITY_ANDROID && !UNITY_EDITOR
			try
			{
				using (AndroidJavaObject prefs = DefaultPreferences())
				{
					return prefs != null ? prefs.Call<int>("getInt", key, fallback) : fallback;
				}
			}
			catch (Exception e)
			{
				try
				{
					using (AndroidJavaObject prefs = DefaultPreferences())
					{
						return prefs != null && int.TryParse(prefs.Call<string>("getString", key, ""), out int value) ? value : fallback;
					}
				}
				catch
				{
					Debug.LogWarning($"[Consent] Cannot read {key}: {e.Message}");
					return fallback;
				}
			}
#else
			return fallback;
#endif
		}

		private static string ReadString(string key)
		{
#if UNITY_ANDROID && !UNITY_EDITOR
			try
			{
				using (AndroidJavaObject prefs = DefaultPreferences())
				{
					return prefs != null ? prefs.Call<string>("getString", key, "") : "";
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[Consent] Cannot read {key}: {e.Message}");
				return "";
			}
#else
			return "";
#endif
		}

#if UNITY_ANDROID && !UNITY_EDITOR
		/// <summary>The app's default SharedPreferences (UMP's TCF strings). Works with GameActivity and UnityPlayerActivity.</summary>
		private static AndroidJavaObject DefaultPreferences()
		{
			using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
			using (AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
			using (AndroidJavaClass manager = new AndroidJavaClass("android.preference.PreferenceManager"))
			{
				return manager.CallStatic<AndroidJavaObject>("getDefaultSharedPreferences", activity);
			}
		}
#endif
	}
}
