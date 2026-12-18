using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Yan-K Pose Editor: poses humanoid avatars in the Scene view and saves each pose as a clip, the kind Idle Master takes
    /// as its source. This part is the window's life and the stage; the others are the frame (View), the characters, its pages
    /// (Body with Mix, Hands, Face), the files, Idle Master (Send) and the right-click menus and shortcuts (Menus).
    /// </summary>
    public sealed partial class PoseEditorWindow : EditorWindow
    {
        /// <summary>The whole name is for the window's title and the header; anywhere else it is <see cref="kName"/>.</summary>
        private const string kTitle = "Yan-K Pose Editor", kName = "Pose Editor";

        [SerializeField] private PoseStageDocument _doc;
        [SerializeField] private bool _editing = true;
        [SerializeField] private PosePage _page = PosePage.Body;
        /// <summary>The joints selected when the stage was last taken down, for after a script reload or Edit off and on.</summary>
        [SerializeField] private List<int> _wasSelected = new List<int>();
        [SerializeField] private int _wasActive = -1;

        /// <summary>Only while Edit is on.</summary>
        [NonSerialized] private PoseStage _stage;
        [NonSerialized] private PoseHandles _handles;
        [NonSerialized] private PoseAutosave _autosave;
        [NonSerialized] private bool _resume;

        /// <summary>The character the window shows: its part of the document, and while Edit is on the one that can be posed.</summary>
        private PoseActorData Data => _doc != null ? _doc.Active : null;
        private PoseActor Actor => _stage?.Active;
        private Animator Avatar => Data?.animator;
        private static bool Playing => EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Tools/Yan-K/Pose Editor")]
        private static void Open()
        {
            var window = GetWindow<PoseEditorWindow>();
            window.minSize = new Vector2(320f, 448f);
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
            _autosave = new PoseAutosave(_doc);
            _left = PoseAutosave.Left;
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
            PoseView.Changed += OnOptions;
            YanKLocalization.LanguageChanged += OnLanguage;
            IdleMasterLink.PreviewAsked += HandOver;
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
            PoseView.Changed -= OnOptions;
            YanKLocalization.LanguageChanged -= OnLanguage;
            IdleMasterLink.PreviewAsked -= HandOver;
            EndStage();
            _autosave?.Flush();
        }

        private void OnDestroy()
        {
            // Closed by the user, who was asked about what isn't saved.
            _autosave?.Discard();
            if (_doc == null) return;
            Undo.ClearUndo(_doc);
            DestroyImmediate(_doc);
        }

        private void Resume()
        {
            _resume = false;
            if (_editing && _stage == null) StartStage();
        }

        /// <summary>A humanoid avatar standing in a scene.</summary>
        private static bool IsAvatar(Animator animator) => animator != null && !EditorUtility.IsPersistent(animator) && animator.avatar != null && animator.avatar.isHuman;

        private static Animator FromSelection() => UnityEditor.Selection.activeGameObject is GameObject go && go.GetComponentInParent<Animator>(true) is Animator animator && IsAvatar(animator) ? animator : null;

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
            _autosave.Tick();
            if (_stage == null) return;
            // First: it lets go of the avatars that were deleted.
            _stage.Tick();
            // Taken over by another preview, or no avatar is left.
            if (_stage.IsValid && _stage.Preview.IsActive) TickScene();
            else StopEditing(_stage.Actors.Count == 0 ? NoAvatar : Taken);
        }

        private static string NoAvatar => T("ypeMissingAvatarTip", "Its avatar isn't in the scene");
        private static string Taken => T("ypeEditTaken", "Edit is off: another preview started");

        // ── The stage ──

        private void StartStage()
        {
            EndStage();
            if (!Playing && _doc.actors.Exists(d => d.animator != null))
            {
                // First the avatars back from any other preview, then read.
                PosePreview.StopOthers();
                _stage = new PoseStage(_doc);
                if (_stage.Error != null) Say(_stage.Error);
                if (_stage.Actors.Count == 0) EndStage();
            }
            if (_stage == null)
            {
                RefreshState();
                return;
            }
            OnOptions();
            _handles = new PoseHandles(_stage) { Page = _page };
            _handles.RightClicked += OnSceneMenu;
            _stage.Changed += Refresh;
            _stage.Changed += _autosave.Touch;
            _stage.Selected += OnPicked;
            _stage.ActorsChanged += RefreshState;
            _stage.Compared += RefreshFoot;
            if (!_stage.Preview.Start())
            {
                Say(T("ypeOtherPreview", "Another preview is running"));
                StopEditing();
                return;
            }
            _stage.Refresh();
            if (!PoseHandles.Moves && !PoseHandles.Turns) Tools.current = Tool.Move;
            if (_wasActive == Actor.Id && _wasSelected.Count > 0) _stage.Select(Actor, _wasSelected);
            BeginScene();
            RefreshState();
        }

        private void EndStage()
        {
            if (_stage == null) return;
            EndScene();
            _wasSelected.Clear();
            if (Actor != null && _stage.Primary != PoseStage.EyeTarget) _wasSelected.AddRange(_stage.Selection);
            _wasActive = Actor != null ? Actor.Id : -1;
            TakeGroups(null);
            _stage.Dispose();
            _stage = null;
            _handles = null;
            Tools.hidden = false;
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        /// <param name="why">For the user to read when it wasn't them who switched it off.</param>
        private void StopEditing(string why = null)
        {
            _editing = false;
            EndStage();
            RefreshState();
            if (why != null) Say(why);
        }

        private void SetEditing(bool on)
        {
            _editing = on;
            Say(null);
            if (!on) StopEditing();
            else
            {
                StartStage();
                // Never without a word.
                if (_stage == null && _problem == null) Say(Playing ? T("ypeNotInPlayMode", "Not in Play Mode") : NoAvatar);
            }
        }

        /// <summary>The switches of the posing take effect at once, and what shows them follows.</summary>
        private void OnOptions()
        {
            if (_stage != null)
            {
                _stage.Symmetry = PoseView.Symmetry;
                _stage.SymmetryExtras = PoseView.SymmetryExtras;
                _stage.Limits = PoseView.Limits;
                _stage.HipsFollow = PoseView.HipsFollow;
                _stage.ShouldersFollow = PoseView.ShouldersFollow;
                _stage.Softness = PoseView.Softness;
                _stage.ChainsFollow = PoseView.ChainsFollow;
                _stage.HeadFollows = PoseView.HeadFollows ? PoseView.HeadFollowsBy.Value / 100f : 0f;
            }
            RefreshOptions();
        }

        private void OnUndoRedo()
        {
            // It is back.
            if (_problem != null && _problem == NoAvatar && Avatar != null) Say(null);
            if (_stage != null)
            {
                bool mixing = _wasMixing;
                _stage.Sync();
                if (_stage.Actors.Count == 0) EndStage();
                else
                {
                    // A mix is back: its list too.
                    if (IsBuilt && !mixing && !_mixOpen && Actor.IsMixing) OpenMix(true);
                    return;
                }
            }
            else if (_editing && !Playing && _doc.actors.Exists(d => d.animator != null))
            {
                // The last character was taken off, and is back.
                StartStage();
                return;
            }
            RefreshState();
        }

        private void OnScene(SceneView view)
        {
            if (_stage == null || !_stage.IsValid || !_stage.Preview.IsActive) return;
            // Unity's own gizmo would move an avatar or a bone for real.
            Tools.hidden = _stage.Primary != PoseStage.Nothing || _stage.Owner(UnityEditor.Selection.activeTransform) != null;
            if (Comparing)
            {
                OnCompareScene();
                return;
            }
            SceneCommands(Event.current);
            _handles.OnSceneGUI(view);
        }

        /// <summary>A bone picked in the Hierarchy is picked here too; with no avatar yet, so is an avatar.</summary>
        private void OnSelection()
        {
            if (_stage == null)
            {
                if (Avatar == null && !_emptied && FromSelection() is Animator animator) SetAvatar(animator);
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
