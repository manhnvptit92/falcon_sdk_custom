using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// Entry point of the Falcon publisher stack (FalconKit). Start order ("CMP first", Falcon checklist 46 / 49):
	/// 1. Falcon SDK boots itself before the first scene (FalconMain: Force Update, data4game remote config, AppsFlyer bridge init).
	/// 2. <see cref="Start"/> (automatic after the first scene when KitConfig.autoStart): Google UMP consent form where required
	///    -> <see cref="KitConsent.MarkResolved"/> -> AppsFlyer start (via Falcon) + Firebase Analytics / Messaging -> MobileAds.Initialize.
	/// Game code only talks to: <see cref="KitAds"/> (ads), <see cref="Track"/> (events), <see cref="KitRemoteConfig"/> (Falcon remote config),
	/// <see cref="KitReview"/>, <see cref="KitNetwork"/>. Set <see cref="LevelProvider"/> once (af_level / Falcon logs carry it).
	/// Editor / PC: no SDK call, every event is printed to the Console ("[Track] ...") when KitConfig.logEventsInEditor.
	/// </summary>
	public static class Kit
	{
		public const string Version = "1.1.1";

		/// <summary>Current progress level of the player (1-based). Falcon logs (maxPassedLevel), af_level and the "level" user
		/// property use it. Set it once at boot, e.g. <c>Kit.LevelProvider = () => Save.Level;</c></summary>
		public static Func<int> LevelProvider;

		public static bool Started { get; private set; }

		/// <summary>true = app went to the background, false = came back (main thread).</summary>
		public static event Action<bool> AppPaused;

		public static bool OnDevice =>
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
			true;
#else
			false;
#endif

		public static int Level
		{
			get
			{
				try
				{
					return Mathf.Max(1, LevelProvider != null ? LevelProvider() : 1);
				}
				catch
				{
					return 1;
				}
			}
		}

		internal static KitConfig Config => KitConfig.Load();

		/// <summary>Editor / PC: print events instead of sending them.</summary>
		internal static bool PrintEvents => !OnDevice && Config.logEventsInEditor;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Started = false;
			AppPaused = null;
			LevelProvider = null;
			while (Queue.TryDequeue(out _))
			{
			}
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
		private static void AutoStart()
		{
			KitRunner.Ensure();
			if (Config.autoStart)
			{
				Start();
			}
		}

		/// <summary>Starts consent + ads + tracking once. Safe to call many times.</summary>
		public static void Start()
		{
			if (Started)
			{
				return;
			}
			Started = true;
			KitRunner.Ensure();
			Debug.Log($"[FalconKit] {Version} start: package {Application.identifier}, device {OnDevice}, ads {Config.adsEnabled}, " +
					  $"test units {Config.useTestAdUnits}.");
			Track.OnKitStart();
			KitAds.StartConsentAndAds();
		}

		// ───────────── main thread / coroutines ─────────────

		private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();

		/// <summary>Runs <paramref name="action"/> on the main thread in the next Update (SDK callbacks may come from Java threads).</summary>
		public static void Post(Action action)
		{
			if (action != null)
			{
				Queue.Enqueue(action);
			}
		}

		internal static void Drain()
		{
			while (Queue.TryDequeue(out Action action))
			{
				Safe(action, "posted action");
			}
		}

		public static Coroutine Run(IEnumerator routine) => KitRunner.Ensure().StartCoroutine(routine);

		/// <summary>Runs <paramref name="action"/> after <paramref name="seconds"/> of real time.</summary>
		public static void After(float seconds, Action action) => Run(AfterRoutine(seconds, action));

		private static IEnumerator AfterRoutine(float seconds, Action action)
		{
			yield return new WaitForSecondsRealtime(seconds);
			Safe(action, "delayed action");
		}

		internal static void RaisePaused(bool paused)
		{
			try
			{
				AppPaused?.Invoke(paused);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
			}
		}

		internal static void Safe(Action action, string what)
		{
			try
			{
				action?.Invoke();
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[FalconKit] {what}: {e}");
			}
		}

		internal static string Describe<T>(IEnumerable<KeyValuePair<string, T>> values)
		{
			if (values == null)
			{
				return "";
			}
			List<string> parts = new List<string>();
			foreach (KeyValuePair<string, T> pair in values)
			{
				parts.Add(pair.Key + "=" + Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
			}
			return parts.Count == 0 ? "" : "{" + string.Join(", ", parts) + "}";
		}

		/// <summary>Numbers for event values: invariant culture, dot as decimal separator (Falcon checklist 8).</summary>
		public static string Num(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

		public static string Num(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// Hidden DontDestroyOnLoad object: main-thread queue, coroutines, app pause / resume, Falcon session log (session = foreground time;
	/// pauses caused by a fullscreen ad do not end it).
	/// </summary>
	[AddComponentMenu("")]
	public sealed class KitRunner : MonoBehaviour
	{
		private static KitRunner _instance;
		private float _sessionStartedAt;
		private bool _sessionOpen;
		private DateTime _pausedAtUtc = DateTime.MinValue;

		public static KitRunner Ensure()
		{
			if (_instance == null)
			{
				GameObject go = new GameObject("FalconKit");
				DontDestroyOnLoad(go);
				_instance = go.AddComponent<KitRunner>();
				_instance.OpenSession();
			}
			return _instance;
		}

		private void Update()
		{
			Kit.Drain();
			KitAds.Tick();
		}

		private void OpenSession()
		{
			_sessionStartedAt = Time.realtimeSinceStartup;
			_sessionOpen = true;
		}

		private void CloseSession()
		{
			if (!_sessionOpen)
			{
				return;
			}
			_sessionOpen = false;
			float seconds = Time.realtimeSinceStartup - _sessionStartedAt;
			if (seconds >= 1f)
			{
				KitFalcon.SessionLog("main", TimeSpan.FromSeconds(seconds));
			}
		}

		private void OnApplicationPause(bool paused)
		{
			if (paused)
			{
				_pausedAtUtc = DateTime.UtcNow;
				if (!KitAds.FullscreenShowing)
				{
					CloseSession();
				}
			}
			else
			{
				double away = _pausedAtUtc == DateTime.MinValue ? 0 : (DateTime.UtcNow - _pausedAtUtc).TotalSeconds;
				_pausedAtUtc = DateTime.MinValue;
				if (!_sessionOpen)
				{
					OpenSession();
				}
				KitAds.OnResume(away);
			}
			Kit.RaisePaused(paused);
		}

		private void OnApplicationQuit()
		{
			CloseSession();
		}
	}
}
