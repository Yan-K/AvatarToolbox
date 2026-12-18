using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>
	/// The Yan-K Scene Controller's window: what its head and pages show belongs to one SceneController in the open scenes.
	/// This part is the frame and what keeps it, the avatar and the cameras up to date; the pages are in the other parts.
	/// </summary>
	public partial class SceneControllerEditor : YanKWindow
	{
		private const string kSheet = "e434df9eea73435ca1a0b4927f65f31b";
		private const int kAvatar = 0, kCamera = 1, kScene = 2, kLights = 3, kPages = 4;

		[SerializeField] private SceneController sc;
		[SerializeField] private string _scScenePath;   // fallback id used to re-find across play mode
		[SerializeField] private bool _autoRef = true;  // auto-reference avatar when none is assigned
		[SerializeField] private int _tab;

		[NonSerialized] private YanKField _controllerField, _avatarField;
		[NonSerialized] private VisualElement _avatarLine, _none, _foot;
		[NonSerialized] private Button _autoButton;
		[NonSerialized] private YanKTabs _tabs;
		[NonSerialized] private VisualElement[] _pageViews;

		/// <summary>Objects came or went: see <see cref="LookAfter"/>.</summary>
		[NonSerialized] private bool _stale;
		[NonSerialized] private int[] _looks;

		protected override string ToolTitle => "Yan-K Scene Controller";
		protected override string TabIcon => "Camera Icon";

		/// <summary>After a script reload the base class may still say it is built.</summary>
		private bool Ready => IsBuilt && _tabs != null;

		public static void ShowWindow() => OpenFor(null);

		public static void OpenFor(SceneController controller)
		{
			var w = GetWindow<SceneControllerEditor>();
			w.minSize = new Vector2(340f, 420f);
			w.Show();
			if (controller != null) w.Target(controller);
		}

		private static string PathOf(SceneController c)
		{
			if (c == null) return null;
			var t = c.transform;
			string path = t.name;
			while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
			return path;
		}

		// ── Life of the window ──

		protected override void OnEnable()
		{
			base.OnEnable();
			TryRebindController();
			_stale = true;
			EditorApplication.hierarchyChanged += OnHierarchyChanged;
			EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
			Undo.undoRedoPerformed += OnUndoRedo;
		}

		protected override void OnDisable()
		{
			base.OnDisable();
			EditorApplication.hierarchyChanged -= OnHierarchyChanged;
			EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
			Undo.undoRedoPerformed -= OnUndoRedo;
		}

		/// <summary>Presets and profiles may have been edited elsewhere meanwhile.</summary>
		private void OnFocus()
		{
			ReloadDirPresets();
			ReloadProfiles();
			_cubemaps = null;
			_stale = true;
			Refresh();
		}

		private void OnHierarchyChanged()
		{
			_stale = true;
			if (sc == null || !_autoRef) return;
			// Detect avatar becoming inactive (SetActive(false) fires hierarchyChanged).
			if (sc.avatarRoot != null && !sc.avatarRoot.gameObject.activeInHierarchy)
			{
				Undo.RecordObject(sc.avatarRoot.transform, "Avatar Deactivated \u2013 Clear Reference");
				Undo.RecordObject(sc, "Avatar Deactivated \u2013 Clear Reference");
				sc.EndAvatarOffset();
				sc.avatarRoot = null;
				sc.avatarRootName = null;
				TryRebindAvatar();
				Refresh();
			}
		}

		private void OnPlayModeStateChanged(PlayModeStateChange change)
		{
			// Scene object refs are invalidated by Unity across play-mode transitions.
			// After each transition completes, rebind by path / name so the UI keeps working.
			if (change == PlayModeStateChange.EnteredPlayMode ||
			    change == PlayModeStateChange.EnteredEditMode)
			{
				EditorApplication.delayCall += () =>
				{
					if (this == null) return;
					TryRebindController();
					TryRebindAvatar();
					_stale = true;
					Refresh();
				};
			}
		}

		private void OnSelectionChange()
		{
			if (Selection.activeGameObject == null) return;
			var picked = Selection.activeGameObject.GetComponentInParent<SceneController>();
			if (picked != null && picked != sc) Target(picked);
		}

		/// <summary>Some of the controller's values change by themselves, and Play Mode's mouse turns the camera.</summary>
		private void OnInspectorUpdate()
		{
			if (!Ready) return;
			// Not between the modes: what is made then is lost, or stays behind.
			if (_stale && EditorApplication.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode)
			{
				_stale = false;
				LookAfter();
				Refresh();
			}
			else if (sc == null) return;
			else if (_avatarField.value != sc.avatarRoot) Refresh();
			else RefreshPage();
		}

		private void OnUndoRedo()
		{
			_stale = true;
			if (sc != null && _looks != null)
			{
				// Only what the undo changed: the rest may have been edited by hand.
				var now = Looks();
				if (now[0] != _looks[0]) sc.ApplySkybox();
				if (now[1] != _looks[1])
				{
					if (sc.sceneSettingsEnabled) RenderSettings.fog = sc.fogEnabled;
					// The scene has its own sky again: its ambient light comes from that.
					else DynamicGI.UpdateEnvironment();
				}
				if (now[2] != _looks[2]) SceneControllerRig.RefreshPointLightPositions(sc);
				if (now[3] != _looks[3]) SceneControllerRig.ApplyReflectionProbe(sc);
				if (now[4] != _looks[4] && sc.postProcessVolumeGo != null)
				{
					if (sc.postProcessingEnabled) SceneControllerRig.EnsurePostProcessVolume(sc);
					else sc.postProcessVolumeGo.SetActive(false);
				}
			}
			Refresh();
		}

		/// <summary>
		/// What the scene only takes over when it is applied, unlike the rest, which the controller writes all the time: the sky,
		/// fog on or off, the point lights, the reflection probe, the post-processing volume.
		/// </summary>
		private int[] Looks()
		{
			var lights = new HashCode();
			lights.Add(sc.pointLightsRadius);
			lights.Add(sc.pointLightsShadows);
			lights.Add(sc.pointLightsShadowStrength);
			foreach (var color in sc.pointLightColors) lights.Add(color);
			foreach (float intensity in sc.pointLightIntensities) lights.Add(intensity);
			return new[]
			{
				HashCode.Combine(sc.skyboxEnabled, sc.skyboxKind, sc.skyboxColor, sc.skyboxCustomMaterial),
				HashCode.Combine(sc.sceneSettingsEnabled, sc.fogEnabled),
				lights.ToHashCode(),
				HashCode.Combine(sc.reflectionProbeCubemap, sc.reflectionProbeIntensity),
				HashCode.Combine(sc.postProcessingEnabled, sc.postProcessingProfile),
			};
		}

		// ── The controller and its avatar ──

		private void Target(SceneController controller)
		{
			// A camera made there keeps the name it was given.
			if (controller != sc) EndNaming();
			if (controller != sc) _activeCamera = null;
			sc = controller;
			TryRebindController();
			_stale = true;
			Refresh();
		}

		/// <summary>Finds the controller and the avatar again, puts missing built-in cameras back and leaves only the active one on.</summary>
		private void LookAfter()
		{
			if (sc == null) TryRebindController();
			if (sc == null) return;
			if (sc.avatarRoot == null) TryRebindAvatar();
			SceneControllerRig.EnsureCameraRig(sc);
			FindActiveCamera();
			ApplyActiveCamera();
		}

		private void TryRebindController()
		{
			if (sc != null)
			{
				_scScenePath = PathOf(sc);
				return;
			}
			var found = SceneControllerMenu.FindExistingController();
			if (found != null) { sc = found; _scScenePath = PathOf(found); }
		}

		private void TryRebindAvatar()
		{
			if (sc == null) return;
			if (sc.avatarRoot != null) return;

			// 1) Try to relink by previously-known name (handles other tools that
			// destroy & recreate an avatar with the same name during runtime edits).
			sc.TryRelinkAvatarByName();
			if (sc.avatarRoot != null) return;

			// 2) Auto-detect: only when auto-ref is enabled.
			if (!_autoRef) return;

			var picked = TryFindUniqueSceneAvatar();
			if (picked != null)
			{
				// It may be the one that was just cleared: first that step, then where it stands now.
				Undo.FlushUndoRecordObjects();
				Undo.RegisterCompleteObjectUndo(picked.transform, "Auto-link Avatar");
				Undo.RecordObject(sc, "Auto-link Avatar");
				sc.EndAvatarOffset();
				sc.avatarRoot = picked;
				sc.avatarRootName = picked.gameObject.name;
				sc.avatarHomePosition = picked.transform.position;
				sc.avatarHomeCaptured = true;
				EditorUtility.SetDirty(sc);
			}
		}

		/// <summary>
		/// Returns the single active humanoid Animator in the scene, or null when
		/// there are zero or multiple candidates (we never auto-pick in that case).
		/// </summary>
		private static Animator TryFindUniqueSceneAvatar()
		{
			Animator found = null;
			var all = Object.FindObjectsOfType<Animator>(false);
			foreach (var a in all)
			{
				if (a == null || !a.isActiveAndEnabled) continue;
				if (a.avatar == null || !a.avatar.isHuman) continue;
				// Skip animators inside our own Scene Controller hierarchy.
				if (a.GetComponentInParent<SceneController>() != null) continue;
				if (found != null) return null; // ambiguous — bail out
				found = a;
			}
			return found;
		}

		private void SetAvatar(Animator newRoot)
		{
			if (sc == null || newRoot == sc.avatarRoot) return;
			// All of the new one's: nothing in it changes here, but Auto Move may move it before this is undone.
			if (newRoot != null) Undo.RegisterCompleteObjectUndo(newRoot.transform, "Change Avatar Root");
			if (sc.avatarRoot != null) Undo.RecordObject(sc.avatarRoot.transform, "Change Avatar Root");
			Change("Change Avatar Root", () =>
			{
				sc.EndAvatarOffset();
				sc.avatarRoot = newRoot;
				sc.avatarRootName = newRoot != null ? newRoot.gameObject.name : null;
				sc.avatarHomeCaptured = false;
				if (sc.avatarRoot != null)
				{
					sc.avatarHomePosition = sc.avatarRoot.transform.position;
					sc.avatarHomeCaptured = true;
				}
				else if (sc.cameraPivot != null)
				{
					// Avatar cleared — reset pivot to default eye-level so orbit still works.
					sc.cameraPivot.position = new Vector3(0f, 1f, 0f);
				}
				SceneControllerRig.EnsureCameraRig(sc);
			});
			if (newRoot == null) LinkAvatar();
		}

		/// <summary>An empty field is filled again while Auto is on.</summary>
		private void LinkAvatar()
		{
			if (_autoRef) TryRebindAvatar();
			Refresh();
		}

		// ── The frame ──

		protected override void Build(VisualElement root)
		{
			YanKUI.AddSheet(root, kSheet);
			_controllerField = new YanKField(typeof(SceneController), true, L("scTargetController", "Scene Controller"), picked => Target(picked as SceneController));
			_avatarField = new YanKField(typeof(Animator), true, L("scAvatarRoot", "Avatar"), picked => SetAvatar(picked as Animator));
			_autoButton = YanKUI.Button(null, L("scAuto", "Auto"), () =>
			{
				_autoRef = !_autoRef;
				LinkAvatar();
			}, L("scAutoRefTip", "Auto Reference: automatically find and assign the only humanoid avatar in the scene."));
			_avatarLine = YanKUI.Line(_avatarField, _autoButton);
			root.Add(YanKUI.Head(YanKUI.Line(_controllerField), _avatarLine));

			_tabs = new YanKTabs(
				("avatar", L("scAvatarSection", "Avatar")),
				("camera", L("scCameraSection", "Camera")),
				("texture", L("scSceneSection", "Scene")),
				("sun", L("scLightsSection", "Lights")));
			_tabs.Picked += tab =>
			{
				_tab = tab;
				Refresh();
			};
			root.Add(_tabs);

			_none = YanKUI.Empty("camera", L("scNoControllerHelp", "No Scene Controller in the open scenes."), YanKUI.Primary(null, L("scCreate", "Create"), SceneControllerMenu.CreateOrSelect));
			_shows = new List<Action>[kPages];
			_pageViews = new[] { Page(kAvatar, BuildAvatar), Page(kCamera, BuildCamera), Page(kScene, BuildScene), Page(kLights, BuildLights) };
			var pages = Pages(_pageViews);
			pages.Add(_none);
			root.Add(pages);

			_foot = YanKUI.Foot(YanKUI.Button(null, L("scDisableScene", "Disable Scene Settings"), TurnOffSceneSettings));
			root.Add(_foot);
		}

		private VisualElement Page(int page, Func<VisualElement> build)
		{
			_shows[_building = page] = new List<Action>();
			return build();
		}

		private static ScrollView Scroll(params VisualElement[] parts)
		{
			var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			page.AddToClassList("yk-page");
			foreach (var part in parts) page.Add(part);
			return page;
		}

		protected override void Built() => Refresh();

		private void Refresh()
		{
			if (sc != null) _looks = Looks();
			if (!Ready) return;
			bool there = sc != null;
			_controllerField.SetValueWithoutNotify(there ? sc : null);
			_avatarField.SetValueWithoutNotify(there && sc.avatarRoot != null ? sc.avatarRoot : null);
			_avatarLine.SetEnabled(there);
			YanKUI.SetOn(_autoButton, _autoRef);
			_tab = Mathf.Clamp(_tab, 0, kPages - 1);
			_tabs.Set(_tab);
			_tabs.SetEnabled(there);
			YanKUI.Show(_none, !there);
			for (int i = 0; i < kPages; i++) YanKUI.Show(_pageViews[i], there && i == _tab);
			YanKUI.Show(_foot, there && _tab >= kScene && sc.sceneSettingsEnabled);
			RefreshPage();
		}

		private void RefreshPage()
		{
			if (!Ready || sc == null) return;
			foreach (var show in _shows[_tab]) show();
		}
	}

	[CustomEditor(typeof(SceneController))]
	internal class SceneControllerStubInspector : Editor
	{
		public override VisualElement CreateInspectorGUI()
		{
			var root = new VisualElement();
			YanKUI.Style(root);
			root.AddToClassList("yk-root--inspector");
			var open = YanKUI.Button(null, string.Empty, () => SceneControllerEditor.OpenFor((SceneController)target));
			root.Add(YanKUI.Block(open));

			void Name() => YanKUI.SetText(open, YanKLocalization.L("scOpenWindow", "Open Scene Controller Window"));
			root.RegisterCallback<AttachToPanelEvent>(_ =>
			{
				YanKLocalization.LanguageChanged += Name;
				Name();
			});
			root.RegisterCallback<DetachFromPanelEvent>(_ => YanKLocalization.LanguageChanged -= Name);
			return root;
		}
	}
}
