using UnityEngine;
using UnityEditor;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Object = UnityEngine.Object;

namespace YanK
{
	public partial class MaterialEditorTool
	{
		private class RendererRef
		{
			public Renderer renderer;
			public int materialIndex;
		}

		private class MaterialSlot : Slot
		{
			public Material current;
			public Material original;
			// Tracks the exact (renderer, slot-index) pairs this slot was scanned from.
			// This keeps distinct slots independent even when they share the same Material asset.
			public List<RendererRef> refs = new List<RendererRef>();

			// Unique renderers for display, asked for once the scan has filled refs.
			private List<Renderer> renderers;
			private List<Renderer> Renderers => renderers ??= refs.Select(r => r.renderer).Distinct().ToList();

			public override Object Current => current;
			public override Object Original => original;
			public override System.Type Kind => typeof(Material);
			public override string Info => current != null && current.shader != null ? current.shader.name : string.Empty;
			public override int UserCount => Renderers.Count;
			public override string UsedBy => string.Format(L("usedBy", "Used by {0} renderer(s)"), UserCount);
			public override int LineCount => Renderers.Count;
			public override Object UserAt(int line) => Renderers[line];
			public override string PropertyAt(int line) => null;
		}

		private readonly List<MaterialSlot> materialSlots = new List<MaterialSlot>();
		private Material batchReplaceMaterial;
		[SerializeField] private List<Material> inspectedMaterials = new List<Material>();

		private List<MaterialSlot> GetFilteredMaterialSlots()
		{
			if (string.IsNullOrEmpty(materialSearchFilter))
				return materialSlots;

			string filter = materialSearchFilter.ToLowerInvariant();
			return materialSlots.Where(s =>
			{
				if (s.current == null) return false;
				if (s.current.name.ToLowerInvariant().Contains(filter)) return true;
				if (s.current.shader != null && s.current.shader.name.ToLowerInvariant().Contains(filter)) return true;
				return false;
			}).ToList();
		}

		// --- Data ---

		private void ScanMaterials()
		{
			// Keep checkbox / foldout state across rescans (undo, redo, include inactive...).
			var previous = new Dictionary<Material, MaterialSlot>();
			foreach (var s in materialSlots)
				if (s.original != null && !previous.ContainsKey(s.original)) previous[s.original] = s;

			materialSlots.Clear();
			texturesScanned = false;

			if (rootObject == null) return;

			if (rootObject is GameObject go)
			{
				var origins = BuildMaterialOriginLookup();
				// Grouped by (original, current) so an edited slot keeps its own original, even when its
				// current material is also used by other, unedited slots.
				var seen = new Dictionary<(Material, Material), MaterialSlot>();
				foreach (var renderer in go.GetComponentsInChildren<Renderer>(includeInactive))
				{
					var mats = renderer.sharedMaterials;
					for (int i = 0; i < mats.Length; i++)
					{
						var material = mats[i];
						if (material == null) continue;
						var original = GetOriginalMaterial(origins, renderer, i, material);
						if (!seen.TryGetValue((original, material), out var slot))
						{
							slot = new MaterialSlot { current = material, original = original };
							if (previous.TryGetValue(original, out var prev))
							{
								slot.selected = prev.selected;
								slot.foldout = prev.foldout;
							}
							seen[(original, material)] = slot;
							materialSlots.Add(slot);
						}
						slot.refs.Add(new RendererRef { renderer = renderer, materialIndex = i });
					}
				}
			}
			else if (rootObject is Material rootMat)
			{
				materialSlots.Add(new MaterialSlot { current = rootMat, original = rootMat });
			}
		}

		// --- Operations ---

		private void ReplaceMaterial(MaterialSlot slot, Material newMaterial)
		{
			var oldMaterial = slot.current;
			// Apply by exact (renderer, index) to avoid touching other slots that happen
			// to share the same material asset on the same renderer.
			foreach (var group in slot.refs.GroupBy(r => r.renderer))
			{
				var renderer = group.Key;
				if (renderer == null) continue; // Deleted since the scan
				Undo.RecordObject(renderer, $"Replace Material {NameOf(oldMaterial)} with {NameOf(newMaterial)}");
				var mats = renderer.sharedMaterials;
				foreach (var r in group)
				{
					if (r.materialIndex < mats.Length)
						mats[r.materialIndex] = newMaterial;
				}
				renderer.sharedMaterials = mats;
				EditorUtility.SetDirty(renderer);
			}
			slot.current = newMaterial;
			texturesScanned = false;
			RefreshUnsavedState();
			RefreshReplaced();
		}

		private void CloneMaterial(MaterialSlot slot)
		{
			string path = AssetDatabase.GetAssetPath(slot.current);
			if (string.IsNullOrEmpty(path)) return;

			string newPath = AssetDatabase.IsMainAsset(slot.current) ? GenerateClonePath(path) : GenerateInnerClonePath(path, slot.current.name);
			AssetDatabase.CreateAsset(new Material(slot.current), newPath);
			AssetDatabase.SaveAssets();

			var cloned = AssetDatabase.LoadAssetAtPath<Material>(newPath);
			if (cloned != null)
				ReplaceMaterial(slot, cloned);
		}

		private void ResetMaterial(MaterialSlot slot)
		{
			if (slot.original == null || slot.original == slot.current) return;
			ReplaceMaterial(slot, slot.original);
		}

		// --- Batch Operations ---

		private void BatchReplaceSelected()
		{
			if (batchReplaceMaterial == null) return;
			foreach (var slot in materialSlots.Where(s => s.selected).ToList())
				ReplaceMaterial(slot, batchReplaceMaterial);
		}

		private void BatchCloneSelected()
		{
			foreach (var slot in materialSlots.Where(s => s.selected).ToList())
				CloneMaterial(slot);
		}

		private void BatchResetSelected()
		{
			foreach (var slot in materialSlots.Where(s => s.selected).ToList())
				ResetMaterial(slot);
		}

		private void ConfirmBatchResetMaterials()
		{
			var selected = materialSlots.Where(s => s.selected).ToList();
			if (selected.Count == 0) return;
			if (EditorUtility.DisplayDialog(
				L("confirmResetTitle", "Confirm Reset"),
				string.Format(L("confirmReset", "Reset {0} item(s) to original?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchResetSelected();
			}
		}

		private void ConfirmBatchCloneMaterials()
		{
			var selected = materialSlots.Where(s => s.selected && s.CanClone).ToList();
			if (selected.Count == 0) return;
			if (EditorUtility.DisplayDialog(
				L("confirmCloneTitle", "Confirm Clone"),
				string.Format(L("confirmClone", "Clone {0} item(s)?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchCloneSelected();
			}
		}

		private void ConfirmBatchReplaceMaterials()
		{
			var selected = materialSlots.Where(s => s.selected).ToList();
			if (selected.Count == 0) return;
			if (batchReplaceMaterial == null) return;
			if (EditorUtility.DisplayDialog(
				L("confirmReplaceTitle", "Confirm Replace"),
				string.Format(L("confirmReplace", "Replace {0} item(s)?"), selected.Count),
				"OK", "Cancel"))
			{
				BatchReplaceSelected();
			}
		}

		private void InspectSelectedMaterials()
		{
			Inspect(materialSlots.Where(s => s.selected).Select(s => s.current));
		}

		private void Inspect(IEnumerable<Material> materials)
		{
			var mats = materials.Where(m => m != null).ToList();
			if (mats.Count == 0) return;
			inspectedMaterials.Clear();
			inspectedMaterials.AddRange(mats);
			textureScrollPosition = Vector2.zero;
			OpenTab(1);
		}
	}
}
