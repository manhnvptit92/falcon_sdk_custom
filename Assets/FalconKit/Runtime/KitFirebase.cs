using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID || UNITY_IOS
using Firebase;
using Firebase.Analytics;
using Firebase.Crashlytics;
using Firebase.Extensions;
using Firebase.Messaging;
#endif

namespace FalconKit
{
	/// <summary>
	/// Firebase 13.12.0: Analytics, Crashlytics, Messaging (Falcon checklist 1-4; remote config is Falcon's, see KitRemoteConfig).
	/// Device only. Without Assets/google-services.json it logs a warning and stays off; the game still runs. CMP first: Crashlytics at
	/// launch, Analytics + Messaging only after <see cref="KitConsent"/> (the manifest keeps firebase_analytics_collection_enabled and
	/// firebase_messaging_auto_init_enabled false until then: Editor/KitAndroidManifest). User id = Falcon DeviceId (checklist 3).
	/// Events sent before Ready are queued (max 200).
	/// </summary>
	public static class KitFirebase
	{
		/// <summary>Firebase initialised and consent given: events go out directly.</summary>
		public static bool Ready { get; private set; }

		public static string MessagingToken { get; private set; }

		public static event Action<string> TokenReceived;

		private static readonly List<Action> Pending = new List<Action>();
		private const int MaxPending = 200;

		// Crashlytics must not be touched before FirebaseApp.DefaultInstance exists: its static PlatformAccessor then throws once and the
		// type stays broken, so creating the app later fails too ("Crashlytics initialization failed") and ALL of Firebase is off
		// (Analytics "app measurement is disabled", no Crashlytics, no Messaging). Seen on Pet Escape 2026-12-04 (Track sets the level key at Kit.Start).
		private static bool _appReady;
		private static readonly Dictionary<string, string> PendingCrashKeys = new Dictionary<string, string>();

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Ready = false;
			_appReady = false;
			PendingCrashKeys.Clear();
			MessagingToken = null;
			TokenReceived = null;
			Pending.Clear();
		}

#if UNITY_ANDROID || UNITY_IOS
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
		private static void Boot()
		{
			if (!Kit.OnDevice || !Kit.Config.firebaseEnabled)
			{
				return;
			}
			FirebaseApp.CheckAndFixDependenciesAsync().ContinueWithOnMainThread(task =>
			{
				if (task.IsFaulted || task.Result != DependencyStatus.Available)
				{
					Debug.LogWarning("[Firebase] Not available: " + (task.IsFaulted ? task.Exception?.GetBaseException().Message : task.Result.ToString()));
					return;
				}
				try
				{
					FirebaseApp app = FirebaseApp.DefaultInstance;
					Debug.Log($"[Firebase] {app.Name} ready (project {app.Options?.ProjectId}).");
				}
				catch (Exception e)
				{
					Debug.LogWarning("[Firebase] google-services.json missing / wrong - Firebase off: " + e.Message);
					return;
				}
				Crashlytics.ReportUncaughtExceptionsAsFatal = true;
				_appReady = true;
				foreach (KeyValuePair<string, string> pair in PendingCrashKeys)
				{
					Run(() => Crashlytics.SetCustomKey(pair.Key, pair.Value));
				}
				PendingCrashKeys.Clear();
				if (!KitConsent.Resolved)
				{
					Debug.Log("[Firebase] Waiting for the CMP before Analytics / Messaging.");
				}
				KitConsent.WhenResolved(StartAfterConsent);
			});
		}

		private static void StartAfterConsent()
		{
			if (Ready)
			{
				return;
			}
			try
			{
				ApplyConsent();
				KitConsent.Changed += ApplyConsent;
				FirebaseAnalytics.SetAnalyticsCollectionEnabled(true);
				string userId = KitFalcon.DeviceId;
				if (!string.IsNullOrEmpty(userId))
				{
					FirebaseAnalytics.SetUserId(userId);
					Crashlytics.SetUserId(userId);
				}
				FirebaseMessaging.TokenReceived += (_, args) => Kit.Post(() =>
				{
					MessagingToken = args.Token;
					TokenReceived?.Invoke(args.Token);
				});
				FirebaseMessaging.MessageReceived += (_, args) =>
					Debug.Log($"[Firebase] Notification: {args.Message?.Notification?.Title} (opened from it: {args.Message?.NotificationOpened})");
				FirebaseMessaging.TokenRegistrationOnInitEnabled = true;
				Debug.Log($"[Firebase] Analytics / Messaging on after the CMP, user id {userId}.");
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Firebase] Start after CMP failed: " + e.Message);
			}
			Ready = true;
			foreach (Action action in Pending)
			{
				Run(action);
			}
			Pending.Clear();
		}

		private static void ApplyConsent()
		{
			ConsentSignals consent = KitConsent.Current;
			ConsentStatus Status(bool granted) => granted ? ConsentStatus.Granted : ConsentStatus.Denied;
			FirebaseAnalytics.SetConsent(new Dictionary<ConsentType, ConsentStatus>
			{
				{ ConsentType.AdStorage, Status(consent.AdStorage) },
				{ ConsentType.AnalyticsStorage, Status(consent.AnalyticsStorage) },
				{ ConsentType.AdUserData, Status(consent.AdUserData) },
				{ ConsentType.AdPersonalization, Status(consent.AdPersonalization) }
			});
			Debug.Log("[Firebase] Consent: " + consent);
		}
#endif

		private static void Run(Action action)
		{
			try
			{
				action();
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Firebase] " + e.Message);
			}
		}

		private static void Enqueue(Action action)
		{
			if (!Kit.OnDevice)
			{
				return;
			}
			if (Ready)
			{
				Run(action);
			}
			else if (Pending.Count < MaxPending)
			{
				Pending.Add(action);
			}
		}

		/// <summary>Analytics event. Values: long / int / double / float / decimal / bool (-> 0/1) / string. Use Track.Event for game code
		/// (it cleans the name).</summary>
		public static void LogEvent(string name, IEnumerable<KeyValuePair<string, object>> parameters = null)
		{
			if (!Kit.OnDevice)
			{
				if (Kit.PrintEvents)
				{
					Debug.Log($"[Firebase] {name} {Kit.Describe(parameters)}");
				}
				return;
			}
#if UNITY_ANDROID || UNITY_IOS
			List<Parameter> list = new List<Parameter>();
			if (parameters != null)
			{
				foreach (KeyValuePair<string, object> pair in parameters)
				{
					list.Add(ToParameter(pair.Key, pair.Value));
				}
			}
			Parameter[] array = list.ToArray();
			Enqueue(() => FirebaseAnalytics.LogEvent(name, array));
#endif
		}

		public static void SetUserProperty(string name, string value)
		{
			if (!Kit.OnDevice)
			{
				if (Kit.PrintEvents)
				{
					Debug.Log($"[Firebase] user property {name} = {value}");
				}
				return;
			}
#if UNITY_ANDROID || UNITY_IOS
			Enqueue(() => FirebaseAnalytics.SetUserProperty(name, value));
#endif
		}

		/// <summary>Key attached to crash reports (level, screen ...). Crashlytics runs before the CMP.</summary>
		public static void SetCrashKey(string key, string value)
		{
#if UNITY_ANDROID || UNITY_IOS
			if (!Kit.OnDevice)
			{
				return;
			}
			if (_appReady)
			{
				Run(() => Crashlytics.SetCustomKey(key, value ?? ""));
			}
			else if (PendingCrashKeys.Count < MaxPending || PendingCrashKeys.ContainsKey(key))
			{
				PendingCrashKeys[key] = value ?? "";
			}
#endif
		}

#if UNITY_ANDROID || UNITY_IOS
		private static Parameter ToParameter(string key, object value)
		{
			switch (value)
			{
			case long l:
				return new Parameter(key, l);
			case int i:
				return new Parameter(key, i);
			case bool b:
				return new Parameter(key, b ? 1L : 0L);
			case double d:
				return new Parameter(key, d);
			case float f:
				return new Parameter(key, f);
			case decimal m:
				return new Parameter(key, (double)m);
			default:
				return new Parameter(key, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
			}
		}
#endif
	}
}
