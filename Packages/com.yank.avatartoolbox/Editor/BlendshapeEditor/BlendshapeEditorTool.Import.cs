using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor;
using UnityEngine.SceneManagement;
using System.Collections.Generic;

namespace YanK
{
	public partial class BlendshapeEditorTool
	{
		// Parsed curves from the importClip, keyed by blendshape name.
		private readonly Dictionary<string, AnimationCurve> importCurves = new Dictionary<string, AnimationCurve>();
		private readonly Dictionary<string, RemapEntry> remapByName = new Dictionary<string, RemapEntry>();
		// The clip the curves and remaps were read from, for the mesh there is; a mismatch reads them again.
		[NonSerialized] private AnimationClip readClip;

		[NonSerialized] private YanKField clipField;
		[NonSerialized] private Button previewButton;
		[NonSerialized] private YanKChoice importModes;
		[NonSerialized] private VisualElement timeLine;
		[NonSerialized] private YanKSlider timeSlider;
		[NonSerialized] private float timeLength;

		// --- Layout ---

		private VisualElement BuildImport()
		{
			string clip = L("bseImportClip", "Animation Clip");
			clipField = new YanKField(typeof(AnimationClip), false, clip, picked => ChangeClip(picked as AnimationClip)) { tooltip = clip };
			previewButton = YanKUI.Button(null, L("bsePreview", "Preview"), () =>
			{
				importPreview = !importPreview;
				EditorPrefs.SetBool(ImportPreviewPrefKey, importPreview);
				SyncImport();
				RefreshAll();
			}, L("bsePreviewTip", "Shows the clip on the avatar right away. Off, nothing changes before Apply."));

			string[] names =
			{
				L("bseImportOverlay", "Overlay"),
				L("bseImportResetZero", "Reset Zero"),
				L("bseImportResetDefault", "Reset Default"),
				L("bseCustomMode", "Custom"),
			};
			importModes = new YanKChoice(names);
			FitTexts(importModes);
			for (int i = 0; i < names.Length; i++) importModes.At(i).tooltip = names[i] + "\n" + GetImportModeDescription((ImportMode)i);
			importModes.Picked += index =>
			{
				importMode = (ImportMode)index;
				if (importMode == ImportMode.Custom) importView = ListKind.Curves;
				ApplyPreview();
				RefreshImport();
				RefreshLists();
			};

			timeLine = YanKUI.Line();
			timeSlider = null;
			cancelButton = YanKUI.Button(null, L("bseCancelPreview", "Cancel"), () => ChangeClip(null));
			applyButton = YanKUI.Primary(null, L("bseApply", "Apply"), CommitImport);
			return YanKUI.Box("bse-import", YanKUI.Line(clipField, previewButton), YanKUI.Line(importModes), timeLine, YanKUI.Line(cancelButton, YanKUI.Space(), applyButton));
		}

		private void RefreshImport()
		{
			clipField.SetValueWithoutNotify(importClip != null ? importClip : null);
			YanKUI.SetOn(previewButton, importPreview);
			importModes.Set((int)importMode);

			// The slider writes seconds, so a clip of another length needs another one.
			bool scrubs = importClip != null && importClipHasMultipleKeyframes && importClip.length > 0f;
			YanKUI.Show(timeLine, scrubs);
			if (!scrubs) return;
			if (timeSlider == null || timeLength != importClip.length)
			{
				timeLength = importClip.length;
				timeSlider = new YanKSlider(null, 0f, 1f, 0f, 2, "s", timeLength) { tooltip = string.Format("{0}: 0 – {1:0.00}s", L("bseNormalizedTime", "Time"), timeLength) };
				timeSlider.AddToClassList("yk-grow");
				timeSlider.Changed += SetImportTime;
				timeSlider.Cancelled += SetImportTime;
				timeLine.Clear();
				timeLine.Add(timeSlider);
			}
			timeSlider.Set(importNormalizedTime);
		}

		private void SetImportTime(float time)
		{
			importNormalizedTime = time;
			if (inPreview) ApplyPreview();
			else RefreshValues();
		}

		private string GetImportModeDescription(ImportMode m)
		{
			switch (m)
			{
				case ImportMode.Overlay: return L("bseImportOverlayDesc", "Keep existing values; only overwrite blendshapes present in the clip.");
				case ImportMode.ResetZero: return L("bseImportResetZeroDesc", "Set all blendshapes to 0, then apply the clip.");
				case ImportMode.ResetDefault: return L("bseImportResetDefaultDesc", "Reset to default (scan-time) values, then apply the clip.");
				case ImportMode.Custom: return L("bseImportCustomDesc", "Choose which source blendshapes to import.");
			}
			return "";
		}

		// --- The clip ---

		// Another clip, or none: what the last one previewed is taken back.
		private void ChangeClip(AnimationClip clip)
		{
			CancelPreview();
			Say(null);
			importClip = clip;
			importNormalizedTime = 0f;
			importView = importMode == ImportMode.Custom ? ListKind.Curves : ListKind.Shapes;
			SyncImport();
			RefreshAll();
		}

		// On the import page: reads the clip where that is still to do, and lets a preview run. Elsewhere none runs.
		private void SyncImport()
		{
			if (page == Page.Import && !IsEmpty && !ReferenceEquals(importClip, readClip)) ReadImportClip();
			if (importPreview && page == Page.Import && importClip != null && !IsEmpty) StartPreview();
			else CancelPreview();
		}

		private void ReadImportClip()
		{
			readClip = importClip;
			ParseImportClip();
			BuildRemapFromClip();

			// Default: all source blendshapes checked for Custom import
			customImportNames.Clear();
			foreach (var kv in importCurves) customImportNames.Add(kv.Key);

			SayAboutClip();
		}

		private void SayAboutClip()
		{
			if (importClip != null && importCurves.Count == 0) Say(L("bseNoCurves", "This clip has no blendshape curves."), true);
			else if (remapEntries.Count > 0)
			{
				Say(string.Format(L("bseRemapMissing", "Curves without a blendshape of that name: {0}"), remapEntries.Count), false, L("bseRemap", "Remap"), () =>
				{
					importView = ListKind.Remap;
					OpenPage(Page.Import);
				});
			}
			else Say(null);
		}

		// --- Preview Lifecycle ---

		private void StartPreview()
		{
			if (inPreview) return;

			// Snapshot existing values so we can cancel cleanly.
			previewSnapshot = new Dictionary<int, float>();
			foreach (var s in slots)
			{
				if (s.isSeparator) continue;
				previewSnapshot[s.index] = s.current;
			}

			inPreview = true;
			ApplyPreview();
		}

		private void CancelPreview()
		{
			if (!inPreview) return;
			RestoreSnapshot();
			inPreview = false;
			previewSnapshot = null;
		}

		private void CommitImport()
		{
			if (importClip == null || IsEmpty) return;
			var edits = ImportedWeights();

			// Back to the values before the preview first, so the write below is one Undo step back to them.
			ChangeClip(null);

			edits.RemoveAll(kv => kv.Value == kv.Key.current);
			WriteWeights(edits, "YBE: Import Blendshape Animation");
		}

		// Leaves the import without restoring the snapshot (the renderer or its mesh is gone).
		private void AbandonPreview()
		{
			inPreview = false;
			previewSnapshot = null;
			importClip = null;
			ReadImportClip();
		}

		private void RestoreSnapshot()
		{
			if (previewSnapshot == null || targetRenderer == null) return;
			foreach (var s in slots)
			{
				if (s.isSeparator || !previewSnapshot.TryGetValue(s.index, out float weight)) continue;
				targetRenderer.SetBlendShapeWeight(s.index, weight);
				s.current = weight;
			}
		}

		// --- Saves and Play Mode: the previewed weights are on the renderer itself, so they would be kept ---

		private bool IsTargetIn(Scene scene) => targetRenderer != null && targetRenderer.gameObject.scene == scene;
		private bool IsTargetIn(GameObject prefab) => targetRenderer != null && prefab != null && targetRenderer.transform.IsChildOf(prefab.transform);

		private void BeforeSceneSave(Scene scene, string path)
		{
			if (IsTargetIn(scene)) HidePreview();
		}

		private void AfterSceneSave(Scene scene)
		{
			if (IsTargetIn(scene)) ShowPreviewAgain();
		}

		private void BeforePrefabSave(GameObject prefab)
		{
			if (IsTargetIn(prefab)) HidePreview();
		}

		private void AfterPrefabSave(GameObject prefab)
		{
			if (IsTargetIn(prefab)) ShowPreviewAgain();
		}

		// Only on the renderer: the preview itself goes on, and the window shows no change.
		private void HidePreview()
		{
			// With another mesh the weights are no longer those of the preview.
			if (!inPreview || previewSnapshot == null || targetRenderer.sharedMesh != scannedMesh) return;
			foreach (var kv in previewSnapshot) targetRenderer.SetBlendShapeWeight(kv.Key, kv.Value);
			previewHidden = true;
			// Nothing tells about a save that failed.
			EditorApplication.delayCall += ShowPreviewAgain;
		}

		private void ShowPreviewAgain()
		{
			if (!previewHidden) return;
			previewHidden = false;
			ApplyPreview();
		}

		// Also on the way back: what a preview in Play Mode would restore are the weights of Play Mode.
		private void EndPreviewForPlayMode(PlayModeStateChange change)
		{
			if (!inPreview || change != PlayModeStateChange.ExitingEditMode && change != PlayModeStateChange.ExitingPlayMode) return;
			// On the import page the script reload would start it again. The clip stays for when the user returns there.
			OpenPage(Page.Edit);
		}

		// --- Clip Parsing ---

		private void ParseImportClip()
		{
			importCurves.Clear();
			importClipHasMultipleKeyframes = false;
			if (importClip == null) return;

			foreach (var binding in AnimationUtility.GetCurveBindings(importClip))
			{
				if (binding.type != typeof(SkinnedMeshRenderer)) continue;
				if (!binding.propertyName.StartsWith("blendShape.")) continue;

				string bsName = binding.propertyName.Substring("blendShape.".Length);
				var curve = AnimationUtility.GetEditorCurve(importClip, binding);
				if (curve == null) continue;

				// Later bindings with the same name overwrite earlier ones.
				importCurves[bsName] = curve;
				if (curve.keys != null && curve.keys.Length > 1) importClipHasMultipleKeyframes = true;
			}
		}

		// --- Remap ---

		private void BuildRemapFromClip()
		{
			remapEntries.Clear();
			remapByName.Clear();

			foreach (var kv in importCurves)
			{
				if (FindSlotIndexByName(kv.Key) >= 0) continue;
				var entry = new RemapEntry { sourceName = kv.Key, targetSlotIndex = -1 };
				remapEntries.Add(entry);
				remapByName[kv.Key] = entry;
			}
		}

		private int FindSlotIndexByName(string name) => slotIndexByName.TryGetValue(name, out int index) ? index : -1;

		private void FillRemaps()
		{
			displayedRemaps.Clear();
			foreach (var entry in remapEntries)
			{
				// In Custom mode only those whose curve is ticked.
				if (importMode != ImportMode.Custom || customImportNames.Contains(entry.sourceName)) displayedRemaps.Add(entry);
			}
		}

		private void SetRemap(RemapEntry entry, int slotIndex)
		{
			entry.targetSlotIndex = slotIndex;
			ApplyPreview();
			RefreshLists();
		}

		private void AutoMatchRemap()
		{
			foreach (var entry in remapEntries)
			{
				if (entry.targetSlotIndex >= 0) continue;
				int best = -1;
				int bestDist = int.MaxValue;
				string srcLower = entry.sourceName.ToLowerInvariant();

				for (int i = 0; i < slots.Count; i++)
				{
					var s = slots[i];
					if (s.isSeparator) continue;
					string candLower = s.name.ToLowerInvariant();

					// Priority 1: Contains (either direction) on lowered names
					if (candLower.Contains(srcLower) || srcLower.Contains(candLower))
					{
						int d = Mathf.Abs(candLower.Length - srcLower.Length);
						if (d < bestDist) { bestDist = d; best = i; }
						continue;
					}

					// Priority 2: Levenshtein distance with threshold
					int lev = LevenshteinDistance(srcLower, candLower);
					int threshold = Mathf.Max(3, srcLower.Length / 3);
					if (lev <= threshold && lev + 10 < bestDist)
					{
						bestDist = lev + 10; // rank below contains matches
						best = i;
					}
				}

				if (best >= 0) entry.targetSlotIndex = best;
			}
		}

		private static int LevenshteinDistance(string a, string b)
		{
			if (string.IsNullOrEmpty(a)) return b?.Length ?? 0;
			if (string.IsNullOrEmpty(b)) return a.Length;
			var d = new int[a.Length + 1, b.Length + 1];
			for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
			for (int j = 0; j <= b.Length; j++) d[0, j] = j;
			for (int i = 1; i <= a.Length; i++)
			{
				for (int j = 1; j <= b.Length; j++)
				{
					int cost = a[i - 1] == b[j - 1] ? 0 : 1;
					d[i, j] = Mathf.Min(
						Mathf.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
						d[i - 1, j - 1] + cost);
				}
			}
			return d[a.Length, b.Length];
		}

		// --- Custom picker ---

		private void FillCurves()
		{
			displayedCurves.Clear();
			string filter = string.IsNullOrEmpty(customImportFilter) ? null : customImportFilter.ToLowerInvariant();
			foreach (var kv in importCurves)
			{
				if (filter != null && kv.Key.ToLowerInvariant().IndexOf(filter, StringComparison.Ordinal) < 0) continue;
				displayedCurves.Add(kv.Key);
			}
		}

		private void PickCurve(string name)
		{
			if (!customImportNames.Remove(name)) customImportNames.Add(name);
			OnPicksChanged();
		}

		// Ticks the curves that show by a rule; the others stay as they are.
		private void PickDisplayed(Func<string, bool> picked)
		{
			foreach (string name in displayedCurves)
			{
				if (picked(name)) customImportNames.Add(name);
				else customImportNames.Remove(name);
			}
			OnPicksChanged();
		}

		private void PickAllDisplayed(bool on) => PickDisplayed(_ => on);

		private GenericMenu PickMenu()
		{
			var menu = new GenericMenu();
			menu.AddItem(YanKUI.Item(L("bseCustomInvert", "Invert")), false, () => PickDisplayed(name => !customImportNames.Contains(name)));
			menu.AddItem(YanKUI.Item(L("bseCustomZero", "Zero")), false, () => PickDisplayed(name => !IsNonZeroNow(name)));
			menu.AddItem(YanKUI.Item(L("bseCustomNonZero", "Non-Zero")), false, () => PickDisplayed(IsNonZeroNow));
			return menu;
		}

		private bool IsNonZeroNow(string name) => importCurves.TryGetValue(name, out var curve) && Mathf.Abs(curve.Evaluate(ImportTime)) > 0.001f;

		private void OnPicksChanged()
		{
			ApplyPreview();
			// Which names are left to remap changes too.
			RefreshLists();
		}

		// --- What the import makes of the weights ---

		private float ImportTime => importClip != null ? importClip.length * Mathf.Clamp01(importNormalizedTime) : 0f;

		// The weight of every blendshape after the import, with the remaps, the picks and the mode as they are.
		private List<KeyValuePair<BlendshapeSlot, float>> ImportedWeights()
		{
			float sampleTime = ImportTime;

			var resolved = new Dictionary<int, float>();
			foreach (var kv in importCurves)
			{
				if (importMode == ImportMode.Custom && !customImportNames.Contains(kv.Key)) continue;

				int slotIdx = FindSlotIndexByName(kv.Key);
				if (slotIdx < 0 && remapByName.TryGetValue(kv.Key, out var entry)) slotIdx = entry.targetSlotIndex;
				if (slotIdx < 0) continue;

				resolved[slots[slotIdx].index] = kv.Value.Evaluate(sampleTime);
			}

			var weights = new List<KeyValuePair<BlendshapeSlot, float>>(slots.Count);
			foreach (var s in slots)
			{
				if (s.isSeparator) continue;
				if (!resolved.TryGetValue(s.index, out float weight))
				{
					switch (importMode)
					{
						case ImportMode.ResetZero: weight = 0f; break;
						case ImportMode.ResetDefault: weight = s.defaultValue; break;
						default: weight = CommittedWeight(s); break;
					}
				}
				weights.Add(new KeyValuePair<BlendshapeSlot, float>(s, weight));
			}
			return weights;
		}

		private bool ImportChangesAnything()
		{
			return importClip != null && ImportedWeights().Exists(kv => kv.Value != CommittedWeight(kv.Key));
		}

		private void ApplyPreview()
		{
			if (!inPreview || targetRenderer == null || importClip == null || previewSnapshot == null) return;

			foreach (var kv in ImportedWeights())
			{
				kv.Key.current = kv.Value;
				targetRenderer.SetBlendShapeWeight(kv.Key.index, kv.Value);
			}
			// Intentionally no SetDirty / no Undo during preview.
			RefreshValues();
		}
	}
}
