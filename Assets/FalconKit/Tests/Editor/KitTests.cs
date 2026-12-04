using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;

namespace FalconKit.Tests
{
	/// <summary>FalconKit pure-logic checks (EditMode, no device): consent mapping, names, remote config ranges, receipts, number format.</summary>
	public class KitTests
	{
		[Test]
		public void Tcf_OutsideGdpr_AllGranted()
		{
			ConsentSignals s = KitConsent.FromTcf(0, "");
			Assert.IsTrue(s.AdStorage && s.AnalyticsStorage && s.AdUserData && s.AdPersonalization && !s.GdprApplies);
		}

		[Test]
		public void Tcf_Gdpr_MapsPurposes()
		{
			ConsentSignals none = KitConsent.FromTcf(1, "0000000000");
			Assert.IsFalse(none.AdStorage || none.AdUserData || none.AdPersonalization);
			ConsentSignals p1 = KitConsent.FromTcf(1, "1000000000");
			Assert.IsTrue(p1.AdStorage && p1.AnalyticsStorage);
			Assert.IsFalse(p1.AdUserData);
			ConsentSignals all = KitConsent.FromTcf(1, "1111111111");
			Assert.IsTrue(all.AdUserData && all.AdPersonalization);
		}

		[Test]
		public void Names_AreFirebaseSafe()
		{
			Assert.AreEqual("ad_interstitial_popup_shop", Track.CleanName("ad_interstitial_popup shop"));
			Assert.AreEqual("impression_Popup_X2_Coins", Track.CleanName("impression_Popup X2-Coins"));
			Assert.AreEqual("lucky_spin_popup", Track.Snake("LuckySpinPopup"));
			Assert.IsTrue(Track.CleanName("1abc").StartsWith("e_"));
			Assert.LessOrEqual(Track.CleanName(new string('a', 80)).Length, 40);
		}

		[Test]
		public void ConversionNames_ValidAndUnique()
		{
			List<string> names = KitConversions.DocumentNames.Select(KitConversions.FirebaseName).ToList();
			Regex valid = new Regex("^[A-Za-z][A-Za-z0-9_]{0,39}$");
			foreach (string n in names)
			{
				Assert.IsTrue(valid.IsMatch(n), n);
			}
			// "LTV D1 > 0.1" and "LTV D1 > 0.10" are two rows of the sheet with the same value -> they map to different names
			Assert.AreEqual("LTV_D1_0_05", KitConversions.FirebaseName("LTV D1 > $0.05"));
			Assert.AreEqual("IAP_D1_1_5", KitConversions.FirebaseName("IAP D1 > 1.5"));
			Assert.AreEqual("Leve_Lose_20", KitConversions.FirebaseName("Leve_Lose_20"));
			Assert.AreEqual(names.Count, names.Distinct().Count());
		}

		[Test]
		public void RemoteConfigRanges()
		{
			Assert.AreEqual(60, KitRemoteConfig.ParseRange("60", 3, "time"));
			Assert.AreEqual(45, KitRemoteConfig.ParseRange("{\"level_start\":0,\"level_end\":10,\"time\":45}", 3, "time"));
			Assert.IsNull(KitRemoteConfig.ParseRange("{\"level_start\":0,\"level_end\":10,\"time\":45}", 11, "time"));
			Assert.AreEqual(30, KitRemoteConfig.ParseRange("[{\"level_start\":0,\"level_end\":10,\"space\":2},{\"level_start\":11,\"level_end\":99,\"space\":30}]", 20, "space"));
			Assert.AreEqual(60, KitRemoteConfig.ParseRange("level: 0-10 / time: 60;", 5, "time"));
			Assert.IsNull(KitRemoteConfig.ParseRange("", 5, "time"));
		}

		[Test]
		public void RemoteConfigTypedReads()
		{
			KitRemoteConfig.SetForTests(new Dictionary<string, object>
			{
				{ KitRemoteConfig.InterAdShowAtLevel, 5L }, { KitRemoteConfig.AdaptiveBannerEnable, "false" }, { "custom", "\"hello\"" }
			});
			try
			{
				Assert.AreEqual(5, KitRemoteConfig.GetLong(KitRemoteConfig.InterAdShowAtLevel, 0));
				Assert.IsFalse(KitRemoteConfig.GetBool(KitRemoteConfig.AdaptiveBannerEnable, true));
				Assert.AreEqual("hello", KitRemoteConfig.GetString("custom"));
				Assert.IsTrue(KitRemoteConfig.GetBool(KitRemoteConfig.NoInternetPopupEnable, true));
			}
			finally
			{
				KitRemoteConfig.SetForTests(null);
			}
		}

		[Test]
		public void Receipt_OrderIdAndToken()
		{
			const string receipt = "{\"Store\":\"GooglePlay\",\"TransactionID\":\"tok123\",\"Payload\":\"{\\\"json\\\":\\\"{\\\\\\\"orderId\\\\\\\":" +
								   "\\\\\\\"GPA.3312-1234-5678-90123\\\\\\\",\\\\\\\"purchaseToken\\\\\\\":\\\\\\\"abcDEF.ghi-123\\\\\\\"}\\\"}\"}";
			Assert.AreEqual("GPA.3312-1234-5678-90123", Track.GooglePlayOrderId(receipt));
			Assert.AreEqual("abcDEF.ghi-123", Track.GooglePlayPurchaseToken(receipt));
			Assert.IsNull(Track.GooglePlayOrderId("{}"));
		}

		[Test]
		public void Numbers_UseDot_InAnyCulture()
		{
			CultureInfo old = Thread.CurrentThread.CurrentCulture;
			try
			{
				Thread.CurrentThread.CurrentCulture = new CultureInfo("vi-VN");
				Assert.AreEqual("0.0125", Kit.Num(0.0125));
				Assert.AreEqual("3.15", Kit.Num(3.15m));
			}
			finally
			{
				Thread.CurrentThread.CurrentCulture = old;
			}
		}

		[Test]
		public void PayingType_Steps()
		{
			Assert.AreEqual(0, Track.PayingType(1.99f));
			Assert.AreEqual(2, Track.PayingType(2f));
			Assert.AreEqual(20, Track.PayingType(49.9f));
			Assert.AreEqual(50, Track.PayingType(120f));
		}

		private static KitConfig MaxConfig(bool testUnits, params string[] testDevices)
		{
			KitConfig c = UnityEngine.ScriptableObject.CreateInstance<KitConfig>();
			c.mediation = KitMediation.MaxAndAdMob;
			c.useTestAdUnits = testUnits;
			c.maxTestDeviceAdvertisingIds = testDevices;
			c.maxInterstitialAndroid = "0123456789abcdef";
			c.maxRewardedAndroid = " fedcba9876543210 ";
			c.maxBannerAndroid = "";
			return c;
		}

		[Test]
		public void Mediation_AdMob_NeverMax()
		{
			KitConfig c = MaxConfig(false);
			c.mediation = KitMediation.AdMob;
			Assert.IsFalse(c.MaxActiveInThisBuild);
			Assert.IsNull(c.MaxUnit(KitConfig.FormatInterstitial));
			Assert.AreEqual(0, c.ActiveMaxUnits.Length);
		}

		[Test]
		public void Mediation_Max_TestBuildWithoutTestDevices_ShowsGoogleTestAds()
		{
			KitConfig c = MaxConfig(true, "", "  ");
			Assert.IsFalse(c.HasMaxTestDevices);
			Assert.IsFalse(c.MaxActiveInThisBuild);
			Assert.IsNull(c.MaxUnit(KitConfig.FormatInterstitial));
			Assert.AreEqual(KitConfig.TestInterstitial, c.InterstitialUnit);
		}

		[Test]
		public void Mediation_Max_TestBuildWithTestDevices_UsesMax()
		{
			KitConfig c = MaxConfig(true, " 38400000-8cf0-11bd-b23e-10b96e40000d ");
			CollectionAssert.AreEqual(new[] { "38400000-8cf0-11bd-b23e-10b96e40000d" }, c.MaxTestDevices);
			Assert.AreEqual("0123456789abcdef", c.MaxUnit(KitConfig.FormatInterstitial));
			Assert.AreEqual("fedcba9876543210", c.MaxUnit(KitConfig.FormatRewarded));
		}

		[Test]
		public void Mediation_Max_StoreBuild_MaxUnitsElseAdMob()
		{
			KitConfig c = MaxConfig(false);
			c.bannerAndroid = "ca-app-pub-1/2";
			Assert.AreEqual("0123456789abcdef", c.MaxUnit(KitConfig.FormatInterstitial));
			Assert.IsNull(c.MaxUnit(KitConfig.FormatBanner), "empty MAX banner unit = AdMob banner");
			Assert.IsNull(c.MaxUnit(KitConfig.FormatAppOpen));
			CollectionAssert.AreEquivalent(new[] { "0123456789abcdef", "fedcba9876543210" }, c.ActiveMaxUnits);
			Assert.AreEqual("ca-app-pub-1/2", c.CollapsibleBannerUnit, "the collapsible banner stays on AdMob");
		}

		[Test]
		public void Mediation_MaxBackend_RegisteredExactlyWhenThePluginIsInstalled()
		{
			bool plugin = System.Type.GetType("MaxSdk, MaxSdk.Scripts") != null;
			Assert.AreEqual(plugin, KitAds.MaxAvailable, plugin ? "MAX installed but FalconKit.Max not registered" : "no MAX plugin but a backend");
		}
	}
}
