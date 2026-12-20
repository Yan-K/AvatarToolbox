using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>The Scene part: its settings on and off, dark and light, sky, fog and floor. Lights and post processing have their own files.</summary>
	public partial class SceneControllerEditor
	{
		private VisualElement[] BuildScene()
		{
			var enable = YanKUI.Primary(null, L("scEnableScene", "Enable Scene Settings"), TurnOnSceneSettings);
			enable.AddToClassList("ysc-enable");
			var off = YanKUI.Block(
				Note(L("scSceneDisabledHint", "Scene settings are disabled. Click Enable to apply the recommended defaults: a gray skybox, linear fog, a directional light, a debug floor, and Basic post-processing. A snapshot is saved so you can revert the changes.")),
				enable);
			var on = new VisualElement();
			Follow(() => sc.sceneSettingsEnabled, enabled =>
			{
				YanKUI.Show(off, !enabled);
				YanKUI.Show(on, enabled);
			});
			While(() => sc.sceneSettingsEnabled, () => AddAll(on, new[]
			{
				BuildSceneHead(), BuildSky(), BuildFog(), BuildFloor(), BuildDirectionalLight(), BuildPointLights(), BuildReflectionProbe(), BuildPostProcessing(),
			}));
			return new[] { off, on };
		}

		private VisualElement BuildSceneHead()
		{
			var shade = new YanKChoice(L("scSceneDark", "Dark"), L("scSceneLight", "Light"));
			shade.Picked += SetShade;
			Follow(CurrentShade, shade.Set);
			return YanKUI.Block(YanKUI.Title(L("scSceneEnabled", "Scene Settings Enabled"), YanKUI.Button(null, L("scDisableScene", "Disable"), TurnOffSceneSettings)), YanKUI.Line(shade));
		}

		private VisualElement BuildSky() => Section("Toggle Skybox", L("scSkybox", "Skybox"), () => sc.skyboxEnabled, on =>
		{
			sc.skyboxEnabled = on;
			if (on) sc.ApplySkybox();
		}, () =>
		{
			var kinds = ChoiceRow(L("scSkybox", "Skybox"), Choose("Change Skybox Kind", () => (int)sc.skyboxKind, i =>
			{
				sc.skyboxKind = (SkyboxKind)i;
				sc.ApplySkybox();
			}, L("scColor", "Color"), L("scSkyProcedural", "Procedural"), L("scSkyCustom", "Custom")));
			var color = YanKUI.Row(L("scColor", "Color"), Paint("Change Skybox Color", () => sc.skyboxColor, c =>
			{
				sc.skyboxColor = c;
				sc.ApplySkybox();
			}));
			var material = YanKUI.Row(L("scSkyboxCustomMat", "Skybox Material"), Hold("Change Skybox Material", false, () => sc.skyboxCustomMaterial, m =>
			{
				sc.skyboxCustomMaterial = m;
				sc.ApplySkybox();
			}));
			Follow(() => sc.skyboxKind, kind =>
			{
				YanKUI.Show(color, kind == SkyboxKind.Color);
				YanKUI.Show(material, kind == SkyboxKind.Custom);
			});
			return new[] { kinds, color, material };
		});

		private VisualElement BuildFog() => Section("Toggle Fog", L("scFog", "Fog"), () => sc.fogEnabled, on =>
		{
			sc.fogEnabled = on;
			RenderSettings.fog = on;
		}, () =>
		{
			var start = Slide("Fog Settings", L("scFogStart", "Start"), 0f, 100f, 8f, () => sc.fogLinearStart, v => sc.fogLinearStart = v, free: true);
			var end = Slide("Fog Settings", L("scFogEnd", "End"), 0f, 100f, 30f, () => sc.fogLinearEnd, v => sc.fogLinearEnd = v, free: true);
			var density = Slide("Fog Settings", L("scFogDensity", "Density"), 0f, 1f, 0.01f, () => sc.fogDensity, v => sc.fogDensity = v, 3);
			Follow(() => sc.fogMode == FogMode.Linear, linear =>
			{
				YanKUI.Show(start, linear);
				YanKUI.Show(end, linear);
				YanKUI.Show(density, !linear);
			});
			return new[]
			{
				YanKUI.Row(L("scFogColor", "Fog Color"), Paint("Fog Settings", () => sc.fogColor, c => sc.fogColor = c)),
				// Unity counts the modes from 1.
				ChoiceRow(L("scFogMode", "Mode"), Choose("Fog Settings", () => (int)sc.fogMode - 1, i => sc.fogMode = (FogMode)(i + 1),
					L("scFogLinear", "Linear"), L("scFogExp", "Exponential"), L("scFogExp2", "Exponential²"))),
				start, end, density,
			};
		});

		private VisualElement BuildFloor() => Section("Toggle Debug Floor", L("scDebugFloor", "Debug Floor (100m × 100m)"), () => sc.debugFloorEnabled, on =>
		{
			sc.debugFloorEnabled = on;
			if (on) SceneControllerRig.EnsureDebugFloor(sc);
			else SceneControllerRig.DestroyDebugFloor(sc);
		}, () => new[]
		{
			YanKUI.Row(L("scFloorBase", "Base Color"), Paint("Debug Floor Colors", () => sc.debugFloorBaseColor, c =>
			{
				sc.debugFloorBaseColor = c;
				SceneControllerRig.ApplyDebugFloorColors(sc);
			})),
			YanKUI.Row(L("scFloorLine", "Line Color"), Paint("Debug Floor Colors", () => sc.debugFloorLineColor, c =>
			{
				sc.debugFloorLineColor = c;
				SceneControllerRig.ApplyDebugFloorColors(sc);
			})),
		});

		// ── Dark and light ──

		private void SetShade(int shade)
		{
			bool dark = shade == 0;
			Change(dark ? "Scene Dark Mode" : "Scene Light Mode", () =>
			{
				sc.skyboxColor = dark ? SceneControllerConstants.DarkBase : SceneControllerConstants.LightBase;
				sc.fogColor = sc.skyboxColor;
				sc.ApplySkybox();
				RenderSettings.fogColor = sc.fogColor;
				sc.debugFloorBaseColor = dark ? SceneControllerConstants.DarkBase : SceneControllerConstants.LightFloor;
				sc.debugFloorLineColor = dark ? SceneControllerConstants.DarkLine : SceneControllerConstants.LightLine;
				SceneControllerRig.ApplyDebugFloorColors(sc);
			});
		}

		/// <summary>0 dark, 1 light, −1 neither: colours of the user's own.</summary>
		private int CurrentShade()
		{
			bool Is(Color back, Color floor, Color line) =>
				sc.skyboxColor == back && sc.fogColor == back && sc.debugFloorBaseColor == floor && sc.debugFloorLineColor == line;
			if (Is(SceneControllerConstants.DarkBase, SceneControllerConstants.DarkBase, SceneControllerConstants.DarkLine)) return 0;
			return Is(SceneControllerConstants.LightBase, SceneControllerConstants.LightFloor, SceneControllerConstants.LightLine) ? 1 : -1;
		}

		// ── On and off ──

		private void TurnOnSceneSettings()
		{
			if (sc == null) return;
			// Offer to disable scene-external lights first so the fresh lighting
			// rig starts from a known blank state.
			SceneControllerMenu.ScanAndOfferToDisableExternalLights(sc);

			RecordAll("Enable Scene Settings");
			// Never of the controller's own look.
			if (!sc.sceneSettingsEnabled) CaptureSceneSnapshot(sc);
			sc.sceneSettingsEnabled = true;
			// Auto-apply Yan-K's recommended defaults so the user doesn't have to
			// toggle each sub-section individually to see anything.
			SceneControllerRig.ApplyRecommendedDefaults(sc);

			// Pick the "Basic" profile if it ships with the package.
			if (PostProcessingReflection.IsAvailable)
			{
				var profiles = PpProfiles;
				var basic = profiles.Find(p => p != null && p.name == "BasicNeutral");
				if (basic != null) sc.postProcessingProfile = basic;
				else if (profiles.Count > 0) sc.postProcessingProfile = profiles[0];
				sc.postProcessingEnabled = true;
				SceneControllerRig.EnsurePostProcessVolume(sc);
			}
			RecordAll("Enable Scene Settings");
			EditorUtility.SetDirty(sc);
			Refresh();
		}

		private void TurnOffSceneSettings()
		{
			if (sc == null) return;
			RecordAll("Disable Scene Settings");
			sc.sceneSettingsEnabled = false;
			RestoreSceneSnapshot(sc);
			if (sc.directionalLight != null) SceneControllerRig.DestroyDirectionalLight(sc);
			if (sc.pointLightsRoot != null) SceneControllerRig.DestroyPointLights(sc);
			if (sc.debugFloorGo != null) SceneControllerRig.DestroyDebugFloor(sc);
			if (sc.reflectionProbe != null) SceneControllerRig.DestroyReflectionProbe(sc);
			if (sc.postProcessVolumeGo != null) SceneControllerRig.SetPostProcessVolumeActive(sc, false);
			sc.skyboxEnabled = false;
			sc.dirLightEnabled = false;
			sc.pointLightsEnabled = false;
			sc.debugFloorEnabled = false;
			sc.reflectionProbeEnabled = false;
			sc.fogEnabled = false;
			sc.postProcessingEnabled = false;
			RecordAll("Disable Scene Settings");
			EditorUtility.SetDirty(sc);
			Refresh();
		}

		/// <summary>
		/// The controller and the scene's sky, ambient light and fog, as they are now: at the start of a step for undo, at its end
		/// for redo. Not RecordObject: Unity compares when the first light is made or destroyed and leaves out what changes after
		/// that, and the controller goes on writing the fog every tick.
		/// </summary>
		private void RecordAll(string undo)
		{
			Undo.RegisterCompleteObjectUndo(sc, undo);
			var get = typeof(RenderSettings).GetMethod("GetRenderSettings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, System.Type.EmptyTypes, null);
			var settings = get?.Invoke(null, null) as Object;
			if (settings != null) Undo.RegisterCompleteObjectUndo(settings, undo);
		}

		private static void CaptureSceneSnapshot(SceneController sc)
		{
			sc.revertSnapshot = new SceneControllerSnapshot
			{
				valid = true,
				skyboxMaterial = RenderSettings.skybox,
				ambientSkyColor = RenderSettings.ambientSkyColor,
				ambientMode = RenderSettings.ambientMode,
				fog = RenderSettings.fog,
				fogColor = RenderSettings.fogColor,
				fogMode = RenderSettings.fogMode,
				fogDensity = RenderSettings.fogDensity,
				fogStartDistance = RenderSettings.fogStartDistance,
				fogEndDistance = RenderSettings.fogEndDistance,
				dirLightEnabled = sc.dirLightEnabled,
				dirLightHorizontal = sc.dirLightHorizontal,
				dirLightVertical = sc.dirLightVertical,
				debugFloorEnabled = sc.debugFloorEnabled,
				skyboxEnabled = sc.skyboxEnabled,
				skyboxKind = sc.skyboxKind,
				skyboxColor = sc.skyboxColor,
				postProcessingEnabled = sc.postProcessingEnabled,
				postProcessingProfile = sc.postProcessingProfile,
			};
		}

		private static void RestoreSceneSnapshot(SceneController sc)
		{
			var s = sc.revertSnapshot;
			if (s == null || !s.valid) return;

			RenderSettings.skybox = s.skyboxMaterial;
			RenderSettings.ambientMode = s.ambientMode;
			RenderSettings.ambientSkyColor = s.ambientSkyColor;
			RenderSettings.fog = s.fog;
			RenderSettings.fogColor = s.fogColor;
			RenderSettings.fogMode = s.fogMode;
			RenderSettings.fogDensity = s.fogDensity;
			RenderSettings.fogStartDistance = s.fogStartDistance;
			RenderSettings.fogEndDistance = s.fogEndDistance;
			DynamicGI.UpdateEnvironment();
			// Kept: undo can switch the settings on again, and the next Disable needs it. Enable makes a new one.
		}
	}
}
