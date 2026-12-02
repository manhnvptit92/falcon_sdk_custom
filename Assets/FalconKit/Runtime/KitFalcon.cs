using System;
using Falcon.FalconAnalytics.Scripts.Enum;
using Falcon.FalconAnalytics.Scripts.Models.Messages.Abstracts;
using Falcon.FalconAnalytics.Scripts.Models.Messages.PreDefines;
using Falcon.FalconAnalytics.Scripts.Payloads;
using Falcon.FalconCore.Scripts.FalconABTesting.Scripts.Model;
using Falcon.FalconCore.Scripts.Repositories;
using Falcon.FalconCore.Scripts.Repositories.News;
using UnityEngine;

namespace FalconKit
{
	/// <summary>
	/// Falcon SDK (FalconCore 3.2.2 + FalconAnalytics 3.1.10). FalconCore starts itself before the first scene (Force Update popup,
	/// data4game remote config, AppsFlyer bridge). FalconAnalytics logs of Falcon checklist 52 go to data4game: Level, In-app, Ads (no
	/// revenue / eCPM), Resource, Session, Funnel. Falcon's DeviceId is the user id of Firebase and the customer user id of AppsFlyer
	/// (checklist 3 / 12). Editor: nothing is uploaded (fCoreAnalyticShouldNotSendLogToServer), logs are printed.
	/// The game must be added to the data4game dashboard by hand (checklist 50) - until then logs answer "Package not exist".
	/// Game code normally calls <see cref="Track"/>, which calls this.
	/// </summary>
	public static class KitFalcon
	{
		/// <summary>Falcon's device id (kept across launches).</summary>
		public static string DeviceId
		{
			get
			{
				try
				{
					return FDeviceInfoRepo.DeviceId;
				}
				catch (Exception e)
				{
					Debug.LogWarning("[Falcon] Cannot read DeviceId: " + e.Message);
					return null;
				}
			}
		}

		private static bool Uploads => !Application.isEditor;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
		private static void Boot()
		{
			if (Uploads)
			{
				return;
			}
			BlockEditorUpload();
			FalconConfig.OnUpdateFromNet += (_, __) => BlockEditorUpload();
		}

		private static void BlockEditorUpload()
		{
			try
			{
				AnalyticConfigs.Instance.fCoreAnalyticShouldNotSendLogToServer = true;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Falcon] " + e.Message);
			}
		}

		private static void Send(Func<PlainLog> build, string description)
		{
			try
			{
				build().Send();
				if (Kit.PrintEvents)
				{
					Debug.Log("[Falcon] " + description);
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[Falcon] {description}: {e.Message}");
			}
		}

		/// <summary>Level result. difficulty = mode / difficulty name ("normal" for the main levels). First pass = Pass; the SDK turns repeats
		/// into ReplayPass / ReplayFail itself.</summary>
		public static void LevelLog(int level, string difficulty, bool passed, TimeSpan duration) =>
			Send(() => new FLevelLog(Mathf.Max(1, level), string.IsNullOrEmpty(difficulty) ? "normal" : difficulty, passed ? LevelStatus.Pass : LevelStatus.Fail,
				duration), $"level {level} {difficulty} {(passed ? "pass" : "fail")} {duration.TotalSeconds:0}s");

		/// <summary>Real-money purchase, local price before store fees. orderId = Google Play order id (GPA....), token = purchase token.</summary>
		public static void InAppLog(string productId, decimal localizedPrice, string currency, string where, string orderId, string purchaseToken) =>
			Send(() => new FInAppLog(productId, localizedPrice, string.IsNullOrEmpty(currency) ? "USD" : currency, where ?? "", orderId ?? "",
				purchaseToken, Kit.Level), $"inapp {productId} {localizedPrice} {currency} @{where} order {orderId}");

		/// <summary>An ad was watched (Interstitial on display, Reward on reward). No revenue (Falcon takes it from Firebase / AppsFlyer).</summary>
		public static void AdLog(AdType type, string where) =>
			Send(() => new FAdLog(type, where ?? "", Kit.Level), $"ad {type} @{where} lv{Kit.Level}");

		/// <summary>Resource gained (source) / spent (sink).</summary>
		public static void ResourceLog(bool source, string itemType, string currency, string itemId, long amount) =>
			Send(() => new FResourceLog(source ? FlowType.Source : FlowType.Sink, itemType ?? "", currency ?? "", itemId ?? "", Math.Max(0, amount), Kit.Level),
				$"resource {(source ? "+" : "-")}{amount} {currency} {itemType}/{itemId}");

		/// <summary>Time spent in a game mode (KitRunner sends one per app session as "main").</summary>
		public static void SessionLog(string gameMode, TimeSpan time) =>
			Send(() => new FSessionLog(gameMode ?? "main", time, Kit.Level), $"session {gameMode} {time.TotalSeconds:0}s");

		/// <summary>
		/// One funnel step. Falcon wants the priorities of a funnel in order from 0, each once per device ("Dwh Log invalid logic"
		/// otherwise), so a step is sent only when it is new and the step before it was sent.
		/// </summary>
		public static void FunnelLog(string funnelName, string action, int priority)
		{
			if (!FunnelStepAllowed(funnelName, priority))
			{
				return;
			}
			Send(() => new FFunnelLog(funnelName, action, priority, Kit.Level), $"funnel {funnelName} {priority} {action}");
		}

		private static bool FunnelStepAllowed(string funnelName, int priority)
		{
			try
			{
				FDataPool pool = FDataPool.Instance;
				if (pool.HasKey(funnelName + priority))
				{
					return false;
				}
				return priority == 0 || pool.HasKey(funnelName + (priority - 1));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Falcon] funnel: " + e.Message);
				return false;
			}
		}
	}
}
