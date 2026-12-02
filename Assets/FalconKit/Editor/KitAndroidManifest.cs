using System.IO;
using UnityEditor.Android;
using UnityEngine;

namespace FalconKit.EditorTools
{
	/// <summary>
	/// "CMP first": the native Firebase SDK starts through its ContentProvider before any Unity code and would log Analytics (first_open,
	/// session_start ...) and fetch the Messaging token at once. Both are switched off in the unityLibrary manifest; KitFirebase turns them on
	/// (SetAnalyticsCollectionEnabled(true), TokenRegistrationOnInitEnabled = true) after the consent answer.
	/// Check a build: aapt2 dump xmltree --file AndroidManifest.xml base.apk | grep firebase_.
	/// </summary>
	public class KitAndroidManifest : IPostGenerateGradleAndroidProject
	{
		private static readonly (string name, string value)[] MetaData =
		{
			("firebase_analytics_collection_enabled", "false"),
			("firebase_messaging_auto_init_enabled", "false"),
		};

		public int callbackOrder => 1001;

		public void OnPostGenerateGradleAndroidProject(string unityLibraryPath)
		{
			string path = Path.Combine(unityLibraryPath, "src", "main", "AndroidManifest.xml");
			if (!File.Exists(path))
			{
				Debug.LogWarning("[FalconKit] unityLibrary manifest not found: " + path);
				return;
			}
			string text = File.ReadAllText(path);
			int application = text.IndexOf("<application", System.StringComparison.Ordinal);
			if (application < 0)
			{
				return;
			}
			int tagEnd = text.IndexOf('>', application);
			if (tagEnd < 0)
			{
				return;
			}
			if (text[tagEnd - 1] == '/')
			{
				text = text.Remove(tagEnd - 1, 1).Insert(tagEnd - 1, "></application");
				tagEnd = text.IndexOf('>', application);
			}
			string insert = "";
			foreach ((string name, string value) in MetaData)
			{
				if (!text.Contains($"android:name=\"{name}\""))
				{
					insert += $"\n    <meta-data android:name=\"{name}\" android:value=\"{value}\" />";
				}
			}
			if (insert.Length == 0)
			{
				return;
			}
			File.WriteAllText(path, text.Insert(tagEnd + 1, insert));
			Debug.Log("[FalconKit] Firebase Analytics / Messaging auto collection off until the CMP.");
		}
	}
}
