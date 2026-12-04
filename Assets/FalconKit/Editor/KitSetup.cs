using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace FalconKit.EditorTools
{
	/// <summary>
	/// One idempotent setup of the Falcon stack in a game project. Menu Tools ▸ FalconKit ▸ Apply Setup; batch:
	/// <c>-executeMethod FalconKit.EditorTools.KitSetup.ApplyFromCommandLine -buildTarget Android [-admobAppId ca-app-pub-...~...]
	/// [-interstitial|-rewarded|-banner|-appOpen|-mrec ca-app-pub-.../...] [-afDevKey &lt;AppsFlyer dev key&gt;]</c> (= how Falcon's real ids go in;
	/// until then Google's test ads). The kit repo is public and ships NO AppsFlyer dev key: pass Falcon's (sheet 'Hướng Dẫn Tích Hợp' row 5).
	/// 1. Assets/FalconKit_Game/Resources/FalconKitConfig.asset (ad units + switches) if missing.
	/// 2. AdMob app id into GoogleMobileAdsSettings (GMA writes it into the manifest; without one the app crashes at start, so Google's
	///    sample app id is used until Falcon's is known).
	/// 3. USE_APPSFLYER on Android / iOS / Standalone (Falcon's AppsFlyer bridge does not compile without it).
	/// 4. Custom Gradle templates (EDM4U writes the Android dependencies into them); Unity 2022 only: R8 + androidx.browser fixes.
	/// 5. EDM4U Android resolve (active target Android).
	/// 6. AppsFlyer dev key from -afDevKey into Assets/AppsFlyer/Resources/AppsFlyerSettings.asset (empty = AppsFlyer off, warning only).
	/// 7. Checks: google-services.json package, Unity splash logo (Falcon 57: only Falcon's logo or none).
	/// </summary>
	public static class KitSetup
	{
		public const string ConfigPath = "Assets/FalconKit_Game/Resources/FalconKitConfig.asset";
		public const string SampleAdMobAppId = "ca-app-pub-3940256099942544~3347511713";
		public const string FalconPrivacyPolicy = "https://falcongames.com.vn/policy/en/privacy-policy.html";
		public const string AppsFlyerSettingsPath = "Assets/AppsFlyer/Resources/AppsFlyerSettings.asset";

		[MenuItem("Tools/FalconKit/Apply Setup")]
		public static void Apply()
		{
			Run(null);
		}

		public static void ApplyFromCommandLine()
		{
			bool ok = Run(GetArg("-admobAppId"));
			EditorApplication.Exit(ok ? 0 : 1);
		}

		[MenuItem("Tools/FalconKit/Select Config")]
		public static void SelectConfig()
		{
			Selection.activeObject = EnsureConfig();
		}

		public static KitConfig EnsureConfig()
		{
			KitConfig config = AssetDatabase.LoadAssetAtPath<KitConfig>(ConfigPath);
			if (config == null)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
				config = ScriptableObject.CreateInstance<KitConfig>();
				AssetDatabase.CreateAsset(config, ConfigPath);
				AssetDatabase.SaveAssets();
				Debug.Log("[FalconKit] created " + ConfigPath);
			}
			return config;
		}

		private static bool Run(string admobAppId)
		{
			bool ok = true;
			KitConfig config = EnsureConfig();
			ok &= ApplyUnitArgs(config);
			string[] empty = new[]
			{
				("interstitial", config.interstitialAndroid), ("rewarded", config.rewardedAndroid), ("banner", config.bannerAndroid),
				("app open", config.appOpenAndroid), ("mrec", config.mrecAndroid)
			}.Where(x => string.IsNullOrWhiteSpace(x.Item2)).Select(x => x.Item1).ToArray();
			if (empty.Length > 0)
			{
				Debug.LogWarning("[FalconKit] real AdMob ad units still empty in " + ConfigPath + ": " + string.Join(", ", empty) +
								 " (test builds use Google's test units; the store build needs the real ones)");
			}

			ok &= SetAdMobAppId(admobAppId);

			foreach (NamedBuildTarget target in new[] { NamedBuildTarget.Android, NamedBuildTarget.iOS, NamedBuildTarget.Standalone })
			{
				string defines = PlayerSettings.GetScriptingDefineSymbols(target);
				if (!defines.Split(';').Contains("USE_APPSFLYER"))
				{
					PlayerSettings.SetScriptingDefineSymbols(target, string.IsNullOrEmpty(defines) ? "USE_APPSFLYER" : defines + ";USE_APPSFLYER");
					Debug.Log("[FalconKit] USE_APPSFLYER added for " + target.TargetName);
				}
			}

			ok &= SetAppsFlyerDevKey(GetArg("-afDevKey"));

			string package = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
			const string googleServices = "Assets/google-services.json";
			if (!File.Exists(googleServices))
			{
				Debug.LogWarning("[FalconKit] " + googleServices + " missing - Firebase stays off in builds (ask Falcon / the Firebase owner for it).");
			}
			else if (!File.ReadAllText(googleServices).Replace(" ", "").Contains("\"package_name\":\"" + package + "\""))
			{
				Debug.LogError("[FalconKit] google-services.json has no Android client for package " + package);
				ok = false;
			}

			if (PlayerSettings.SplashScreen.show && PlayerSettings.SplashScreen.showUnityLogo)
			{
				Debug.LogWarning("[FalconKit] Unity splash logo is on - Falcon checklist 57 wants only Falcon's logo or none (Player ▸ Splash Image).");
			}

			EnsureGradleTemplates();
			AssetDatabase.SaveAssets();
			ok &= ResolveAndroid();
			Debug.Log($"[FalconKit] setup {(ok ? "OK" : "with ERRORS")}: package {package}, ad units {(config.useTestAdUnits ? "Google TEST" : "REAL")}, " +
					  $"privacy policy for the store / UMP message: {FalconPrivacyPolicy}");
			return ok;
		}

		/// <summary>Real AdMob units from the command line: -interstitial / -rewarded / -banner / -appOpen / -mrec ca-app-pub-…/…
		/// (unit ids have '/', the app id has '~'). Test builds keep Google's test units (useTestAdUnits); the store build uses these.</summary>
		private static bool ApplyUnitArgs(KitConfig config)
		{
			bool ok = true;
			bool changed = false;
			void Set(string arg, ref string field)
			{
				string value = GetArg(arg)?.Trim();
				if (string.IsNullOrEmpty(value))
				{
					return;
				}
				if (!value.StartsWith("ca-app-pub-") || !value.Contains("/"))
				{
					Debug.LogError($"[FalconKit] {arg} '{value}' is not an AdMob ad unit id (ca-app-pub-…/…; the app id with '~' goes to -admobAppId)");
					ok = false;
					return;
				}
				if (field != value)
				{
					field = value;
					changed = true;
					Debug.Log($"[FalconKit] {arg} unit {value}");
				}
			}
			Set("-interstitial", ref config.interstitialAndroid);
			Set("-rewarded", ref config.rewardedAndroid);
			Set("-banner", ref config.bannerAndroid);
			Set("-appOpen", ref config.appOpenAndroid);
			Set("-mrec", ref config.mrecAndroid);
			if (changed)
			{
				EditorUtility.SetDirty(config);
			}
			return ok;
		}

		/// <summary>AppsFlyer dev key in AppsFlyerSettings.asset (null when the asset is missing).</summary>
		public static string CurrentAppsFlyerDevKey()
		{
			UnityEngine.Object af = AssetDatabase.LoadMainAssetAtPath(AppsFlyerSettingsPath);
			return af == null ? null : new SerializedObject(af).FindProperty("devKey")?.stringValue?.Trim();
		}

		/// <summary>-afDevKey into AppsFlyerSettings.asset (Falcon's bridge reads it from Resources). null = keep the current one; still
		/// empty = AppsFlyer off (warning: test builds run without it, the store build refuses).</summary>
		private static bool SetAppsFlyerDevKey(string key)
		{
			UnityEngine.Object af = AssetDatabase.LoadMainAssetAtPath(AppsFlyerSettingsPath);
			if (af == null)
			{
				Debug.LogError("[FalconKit] " + AppsFlyerSettingsPath + " missing - re-run install.ps1.");
				return false;
			}
			SerializedObject serialized = new SerializedObject(af);
			SerializedProperty devKey = serialized.FindProperty("devKey");
			key = key?.Trim();
			if (!string.IsNullOrEmpty(key))
			{
				if (key.Length < 10 || !key.All(char.IsLetterOrDigit))
				{
					Debug.LogError($"[FalconKit] -afDevKey '{key}' does not look like an AppsFlyer dev key (letters / digits only, ~22 chars)");
					return false;
				}
				if (devKey.stringValue != key)
				{
					devKey.stringValue = key;
					serialized.ApplyModifiedPropertiesWithoutUndo();
					EditorUtility.SetDirty(af);
				}
				Debug.Log($"[FalconKit] AppsFlyer dev key set ({key.Length} chars, {key.Substring(0, 4)}…)");
				return true;
			}
			if (string.IsNullOrWhiteSpace(devKey.stringValue))
			{
				Debug.LogWarning("[FalconKit] AppsFlyer dev key EMPTY - AppsFlyer off. Pass -afDevKey <key> (Falcon sheet 'Hướng Dẫn Tích Hợp' row 5, " +
								 "same key for every Falcon game) before a store build.");
			}
			return true;
		}

		private static UnityEngine.Object GmaSettings()
		{
			Type type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("GoogleMobileAds.Editor.GoogleMobileAdsSettings", false))
				.FirstOrDefault(t => t != null);
			MethodInfo load = type?.GetMethod("LoadInstance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
			return load?.Invoke(null, null) as UnityEngine.Object;
		}

		/// <summary>Android AdMob app id currently in GoogleMobileAdsSettings (null when the plugin is missing).</summary>
		public static string CurrentAdMobAppId()
		{
			UnityEngine.Object settings = GmaSettings();
			return settings == null ? null : new SerializedObject(settings).FindProperty("adMobAndroidAppId")?.stringValue;
		}

		/// <summary>AdMob app id into GoogleMobileAdsSettings (internal class of com.google.ads.mobile: LoadInstance via reflection, field via
		/// SerializedObject). null = keep the current one, or Google's sample id when empty.</summary>
		private static bool SetAdMobAppId(string appId)
		{
			UnityEngine.Object settings = GmaSettings();
			if (settings == null)
			{
				Debug.LogError("[FalconKit] GoogleMobileAdsSettings not found - is com.google.ads.mobile installed (install.ps1)?");
				return false;
			}
			if (!string.IsNullOrWhiteSpace(appId) && (!appId.Trim().StartsWith("ca-app-pub-") || !appId.Contains("~")))
			{
				Debug.LogError($"[FalconKit] -admobAppId '{appId}' is not an AdMob app id (ca-app-pub-…~…; ad unit ids with '/' go to -interstitial …)");
				return false;
			}
			SerializedObject serialized = new SerializedObject(settings);
			SerializedProperty android = serialized.FindProperty("adMobAndroidAppId");
			string current = android?.stringValue;
			string value = !string.IsNullOrWhiteSpace(appId) ? appId.Trim() : !string.IsNullOrWhiteSpace(current) ? current : SampleAdMobAppId;
			if (android != null && value != current)
			{
				android.stringValue = value;
				serialized.ApplyModifiedPropertiesWithoutUndo();
				EditorUtility.SetDirty(settings);
			}
			if (value == SampleAdMobAppId)
			{
				Debug.LogWarning("[FalconKit] AdMob app id = Google's SAMPLE id (test builds only). Pass -admobAppId with Falcon's id before a store build.");
			}
			else
			{
				Debug.Log("[FalconKit] AdMob app id " + value);
			}
			return true;
		}

		private static readonly string[] GradleTemplates = { "mainTemplate.gradle", "gradleTemplate.properties", "settingsTemplate.gradle" };

		private static void EnsureGradleTemplates()
		{
			string source = Path.Combine(BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.Android, BuildOptions.None), "Tools", "GradleTemplates");
			string target = Path.Combine(Application.dataPath, "Plugins", "Android");
			if (!Directory.Exists(source))
			{
				Debug.LogWarning("[FalconKit] Android build support not installed - Gradle templates skipped.");
				return;
			}
			Directory.CreateDirectory(target);
			foreach (string file in GradleTemplates)
			{
				string path = Path.Combine(target, file);
				if (!File.Exists(path) && File.Exists(Path.Combine(source, file)))
				{
					File.Copy(Path.Combine(source, file), path);
					Debug.Log("[FalconKit] Gradle template Assets/Plugins/Android/" + file);
				}
			}
#if !UNITY_6000_0_OR_NEWER
			Unity2022GradleFixes(source, target);
#endif
			AssetDatabase.Refresh();
		}

#if !UNITY_6000_0_OR_NEWER
		// Unity 2022.3 (Gradle 7.5.1, AGP 7.4.2 + D8 4.0.52) vs the 2026 ad SDKs (IdleClicker 2026-11-17): D8 4.0 cannot read Kotlin 2 metadata
		// ("Error while dexing") -> newer R8 on the root buildscript classpath; androidx.browser 1.9.0 needs AGP 8.9.1 -> forced to 1.8.0;
		// the manifest Firebase Messaging generates sets label / icon that do not exist in unityLibrary.
		private static void Unity2022GradleFixes(string source, string target)
		{
			foreach (string file in new[] { "baseProjectTemplate.gradle", "launcherTemplate.gradle" })
			{
				string path = Path.Combine(target, file);
				if (!File.Exists(path) && File.Exists(Path.Combine(source, file)))
				{
					File.Copy(Path.Combine(source, file), path);
				}
			}
			string baseProject = Path.Combine(target, "baseProjectTemplate.gradle");
			string text = File.ReadAllText(baseProject);
			if (!text.Contains("com.android.tools:r8:"))
			{
				File.WriteAllText(baseProject, "buildscript {\n    repositories {\n        google()\n        mavenCentral()\n    }\n    dependencies {\n" +
											   "        // FalconKit: newer D8/R8 for Kotlin 2 metadata of the ad SDKs (AGP 7.4.2 ships D8 4.0.52)\n" +
											   "        classpath 'com.android.tools:r8:8.13.25'\n    }\n}\n\n" + text);
			}
			foreach (string file in new[] { "mainTemplate.gradle", "launcherTemplate.gradle" })
			{
				string path = Path.Combine(target, file);
				string gradle = File.ReadAllText(path);
				if (!gradle.Contains("androidx.browser:browser:1.8.0"))
				{
					File.WriteAllText(path, gradle.TrimEnd() + "\n\n// FalconKit: androidx.browser 1.9.0 needs AGP 8.9.1\nconfigurations.all {\n" +
											"    resolutionStrategy.force 'androidx.browser:browser:1.8.0'\n}\n");
				}
			}
			string manifest = Path.Combine(target, "AndroidManifest.xml");
			if (File.Exists(manifest))
			{
				string xml = File.ReadAllText(manifest);
				string cleaned = xml.Replace(" android:label=\"@string/app_name\"", "").Replace(" android:icon=\"@drawable/app_icon\"", "");
				if (cleaned != xml)
				{
					File.WriteAllText(manifest, cleaned);
				}
			}
		}
#endif

		/// <summary>EDM4U Android resolve (needs the Android build target: run with -buildTarget Android).</summary>
		private static bool ResolveAndroid()
		{
			if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
			{
				Debug.LogWarning("[FalconKit] active target is not Android - EDM4U resolve skipped (run with -buildTarget Android).");
				return true;
			}
			Type resolver = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("GooglePlayServices.PlayServicesResolver", false))
				.FirstOrDefault(t => t != null);
			MethodInfo resolve = resolver?.GetMethod("ResolveSync", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(bool) }, null);
			if (resolve == null)
			{
				Debug.LogError("[FalconKit] EDM4U (GooglePlayServices.PlayServicesResolver) not found.");
				return false;
			}
			object result = resolve.Invoke(null, new object[] { true });
			bool ok = !(result is bool success) || success;
			Debug.Log("[FalconKit] EDM4U resolve: " + (ok ? "OK" : "FAILED"));
			return ok;
		}

		internal static string GetArg(string name)
		{
			string[] args = Environment.GetCommandLineArgs();
			int i = Array.IndexOf(args, name);
			return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
		}
	}

	/// <summary>
	/// Store build switches for build scripts: real ad units, AppsFlyer debug off, Purchase Connector sandbox off, Ad Inspector / UMP debug off,
	/// ads on. <c>using (KitBuild.StoreBuildScope()) { BuildPipeline.BuildPlayer(...); }</c> - the config asset is restored afterwards.
	/// Throws when a real unit is missing (interstitial / rewarded / banner), the AdMob app id is still Google's sample or the AppsFlyer dev key is empty.
	/// </summary>
	public static class KitBuild
	{
		private sealed class Restore : IDisposable
		{
			private readonly KitConfig _config;
			private readonly string _json;

			public Restore(KitConfig config, string json)
			{
				_config = config;
				_json = json;
			}

			public void Dispose()
			{
				EditorJsonUtility.FromJsonOverwrite(_json, _config);
				EditorUtility.SetDirty(_config);
				AssetDatabase.SaveAssets();
				Debug.Log("[FalconKit] config restored after the store build.");
			}
		}

		public static IDisposable StoreBuildScope()
		{
			KitConfig config = KitSetup.EnsureConfig();
			string missing = string.Join(", ", new[]
			{
				("interstitial", config.interstitialAndroid), ("rewarded", config.rewardedAndroid), ("banner", config.bannerAndroid)
			}.Where(x => string.IsNullOrWhiteSpace(x.Item2)).Select(x => x.Item1));
			if (missing.Length > 0)
			{
				throw new InvalidOperationException("[FalconKit] store build without real AdMob units: " + missing + " (" + KitSetup.ConfigPath + ")");
			}
			string appId = KitSetup.CurrentAdMobAppId();
			if (string.IsNullOrWhiteSpace(appId) || appId == KitSetup.SampleAdMobAppId)
			{
				throw new InvalidOperationException("[FalconKit] store build with Google's SAMPLE AdMob app id - run the setup with -admobAppId <Falcon's id>.");
			}
			if (string.IsNullOrEmpty(KitSetup.CurrentAppsFlyerDevKey()))
			{
				throw new InvalidOperationException("[FalconKit] store build without an AppsFlyer dev key - run the setup with -afDevKey <key> (Falcon sheet row 5).");
			}
			string json = EditorJsonUtility.ToJson(config);
			config.useTestAdUnits = false;
			config.appsFlyerDebug = false;
			config.purchaseConnectorSandbox = false;
			config.openAdInspector = false;
			config.umpDebugAsEea = false;
			config.adsEnabled = true;
			EditorUtility.SetDirty(config);
			AssetDatabase.SaveAssets();
			Debug.Log("[FalconKit] store build: real ad units, AppsFlyer debug off, Purchase Connector live.");
			return new Restore(config, json);
		}
	}
}
