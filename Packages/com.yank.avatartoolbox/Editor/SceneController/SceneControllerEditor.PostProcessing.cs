using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The Scene page's block for post processing, and the profiles in the project.</summary>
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

		/// <summary>This project's record of the shipped profiles it was given.</summary>
		private const string kSeededProfiles = "YSC_SeededProfiles";

		private void ReloadProfiles() => _ppProfiles = null;

		private VisualElement BuildPostProcessing()
		{
			string title = L("scPostSection", "Post Processing");
			if (!PostProcessingReflection.IsAvailable)
				return YanKUI.Block(YanKUI.Title(title, YanKUI.Button(null, L("scInstall", "Install"), () => UnityEditor.PackageManager.Client.Add("com.unity.postprocessing"),
					L("scPpMissingHelp", "Installs com.unity.postprocessing."))));

			var ping = YanKUI.Flat("target", () => EditorGUIUtility.PingObject(sc.postProcessingProfile), L("scPing", "Ping"));
			// No ping when another one is picked: that must not take the Project window away from the user.
			var profiles = new ScenePresetLine(
				under => YanKSearchableDropdown.Show(under, ProfileItems(), picked => PickProfile((ScriptableObject)picked)),
				() => NextDefaultProfileName("NewProfile"), AddBlankProfile, RemoveProfile, ping);
			profiles.AddToClassList("ysc-above");
			Follow(() => (profile: sc.postProcessingProfile, there: sc.postProcessingProfile != null), now =>
			{
				profiles.Set(now.there ? now.profile.name : L("scPickPreset", "— Pick preset —"), now.there && IsUserProfile(now.profile));
				ping.SetEnabled(now.there);
			});

			return Section("Toggle Post Processing", title, () => sc.postProcessingEnabled, on =>
			{
				sc.postProcessingEnabled = on;
				if (on)
				{
					if (sc.postProcessingProfile == null && PpProfiles.Count > 0)
						sc.postProcessingProfile = PpProfiles[0];
					SceneControllerRig.EnsurePostProcessVolume(sc);
				}
				else SceneControllerRig.SetPostProcessVolumeActive(sc, false);
			}, profiles);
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

		private static bool IsUserProfile(ScriptableObject profile) =>
			AssetDatabase.GetAssetPath(profile).StartsWith(SceneControllerConstants.ProfileFolder + "/", StringComparison.Ordinal);

		private void RemoveProfile()
		{
			if (sc == null || sc.postProcessingProfile == null) return;
			string path = AssetDatabase.GetAssetPath(sc.postProcessingProfile);
			if (string.IsNullOrEmpty(path) || !EditorUtility.DisplayDialog(
				L("scPpRemoveTitle", "Remove Profile"),
				string.Format(L("scPpRemoveMsg", "The file is deleted and Undo can't bring it back:\n{0}"), path),
				L("scRemove", "Remove"), L("scCancel", "Cancel"))) return;

			// A project from before the record has none yet: this one must be in it when it goes.
			SeedUserProfilesFromPackage();
			AssetDatabase.DeleteAsset(path);
			AssetDatabase.Refresh();
			ReloadProfiles();
			// Without undo: it would bring back a profile that is gone.
			sc.postProcessingProfile = _profileBefore != null ? _profileBefore : PpProfiles.Count > 0 ? PpProfiles[0] : null;
			if (sc.postProcessingEnabled) SceneControllerRig.EnsurePostProcessVolume(sc);
			EditorUtility.SetDirty(sc);
			Refresh();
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
