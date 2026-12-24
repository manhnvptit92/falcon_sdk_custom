using Falcon.Modules.Core.ThirdParty.Mediation.Runtime;
using NUnit.Framework;
using UnityEngine;

namespace FalconKit.Tests
{
	/// <summary>KitFsn: Falcon's FSN code and config are used as shipped (never changed, no fallback unit); test builds never start FSN.</summary>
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
		public void EmptyOrBrokenConfig_NoFallbackUnit()
		{
			Assert.IsNull(KitFsn.ParseConfig(null));
			Assert.IsNull(KitFsn.ParseConfig(""));
			Assert.IsNull(KitFsn.ParseConfig("not json"));
			Assert.IsFalse(KitFsn.HasAnyUnit(null));
			Assert.IsFalse(KitFsn.HasAnyUnit(KitFsn.ParseConfig("{}")), "no units from Falcon must stay no units");
			Assert.IsTrue(KitFsn.HasAnyUnit(KitFsn.ParseConfig(FalconJson)));
		}

		[Test]
		public void FalconConfig_IsNotChanged()
		{
			FsnAdsConfigsData data = KitFsn.ParseConfig(FalconJson);
			Assert.AreEqual(JsonUtility.ToJson(Parse(FalconJson)), JsonUtility.ToJson(data));
			CollectionAssert.AreEqual(new[] { "ca-app-pub-1/111", "ca-app-pub-1/112", "ca-app-pub-1/113" }, data.interstitial.adIds);
			Assert.AreEqual(3, data.interstitial.BuildLadder().Count);
			Assert.IsTrue(data.interstitial.BuildLadder()[0].IsDefault);
			Assert.AreEqual(30, data.interstitial.nativeStyleRatio.skip);
			Assert.AreEqual(10, data.interstitial.nativeStyleRatio.countdown);
			Assert.AreEqual(60, data.interstitial.nativeStyleRatio.openStore);
			Assert.IsTrue(data.collapsible.isEnable && data.adBreak.isEnable);
		}

		[Test]
		public void FalconFsnCode_HasNoKitHook()
		{
			Assert.IsNull(typeof(FsnAdManager).GetField("ConfigFilter"), "FsnAdManager.cs must be Falcon's original file");
		}

		[Test]
		public void TestBuild_NeverStartsFsn()
		{
			_config.fsnEnabled = true;
			_config.useTestAdUnits = true;
			Assert.IsFalse(KitFsn.AllowedBy(_config), "a test build would request Falcon's real units");
			_config.useTestAdUnits = false;
			Assert.IsTrue(KitFsn.AllowedBy(_config));
			_config.fsnEnabled = false;
			Assert.IsFalse(KitFsn.AllowedBy(_config));
		}
	}
}
