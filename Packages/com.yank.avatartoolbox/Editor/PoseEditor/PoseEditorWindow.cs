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
        /// <summary>A window was there since Unity was started.</summary>
        private const string kStartedKey = "YanK.PoseEditor.Started";

        [SerializeField] private PoseStageDocument _doc;
        /// <summary>The document's name. A layout file only keeps this of it: the window that comes out of one finds its document by it (<see cref="PoseKeeper"/>).</summary>
        [SerializeField] private string _docName;
        /// <summary>
        /// Switched on by the user, by the button or by putting a character or a clip here. Whatever ends Edit switches it off: apart from a reload of the
        /// scripts it never comes back by itself.
        /// </summary>
        [SerializeField] private bool _editing;
        [SerializeField] private PosePage _page = PosePage.Body;
        /// <summary>The joints selected when the stage was last taken down, for after a script reload or Edit off and on.</summary>
        [SerializeField] private List<int> _wasSelected = new List<int>();
        [SerializeField] private int _wasActive = -1;

        /// <summary>A character that was given another avatar, which its pose has yet to be fitted to.</summary>
        [Serializable]
        private struct Fitting
        {
            public int id;
            public Animator animator;
        }

        [SerializeField] private List<Fitting> _toFit = new List<Fitting>();

        /// <summary>Only while Edit is on.</summary>
        [NonSerialized] private PoseStage _stage;
        [NonSerialized] private PoseHandles _handles;
        [NonSerialized] private PoseAutosave _autosave;
        [NonSerialized] private bool _resume;
        /// <summary>A window that is maximized while this one is there all the same: not the reason for this one to go.</summary>
        [NonSerialized] private EditorWindow _maximized;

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
            // When this window stops being maximized Unity builds a second one from the layout's file, and destroys that one right away.
            // Nothing of the first one's is for that.
            var others = Array.FindAll(Resources.FindObjectsOfTypeAll<PoseEditorWindow>(), w => w != this);
            if (!Array.Exists(others, w => w._stage != null)) PosePreview.StopLeftovers();
            if (Array.Exists(others, w => w._doc == _doc)) _doc = null;
            var kept = string.IsNullOrEmpty(_docName) || Array.Exists(others, w => w._docName == _docName) ? null : PoseKeeper.Take(_docName, _doc != null);
            if (_doc == null) _doc = kept;
            // Undo may have changed it while no window was there to follow.
            if (kept != null) _doc.Settle();
            if (_doc == null)
            {
                _doc = CreateInstance<PoseStageDocument>();
                _doc.hideFlags = HideFlags.HideAndDontSave;
                _doc.name = kName;
            }
            // One of its own.
            if (_doc.name == kName) _doc.name += " " + Guid.NewGuid().ToString("N");
            if (_docName != _doc.name)
            {
                // What the window has kept was of another one.
                _wasSelected.Clear();
                _toFit.Clear();
                _docName = _doc.name;
            }
            _maximized = PoseKeeper.Maximized(this);
            _autosave = new PoseAutosave(_doc);
            // Its last window may have given its file up (SaveChanges).
            if (kept != null) _autosave.Touch();
            _left = PoseAutosave.Left;
            if (kept == null && Avatar == null && FromSelection() is Animator picked)
            {
                if (Data == null) _doc.Add(picked);
                // A pose that has lost its avatar goes on with this one.
                else if (!Playing && !_doc.actors.Exists(d => d.animator == picked)) Put(Data, picked);
            }
            SceneView.duringSceneGui += OnScene;
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += OnPlayMode;
            UnityEditor.Selection.selectionChanged += OnSelection;
            Undo.undoRedoPerformed += OnUndoRedo;
            PoseView.Changed += OnOptions;
            YanKLocalization.LanguageChanged += OnLanguage;
            IdleMasterLink.PreviewAsked += HandOver;
            BuildLink.Starting += OnBuildStarting;
            BuildLink.Copied += OnAvatarCopied;
            EditorApplication.quitting += PoseKeeper.Quit;
            YanKUpdateChecker.CheckOnWindowOpen();
            // The layout Unity starts with has it as it was when Unity was closed.
            if (!SessionState.GetBool(kStartedKey, false)) _editing = false;
            SessionState.SetBool(kStartedKey, true);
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
            BuildLink.Starting -= OnBuildStarting;
            BuildLink.Copied -= OnAvatarCopied;
            EditorApplication.quitting -= PoseKeeper.Quit;
            EndStage();
            _autosave?.Flush();
        }

        private void OnDestroy()
        {
            if (_doc == null) return;
            var over = PoseKeeper.Maximized(this);
            if (over == _maximized) over = null;
            if (over != null) _autosave?.Keep();
            // Unity destroys the second window at once that it builds when this one stops being maximized: that one had no stage.
            if (over == null && _hadTurn) SceneTurn.PoseEditor.Leave();
            // Whether the user has closed it shows with the next update.
            PoseKeeper.Keep(_doc, over);
        }

        private void Resume()
        {
            _resume = false;
            if (_editing && _stage == null) StartStage();
            if (IsBuilt) return;
            // A tab behind another one is only built once it shows, but Unity asks about its poses all the same.
            hasUnsavedChanges = _doc.Edited;
            if (hasUnsavedChanges) saveChangesMessage = T("ypeUnsaved", "Poses that are not saved to a clip:") + "\n" + string.Join("\n", _doc.actors.FindAll(d => d.edited).ConvertAll(NameOf));
        }

        /// <summary>A humanoid avatar standing in a scene.</summary>
        private static bool IsAvatar(Animator animator) => animator != null && !EditorUtility.IsPersistent(animator) && animator.avatar != null && animator.avatar.isHuman;

        private static Animator FromSelection() => UnityEditor.Selection.activeGameObject is GameObject go && go.GetComponentInParent<Animator>(true) is Animator animator && IsAvatar(animator) ? animator : null;

        private void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode && _editing) StopEditing();
            else RefreshState();
        }

        /// <summary>The VRChat SDK is about to copy an avatar: they all have to stand as in the scene.</summary>
        private void OnBuildStarting()
        {
            if (_editing) StopEditing();
        }

        /// <summary>NDMF only tells once it has copied an avatar, so the copy is put right too.</summary>
        private void OnAvatarCopied(GameObject copy)
        {
            var original = _stage?.Preview.OriginalOf(copy.transform);
            if (original == null) return;
            StopEditing();
            PosePreview.Align(original, copy.transform);
        }

        private void Tick()
        {
            if (_resume) Resume();
            if (Tools.current != _shownTool) RefreshTools();
            _autosave.Tick();
            // The component may also come and go in the Inspector, or by Undo.
            if (_viewPanel != null && ShowsInGame != _shownInGame)
            {
                _shownInGame = !_shownInGame;
                _viewPanel.Refresh();
            }
            if (_maximized != null && !_maximized.maximized) _maximized = null;
            if (_maximized == null && focusedWindow != null && focusedWindow != this && focusedWindow.maximized) _maximized = focusedWindow;
            if (_stage == null) return;
            // Another tool has the Scene view. What is held is finished first: else the mouse would never be let go.
            SceneTurn.PoseEditor.Look();
            if (SceneTurn.PoseEditor.Yields && !_handles.IsHeld)
            {
                SetEditing(false);
                return;
            }
            // First: it lets go of the avatars that were deleted.
            _stage.Tick();
            // Taken over by another preview, or no avatar is left.
            if (_stage.IsValid && _stage.Preview.IsActive)
            {
                TickScene();
                TickTarget();
            }
            else StopEditing(_stage.Actors.Count == 0 ? NoAvatar : Taken);
        }

        private static string NoAvatar => T("ypeMissingAvatarTip", "Its avatar isn't in the scene");
        private static string Taken => T("ypeEditTaken", "Edit is off: another preview started");

        // ── The stage ──

        private void StartStage()
        {
            EndStage();
            Dictionary<int, KeyTarget> targets = null;
            if (!Playing && _doc.actors.Exists(d => d.animator != null))
            {
                // Not to save with Edit off: what is to be saved is the pose that is here.
                if (_editing) targets = PoseStage.TargetsOf(_doc);
                // First the avatars back from any other preview, then read.
                PosePreview.StopOthers();
                _stage = new PoseStage(_doc);
                if (_stage.Error != null) Say(_stage.Error);
                if (_stage.Actors.Count == 0) EndStage();
            }
            if (_stage == null)
            {
                _editing = false;
                RefreshState();
                return;
            }
            OnOptions();
            _handles = new PoseHandles(_stage) { Page = _page };
            _handles.RightClicked += OnSceneMenu;
            _stage.Changed += Refresh;
            _stage.Changed += _autosave.Touch;
            _stage.Selected += OnPicked;
            _stage.Selected += KeepSelection;
            _stage.ActorsChanged += RefreshState;
            _stage.Compared += RefreshFoot;
            if (!_stage.Preview.Start())
            {
                Say(T("ypeOtherPreview", "Another preview is running"));
                StopEditing();
                return;
            }
            FitAvatars();
            _stage.Refresh();
            if (targets != null) _stage.Follow(targets);
            if (!PoseHandles.Moves && !PoseHandles.Turns) Tools.current = Tool.Move;
            if (_wasActive == Actor.Id && _wasSelected.Count > 0) _stage.Select(Actor, _wasSelected);
            KeepSelection();
            BeginScene();
            RefreshState();
        }

        private void EndStage()
        {
            if (_stage == null) return;
            EndScene();
            KeepSelection();
            TakeGroups(null);
            _stage.Dispose();
            _stage = null;
            _handles = null;
            HideTool(false);
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        /// <summary>Each time it changes: a layout file is written while the stage is still there.</summary>
        private void KeepSelection()
        {
            _wasSelected.Clear();
            if (Actor != null && _stage.Primary != PoseStage.EyeTarget) _wasSelected.AddRange(_stage.Selection);
            _wasActive = Actor != null ? Actor.Id : -1;
        }

        /// <param name="why">For the user to read when it wasn't them who switched it off.</param>
        private void StopEditing(string why = null)
        {
            _editing = false;
            EndStage();
            SceneTurn.PoseEditor.Leave();
            RefreshState();
            if (why != null) Say(why);
        }

        private void SetEditing(bool on)
        {
            _editing = on;
            Say(null);
            if (!on)
            {
                // One by the mouse wheel may only just be over.
                _stage?.KeyDue();
                StopEditing();
            }
            // Another tool only just took the Scene view.
            else if (_stage != null) SceneTurn.PoseEditor.Take();
            else
            {
                StartStage();
                if (_stage != null) SceneTurn.PoseEditor.Take();
                // Never without a word.
                if (_stage == null && _problem == null) Say(Playing ? T("ypeNotInPlayMode", "Not in Play Mode") : NoAvatar);
            }
        }

        /// <summary>The switches of the posing take effect at once, and what shows them follows.</summary>
        private void OnOptions()
        {
            if (_stage != null)
            {
                _stage.AutoKey = PoseView.AutoKey;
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
            // Before anything asks what is unsaved, and also without a stage.
            _doc.Settle();
            // It is back.
            if (_problem != null && _problem == NoAvatar && Avatar != null) Say(null);
            // The same characters may have other avatars.
            _unsaved = null;
            if (_stage != null)
            {
                bool mixing = _wasMixing;
                _stage.Undone();
                FitAvatars();
                if (_stage.Actors.Count == 0) StopEditing();
                else
                {
                    // A mix is back: its list too.
                    if (IsBuilt && !mixing && !_mixOpen && Actor.IsMixing) OpenMix(true);
                    return;
                }
            }
            RefreshState();
            // What was saved may be unsaved again.
            _autosave.Touch();
        }

        private void OnScene(SceneView view)
        {
            if (_stage == null || !_stage.IsValid || !_stage.Preview.IsActive) return;
            var type = Event.current.type;
            if (type == EventType.Layout) SceneTurn.PoseEditor.Look();
            // What is held is finished first: else the mouse would never be let go.
            if (SceneTurn.PoseEditor.Yields && !_handles.IsHeld)
            {
                if (type == EventType.Repaint) SceneTurn.PoseEditor.Watch();
                return;
            }
            // Unity's own gizmo would move an avatar or a bone for real.
            HideTool(_stage.Primary != PoseStage.Nothing || _stage.Owner(UnityEditor.Selection.activeTransform) != null);
            if (Comparing) OnCompareScene();
            else
            {
                SceneCommands(Event.current);
                _handles.OnSceneGUI(view);
            }
            if (type == EventType.Repaint) SceneTurn.PoseEditor.Drew();
        }

        /// <summary>Only what was hidden here is shown again: another tool may have hidden it meanwhile.</summary>
        private void HideTool(bool on)
        {
            if (on || _toolHidden) Tools.hidden = on;
            _toolHidden = on;
        }
        [NonSerialized] private bool _toolHidden;

        /// <summary>A bone picked in the Hierarchy is picked here too; with no avatar yet, so is an avatar.</summary>
        private void OnSelection()
        {
            if (_stage == null)
            {
                // In Play Mode the avatars of the scene may only be gone until it ends.
                if (Avatar == null && !_emptied && (Data == null || !Playing) && FromSelection() is Animator animator) SetAvatar(animator, false);
                return;
            }
            // What is selected here is to be there when the Scene view is back.
            if (SceneTurn.PoseEditor.Yields) return;
            var active = UnityEditor.Selection.activeTransform;
            var owner = _stage.Owner(active);
            if (active == null || owner != null && active == owner.Rig.Animator.transform) return;
            var link = owner?.Rig.Find(active);
            if (link != null && (link.IsHuman || link.Skinned)) _stage.Select(owner, link.Index);
            else _stage.ClearSelection();
        }
    }
}
