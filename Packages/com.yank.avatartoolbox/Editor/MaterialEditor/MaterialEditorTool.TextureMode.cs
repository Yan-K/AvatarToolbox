using UnityEngine;
using UnityEditor;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace YanK
{
	public partial class MaterialEditorTool
	{
		private struct TextureUsageInfo
		{
			public Material material;
			public string propertyName;
		}

		private class TextureSlot : Slot
		{
			public Texture current;
			public Texture original;
			public List<TextureUsageInfo> usages = new List<TextureUsageInfo>();

			// Counted once the scan has filled usages.
			private int materialCount = -1;

			public override Object Current => current;
			public override Object Original => original;
			public override System.Type Kind => typeof(Texture);
			public override string Info => current != null ? $"{current.width}x{current.height}" : string.Empty;
			public override int UserCount => materialCount >= 0 ? materialCount : materialCount = usages.Select(u => u.material).Distinct().Count();
			public override string UsedBy => string.Format(L("usedByMaterials", "Used by {0} material(s)"), UserCount);
			public override int LineCount => usages.Count;
			public override Object UserAt(int line) => usages[line].material;
			public override string PropertyAt(int line) => usages[line].propertyName;
			// A clone copies the file. One inside an FBX has none of its own, and Unity can't copy it alone: its pixels are not readable.
			public override bool CanClone => current != null && AssetDatabase.IsMainAsset(current);
		}

		private readonly List<TextureSlot> textureSlots = new List<TextureSlot>();
		private Texture batchReplaceTexture;
		// Only then does the tab show a count: materials may have been replaced since.
		[System.NonSerialized] private bool texturesScanned;

		private List<TextureSlot> GetFilteredTextureSlots()
		{
			if (string.IsNullOrEmpty(textureSearchFilter))
				return textureSlots;

			string filter = textureSearchFilter.ToLowerInvariant();
			return textureSlots.Where(s =>
			{
				if (s.current == null) return false;
				if (s.current.name.ToLowerInvariant().Contains(filter)) return true;
				if (s.usages.Any(u => u.propertyName.ToLowerInvariant().Contains(filter))) return true;
				return false;
			}).ToList();
		}

		// --- Data ---

		private void ScanTextures()
		{
			// Keep checkbox / foldout state across rescans (undo, redo, include inactive...).
			var previous = new Dictionary<Texture, TextureSlot>();
			foreach (var s in textureSlots)
				if (s.original != null && !previous.ContainsKey(s.original)) previous[s.original] = s;

			textureSlots.Clear();
			texturesScanned = true;

			var materials = new List<Material>();

			if (inspectedMaterials.Count > 0)
			{
				materials.AddRange(inspectedMaterials);
			}
			else if (rootObject is GameObject go)
			{
				var seen = new HashSet<Material>();
				foreach (var renderer in go.GetComponentsInChildren<Renderer>(includeInactive))
				{
					foreach (var mat in renderer.sharedMaterials)
					{
						if (mat != null && seen.Add(mat))
							materials.Add(mat);
					}
				}
			}
			else if (rootObject is Material rootMat)
			{
				materials.Add(rootMat);
			}

			var origins = BuildTextureOriginLookup();
			// Grouped by (original, current), like material slots.
			var seenTextures = new Dictionary<(Texture, Texture), TextureSlot>();
			foreach (var material in materials)
			{
				if (material == null || material.shader == null) continue;
				var shader = material.shader;
				int propCount = shader.GetPropertyCount();
				for (int i = 0; i < propCount; i++)
				{
					if (shader.GetPropertyType(i) != ShaderPropertyType.Texture)
						continue;

					string propName = shader.GetPropertyName(i);
					var texture = material.GetTexture(propName);
					if (texture == null) continue;

					var original = GetOriginalTexture(origins, material, propName, texture);
					if (!seenTextures.TryGetValue((original, texture), out var slot))
					{
						slot = new TextureSlot { current = texture, original = original };
						if (previous.TryGetValue(original, out var prev))
						{
							slot.selected = prev.selected;
							slot.foldout = prev.foldout;
						}
						seenTextures[(original, texture)] = slot;
						textureSlots.Add(slot);
					}
					slot.usages.Add(new TextureUsageInfo { material = material, propertyName = propName });
				}
			}
		}

		// --- Operations ---

		private void ReplaceTexture(TextureSlot slot, Texture newTexture)
		{
			var oldTexture = slot.current;
			foreach (var usage in slot.usages)
			{
				if (usage.material == null) continue; // Deleted since the scan
				Undo.RecordObject(usage.material, $"Replace Texture {NameOf(oldTexture)} with {NameOf(newTexture)}");
				usage.material.SetTexture(usage.propertyName, newTexture);
				EditorUtility.SetDirty(usage.material);
			}
			slot.current = newTexture;
			RefreshUnsavedState();
			RefreshReplaced();
		}

		private void CloneTexture(TextureSlot slot)
		{
			if (!slot.CanClone) return;

			string path = AssetDatabase.GetAssetPath(slot.current);
			string newPath = GenerateClonePath(path);
			AssetDatabase.CopyAsset(path, newPath);
			AssetDatabase.SaveAssets();

			var newTexture = AssetDatabase.LoadAssetAtPath<Texture>(newPath);
			if (newTexture != null)
				ReplaceTexture(slot, newTexture);
		}

		private void ResetTexture(TextureSlot slot)
		{
			if (slot.original == null || slot.original == slot.current) return;
			ReplaceTexture(slot, slot.original);
		}

		// --- Batch Operations ---

		private void BatchReplaceSelectedTextures()
		{
			if (batchReplaceTexture == null) return;
			foreach (var slot in textureSlots.Where(s => s.selected).ToList())
				ReplaceTexture(slot, batchReplaceTexture);
		}

		private void BatchCloneSelectedTextures()
		{
			foreach (var slot in textureSlots.Where(s => s.selected).ToList())
				CloneTexture(slot);
		}

		private void BatchResetSelectedTextures()
		{
			foreach (var slot in textureSlots.Where(s => s.selected).ToList())
				ResetTexture(slot);
		}

		private void ConfirmBatchResetTextures()
		{
			var selected = textureSlots.Where(s => s.selected).ToList();
			if (selected.Count == 0) return;
			if (EditorUtility.DisplayDialog(
				L("confirmResetTitle", "Confirm Reset"),
				string.Format(L("confirmReset", "Reset {0} item(s) to original?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchResetSelectedTextures();
			}
		}

		private void ConfirmBatchCloneTextures()
		{
			var selected = textureSlots.Where(s => s.selected && s.CanClone).ToList();
			if (selected.Count == 0) return;
			if (EditorUtility.DisplayDialog(
				L("confirmCloneTitle", "Confirm Clone"),
				string.Format(L("confirmClone", "Clone {0} item(s)?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchCloneSelectedTextures();
			}
		}

		private void ConfirmBatchReplaceTextures()
		{
			var selected = textureSlots.Where(s => s.selected).ToList();
			if (selected.Count == 0) return;
			if (batchReplaceTexture == null) return;
			if (EditorUtility.DisplayDialog(
				L("confirmReplaceTitle", "Confirm Replace"),
				string.Format(L("confirmReplace", "Replace {0} item(s)?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchReplaceSelectedTextures();
			}
		}
	}
}
