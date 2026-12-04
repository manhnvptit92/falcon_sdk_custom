using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace FalconKit.EditorTools
{
	/// <summary>
	/// Ads are TEST by default (Google's sample AdMob app id + test units, useTestAdUnits on) so a freshly installed game shows test ads at
	/// once. Every Android build logs which ads it carries; an AAB (= store upload) that would still carry test ads fails here, so swapping
	/// in Falcon's ids is never forgotten. Store build = real ids (KitSetup -admobAppId / -interstitial …) + KitBuild.StoreBuildScope().
	/// Deliberate test-ads AAB (internal track only): environment variable FALCONKIT_ALLOW_TEST_ADS=1.
	/// </summary>
	internal sealed class KitBuildGuard : IPreprocessBuildWithReport
	{
		public int callbackOrder => -100;

		public void OnPreprocessBuild(BuildReport report)
		{
			if (report.summary.platform != BuildTarget.Android)
			{
				return;
			}
			KitConfig config = AssetDatabase.LoadAssetAtPath<KitConfig>(KitSetup.ConfigPath);
			string appId = KitSetup.CurrentAdMobAppId();
			bool sampleApp = string.IsNullOrWhiteSpace(appId) || appId == KitSetup.SampleAdMobAppId;
			bool adsOn = config == null || config.adsEnabled;
			bool testUnits = config == null || config.useTestAdUnits;
			string mediation = config == null ? "AdMob" : !config.MaxSelected ? "AdMob" :
				$"MaxAndAdMob ({(KitSetup.KitMaxCompiled ? "MAX " + (config.MaxActiveInThisBuild ? config.ActiveMaxUnits.Length + " units" : "unused in this test build") : "MAX PLUGIN MISSING")})";
			Debug.Log($"[FalconKit] build: {(!adsOn ? "ads OFF" : testUnits ? "Google TEST ad units" : "REAL ad units")}, " +
					  $"AdMob app id {(sampleApp ? "Google SAMPLE" : appId)}, mediation {mediation}");

			bool aab = EditorUserBuildSettings.buildAppBundle ||
					   (report.summary.outputPath ?? "").EndsWith(".aab", StringComparison.OrdinalIgnoreCase);
			if (aab && adsOn && (testUnits || sampleApp) && Environment.GetEnvironmentVariable("FALCONKIT_ALLOW_TEST_ADS") != "1")
			{
				throw new BuildFailedException("[FalconKit] AAB with Google TEST ads (" + (sampleApp ? "sample AdMob app id" : "test ad units") +
											   "). Put Falcon's ids in (KitSetup -admobAppId … -interstitial … -rewarded … -banner … -appOpen … -mrec …) " +
											   "and build inside KitBuild.StoreBuildScope(). Deliberate test-ads AAB: env FALCONKIT_ALLOW_TEST_ADS=1.");
			}
		}
	}
}
