using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The lights of the Scene part: the directional light with its presets, the point lights and the reflection probe.</summary>
	public partial class SceneControllerEditor
	{
		private const string kCubemapFolder = "Packages/com.yank.avatartoolbox/Runtime/Cubemaps";

		// null = to be loaded again.
		[NonSerialized] private List<SceneControllerPresets.DirLightPreset> _dirPresetsMerged;
		[NonSerialized] private HashSet<string> _dirUserNames;
		[NonSerialized] private List<string> _cubemaps;

		/// <summary>The preset that was picked or saved last: several may have the same angles.</summary>
		private string _dirPicked;

		private VisualElement ShadowRow(string text, string undo, Func<LightShadows> get, Action<LightShadows> set) =>
			ChoiceRow(text, Choose(undo, () => (int)get(), i => set((LightShadows)i), L("scShadowNone", "None"), L("scShadowHard", "Hard"), L("scShadowSoft", "Soft")));

		// ── Directional light ──

		private VisualElement BuildDirectionalLight() => Section("Toggle Directional Light", L("scDirLight", "Directional Light"), () => sc.dirLightEnabled, on =>
		{
			sc.dirLightEnabled = on;
			if (on) SceneControllerRig.EnsureDirectionalLight(sc);
			else SceneControllerRig.DestroyDirectionalLight(sc);
		}, () =>
		{
			const string undo = "Directional Light Settings";
			ScenePresetLine presets = null;
			presets = new ScenePresetLine(L("scLightingPreset", "Preset"),
				under => YanKSearchableDropdown.Show(under, DirPresetItems(), picked => PickDirPreset((SceneControllerPresets.DirLightPreset)picked)),
				() => presets.OpenName(SceneControllerPresets.NextDefaultDirLightPresetName("MyLight")),
				RemovableDirPresets, L("scDirNoUserPresets", "No user presets. Built-ins cannot be removed."), RemoveDirPresets);
			presets.Saved += SaveDirPreset;
			Follow(CurrentDirPreset, now => presets.Set(now != null ? LabelOf(now) : L("scPickPreset", "— Pick preset —")));
			_shows.Add(presets.RefreshRemovable);

			var strength = Slide(undo, L("scShadowStrength", "Shadow Strength"), 0f, 1f, 0.75f, () => sc.dirLightShadowStrength, v => sc.dirLightShadowStrength = v);
			Follow(() => sc.dirLightShadows != LightShadows.None, strength.SetEnabled);
			return new[]
			{
				Slide("Directional Light HV", L("scHorizontal", "Horizontal"), 0f, 360f, 120f, () => sc.dirLightHorizontal, v => sc.dirLightHorizontal = v, 1, "°"),
				Slide("Directional Light HV", L("scVertical", "Vertical"), -89f, 89f, 50f, () => sc.dirLightVertical, v => sc.dirLightVertical = v, 1, "°"),
				presets,
				YanKUI.Row(L("scColor", "Color"), Paint(undo, () => sc.dirLightColor, c => sc.dirLightColor = c)),
				Slide(undo, L("scIntensity", "Intensity"), 0f, 2f, 1f, () => sc.dirLightIntensity, v => sc.dirLightIntensity = v),
				ShadowRow(L("scShadows", "Shadows"), undo, () => sc.dirLightShadows, s => sc.dirLightShadows = s),
				strength,
			};
		});

		private List<SceneControllerPresets.DirLightPreset> DirPresets
		{
			get
			{
				if (_dirPresetsMerged != null) return _dirPresetsMerged;
				_dirUserNames = new HashSet<string>();
				foreach (var p in SceneControllerPresets.LoadDirLightPresets())
					if (p != null && !string.IsNullOrEmpty(p.name)) _dirUserNames.Add(p.name);
				return _dirPresetsMerged = SceneControllerPresets.LoadMergedDirLightPresets(out _);
			}
		}

		private void ReloadDirPresets() => _dirPresetsMerged = null;

		private static string LabelOf(SceneControllerPresets.DirLightPreset p) => string.Format("{0}  (H {1:0}°, V {2:0}°)", p.name, p.horizontal, p.vertical);

		private List<YanKSearchableDropdown.Item> DirPresetItems()
		{
			var items = new List<YanKSearchableDropdown.Item>();
			foreach (var p in DirPresets) items.Add(new YanKSearchableDropdown.Item { label = LabelOf(p), payload = p });
			return items;
		}

		/// <summary>The preset with the angles the light has now.</summary>
		private SceneControllerPresets.DirLightPreset CurrentDirPreset()
		{
			SceneControllerPresets.DirLightPreset first = null;
			foreach (var p in DirPresets)
			{
				if (!Mathf.Approximately(p.horizontal, sc.dirLightHorizontal) || !Mathf.Approximately(p.vertical, sc.dirLightVertical)) continue;
				if (p.name == _dirPicked) return p;
				first ??= p;
			}
			return first;
		}

		private void PickDirPreset(SceneControllerPresets.DirLightPreset p)
		{
			_dirPicked = p.name;
			Change("Apply Dir Light Preset", () =>
			{
				sc.dirLightHorizontal = p.horizontal;
				sc.dirLightVertical = p.vertical;
			});
		}

		private void SaveDirPreset(string requested)
		{
			if (sc == null) return;
			var user = SceneControllerPresets.LoadDirLightPresets();
			bool overwrite = user.Exists(p => p.name == requested);
			string finalName = overwrite ? requested : SceneControllerPresets.MakeUniqueDirLightPresetName(requested);

			SceneControllerPresets.AddDirLightPreset(new SceneControllerPresets.DirLightPreset
			{
				name = finalName,
				horizontal = sc.dirLightHorizontal,
				vertical = sc.dirLightVertical
			});
			_dirPicked = finalName;
			ReloadDirPresets();
			Refresh();
		}

		private List<SceneRemovable> RemovableDirPresets() =>
			DirPresets.FindAll(p => _dirUserNames.Contains(p.name)).ConvertAll(p => new SceneRemovable(p.name, LabelOf(p)));

		/// <summary>Presets are not in the scene, so Undo doesn't know them: the notice brings all of them back.</summary>
		private bool RemoveDirPresets(List<object> names)
		{
			string picked = _dirPicked;
			var removed = SceneControllerPresets.LoadDirLightPresets().FindAll(p => names.Contains(p.name));
			foreach (var preset in removed) SceneControllerPresets.RemoveDirLightPreset(preset.name);
			ReloadDirPresets();
			Refresh();
			Say(string.Format(L("scPresetRemoved", "“{0}” removed"), string.Join(", ", removed.ConvertAll(p => p.name))), false, L("scRestore", "Restore"), () =>
			{
				var now = SceneControllerPresets.LoadDirLightPresets();
				foreach (var preset in removed)
				{
					// Not over one that was saved since.
					if (now.Exists(p => p.name == preset.name)) preset.name = SceneControllerPresets.MakeUniqueDirLightPresetName(preset.name);
					SceneControllerPresets.AddDirLightPreset(preset);
				}
				_dirPicked = picked;
				ReloadDirPresets();
				Refresh();
			});
			return true;
		}

		// ── Point lights ──

		private VisualElement BuildPointLights() => Section("Toggle Point Lights", L("scPointLights", "Rotating Point Lights (5)"), () => sc.pointLightsEnabled, on =>
		{
			sc.pointLightsEnabled = on;
			if (on) SceneControllerRig.EnsurePointLights(sc);
			else SceneControllerRig.DestroyPointLights(sc);
		}, () =>
		{
			const string undo = "Point Lights Settings";
			YanKSlider Knob(string text, float min, float max, float rest, Func<float> get, Action<float> set, int digits = 2) => Slide(undo, text, min, max, rest, get, v =>
			{
				set(v);
				SceneControllerRig.RefreshPointLightPositions(sc);
			}, digits);

			var lights = new VisualElement();
			for (int i = 0; i < 5; i++)
			{
				int light = i;
				var color = Paint(undo, () => sc.pointLightColors[light], c =>
				{
					sc.pointLightColors[light] = c;
					SceneControllerRig.RefreshPointLightPositions(sc);
				});
				color.showAlpha = color.showEyeDropper = false;
				color.AddToClassList("ysc-color");
				var intensity = Knob(null, 0f, 4f, 1f, () => sc.pointLightIntensities[light], v => sc.pointLightIntensities[light] = v);
				intensity.tooltip = L("scIntensity", "Intensity");
				intensity.AddToClassList("yk-row__control");
				// Number and colour stand in the place of a name, so that the slider begins where the others do.
				lights.Add(YanKUI.Box("yk-row", YanKUI.Box("ysc-light", YanKUI.Text("#" + (i + 1), "ysc-number"), color), intensity));
			}
			lights.AddToClassList("ysc-above");

			var strength = Knob(L("scPlShadowStrength", "Shadow Strength (all)"), 0f, 1f, 1f, () => sc.pointLightsShadowStrength, v => sc.pointLightsShadowStrength = v);
			Follow(() => sc.pointLightsShadows != LightShadows.None, strength.SetEnabled);
			return new[]
			{
				lights,
				Knob(L("scPlRadius", "Radius"), 0.5f, 5f, 1.5f, () => sc.pointLightsRadius, v => sc.pointLightsRadius = v),
				Knob(L("scPlHeight", "Height"), 0f, 3f, 1.5f, () => sc.pointLightsHeight, v => sc.pointLightsHeight = v),
				Knob(L("scPlRotSpeed", "Rotation Speed"), -360f, 360f, 30f, () => sc.pointLightsRotationSpeed, v => sc.pointLightsRotationSpeed = v, 1),
				ShadowRow(L("scPlShadows", "Shadows (all)"), undo, () => sc.pointLightsShadows, s =>
				{
					sc.pointLightsShadows = s;
					SceneControllerRig.RefreshPointLightPositions(sc);
				}),
				strength,
			};
		});

		// ── Reflection probe ──

		private VisualElement BuildReflectionProbe() => Section("Toggle Reflection Probe", L("scReflProbe", "Reflection Probe"), () => sc.reflectionProbeEnabled, on =>
		{
			sc.reflectionProbeEnabled = on;
			if (on) SceneControllerRig.EnsureReflectionProbe(sc);
			else SceneControllerRig.DestroyReflectionProbe(sc);
		}, () =>
		{
			var cubemap = ScenePresetLine.Picker(under => YanKSearchableDropdown.Show(under, CubemapItems(), PickCubemap));
			Follow(() => (cube: sc.reflectionProbeCubemap, there: sc.reflectionProbeCubemap != null), now =>
				YanKUI.SetText(cubemap, now.there ? now.cube.name : L("scPickPreset", "— Pick preset —")));
			var ping = YanKUI.Button(null, L("scPing", "Ping"), () => EditorGUIUtility.PingObject(sc.reflectionProbe));
			Follow(() => sc.reflectionProbe != null, ping.SetEnabled);
			var line = YanKUI.Row(L("scReflCubemap", "Cubemap"), YanKUI.Box("ysc-pair", cubemap, ping));
			line.AddToClassList("ysc-spaced");
			line.AddToClassList("ysc-cubemap");

			var missing = Note(L("scReflNoCubes", "No Cubemaps found in Packages/com.yank.avatartoolbox/Runtime/Cubemaps. Drop HDRIs in that folder and set their Texture Shape to Cube."));
			Follow(() => Cubemaps.Count == 0, on => YanKUI.Show(missing, on));
			return new[]
			{
				line, missing,
				Slide("Reflection Intensity", L("scReflIntensity", "Intensity"), 0f, 4f, 1f, () => sc.reflectionProbeIntensity, v =>
				{
					sc.reflectionProbeIntensity = v;
					SceneControllerRig.ApplyReflectionProbe(sc);
				}),
			};
		});

		/// <summary>Paths only: the cubemaps are large, so just the one that is picked is loaded.</summary>
		private List<string> Cubemaps
		{
			get
			{
				if (_cubemaps != null) return _cubemaps;
				_cubemaps = new List<string>();
				foreach (string guid in AssetDatabase.FindAssets("t:Cubemap", new[] { kCubemapFolder })) _cubemaps.Add(AssetDatabase.GUIDToAssetPath(guid));
				_cubemaps.Sort((a, b) => string.Compare(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase));
				return _cubemaps;
			}
		}

		private List<YanKSearchableDropdown.Item> CubemapItems()
		{
			_cubemaps = null;
			return Cubemaps.ConvertAll(path => new YanKSearchableDropdown.Item { label = Path.GetFileNameWithoutExtension(path), payload = path });
		}

		private void PickCubemap(object path) => Change("Change Reflection Cubemap", () =>
		{
			sc.reflectionProbeCubemap = AssetDatabase.LoadAssetAtPath<Cubemap>((string)path);
			SceneControllerRig.ApplyReflectionProbe(sc);
		});
	}
}
