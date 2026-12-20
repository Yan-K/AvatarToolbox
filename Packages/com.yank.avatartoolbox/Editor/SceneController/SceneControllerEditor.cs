using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>
	/// The Yan-K Scene Controller's window: all it shows belongs to one SceneController in the open scenes. One page with four
	/// parts that open and close: Avatar, Play Mode Input, Camera, Scene. They are in the other files; this one is the frame, and
	/// what keeps it, the avatar and the cameras up to date.
	/// </summary>
	public partial class SceneControllerEditor : YanKWindow
	{
		private const string kSheet = "e434df9eea73435ca1a0b4927f65f31b";

		[SerializeField] private SceneController sc;
		[SerializeField] private string _scScenePath;   // fallback id used to re-find across play mode
		[SerializeField] private bool _autoRef = true;  // auto-reference avatar when none is assigned

		// Which parts are open and how far down the page is, until the window is closed.
		private bool _avatarFoldout = true;
		private bool _inputFoldout;
		private bool _cameraFoldout = true;
		private bool _sceneFoldout = true;
		private float _scroll;

		[NonSerialized] private YanKField _controllerField, _avatarField;
		[NonSerialized] private VisualElement _avatarLine, _noAvatar, _none;
		[NonSerialized] private Button _pingButton, _clearButton, _autoButton;
		[NonSerialized] private ScrollView _page;

		/// <summary>Objects came or went: see <see cref="LookAfter"/>.</summary>
		[NonSerialized] private bool _stale;
		[NonSerialized] private int[] _looks;

		protected override string ToolTitle => "Yan-K Scene Controller";
		protected override string TabIcon => "Camera Icon";

		/// <summary>After a script reload the base class may still say it is built.</summary>
		private bool Ready => IsBuilt && _page != null;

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
			root.AddToClassList("ysc");
			_controllerField = new YanKField(typeof(SceneController), true, None<SceneController>(), picked => Target(picked as SceneController));
			_pingButton = YanKUI.Button(null, L("scPing", "Ping"), () => EditorGUIUtility.PingObject(sc.gameObject));
			_avatarField = new YanKField(typeof(Animator), true, None<Animator>(), picked => SetAvatar(picked as Animator));
			_clearButton = YanKUI.Flat("close", () => SetAvatar(null), null, 11f);
			_autoButton = YanKUI.Button(null, L("scAuto", "Auto"), () =>
			{
				_autoRef = !_autoRef;
				LinkAvatar();
			}, L("scAutoRefTip", "Auto Reference: automatically find and assign the only humanoid avatar in the scene."));
			_avatarLine = YanKUI.Line(YanKUI.Text(L("scAvatarRoot", "Avatar"), "ysc-head__name"), _avatarField, _clearButton, _autoButton);
			_noAvatar = Note(L("scNoAvatarWarning", "No avatar assigned. Avatar controls are disabled; Camera and Input are still accessible."));
			root.Add(YanKUI.Head(YanKUI.Line(YanKUI.Text(L("scTargetController", "Target"), "ysc-head__name"), _controllerField, _pingButton), _avatarLine, _noAvatar));

			_none = YanKUI.Empty("camera", L("scNoControllerHelp", "No Scene Controller found in the loaded scenes. Click Create to add one."),
				YanKUI.Primary(null, L("scCreate", "Create Scene Controller"), SceneControllerMenu.CreateOrSelect));
			_shows = new List<Action>();
			_page = Scroll(
				Fold(L("scAvatarSection", "Avatar"), _avatarFoldout, on => _avatarFoldout = on, BuildAvatar),
				Fold(L("scInputSection", "Play Mode Input"), _inputFoldout, on => _inputFoldout = on, BuildInput),
				Fold(L("scCameraSection", "Camera"), _cameraFoldout, on => _cameraFoldout = on, BuildCamera),
				Fold(L("scSceneSection", "Scene"), _sceneFoldout, on => _sceneFoldout = on, BuildScene));
			root.Add(Pages(_page, _none));
		}

		/// <summary>The page, as far down as it was before it was built anew.</summary>
		private ScrollView Scroll(params VisualElement[] parts)
		{
			var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			page.AddToClassList("yk-page");
			foreach (var part in parts) page.Add(part);
			void LaidOut(GeometryChangedEvent e)
			{
				if (!(e.newRect.height > 0f)) return;
				page.contentContainer.UnregisterCallback<GeometryChangedEvent>(LaidOut);
				page.verticalScroller.value = _scroll;
				page.verticalScroller.valueChanged += value => _scroll = value;
			}
			page.contentContainer.RegisterCallback<GeometryChangedEvent>(LaidOut);
			return page;
		}

		protected override void Built() => Refresh();

		private void Refresh()
		{
			if (sc != null) _looks = Looks();
			if (!Ready) return;
			bool there = sc != null, avatar = there && sc.avatarRoot != null;
			_controllerField.SetValueWithoutNotify(there ? sc : null);
			_pingButton.SetEnabled(there);
			_avatarField.SetValueWithoutNotify(avatar ? sc.avatarRoot : null);
			_clearButton.SetEnabled(avatar);
			YanKUI.SetOn(_autoButton, _autoRef);
			YanKUI.Show(_avatarLine, there);
			YanKUI.Show(_noAvatar, there && !avatar);
			YanKUI.Show(_none, !there);
			YanKUI.Show(_page, there);
			RefreshPage();
		}

		private void RefreshPage()
		{
			if (!Ready || sc == null) return;
			foreach (var show in _shows) show();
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
