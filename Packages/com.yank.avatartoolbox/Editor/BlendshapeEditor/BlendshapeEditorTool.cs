using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor;
using UnityEditor.SceneManagement;
using System.Collections.Generic;

namespace YanK
{
	public partial class BlendshapeEditorTool : YanKWindow
	{
		protected override string ToolTitle => L("bseTitle", "Yan-K Blendshape Editor");
		protected override string TabIcon => "SkinnedMeshRenderer Icon";

		private enum Page { Edit, Import, Export }

		private const string AutoAssignRootPrefKey = "YBE_AutoAssignRoot";
		private const string ImportPreviewPrefKey = "YBE_ImportPreview";
		/// <summary>BlendshapeEditor.uss.</summary>
		private const string SheetGuid = "7a44d12128fb40fabcec84b9d56ec731";

		// --- Window state (serialized so the target survives script reloads) ---
		[SerializeField] private GameObject avatarRoot;
		[SerializeField] private SkinnedMeshRenderer targetRenderer;
		private bool autoAssignRoot = true;

		private readonly List<BlendshapeSlot> slots = new List<BlendshapeSlot>();
		// Mesh the slots were built from; a mismatch triggers a rescan. A script reload must not keep it: the slots are gone then.
		[NonSerialized] private Mesh scannedMesh;
		private readonly List<string> groupNames = new List<string>(); // index 0 reserved for "View All"
		private int currentGroupIndex;

		private string searchFilter = "";

		// Tracks last checkbox click (display-list index) for shift-range selection.
		[NonSerialized] private int shiftAnchorDisplayIndex = -1;

		// Batch slider
		private float globalBatchValue;
		private bool batchIsSet; // By the user, since the last apply: 0 is a value too.

		private Page page = Page.Edit;
		private ExportMode exportMode = ExportMode.AllBlendshapes;
		private ImportMode importMode = ImportMode.Overlay;

		// Import preview state
		private AnimationClip importClip;
		private float importNormalizedTime;
		private bool importClipHasMultipleKeyframes;
		private bool importPreview = true; // The user's choice; inPreview tells whether one runs now.
		[NonSerialized] private bool inPreview;
		[NonSerialized] private bool previewHidden; // While a file is written.
		[NonSerialized] private Dictionary<int, float> previewSnapshot;
		private readonly List<RemapEntry> remapEntries = new List<RemapEntry>();
		private readonly HashSet<string> customImportNames = new HashSet<string>();
		private string customImportFilter = "";

		// --- Controls, made anew by Build ---
		[NonSerialized] private YanKField rendererField, rootField;
		[NonSerialized] private Button autoButton, revertButton, keepButton, cancelButton, applyButton, exportButton;
		[NonSerialized] private YanKTabs tabs;
		[NonSerialized] private VisualElement work, empty, foot, notice;
		[NonSerialized] private VisualElement[] pageBlocks;
		[NonSerialized] private bool shownEmpty;

		[MenuItem("Tools/Yan-K/Blendshape Editor")]
		public static void ShowWindow()
		{
			GetWindow<BlendshapeEditorTool>();
		}

		protected override void OnEnable()
		{
			base.OnEnable();
			minSize = new Vector2(320f, 420f);
			autoAssignRoot = EditorPrefs.GetBool(AutoAssignRootPrefKey, true);
			importPreview = EditorPrefs.GetBool(ImportPreviewPrefKey, true);
			Undo.undoRedoPerformed += TakeChanges;
			EditorSceneManager.sceneSaving += BeforeSceneSave;
			EditorSceneManager.sceneSaved += AfterSceneSave;
			PrefabStage.prefabSaving += BeforePrefabSave;
			PrefabStage.prefabSaved += AfterPrefabSave;
			EditorApplication.playModeStateChanged += EndPreviewForPlayMode;
		}

		protected override void OnDisable()
		{
			Undo.undoRedoPerformed -= TakeChanges;
			EditorSceneManager.sceneSaving -= BeforeSceneSave;
			EditorSceneManager.sceneSaved -= AfterSceneSave;
			PrefabStage.prefabSaving -= BeforePrefabSave;
			PrefabStage.prefabSaved -= AfterPrefabSave;
			EditorApplication.playModeStateChanged -= EndPreviewForPlayMode;
			// If user closes the window while previewing, restore original values.
			CancelPreview();
			base.OnDisable();
		}

		private void OnInspectorUpdate() => TakeChanges();

		private void OnHierarchyChange()
		{
			TakeChanges();
			RefreshHead();
		}

		// Picks up what changed elsewhere: undo, the Inspector, an Animation / Timeline preview, another mesh, deleted objects.
		private void TakeChanges()
		{
			var mesh = scannedMesh;
			bool changed = RefreshFromRenderer();
			RefreshUnsavedState();
			if (!ReferenceEquals(importClip, null) && importClip == null) ChangeClip(null);
			if (!ReferenceEquals(mesh, scannedMesh) || IsBuilt && IsEmpty != shownEmpty)
			{
				SyncImport();
				RefreshAll();
			}
			else if (changed) RefreshValues();
		}

		// --- Layout ---

		protected override void Build(VisualElement root)
		{
			YanKUI.AddSheet(root, SheetGuid);

			rendererField = new YanKField(typeof(SkinnedMeshRenderer), true, L("bseSMR", "Skinned Mesh Renderer"), picked =>
			{
				ChangeTargetRenderer(picked as SkinnedMeshRenderer);
				RefreshHead();
			}) { tooltip = L("bseSMR", "Skinned Mesh Renderer") };
			rootField = new YanKField(typeof(GameObject), true, L("bseRoot", "Avatar Root"), picked =>
			{
				ChangeAvatarRoot(picked as GameObject);
				RefreshHead();
			}) { tooltip = L("bseRoot", "Avatar Root") };
			autoButton = YanKUI.Button(null, L("bseAutoRoot", "Auto"), () =>
			{
				SetAutoAssignRoot(!autoAssignRoot);
				RefreshAll();
			}, L("bseAutoRootTip", "Takes the avatar the renderer belongs to."));
			root.Add(YanKUI.Head(YanKUI.Line(rendererField), YanKUI.Line(rootField, autoButton)));

			tabs = new YanKTabs(("options", L("bseEdit", "Edit")), ("import", L("bseImport", "Import")), ("export", L("bseExport", "Export")));
			tabs.Picked += index => OpenPage((Page)index);
			root.Add(tabs);

			pageBlocks = new[] { BuildBatch(), BuildImport(), BuildExport() };
			work = YanKUI.Box("yk-page", YanKUI.Block(pageBlocks));
			BuildLists(work);
			empty = YanKUI.Empty("face", null);
			// Built again for another language: what was still said is said in that one. What the user closed stays closed.
			bool said = notice != null && !notice.ClassListContains("yk-hidden");
			root.Add(Pages(work, empty));
			notice = root.Q(className: "yk-notice");
			if (said) SayAboutClip();

			revertButton = YanKUI.Button(null, L("bseCancelValues", "Revert"), CancelAllToDefault, L("bseCancelValuesTip", "Gives every changed blendshape its original value back."));
			keepButton = YanKUI.Primary(null, L("bseApplyValues", "Keep"), ApplyCurrentAsDefault, L("bseApplyValuesTip", "The values as they are now become the originals."));
			root.Add(foot = YanKUI.Foot(revertButton, YanKUI.Space(), keepButton));
		}

		/// <summary>
		/// The buttons of a choice are as wide as each other. Where a text doesn't fit that way each gets what its text needs, and
		/// those that still don't fit go below.
		/// </summary>
		private static void FitTexts(YanKChoice choice)
		{
			choice.RegisterCallback<GeometryChangedEvent>(_ =>
			{
				float widest = 0f;
				int count = choice.childCount;
				foreach (var button in choice.Children())
				{
					var label = button.Q<Label>();
					float text = label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
					var style = button.resolvedStyle;
					widest = Mathf.Max(widest, text + style.paddingLeft + style.paddingRight + style.borderLeftWidth + style.borderRightWidth);
				}
				choice.EnableInClassList("bse-uneven", widest * count > choice.contentRect.width);
			});
		}

		protected override void Built()
		{
			RefreshFromRenderer();
			SyncImport();
			RefreshUnsavedState();
			RefreshAll();
		}

		private void OpenPage(Page opened)
		{
			page = opened;
			// What was said is about the page that was open.
			Say(null);
			SyncImport();
			RefreshAll();
		}

		// --- Keeping it up to date ---

		private bool IsEmpty => targetRenderer == null || targetRenderer.sharedMesh == null;

		private void RefreshAll()
		{
			if (!IsBuilt) return;
			shownEmpty = IsEmpty;
			RefreshHead();
			tabs.Set((int)page);
			tabs.SetEnabled(!shownEmpty);
			for (int i = 0; i < pageBlocks.Length; i++) YanKUI.Show(pageBlocks[i], i == (int)page);
			YanKUI.Show(work, !shownEmpty);
			YanKUI.Show(empty, shownEmpty);
			empty.Q<Label>(className: "yk-empty__text").text = autoAssignRoot
				? L("bseNoSMRAuto", "Assign a SkinnedMeshRenderer above to begin.")
				: L("bseNoSMR", "Assign an Avatar Root and a SkinnedMeshRenderer above to begin.");
			// Import and Export have their buttons in their own block.
			YanKUI.Show(foot, page == Page.Edit);
			exportModes.Set((int)exportMode);
			RefreshImport();
			RefreshGroups();
			RefreshLists();
		}

		private void RefreshHead()
		{
			if (!IsBuilt) return;
			// What was deleted is not null for the fields.
			rendererField.SetValueWithoutNotify(targetRenderer != null ? targetRenderer : null);
			rootField.SetValueWithoutNotify(avatarRoot != null ? avatarRoot : null);
			rootField.SetEnabled(!autoAssignRoot);
			YanKUI.SetOn(autoButton, autoAssignRoot);
		}

		// Values, ticks and what can be pressed: at every step of a drag, so nothing is built here.
		private void RefreshValues()
		{
			if (!IsBuilt) return;
			foreach (var row in slotRows) row.Refresh();
			foreach (var row in curveRows) row.Refresh();
			RefreshCounts();
			RefreshButtons();
		}

		private void RefreshButtons()
		{
			switch (page)
			{
				case Page.Edit:
					bool edited = !shownEmpty && AnyModified();
					revertButton.SetEnabled(edited);
					keepButton.SetEnabled(edited);
					break;
				case Page.Import:
					cancelButton.SetEnabled(importClip != null);
					applyButton.SetEnabled(!shownEmpty && ImportChangesAnything());
					break;
				case Page.Export:
					int count = CountForExport(exportMode);
					YanKUI.SetText(exportButton, string.Format(L("bseExportButton", "Export {0}..."), count));
					exportButton.SetEnabled(!shownEmpty && count > 0);
					break;
			}
		}

		// --- Target changes ---

		// Manual root change. The renderer is kept only while it still lives under the new root.
		private void ChangeAvatarRoot(GameObject newRoot)
		{
			if (newRoot != null && newRoot.GetComponentInParent<Animator>() == null && newRoot.GetComponent<Animator>() == null)
			{
				if (!EditorUtility.DisplayDialog(
					L("bseNoAnimatorTitle", "No Animator"),
					L("bseNoAnimatorMsg", "The selected GameObject has no Animator. Animation paths may be incorrect. Continue anyway?"),
					"OK", "Cancel"))
					return;
			}

			var keptRenderer = newRoot != null && targetRenderer != null && targetRenderer.transform.IsChildOf(newRoot.transform)
				? targetRenderer
				: null;
			if (keptRenderer != targetRenderer && !ConfirmUnsavedEdits()) return;

			avatarRoot = newRoot;
			SetTargetRenderer(keptRenderer);
		}

		private void ChangeTargetRenderer(SkinnedMeshRenderer newSMR)
		{
			GameObject newRoot = avatarRoot;
			if (autoAssignRoot)
			{
				newRoot = newSMR != null ? FindAvatarRoot(newSMR.transform) : null;
			}
			else if (newSMR != null && avatarRoot != null && !newSMR.transform.IsChildOf(avatarRoot.transform))
			{
				EditorUtility.DisplayDialog(
					L("bseSMRNotInRootTitle", "Invalid SkinnedMeshRenderer"),
					L("bseSMRNotInRoot", "The SkinnedMeshRenderer must be a child of the Avatar Root."),
					"OK");
				return;
			}

			if (!ConfirmUnsavedEdits()) return;

			avatarRoot = newRoot;
			SetTargetRenderer(newSMR);
		}

		private void SetTargetRenderer(SkinnedMeshRenderer smr)
		{
			if (inPreview) CancelPreview();
			// A different target starts a new session (pending edits were resolved by ConfirmUnsavedEdits).
			if (smr != targetRenderer) ClearOriginals();
			targetRenderer = smr;
			shiftAnchorDisplayIndex = -1;
			RescanSlots();
			SyncImport();
			RefreshUnsavedState();
			RefreshAll();
		}

		private void SetAutoAssignRoot(bool value)
		{
			autoAssignRoot = value;
			EditorPrefs.SetBool(AutoAssignRootPrefKey, value);
			// The renderer stays the same, so edits stay in session; only the root is re-derived.
			if (value) avatarRoot = targetRenderer != null ? FindAvatarRoot(targetRenderer.transform) : null;
		}

		// --- Avatar root detection ---

		// Components that mark the top of an avatar, matched by type name so no SDK reference is needed.
		private static readonly HashSet<string> AvatarRootComponentNames = new HashSet<string>
		{
			"VRC_AvatarDescriptor", "VRCAvatarDescriptor", // VRChat
			"VRMMeta", "Vrm10Instance",                     // VRM 0.x / 1.0
			"CVRAvatar",                                    // ChilloutVR
		};

		/// <summary>
		/// Walks up from <paramref name="start"/> to the GameObject animations for this avatar are rooted at:
		/// the nearest avatar descriptor, else the outermost Animator with a humanoid Avatar (so an outfit's own
		/// Animator nested inside the avatar is skipped), else the nearest Animator with any valid Avatar,
		/// else the nearest Animator. Returns null when no candidate exists.
		/// </summary>
		private static GameObject FindAvatarRoot(Transform start)
		{
			Transform outermostHumanoid = null, nearestWithAvatar = null, nearestAnimator = null;
			for (var t = start; t != null; t = t.parent)
			{
				if (HasAvatarRootComponent(t)) return t.gameObject;

				var animator = t.GetComponent<Animator>();
				if (animator == null) continue;
				if (nearestAnimator == null) nearestAnimator = t;

				var avatar = animator.avatar;
				if (avatar == null || !avatar.isValid) continue;
				if (nearestWithAvatar == null) nearestWithAvatar = t;
				if (avatar.isHuman) outermostHumanoid = t;
			}

			var root = outermostHumanoid != null ? outermostHumanoid
				: nearestWithAvatar != null ? nearestWithAvatar
				: nearestAnimator;
			return root != null ? root.gameObject : null;
		}

		private static bool HasAvatarRootComponent(Transform t)
		{
			foreach (var component in t.GetComponents<MonoBehaviour>())
			{
				if (component == null) continue; // Missing script
				for (var type = component.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
				{
					if (AvatarRootComponentNames.Contains(type.Name)) return true;
				}
			}
			return false;
		}
	}
}
