using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using Google.Play.Review;
#endif

namespace FalconKit
{
	/// <summary>
	/// Store review (remote config show_app_review_at_level; Falcon tab "App Review rating"). The game shows its own Rate Us popup (5 stars,
	/// game theme); 5 stars -> <see cref="Request"/> = Google Play In-App Review 1.8.3 (on error: the store page), fewer stars -> thank you.
	/// <see cref="ShouldOffer"/> tells when to offer it.
	/// </summary>
	public static class KitReview
	{
		private const string AskedKey = "fk_review_asked";

		/// <summary>true once when <paramref name="level"/> reached show_app_review_at_level (0 / unset = never) and the player was not asked yet.</summary>
		public static bool ShouldOffer(int level)
		{
			long at = KitRemoteConfig.GetLong(KitRemoteConfig.ShowAppReviewAtLevel, 0);
			return at > 0 && level >= at && PlayerPrefs.GetInt(AskedKey, 0) == 0;
		}

		/// <summary>Call when the Rate Us popup was shown (so it is offered only once).</summary>
		public static void MarkOffered()
		{
			PlayerPrefs.SetInt(AskedKey, 1);
			PlayerPrefs.Save();
		}

		/// <summary>The rating the player picked in the game's popup (Firebase app_review {rating}).</summary>
		public static void LogRating(int stars) => Track.Event("app_review", "rating", (long)stars);

		/// <summary>Native review dialog (Android: Play In-App Review; iOS: StoreKit). The store may decide not to show it.</summary>
		public static void Request()
		{
			KitAds.SuppressNextAppOpen();
#if UNITY_ANDROID && !UNITY_EDITOR
			Kit.Run(PlayReview());
#elif UNITY_IOS && !UNITY_EDITOR
			if (!UnityEngine.iOS.Device.RequestStoreReview())
			{
				Application.OpenURL("https://apps.apple.com/app/" + Application.identifier);
			}
#else
			Debug.Log("[Review] store review (device only).");
#endif
		}

		public static void OpenStorePage()
		{
			KitAds.SuppressNextAppOpen();
#if UNITY_ANDROID
			Application.OpenURL("market://details?id=" + Application.identifier);
#else
			Application.OpenURL("https://play.google.com/store/apps/details?id=" + Application.identifier);
#endif
		}

#if UNITY_ANDROID && !UNITY_EDITOR
		private static IEnumerator PlayReview()
		{
			ReviewManager manager = new ReviewManager();
			var request = manager.RequestReviewFlow();
			yield return request;
			if (request.Error != ReviewErrorCode.NoError)
			{
				Debug.LogWarning("[Review] Play review error: " + request.Error);
				OpenStorePage();
				yield break;
			}
			var launch = manager.LaunchReviewFlow(request.GetResult());
			yield return launch;
			if (launch.Error != ReviewErrorCode.NoError)
			{
				Debug.LogWarning("[Review] Play review error: " + launch.Error);
			}
		}
#endif
	}

	/// <summary>
	/// Internet check for the "No internet" popup (remote config no_internet_popup_enable, default on). The game owns the popup UI (game theme);
	/// poll <see cref="CheckOnline"/> (e.g. every 5-15 s and on Retry) and block play while it reports false.
	/// </summary>
	public static class KitNetwork
	{
		/// <summary>Remote config no_internet_popup_enable (default true).</summary>
		public static bool PopupEnabled => KitRemoteConfig.GetBool(KitRemoteConfig.NoInternetPopupEnable, true);

		/// <summary>Quick local guess (no request): false = surely offline.</summary>
		public static bool MaybeOnline => Application.internetReachability != NetworkReachability.NotReachable;

		/// <summary>Real check: HTTP 204 from Google's connectivity URL within <paramref name="timeoutSeconds"/>. Callback on the main thread.</summary>
		public static void CheckOnline(Action<bool> done, int timeoutSeconds = 5)
		{
			if (!MaybeOnline)
			{
				Kit.Safe(() => done?.Invoke(false), "CheckOnline");
				return;
			}
			Kit.Run(Probe(done, timeoutSeconds));
		}

		private static IEnumerator Probe(Action<bool> done, int timeoutSeconds)
		{
			using (UnityWebRequest request = UnityWebRequest.Head("https://clients3.google.com/generate_204"))
			{
				request.timeout = Mathf.Max(1, timeoutSeconds);
				yield return request.SendWebRequest();
				bool online = request.result == UnityWebRequest.Result.Success && (request.responseCode == 204 || request.responseCode == 200);
				Kit.Safe(() => done?.Invoke(online), "CheckOnline");
			}
		}
	}
}
