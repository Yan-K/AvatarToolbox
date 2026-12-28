using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>Something that is on or off: one for all places that show it, the Scene view's toolbar, the eye's panel and the menus.</summary>
    internal sealed class PoseSwitch
    {
        private readonly Func<string> _label, _tip;
        private readonly Func<bool> _isOn, _canSet;
        public readonly string Icon;
        public readonly Action<bool> Set;

        public PoseSwitch(string icon, Func<string> label, Func<string> tip, Func<bool> isOn, Func<bool> canSet, Action<bool> set)
        {
            Icon = icon;
            _label = label;
            _tip = tip;
            _isOn = isOn;
            _canSet = canSet;
            Set = set;
        }

        public string Label => _label();
        public string Tip => _tip();
        public bool IsOn => _isOn();
        public bool CanSet => _canSet();
    }

    /// <summary>What the window does in the Scene view beside the handles: the starting poses, the characters alone, and the toolbar there.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kOnlyKey = "YanK.PoseEditor.OnlyCharacters", kStartKey = "Pose Editor/Show Loaded Pose";

        /// <summary>The window whose characters are being posed, or null. Only one can: Unity runs one preview at a time.</summary>
        internal static PoseEditorWindow Editing { get; private set; }

        /// <summary>One of the switches below, or <see cref="Editing"/>, may have changed.</summary>
        internal static event Action SceneChanged;

        internal static readonly PoseSwitch EditSwitch = new PoseSwitch("power", () => T("ypeEdit", "Edit"), () => T("ypeEditTip", "Pose the avatar in the Scene view. Off, it stands as in the scene."),
            () => Editing != null && Editing.HasScene, () => Editing != null, on => Editing?.SetEditing(on));
        internal static readonly PoseSwitch SymmetrySwitch = new PoseSwitch("symmetry", () => T("ypeSymmetry", "Symmetry"), () => T("ypeSymmetryTip", "The other arm or leg does the same"),
            () => PoseView.Symmetry, () => true, on => PoseView.Symmetry = on);
        internal static readonly PoseSwitch StartSwitch = new PoseSwitch("compare", () => T("ypeLoadedPose", "Loaded Pose"), () => T("ypeStartPoseTip", "Shows the poses as they were loaded. Nothing can be edited meanwhile."),
            () => Editing != null && Editing.Comparing, () => Editing != null && Editing.HasScene, on => Editing?.Compare(on));
        internal static readonly PoseSwitch OnlySwitch = new PoseSwitch("only", () => T("ypeOnlyCharacters", "Only the Characters"),
            () => Editing != null && Editing._isolation.IsTaken ? T("ypeIsolatedTip", "The Scene view is isolated already") : T("ypeOnlyCharactersTip", "Hides everything else in the Scene view until Edit is off"),
            () => Editing != null && Editing._isolation.IsOn, () => Editing != null && Editing.HasScene && !Editing._isolation.IsTaken, on => Editing?.SetOnlyCharacters(on));

        [NonSerialized] private readonly PoseIsolation _isolation = new PoseIsolation();
        [NonSerialized] private (bool on, bool taken) _shownIsolation;
        /// <summary>The window the key for the starting pose was pressed in, while it is down.</summary>
        [NonSerialized] private EditorWindow _heldIn;
        /// <summary>The starting poses only show while that key or the toolbar's button is held down. Letting go is the way back, so nothing is said about it.</summary>
        [NonSerialized] private bool _held;

        /// <summary>For the button that has to be held down, with the key as the user has set it.</summary>
        internal static string HoldTip => T("ypeHoldStartTip", "Hold to see the poses as they were loaded") + KeyOf(kStartKey);

        private static string KeyOf(string shortcut)
        {
            string key = ShortcutManager.instance.GetAvailableShortcutIds().Contains(shortcut) ? ShortcutManager.instance.GetShortcutBinding(shortcut).ToString() : string.Empty;
            return key.Length > 0 ? " (" + key + ")" : string.Empty;
        }

        // ── With the stage ──

        /// <summary>Edit is on, for the user: the stage is there, and no other tool has the Scene view.</summary>
        private bool HasScene => _stage != null && !SceneTurn.PoseEditor.Yields;

        /// <summary>This window's stage was in the Scene view.</summary>
        [NonSerialized] private bool _hadTurn;

        /// <summary>
        /// Another tool took the Scene view, or it is back. Edit shows off meanwhile, but isn't: the poses, what is selected and the avatars' preview stay.
        /// </summary>
        private void OnTurn()
        {
            if (HasScene) ShowOnlyCharacters();
            else
            {
                HideTool(false);
                _isolation.Stop();
                _shownIsolation = default;
            }
            RefreshState();
        }

        private void ShowOnlyCharacters()
        {
            if (SessionState.GetBool(kOnlyKey, false)) SetOnlyCharacters(true);
        }

        /// <summary>The stage is up and shows its poses.</summary>
        private void BeginScene()
        {
            Editing = this;
            _stage.Compared += OnCompared;
            _stage.ActorsChanged += OnCharacters;
            EditorApplication.focusChanged += OnEditorFocus;
            EditorApplication.quitting += _isolation.Stop;
            // Not for a stage that is only borrowed to save with.
            if (!_editing) return;
            _hadTurn = true;
            SceneTurn.PoseEditor.Join();
            SceneTurn.PoseEditor.Changed += OnTurn;
            if (HasScene) ShowOnlyCharacters();
        }

        /// <summary>Before the stage goes, for whatever reason: Edit off, the window closed, scripts reloading, play mode.</summary>
        private void EndScene()
        {
            EditorApplication.focusChanged -= OnEditorFocus;
            EditorApplication.quitting -= _isolation.Stop;
            SceneTurn.PoseEditor.Changed -= OnTurn;
            _isolation.Stop();
            _shownIsolation = default;
            _heldIn = null;
            _held = false;
            if (Editing == this) Editing = null;
            SceneChanged?.Invoke();
        }

        /// <summary>Once per editor update while Edit is on.</summary>
        private void TickScene()
        {
            // Also while no Scene view is open: the window shows it.
            SceneTurn.PoseEditor.Look();
            if (Comparing && (!InternalEditorUtility.isApplicationActive || _heldIn != null && focusedWindow != _heldIn)) Compare(false);
            var isolation = (_isolation.IsOn, _isolation.IsTaken);
            if (isolation == _shownIsolation) return;
            // Ended in the Scene view or by another stage: then it stays off.
            if (_shownIsolation.on) SessionState.EraseBool(kOnlyKey);
            _shownIsolation = isolation;
            RefreshScene();
        }

        private void OnCharacters()
        {
            _stage.ShowPose();
            if (_isolation.IsOn) _isolation.Start(_stage.Actors.Select(a => a.Rig.Animator.gameObject));
        }

        /// <summary>What can't be used meanwhile, and what shows the switches.</summary>
        private void RefreshScene()
        {
            if (IsBuilt)
            {
                _clipField.parent.SetEnabled(!Comparing);
                _pages.SetEnabled(!Comparing);
                _viewPanel?.Refresh();
            }
            SceneChanged?.Invoke();
        }

        // ── Only the characters ──

        /// <summary>Kept until Unity is closed, also while Edit is off.</summary>
        private void SetOnlyCharacters(bool on)
        {
            if (on) on = _stage != null && _isolation.Start(_stage.Actors.Select(a => a.Rig.Animator.gameObject));
            else _isolation.Stop();
            if (on) SessionState.SetBool(kOnlyKey, true);
            else SessionState.EraseBool(kOnlyKey);
            _shownIsolation = (_isolation.IsOn, _isolation.IsTaken);
            SceneView.RepaintAll();
            RefreshScene();
        }

        // ── The skeletons in the Game view ──

        [NonSerialized] private bool _shownInGame;

        private PoseSwitch GameSwitch => new PoseSwitch(null, () => T("ypeShowGameSkeleton", "Show Skeleton in Game View"), () => null, () => ShowsInGame, () => InScene.Any(), ShowInGame);

        private IEnumerable<Animator> InScene => _doc == null ? Enumerable.Empty<Animator>() : _doc.actors.Where(d => d.animator != null).Select(d => d.animator);

        /// <summary>Every character here has a <see cref="SkeletonDisplay"/> that is on, its own or one on an object above it.</summary>
        private bool ShowsInGame => InScene.Any() && InScene.All(a => SkeletonDisplay.Of(a) is SkeletonDisplay display && display != null && display.enabled);

        /// <summary>Gives the characters here the component, or takes it off them. One on an object above them would still show them, but is the user's own and may be there for others too: it is only switched off.</summary>
        private void ShowInGame(bool on)
        {
            const string name = "Show Skeleton in Game View";
            _stage?.End();
            Undo.IncrementCurrentGroup();
            var avatars = InScene.ToArray();
            if (!on)
                foreach (var avatar in avatars)
                    if (avatar.TryGetComponent<SkeletonDisplay>(out var own)) Undo.DestroyObjectImmediate(own);
            foreach (var avatar in avatars)
            {
                var display = SkeletonDisplay.Of(avatar);
                if (display == null)
                {
                    if (on) Undo.AddComponent<SkeletonDisplay>(avatar.gameObject);
                }
                else if (display.enabled != on)
                {
                    Undo.RecordObject(display, name);
                    display.enabled = on;
                }
            }
            Undo.SetCurrentGroupName(name);
            Undo.IncrementCurrentGroup();
            // The Game view is drawn again.
            EditorApplication.QueuePlayerLoopUpdate();
        }

        // ── The starting poses ──

        /// <summary>The avatars show their starting poses, and nothing can be edited.</summary>
        private bool Comparing => _stage != null && _stage.ShowsStart;

        /// <param name="heldIn">The window a key is held down in: leaving it ends it. Without one it lasts until it is switched off, or the user clicks into the Scene view.</param>
        /// <param name="held">The mouse is held down for it.</param>
        internal void Compare(bool on, EditorWindow heldIn = null, bool held = false)
        {
            if (_stage == null || on && !_stage.ShowStart()) return;
            _heldIn = on ? heldIn : null;
            _held = on && (held || heldIn != null);
            if (!on) _stage.ShowPose();
            // Also where they showed already: it may stay now, or no longer.
            RefreshNotice();
        }

        private void OnCompared()
        {
            if (!_stage.ShowsStart)
            {
                _heldIn = null;
                _held = false;
            }
            _toldMeanwhile = false;
            RefreshNotice();
            RefreshScene();
        }

        /// <summary>A key let go while another program has the keyboard never arrives.</summary>
        private void OnEditorFocus(bool focused)
        {
            if (focused) return;
            Compare(false);
            HoldClothes(ShortcutStage.End);
        }

        /// <summary>In place of the handles. A click or Esc goes back to editing; while the key is held, letting go does.</summary>
        private void OnCompareScene()
        {
            if (_handles.OnCompareGUI() && _heldIn == null) Compare(false);
            else if (Event.current.commandName == "Copy") SceneCommands(Event.current);
        }

        private static void HoldStart(ShortcutStage stage)
        {
            var window = Editing;
            if (window == null) return;
            if (stage == ShortcutStage.End)
            {
                if (window._heldIn != null) window.Compare(false);
            }
            // Not in the middle of dragging a slider or a picture.
            else if (window.HasScene && window.rootVisualElement.panel?.GetCapturingElement(PointerId.mousePointerId) == null) window.Compare(true, focusedWindow != null ? focusedWindow : window);
        }

        // B (before) is free in the Scene view of 2022.3 to 6000.7. Each works in its own window only, so it takes the key from no one else.
        [ClutchShortcut(kStartKey, typeof(SceneView), KeyCode.B)] private static void StartKey(ShortcutArguments arguments) => HoldStart(arguments.stage);
        [ClutchShortcut(kStartKey + " (Pose Editor Window)", typeof(PoseEditorWindow), KeyCode.B)] private static void StartWindowKey(ShortcutArguments arguments) => HoldStart(arguments.stage);

        /// <summary>A command that changes a pose: none while the starting poses show, or the empty page lies over the character.</summary>
        private static void Change(Action<PoseEditorWindow> act) => Do(window =>
        {
            if (window.HasScene && !window.Comparing && !window._adding) act(window);
        });

        // ── The menu of the toolbar ──

        /// <summary>What the eye's panel always shows, and the extra bones; the rest is in the panel.</summary>
        internal void DropViewMenu(VisualElement under)
        {
            var menu = new GenericMenu();
            foreach (var setting in PoseView.All)
            {
                if (setting.Advanced && !PoseView.HasControl(setting)) continue;
                if (setting is PoseToggle toggle) Add(menu, Item(string.Empty, toggle.Label), () => toggle.Value = !toggle.Value, true, toggle.Value);
                else if (setting is PoseChoice choice)
                    for (int i = 0; i < choice.Names.Length; i++)
                    {
                        int each = i;
                        Add(menu, Item(choice.Label.Replace('/', '∕') + "/", choice.Names[i]), () => choice.Value = each, true, choice.Value == i);
                    }
            }
            menu.AddSeparator(string.Empty);
            Add(menu, Item(string.Empty, StartSwitch.Label), () => Compare(!Comparing), StartSwitch.CanSet, Comparing);
            menu.AddSeparator(string.Empty);
            Add(menu, Item(T("ypeAllOptions", "All Options…")), () =>
            {
                Focus();
                if (_viewPanel == null) ToggleViewPanel();
            });
            Add(menu, Item(T("ypeHideToolbar", "Hide This Toolbar")), () => PoseToolbar.Shown.Value = false);
            Drop(menu, under);
        }
    }
}
