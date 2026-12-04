using System;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("FalconKit.Max")]

namespace FalconKit
{
	/// <summary>
	/// AppLovin MAX side of <see cref="KitAds"/> (mediation = <see cref="KitMediation.MaxAndAdMob"/>). Implemented by the FalconKit.Max
	/// assembly (Assets/FalconKit/Max), which compiles only when the MAX plugin com.applovin.mediation.ads >= 8.0 is in the project
	/// (install.ps1 -Max) or the define FALCONKIT_MAX is set; it registers itself in KitAds.Max at load. KitAds keeps the flow (CMP first,
	/// pacing, fullscreen state, tracking); the backend only talks to MaxSdk and reports back through the KitAds.Max* callbacks.
	/// Formats: <see cref="KitConfig.FormatInterstitial"/>, <see cref="KitConfig.FormatRewarded"/>, <see cref="KitConfig.FormatAppOpen"/>
	/// (fullscreen), banner, MREC.
	/// </summary>
	internal interface IKitMaxAds
	{
		string SdkVersion { get; }

		/// <summary>Test devices, user id, debuggers, then MaxSdk.InitializeSdk; <paramref name="done"/>(success) on the main thread.</summary>
		void Initialize(KitConfig config, string[] adUnits, Action<bool> done);

		void LoadFullscreen(string format, string unit);

		bool IsFullscreenReady(string format, string unit);

		void ShowFullscreen(string format, string unit, string placement);

		/// <summary>Creates the bottom banner on the first call (it loads + refreshes by itself), then shows it.</summary>
		void ShowBanner(string unit, string placement, bool adaptive);

		void HideBanner();

		void DestroyBanner();

		bool BannerLoaded { get; }

		float BannerHeightPixels { get; }

		/// <summary>Creates (hidden) / moves the 300x250 MREC centred on <paramref name="centerScreenPixels"/> (Unity screen pixels, origin
		/// bottom-left); shows it when <paramref name="show"/> and loaded. Returns true when it is visible.</summary>
		bool ShowMrec(string unit, string placement, Vector2 centerScreenPixels, bool show);

		bool MrecLoaded { get; }

		void HideMrec();

		void DestroyMrec();

		void OpenMediationDebugger();
	}
}
