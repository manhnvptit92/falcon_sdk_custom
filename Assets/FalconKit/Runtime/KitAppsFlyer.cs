using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID || UNITY_IOS
using AppsFlyerSDK;
using Falcon.FalconCore.Scripts;
using Falcon.FalconCore.Scripts.Utils.Entities;
#endif

namespace FalconKit
{
	/// <summary>
	/// AppsFlyer through Falcon's AppsFlyer add-on (lesson of RobotRacing 2026-10-27: AppsFlyer data reaches Falcon's data4game only through
	/// <c>FalconAppsFlyerAndAdjust</c> + define <c>USE_APPSFLYER</c>, and the SDK must be started with <c>FalconAppsFlyerAndAdjust.StartSDK()</c>,
	/// never AppsFlyer.startSDK() directly). AppsFlyer Unity 6.18.1 (rule: >= 6.17.9, 6.x only - 7.x breaks Falcon's bridge).
	/// Falcon creates the bridge at boot (FalconSDKInit -> initSDK with the dev key of Assets/AppsFlyer/Resources/AppsFlyerSettings.asset,
	/// no network yet). This class waits for the CMP and for that component, then setCustomerUserId(Falcon DeviceId) (checklist 12;
	/// Falcon's own call happens before initSDK and is a no-op), enableTCFDataCollection, Purchase Connector (ROI360, checklist 7), start.
	/// Events sent earlier are queued (max 100). Logcat: "[AppsFlyer] Started via Falcon - AppsFlyer ID ...", Falcon "------conversionData".
	/// </summary>
	public static class KitAppsFlyer
	{
		public static bool Started { get; private set; }

		/// <summary>The Purchase Connector observes Google Play purchases and sends a validated af_purchase itself, so the game's own
		/// af_purchase is dropped (both = revenue counted twice).</summary>
		public static bool PurchaseConnectorActive { get; private set; }

		private static bool _startQueued;
		private static readonly List<Action> Pending = new List<Action>();
		private const int MaxPending = 100;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			Started = _startQueued = PurchaseConnectorActive = false;
			Pending.Clear();
		}

#if UNITY_ANDROID || UNITY_IOS
		private static AppsFlyerSettings Settings => Resources.Load<AppsFlyerSettings>("AppsFlyerSettings");

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
		private static void Boot()
		{
			if (!Kit.OnDevice)
			{
				return;
			}
			AppsFlyerSettings settings = Settings;
			if (settings == null || string.IsNullOrWhiteSpace(settings.devKey))
			{
				Debug.LogWarning("[AppsFlyer] No dev key (Assets/AppsFlyer/Resources/AppsFlyerSettings.asset) - AppsFlyer off.");
				return;
			}
			if (!KitConsent.Resolved)
			{
				Debug.Log("[AppsFlyer] Waiting for the CMP before start.");
			}
			KitConsent.WhenResolved(() => Kit.Run(StartWhenReady()));
		}

		/// <summary>Waits until Falcon created FalconAppsFlyerAndAdjust (one step of FalconMain's init chain), then starts. If Falcon
		/// finished without it (USE_APPSFLYER missing, an earlier step threw) AppsFlyer starts directly so installs are still measured,
		/// but data4game logs then lack the AppsFlyer data (logged as an error).</summary>
		private static IEnumerator StartWhenReady()
		{
			if (_startQueued)
			{
				yield break;
			}
			_startQueued = true;
			bool viaFalcon;
			while (!(viaFalcon = UnityEngine.Object.FindAnyObjectByType<FalconAppsFlyerAndAdjust>() != null) &&
				   (FalconMain.InitState == ExecState.NotStarted || FalconMain.InitState == ExecState.Processing))
			{
				yield return null;
			}
			try
			{
				if (!viaFalcon)
				{
					Debug.LogError($"[AppsFlyer] Falcon SDK finished init ({FalconMain.InitState}) without FalconAppsFlyerAndAdjust " +
								   "(USE_APPSFLYER missing?) - starting AppsFlyer directly, data4game logs will lack AppsFlyer data.");
					AppsFlyerSettings settings = Settings;
					AppsFlyer.initSDK(settings.devKey.Trim(), string.IsNullOrWhiteSpace(settings.appID) ? null : settings.appID.Trim());
				}
				KitConfig config = Kit.Config;
				if (config.appsFlyerDebug)
				{
					AppsFlyer.setIsDebug(true);
				}
				string userId = KitFalcon.DeviceId;
				if (!string.IsNullOrEmpty(userId))
				{
					AppsFlyer.setCustomerUserId(userId);
				}
				AppsFlyer.enableTCFDataCollection(true);
				bool connector = config.purchaseConnectorEnabled && BuildPurchaseConnector(config.purchaseConnectorSandbox);
				if (viaFalcon)
				{
					FalconAppsFlyerAndAdjust.StartSDK();
				}
				else
				{
					AppsFlyer.startSDK();
				}
				Started = true;
				if (connector)
				{
					StartPurchaseConnector(config.purchaseConnectorSandbox);
				}
				Debug.Log($"[AppsFlyer] Started{(viaFalcon ? " via Falcon" : "")} - AppsFlyer ID {AppsFlyer.getAppsFlyerId()}, customer user id " +
						  $"{userId}, SDK {AppsFlyer.getSdkVersion()}, plugin {AppsFlyer.kAppsFlyerPluginVersion}, package {Application.identifier}, " +
						  $"consent: {KitConsent.Current}, Purchase Connector: {(PurchaseConnectorActive ? "on" : "off")}.");
				KitFirebase.TokenReceived += token => Run(() => AppsFlyer.updateServerUninstallToken(token));
				if (KitFirebase.MessagingToken != null)
				{
					Run(() => AppsFlyer.updateServerUninstallToken(KitFirebase.MessagingToken));
				}
				foreach (Action action in Pending)
				{
					Run(action);
				}
				Pending.Clear();
			}
			catch (Exception e)
			{
				Debug.LogWarning("[AppsFlyer] Start failed: " + e.Message);
			}
		}

		/// <summary>Purchase Connector (ROI360 in-app validation; Android lib com.appsflyer:purchase-connector from
		/// Assets/AppsFlyer/Editor/AppsFlyerDependencies.xml). AppsFlyer's order: after initSDK, before startSDK - init, sandbox, auto-log,
		/// listeners, build; startObservingTransactions right after startSDK. Console side (service account, Android Publisher API, RTDN)
		/// is done in AppsFlyer by Falcon (sheet "Tích hợp ROI 360 AF"). A failure only turns it off (manual af_purchase).</summary>
		private static bool BuildPurchaseConnector(bool sandbox)
		{
			try
			{
				AppsFlyerPurchaseConnector.init(KitPurchaseValidation.Instance, Store.GOOGLE);
				AppsFlyerPurchaseConnector.setIsSandbox(sandbox);
				AppsFlyerPurchaseConnector.setAutoLogPurchaseRevenue(
					AppsFlyerAutoLogPurchaseRevenueOptions.AppsFlyerAutoLogPurchaseRevenueOptionsAutoRenewableSubscriptions,
					AppsFlyerAutoLogPurchaseRevenueOptions.AppsFlyerAutoLogPurchaseRevenueOptionsInAppPurchases);
				AppsFlyerPurchaseConnector.setPurchaseRevenueValidationListeners(true);
				AppsFlyerPurchaseConnector.build();
				return true;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[AppsFlyer] Purchase Connector setup failed (manual af_purchase instead): " + e.Message);
				return false;
			}
		}

		private static void StartPurchaseConnector(bool sandbox)
		{
			try
			{
				AppsFlyerPurchaseConnector.startObservingTransactions();
				PurchaseConnectorActive = true;
				Debug.Log($"[AppsFlyer] Purchase Connector observing Google Play purchases (sandbox {sandbox}).");
			}
			catch (Exception e)
			{
				Debug.LogWarning("[AppsFlyer] Purchase Connector start failed (manual af_purchase instead): " + e.Message);
			}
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
				Debug.LogWarning("[AppsFlyer] " + e.Message);
			}
		}

		private static void Enqueue(Action action)
		{
			if (Started)
			{
				Run(action);
			}
			else if (Pending.Count < MaxPending)
			{
				Pending.Add(action);
			}
		}

		/// <summary>In-app event (af_level_achieved, af_inters_show ...). Values must be strings (numbers: Kit.Num).</summary>
		public static void LogEvent(string name, Dictionary<string, string> values = null)
		{
			if (!Kit.OnDevice)
			{
				if (Kit.PrintEvents)
				{
					Debug.Log($"[AppsFlyer] {name} {Kit.Describe(values)}");
				}
				return;
			}
#if UNITY_ANDROID || UNITY_IOS
			Dictionary<string, string> copy = values != null ? new Dictionary<string, string>(values) : new Dictionary<string, string>();
			Enqueue(() => AppsFlyer.sendEvent(name, copy));
#endif
		}

		/// <summary>af_purchase of a store purchase, sent only without the Purchase Connector (decided when the event leaves the queue).</summary>
		public static void LogPurchase(Dictionary<string, string> values)
		{
			if (!Kit.OnDevice)
			{
				if (Kit.PrintEvents)
				{
					Debug.Log($"[AppsFlyer] af_purchase {Kit.Describe(values)} (on device: only without the Purchase Connector)");
				}
				return;
			}
#if UNITY_ANDROID || UNITY_IOS
			Dictionary<string, string> copy = values != null ? new Dictionary<string, string>(values) : new Dictionary<string, string>();
			Enqueue(() =>
			{
				if (PurchaseConnectorActive)
				{
					Debug.Log($"[AppsFlyer] af_purchase {Kit.Describe(copy)} left to the Purchase Connector (validated revenue).");
					return;
				}
				AppsFlyer.sendEvent("af_purchase", copy);
			});
#endif
		}

		/// <summary>AdMob revenue (kept for games that call it directly).</summary>
		public static void LogAdRevenue(string networkName, double revenue, string currency, Dictionary<string, string> extra) =>
			LogAdRevenue(networkName, revenue, currency, false, extra);

		/// <summary>Revenue of one ad impression (Ad Revenue SDK API, checklist 6): mediation GoogleAdMob or ApplovinMax (<paramref name="viaMax"/>),
		/// network = the winning source.</summary>
		public static void LogAdRevenue(string networkName, double revenue, string currency, bool viaMax, Dictionary<string, string> extra)
		{
			if (!Kit.OnDevice)
			{
				if (Kit.PrintEvents)
				{
					Debug.Log($"[AppsFlyer] ad_revenue {(viaMax ? "ApplovinMax" : "GoogleAdMob")} {networkName} {Kit.Num(revenue)} {currency} {Kit.Describe(extra)}");
				}
				return;
			}
#if UNITY_ANDROID || UNITY_IOS
			string cur = string.IsNullOrEmpty(currency) ? "USD" : currency;
			MediationNetwork mediation = viaMax ? MediationNetwork.ApplovinMax : MediationNetwork.GoogleAdMob;
			Enqueue(() => AppsFlyer.logAdRevenue(new AFAdRevenueData(networkName ?? "unknown", mediation, cur, revenue), extra));
#endif
		}
	}

#if UNITY_ANDROID || UNITY_IOS
	/// <summary>Receiver of the Purchase Connector's validation callbacks (UnitySendMessage on this object's name: fixed name, never
	/// destroyed, not hidden). Logcat: "[AppsFlyer] Purchase validated: {...}".</summary>
	[AddComponentMenu("")]
	public class KitPurchaseValidation : MonoBehaviour, IAppsFlyerPurchaseValidation
	{
		public const string ObjectName = "FalconKit_AppsFlyerPurchaseValidation";

		private static KitPurchaseValidation _instance;

		public static KitPurchaseValidation Instance
		{
			get
			{
				if (_instance == null)
				{
					GameObject go = new GameObject(ObjectName);
					DontDestroyOnLoad(go);
					_instance = go.AddComponent<KitPurchaseValidation>();
				}
				return _instance;
			}
		}

		public void didReceivePurchaseRevenueValidationInfo(string validationInfo)
		{
			Debug.Log("[AppsFlyer] Purchase validated: " + validationInfo);
		}

		public void didReceivePurchaseRevenueError(string error)
		{
			Debug.LogWarning("[AppsFlyer] Purchase validation error: " + error);
		}
	}
#endif
}
