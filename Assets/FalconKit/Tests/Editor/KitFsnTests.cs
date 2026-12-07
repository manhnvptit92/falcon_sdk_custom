using Falcon.Modules.Core.ThirdParty.Mediation.Runtime;
using NUnit.Framework;
using UnityEngine;

namespace FalconKit.Tests
{
	/// <summary>KitFsn.FilterConfig: which native units FSN may load (release = Falcon's units only, never a fallback; test = Google's test unit).</summary>
	public class KitFsnTests
	{
		// Same shape as Falcon's moMulFsnAdsConfigsVer2 (IdleClicker, 2026-12), ids shortened to fake ones.
		private const string FalconJson =
			"{\"interstitial\":{\"adIds\":[\"ca-app-pub-1/111\",\"ca-app-pub-1/112\",\"ca-app-pub-1/113\"],\"adMultipliers\":[\"0\",\"1.1\",\"1.2\"],\"isEnable\":true," +
			"\"timeShowCloseButton\":4,\"delayTimeForCountdown\":1,\"nativeStyleRatio\":{\"openStore\":60,\"skip\":30,\"countdown\":10}}," +
			"\"rewarded\":{\"adIds\":[\"ca-app-pub-1/211\",\"ca-app-pub-1/212\"],\"adMultipliers\":[\"0\",\"1.1\"],\"isEnable\":true,\"nativeStyleRatio\":{\"openStore\":100}}," +
			"\"collapsible\":{\"adIds\":[\"ca-app-pub-1/311\"],\"adMultipliers\":[\"0\"],\"isEnable\":true}," +
			"\"aoa\":{\"adIds\":[\"ca-app-pub-1/411\"],\"adMultipliers\":[\"0\"],\"isEnable\":true}," +
			"\"adBreak\":{\"adIds\":[\"ca-app-pub-1/511\"],\"adMultipliers\":[\"0\"],\"isEnable\":true}}";

		private KitConfig _config;

		[SetUp]
		public void SetUp()
		{
			_config = ScriptableObject.CreateInstance<KitConfig>();
			KitConfig.OverrideForTests(_config);
		}

		[TearDown]
		public void TearDown()
		{
			KitConfig.OverrideForTests(null);
			Object.DestroyImmediate(_config);
		}

		private static FsnAdsConfigsData Parse(string json) => JsonUtility.FromJson<FsnAdsConfigsData>(json);

		[Test]
		public void Release_EmptyConfig_NoFallbackUnit()
		{
			_config.useTestAdUnits = false;
			Assert.IsNull(KitFsn.FilterConfig(null, null));
			FsnAdsConfigsData none = KitFsn.FilterConfig("{}", Parse("{}"));
			foreach (FsnAdType type in new[] { FsnAdType.Interstitial, FsnAdType.Rewarded, FsnAdType.Aoa, FsnAdType.AdBreak, FsnAdType.Collapsible })
			{
				Assert.AreEqual(0, none.GetConfig(type).BuildLadder().Count, type + " must stay empty (no fallback unit)");
			}
		}

		[Test]
		public void Release_KeepsFalconUnits_AndLadder()
		{
			_config.useTestAdUnits = false;
			FsnAdsConfigsData data = KitFsn.FilterConfig(FalconJson, Parse(FalconJson));
			CollectionAssert.AreEqual(new[] { "ca-app-pub-1/111", "ca-app-pub-1/112", "ca-app-pub-1/113" }, data.interstitial.adIds);
			Assert.AreEqual(3, data.interstitial.BuildLadder().Count);
			Assert.IsTrue(data.interstitial.BuildLadder()[0].IsDefault);
			Assert.AreEqual("ca-app-pub-1/411", data.aoa.adIds[0]);
			Assert.IsTrue(data.interstitial.isEnable && data.rewarded.isEnable && data.aoa.isEnable);
		}

		[Test]
		public void Release_NoFakeClose_NoCollapsible_AdBreakOptIn()
		{
			_config.useTestAdUnits = false;
			_config.fsnAdBreak = false;
			FsnAdsConfigsData data = KitFsn.FilterConfig(FalconJson, Parse(FalconJson));
			Assert.AreEqual(0, data.interstitial.nativeStyleRatio.skip);
			Assert.AreEqual(40, data.interstitial.nativeStyleRatio.countdown);
			Assert.AreEqual(60, data.interstitial.nativeStyleRatio.openStore);
			Assert.IsFalse(data.collapsible.isEnable);
			Assert.IsFalse(data.adBreak.isEnable);

			_config.fsnAdBreak = true;
			Assert.IsTrue(KitFsn.FilterConfig(FalconJson, Parse(FalconJson)).adBreak.isEnable);
		}

		[Test]
		public void TestBuild_SwapsEveryUnitForGoogleTestNative()
		{
			_config.useTestAdUnits = true;
			FsnAdsConfigsData data = KitFsn.FilterConfig(FalconJson, Parse(FalconJson));
			foreach (FsnAdUnitConfig unit in new[] { data.interstitial, data.rewarded, data.aoa })
			{
				CollectionAssert.AreEqual(new[] { KitFsn.TestNativeUnitAndroid }, unit.adIds);
				Assert.AreEqual(1, unit.BuildLadder().Count);
			}
		}

		[Test]
		public void TestBuild_EmptyConfig_InjectsTestConfig()
		{
			_config.useTestAdUnits = true;
			FsnAdsConfigsData data = KitFsn.FilterConfig(null, null);
			Assert.IsNotNull(data);
			foreach (FsnAdUnitConfig unit in new[] { data.interstitial, data.rewarded, data.aoa })
			{
				Assert.IsTrue(unit.isEnable);
				CollectionAssert.AreEqual(new[] { KitFsn.TestNativeUnitAndroid }, unit.adIds);
				Assert.Greater(unit.timeShowCloseButton, 0);
			}
			Assert.IsFalse(data.collapsible.isEnable);
		}
	}
}
