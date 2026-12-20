using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The last block of the Scene part, post processing, and the profiles in the project.</summary>
	public partial class SceneControllerEditor
	{
		/// <summary>
		/// The profiles in the user's folder; null = to be loaded again. Loading may copy the shipped ones there, so only what the
		/// user does asks for them, never what shows something.
		/// </summary>
		[NonSerialized] private List<ScriptableObject> _ppProfiles;
		private List<ScriptableObject> PpProfiles => _ppProfiles ??= LoadProfiles();

		/// <summary>The one in use before the last was picked: back to it when that is removed.</summary>
		[NonSerialized] private ScriptableObject _profileBefore;

		/// <summary>Answers in place of the user before profiles are deleted, for tests: an open dialog stops the whole editor.</summary>
		internal static Func<string, bool> ProfilesAsker = null;

		/// <summary>This project's record of the shipped profiles it was given.</summary>
		private const string kSeededProfiles = "YSC_SeededProfiles";

		private void ReloadProfiles() => _ppProfiles = null;

		private VisualElement BuildPostProcessing()
		{
			var title = YanKUI.Title(L("scPostSection", "Post Processing"));
			if (!PostProcessingReflection.IsAvailable)
				return YanKUI.Block(title,
					Note(L("scPpMissingHelp", "Post Processing package is not installed. Click below to install com.unity.postprocessing."), "warning"),
					YanKUI.Button(null, L("scInstallPp", "Install Post Processing"), () => UnityEditor.PackageManager.Client.Add("com.unity.postprocessing")));

			var ping = YanKUI.Button(null, L("scPing", "Ping"), () => EditorGUIUtility.PingObject(sc.postProcessingProfile));
			ScenePresetLine profiles = null;
			// No ping when another one is picked: that must not take the Project window away from the user.
			profiles = new ScenePresetLine(L("scProfile", "Profile"),
				under => YanKSearchableDropdown.Show(under, ProfileItems(), picked => PickProfile((ScriptableObject)picked)),
				() => profiles.OpenName(NextDefaultProfileName("NewProfile")),
				() => PpProfiles.FindAll(p => p != null).ConvertAll(p => new SceneRemovable(p, p.name)), L("scPpNoProfiles", "No profiles to remove."), RemoveProfiles, ping);
			profiles.Saved += AddBlankProfile;
			Follow(() => (profile: sc.postProcessingProfile, there: sc.postProcessingProfile != null), now =>
			{
				profiles.Set(now.there ? now.profile.name : L("scPickPreset", "— Pick preset —"));
				ping.SetEnabled(now.there);
			});
			_shows.Add(profiles.RefreshRemovable);
			Follow(() => sc.postProcessingEnabled, profiles.SetEnabled);

			var enable = Tick("Toggle Post Processing", L("scPpEnable", "Enable Post Processing"), () => sc.postProcessingEnabled, on =>
			{
				sc.postProcessingEnabled = on;
				if (on)
				{
					if (sc.postProcessingProfile == null && PpProfiles.Count > 0)
						sc.postProcessingProfile = PpProfiles[0];
					SceneControllerRig.EnsurePostProcessVolume(sc);
				}
				else SceneControllerRig.SetPostProcessVolumeActive(sc, false);
			});
			return YanKUI.Block(title, enable, profiles);
		}

		private List<YanKSearchableDropdown.Item> ProfileItems()
		{
			ReloadProfiles();
			return PpProfiles.ConvertAll(p => new YanKSearchableDropdown.Item { label = p.name, payload = p });
		}

		private void PickProfile(ScriptableObject profile) => Change("Change PP Profile", () =>
		{
			if (profile != sc.postProcessingProfile) _profileBefore = sc.postProcessingProfile;
			sc.postProcessingProfile = profile;
			// Rebuild / reassign the volume through the rig helper so the profile
			// is guaranteed to be applied to the live component.
			SceneControllerRig.EnsurePostProcessVolume(sc);
		});

		/// <summary>Deletes the files of the profiles, once the user has seen which ones. False when they said no.</summary>
		private bool RemoveProfiles(List<object> picked)
		{
			var profiles = picked.ConvertAll(p => (ScriptableObject)p).FindAll(p => p != null);
			var paths = profiles.ConvertAll(AssetDatabase.GetAssetPath).FindAll(p => !string.IsNullOrEmpty(p));
			if (sc == null || paths.Count == 0) return false;
			string question = string.Format(L("scPpRemoveMsg", "Files that will be deleted (Undo can't bring them back):\n{0}"), string.Join("\n", paths));
			bool sure = ProfilesAsker != null ? ProfilesAsker(question) :
				EditorUtility.DisplayDialog(L("scPpRemoveTitle", "Remove Profile"), question, L("scRemove", "Remove"), L("scCancel", "Cancel"));
			if (!sure) return false;

			bool inUse = sc.postProcessingProfile != null && profiles.Contains(sc.postProcessingProfile);
			// A project from before the record has none yet: these must be in it when they go.
			SeedUserProfilesFromPackage();
			foreach (string path in paths) AssetDatabase.DeleteAsset(path);
			AssetDatabase.Refresh();
			ReloadProfiles();
			if (inUse)
			{
				// Without undo: it would bring back a profile that is gone.
				sc.postProcessingProfile = _profileBefore != null ? _profileBefore : PpProfiles.Count > 0 ? PpProfiles[0] : null;
				if (sc.postProcessingEnabled) SceneControllerRig.EnsurePostProcessVolume(sc);
				EditorUtility.SetDirty(sc);
			}
			Refresh();
			return true;
		}

		// ── The profiles' files ──

		private static List<ScriptableObject> LoadProfiles()
		{
			var result = new List<ScriptableObject>();
			if (!PostProcessingReflection.IsAvailable) return result;

			EnsureUserProfileFolder();
			SeedUserProfilesFromPackage();

			var folder = SceneControllerConstants.ProfileFolder;
			var guids = AssetDatabase.FindAssets(
				"t:" + PostProcessingReflection.ProfileType.Name, new[] { folder });
			foreach (var g in guids)
			{
				var path = AssetDatabase.GUIDToAssetPath(g);
				var so = AssetDatabase.LoadAssetAtPath(path, PostProcessingReflection.ProfileType) as ScriptableObject;
				if (so != null) result.Add(so);
			}
			result.Sort((a, b) => string.Compare(a.name, b.name, System.StringComparison.OrdinalIgnoreCase));
			return result;
		}

		/// <summary>
		/// Creates the user-editable profiles folder (default <c>Assets/YanK/PostProcessingProfiles</c>)
		/// when missing — including any parent folders. Honours the EditorPrefs override.
		/// </summary>
		private static void EnsureUserProfileFolder()
		{
			var folder = SceneControllerConstants.ProfileFolder;
			if (AssetDatabase.IsValidFolder(folder)) return;
			// A new folder gets all the shipped profiles again.
			EditorUserSettings.SetConfigValue(kSeededProfiles, string.Empty);

			// Walk the path and create any missing segments via AssetDatabase so the
			// folder shows up correctly with .meta files.
			var parts = folder.Split('/');
			string acc = parts[0]; // "Assets"
			for (int i = 1; i < parts.Length; i++)
			{
				string next = acc + "/" + parts[i];
				if (!AssetDatabase.IsValidFolder(next))
					AssetDatabase.CreateFolder(acc, parts[i]);
				acc = next;
			}
			AssetDatabase.Refresh();
		}

		/// <summary>
		/// Copies the package-shipped seed profiles into the user folder, each one once,
		/// so they survive package updates. Existing files (matched by filename) are
		/// preserved — we never overwrite the user's customised assets.
		/// </summary>
		private static void SeedUserProfilesFromPackage()
		{
			var seedFolder = SceneControllerConstants.ProfileSeedFolder;
			var userFolder = SceneControllerConstants.ProfileFolder;
			if (!AssetDatabase.IsValidFolder(seedFolder)) return;
			if (!AssetDatabase.IsValidFolder(userFolder)) return;

			var seedGuids = AssetDatabase.FindAssets(
				"t:" + PostProcessingReflection.ProfileType.Name, new[] { seedFolder });
			bool didCopy = false;
			string before = EditorUserSettings.GetConfigValue(kSeededProfiles) ?? string.Empty;
			string after = SeedOnce(Array.ConvertAll(seedGuids, AssetDatabase.GUIDToAssetPath), before, srcPath =>
			{
				var dstPath = userFolder + "/" + Path.GetFileName(srcPath);
				if (File.Exists(dstPath)) return true; // never overwrite user changes
				if (!AssetDatabase.CopyAsset(srcPath, dstPath)) return false;
				return didCopy = true;
			});
			if (after != before) EditorUserSettings.SetConfigValue(kSeededProfiles, after);
			if (didCopy)
			{
				AssetDatabase.SaveAssets();
				AssetDatabase.Refresh();
			}
		}

		/// <summary>
		/// Copies what is not in the record and returns the new record: file names with a slash between them. One that is in it but
		/// no longer in the folder was removed by the user.
		/// </summary>
		private static string SeedOnce(string[] shipped, string record, Func<string, bool> copy)
		{
			var seeded = new List<string>(record.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries));
			foreach (string path in shipped)
			{
				string name = Path.GetFileName(path);
				if (!seeded.Contains(name) && copy(path)) seeded.Add(name);
			}
			return string.Join("/", seeded);
		}

		private string MakeUniqueProfileName(string requested)
		{
			if (string.IsNullOrWhiteSpace(requested)) requested = "Profile";
			var profiles = PpProfiles;
			bool Exists(string n) => profiles.Exists(p => p != null && p.name == n);
			if (!Exists(requested)) return requested;
			int i = 1;
			while (Exists(requested + i)) i++;
			return requested + i;
		}

		/// <summary>Auto-numbered default name for the Add text field ("NewProfile1", "NewProfile2" …).</summary>
		private string NextDefaultProfileName(string baseName)
		{
			if (string.IsNullOrWhiteSpace(baseName)) baseName = "NewProfile";
			var profiles = PpProfiles;
			bool Exists(string n) => profiles.Exists(p => p != null && p.name == n);
			int i = 1;
			while (Exists(baseName + i)) i++;
			return baseName + i;
		}

		private void AddBlankProfile(string requested)
		{
			if (!PostProcessingReflection.IsAvailable) return;
			EnsureUserProfileFolder();

			// Auto-rename on duplicate unless user typed an EXACT existing name (overwrite case).
			var profiles = PpProfiles;
			bool overwrite = profiles.Exists(p => p != null && p.name == requested);
			string finalName = overwrite ? requested : MakeUniqueProfileName(requested);

			string path = overwrite
				? AssetDatabase.GetAssetPath(profiles.Find(p => p.name == finalName))
				: AssetDatabase.GenerateUniqueAssetPath($"{SceneControllerConstants.ProfileFolder}/{finalName}.asset");

			if (!overwrite || string.IsNullOrEmpty(path))
			{
				var asset = ScriptableObject.CreateInstance(PostProcessingReflection.ProfileType);
				asset.name = finalName;
				AssetDatabase.CreateAsset(asset, path);
				AssetDatabase.SaveAssets();
				AssetDatabase.Refresh();
			}
			ReloadProfiles();

			var created = AssetDatabase.LoadAssetAtPath(path, PostProcessingReflection.ProfileType) as ScriptableObject;
			if (created != null)
			{
				Change("Add PP Profile", () =>
				{
					sc.postProcessingProfile = created;
					if (sc.postProcessingEnabled)
						SceneControllerRig.EnsurePostProcessVolume(sc);
				});
			}
		}
	}
}
