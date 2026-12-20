using UnityEngine;
using UnityEditor;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YanK
{
	public partial class MaterialEditorTool : YanKWindow
	{
		protected override string ToolTitle => "Yan-K Material Editor";
		protected override string TabIcon => "Material Icon";

		// Single source of truth for the YME include-inactive EditorPref key.
		private const string IncludeInactivePrefKey = "YME_IncludeInactive";

		// Serialized so the target survives script reloads.
		[SerializeField] private UnityEngine.Object rootObject;
		[SerializeField] private int currentTab;
		private bool includeInactive;
		[System.NonSerialized] private bool needsRescan; // Slots aren't serialized; rebuild them after a reload.

		private string materialSearchFilter = "";
		private string textureSearchFilter = "";

		[MenuItem("Tools/Yan-K/Material Editor")]
		public static void ShowWindow()
		{
			GetWindow<MaterialEditorTool>();
		}

		protected override void OnEnable()
		{
			base.OnEnable();
			minSize = new Vector2(320f, 360f);
			includeInactive = EditorPrefs.GetBool(IncludeInactivePrefKey, false);
			Undo.undoRedoPerformed += OnUndoRedoPerformed;
			needsRescan = rootObject != null;
		}

		protected override void OnDisable()
		{
			base.OnDisable();
			Undo.undoRedoPerformed -= OnUndoRedoPerformed;
			KeepScroll();
		}

		private void OnUndoRedoPerformed()
		{
			Rescan();
			RefreshUnsavedState();
		}

		// The list stays as it is until the user scans again.
		private void SetIncludeInactive(bool value)
		{
			if (includeInactive == value) return;
			includeInactive = value;
			EditorPrefs.SetBool(IncludeInactivePrefKey, value);
		}

		private void ChangeRoot(UnityEngine.Object newRoot)
		{
			if (!ConfirmUnsavedEdits()) return;

			rootObject = newRoot;
			ClearSession();
			if (rootObject != null) Rescan();
			else ClearAllData();
			RefreshUnsavedState();
		}

		private void Rescan()
		{
			ScanMaterials();
			if (currentTab == 1) ScanTextures();
			RefreshList();
		}

		// --- Session originals ---
		// What each renderer material slot and texture property held when it was first scanned for the
		// current root. They survive undo/redo, rescans and script reloads, and reset only when the root
		// changes (after the unsaved-edits prompt) or the window closes.

		[System.Serializable]
		private class MaterialOrigin
		{
			public Renderer renderer;
			public int index;
			public Material material;
		}

		[System.Serializable]
		private class TextureOrigin
		{
			public Material material;
			public string property;
			public Texture texture;
		}

		[SerializeField] private List<MaterialOrigin> materialOrigins = new List<MaterialOrigin>();
		[SerializeField] private List<TextureOrigin> textureOrigins = new List<TextureOrigin>();

		private void ClearSession()
		{
			materialOrigins.Clear();
			textureOrigins.Clear();
			inspectedMaterials.Clear();
		}

		private Dictionary<(Renderer, int), Material> BuildMaterialOriginLookup()
		{
			var lookup = new Dictionary<(Renderer, int), Material>();
			foreach (var o in materialOrigins)
				if (o.renderer != null) lookup[(o.renderer, o.index)] = o.material;
			return lookup;
		}

		// Returns the session original for a renderer slot, recording the current material on first sight.
		private Material GetOriginalMaterial(Dictionary<(Renderer, int), Material> lookup, Renderer renderer, int index, Material current)
		{
			if (lookup.TryGetValue((renderer, index), out var original))
			{
				if (original != null) return original;
				materialOrigins.RemoveAll(o => o.renderer == renderer && o.index == index); // Original asset was deleted
			}
			lookup[(renderer, index)] = current;
			materialOrigins.Add(new MaterialOrigin { renderer = renderer, index = index, material = current });
			return current;
		}

		private Dictionary<(Material, string), Texture> BuildTextureOriginLookup()
		{
			var lookup = new Dictionary<(Material, string), Texture>();
			foreach (var o in textureOrigins)
				if (o.material != null) lookup[(o.material, o.property)] = o.texture;
			return lookup;
		}

		// Returns the session original for a material texture property, recording the current texture on first sight.
		private Texture GetOriginalTexture(Dictionary<(Material, string), Texture> lookup, Material material, string property, Texture current)
		{
			if (lookup.TryGetValue((material, property), out var original))
			{
				if (original != null) return original;
				textureOrigins.RemoveAll(o => o.material == material && o.property == property); // Original asset was deleted
			}
			lookup[(material, property)] = current;
			textureOrigins.Add(new TextureOrigin { material = material, property = property, texture = current });
			return current;
		}

		protected override bool HasUnsavedEdits()
		{
			var materialsByRenderer = new Dictionary<Renderer, Material[]>();
			foreach (var o in materialOrigins)
			{
				if (o.renderer == null || o.material == null) continue;
				if (!materialsByRenderer.TryGetValue(o.renderer, out var mats))
					materialsByRenderer[o.renderer] = mats = o.renderer.sharedMaterials;
				if (o.index < mats.Length && mats[o.index] != null && mats[o.index] != o.material) return true;
			}
			foreach (var o in textureOrigins)
			{
				if (o.material == null || o.texture == null || !o.material.HasProperty(o.property)) continue;
				var texture = o.material.GetTexture(o.property);
				if (texture != null && texture != o.texture) return true;
			}
			return false;
		}

		protected override void SaveEdits()
		{
			materialOrigins.Clear();
			textureOrigins.Clear();
			Rescan(); // Records the current values as the new originals.
		}

		protected override void RevertEdits()
		{
			const string undoName = "YME: Revert to Original";
			bool any = false;

			foreach (var group in materialOrigins.Where(o => o.renderer != null && o.material != null).GroupBy(o => o.renderer))
			{
				var renderer = group.Key;
				var mats = renderer.sharedMaterials;
				bool changed = false;
				foreach (var o in group)
				{
					if (o.index >= mats.Length || mats[o.index] == null || mats[o.index] == o.material) continue;
					mats[o.index] = o.material;
					changed = true;
				}
				if (!changed) continue;
				Undo.RecordObject(renderer, undoName);
				renderer.sharedMaterials = mats;
				EditorUtility.SetDirty(renderer);
				any = true;
			}

			foreach (var o in textureOrigins)
			{
				if (o.material == null || o.texture == null || !o.material.HasProperty(o.property)) continue;
				var texture = o.material.GetTexture(o.property);
				if (texture == null || texture == o.texture) continue;
				Undo.RecordObject(o.material, undoName);
				o.material.SetTexture(o.property, o.texture);
				EditorUtility.SetDirty(o.material);
				any = true;
			}

			if (any) Undo.SetCurrentGroupName(undoName);
			Rescan();
		}

		// --- Utilities ---

		private void ClearAllData()
		{
			materialSlots.Clear();
			textureSlots.Clear();
			inspectedMaterials.Clear();
			RefreshList();
		}

		private static string GenerateClonePath(string originalPath)
		{
			string dir = Path.GetDirectoryName(originalPath);
			string baseName = Path.GetFileNameWithoutExtension(originalPath);
			string ext = Path.GetExtension(originalPath);

			// Strip existing (YMEClone N) suffix to avoid stacking
			baseName = System.Text.RegularExpressions.Regex.Replace(baseName, @"\s*\(YMEClone \d+\)$", "");

			int n = 1;
			string newPath;
			do { newPath = Path.Combine(dir, $"{baseName} (YMEClone {n++}){ext}"); }
			while (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(newPath) != null);
			return newPath;
		}

		// For a material inside another file, such as an FBX: that file's name and extension are not the material's.
		private static string GenerateInnerClonePath(string filePath, string name)
		{
			// The same characters on every system, as the project may move to another. Unity doesn't import a file that begins with a dot.
			name = System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"^\.|[\x00-\x1f/\\:*?""<>|]", "_");
			if (name.Length == 0) name = "Material";
			return AssetDatabase.GenerateUniqueAssetPath($"{Path.GetDirectoryName(filePath).Replace('\\', '/')}/{name}.mat");
		}
	}
}
