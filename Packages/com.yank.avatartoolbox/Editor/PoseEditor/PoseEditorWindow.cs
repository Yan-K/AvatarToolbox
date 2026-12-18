using System;
using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Yan-K Pose Editor: poses humanoid avatars in the Scene view and saves each pose as a clip, the kind Idle Master takes
    /// as its source. This part is the window's life and the stage; the others are the frame (View), its sections (Body,
    /// Hands, Face) and the files (Files).
    /// </summary>
    public sealed partial class PoseEditorWindow : EditorWindow
    {
        /// <summary>The whole name is for the window's title and the header; anywhere else it is <see cref="kName"/>.</summary>
        private const string kTitle = "Yan-K Pose Editor", kName = "Pose Editor";
        /// <summary>Idle Master's window, by name only: the two tools share nothing but clips.</summary>
        private const string kIdleMaster = "YanK.IdleMasterWindow";

        [SerializeField] private PoseStageDocument _doc;
        [SerializeField] private bool _editing = true;

        /// <summary>Only while Edit is on.</summary>
        [NonSerialized] private PoseStage _stage;
        [NonSerialized] private PoseHandles _handles;
        [NonSerialized] private string _error;
        [NonSerialized] private bool _resume;

        /// <summary>The character the window shows: its part of the document, and while Edit is on the one that can be posed.</summary>
        private PoseActorData Data => _doc != null ? _doc.Active : null;
        private PoseActor Actor => _stage?.Active;
        private Animator Avatar => Data?.animator;

        [MenuItem("Tools/Yan-K/Pose Editor")]
        private static void Open()
        {
            var window = GetWindow<PoseEditorWindow>();
            window.minSize = new Vector2(330f, 448f);
            window.Show();
        }

        // ── Life of the window ──

        private void OnEnable()
        {
            titleContent = new GUIContent(kTitle, EditorGUIUtility.IconContent("AvatarSelector").image);
            PosePreview.StopLeftovers();
            if (_doc == null)
            {
                _doc = CreateInstance<PoseStageDocument>();
                _doc.hideFlags = HideFlags.HideAndDontSave;
                _doc.name = kName;
            }
            if (Avatar == null && FromSelection() is Animator picked)
            {
                // A pose that has lost its avatar goes on with this one.
                if (Data != null) Data.animator = picked;
                else _doc.Add(picked);
            }
            SceneView.duringSceneGui += OnScene;
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += OnPlayMode;
            UnityEditor.Selection.selectionChanged += OnSelection;
            Undo.undoRedoPerformed += OnUndoRedo;
            YanKLocalization.LanguageChanged += OnLanguage;
            YanKUpdateChecker.CheckOnWindowOpen();
            // On the next update: after a script reload other windows may still be giving the avatar back.
            _resume = true;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnScene;
            EditorApplication.update -= Tick;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            UnityEditor.Selection.selectionChanged -= OnSelection;
            Undo.undoRedoPerformed -= OnUndoRedo;
            YanKLocalization.LanguageChanged -= OnLanguage;
            EndStage();
        }

        private void OnDestroy()
        {
            if (_doc == null) return;
            Undo.ClearUndo(_doc);
            DestroyImmediate(_doc);
        }

        private void Resume()
        {
            _resume = false;
            if (_editing && _stage == null) StartStage();
        }

        private static Animator FromSelection()
        {
            var go = UnityEditor.Selection.activeGameObject;
            var animator = go != null ? go.GetComponentInParent<Animator>(true) : null;
            return animator != null && !EditorUtility.IsPersistent(animator) && animator.avatar != null && animator.avatar.isHuman ? animator : null;
        }

        private void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) EndStage();
            else if (change == PlayModeStateChange.EnteredEditMode) Resume();
            RefreshState();
        }

        private void Tick()
        {
            if (_resume) Resume();
            if (Tools.current != _shownTool) RefreshTools();
            if (_stage == null) return;
            // First: it lets go of the avatars that were deleted.
            _stage.Tick();
            // Taken over by another preview, or no avatar is left.
            if (!_stage.IsValid || !_stage.Preview.IsActive) StopEditing();
            // Idle Master shows its idle on the same avatars: going to its window hands them over.
            else if (focusedWindow != null && focusedWindow.GetType().FullName == kIdleMaster) StopEditing();
        }

        // ── The stage ──

        private void StartStage()
        {
            EndStage();
            _error = null;
            if (!EditorApplication.isPlayingOrWillChangePlaymode && _doc.actors.Exists(d => d.animator != null))
            {
                // First the avatars back from any other preview, then read.
                PosePreview.StopOthers();
                _stage = new PoseStage(_doc);
                PoseView.Changed += OnOptions;
                OnOptions();
                _error = _stage.Error;
                if (_stage.Actors.Count == 0) EndStage();
            }
            if (_stage == null)
            {
                RefreshState();
                return;
            }
            _handles = new PoseHandles(_stage);
            _stage.Changed += Refresh;
            _stage.Selected += OnBoneSelected;
            _stage.ActorsChanged += RefreshState;
            if (!_stage.Preview.Start())
            {
                _error = T("ypeOtherPreview", "Another preview is running.");
                StopEditing();
                return;
            }
            _stage.Refresh();
            if (!PoseHandles.Moves && !PoseHandles.Turns) Tools.current = Tool.Move;
            if (_picker != null) _picker.Stage = _stage;
            OnBoneSelected();
            RefreshState();
        }

        private void EndStage()
        {
            if (_stage == null) return;
            PoseView.Changed -= OnOptions;
            _stage.Dispose();
            _stage = null;
            _handles = null;
            Tools.hidden = false;
            if (_picker != null) _picker.Stage = null;
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        /// <summary>The switches of the posing take effect at once; the picture has the colours chosen.</summary>
        private void OnOptions()
        {
            _stage.Symmetry = PoseView.Symmetry;
            _stage.Limits = PoseView.Limits;
            _stage.HipsFollow = PoseView.HipsFollow;
            _stage.ShouldersFollow = PoseView.ShouldersFollow;
            _picker?.MarkDirtyRepaint();
        }

        private void StopEditing()
        {
            _editing = false;
            EndStage();
            OnBoneSelected();
            RefreshState();
        }

        private void SetEditing(bool on)
        {
            _editing = on;
            if (on) StartStage();
            else StopEditing();
        }

        /// <summary>Another avatar in the same place: a loaded or edited pose goes over to it, an untouched scene pose doesn't.</summary>
        private void SetAvatar(Animator avatar)
        {
            if (avatar == Avatar) return;
            EndStage();
            _editing = true;
            var last = Data;
            if (last == null)
            {
                _doc.Add(avatar);
                StartStage();
                return;
            }
            var next = _doc.Create(avatar);
            _doc.Replace(last, next);
            StartStage();
            if (_stage == null)
            {
                // Nothing to pose: the pose waits for an avatar that can take it.
                last.animator = avatar;
                _doc.Replace(next, last);
                OnBoneSelected();
                RefreshState();
                return;
            }
            if (last.clip != null || last.edited)
            {
                Actor.Load(last.pose, last.kept, last.clip, last.frame, null);
                Data.edited = last.edited;
                Refresh();
            }
            Undo.ClearUndo(_doc);
        }

        private void OnUndoRedo()
        {
            if (_stage != null) _stage.Sync();
            else RefreshState();
        }

        private void OnScene(SceneView view)
        {
            if (_stage == null || !_stage.IsValid || !_stage.Preview.IsActive) return;
            // Unity's own gizmo would move an avatar or a bone for real.
            Tools.hidden = _stage.Primary != PoseStage.Nothing || _stage.Owner(UnityEditor.Selection.activeTransform) != null;
            _handles.OnSceneGUI(view);
        }

        /// <summary>A bone picked in the Hierarchy is picked here too; with no avatar yet, so is an avatar.</summary>
        private void OnSelection()
        {
            if (_stage == null)
            {
                if (Avatar == null && FromSelection() is Animator animator) SetAvatar(animator);
                return;
            }
            var active = UnityEditor.Selection.activeTransform;
            var owner = _stage.Owner(active);
            if (active == null || owner != null && active == owner.Rig.Animator.transform) return;
            var link = owner?.Rig.Find(active);
            if (link != null && (link.IsHuman || link.Skinned)) _stage.Select(owner, link.Index);
            else _stage.ClearSelection();
        }
    }
}
