using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The window's frame: what stays above and below the pages, the pages' tabs, and what keeps it all up to date.</summary>
    public sealed partial class PoseEditorWindow
    {
        /// <summary>From this width on a page has its picture and its numbers side by side.</summary>
        private const float kWide = 560f;
        private static readonly Tool[] kTools = { Tool.Move, Tool.Rotate, Tool.Transform };
        private static readonly PosePage[] kPages = { PosePage.Body, PosePage.Hands, PosePage.Face };

        // Built anew by CreateGUI, so never kept over a script reload.
        [NonSerialized] private PoseField _clipField;
        [NonSerialized] private FrameBox _frameBox;
        [NonSerialized] private VisualElement _starts, _modes, _tabs, _pages, _foot;
        [NonSerialized] private Button _editButton, _symmetryButton, _viewButton;
        [NonSerialized] private Button[] _toolButtons, _tabButtons;
        [NonSerialized] private PosePageView[] _pageViews;
        [NonSerialized] private PoseViewPanel _viewPanel;
        [NonSerialized] private Tool _shownTool = Tool.None;

        // A line that lies on the page's lower end, so that nothing moves when it comes and goes: the loaded poses are showing, a problem, the poses a crash left, or the
        // pose that was loaded over.
        [NonSerialized] private VisualElement _notice;
        [NonSerialized] private Label _noticeText;
        [NonSerialized] private Button _noticeButton;
        [NonSerialized] private string _problem;
        /// <summary>The problem came up while the loaded poses were showing.</summary>
        [NonSerialized] private bool _toldMeanwhile;
        [NonSerialized] private PoseAutosave.LeftOver? _left;

        /// <summary>The window is there, with everything in it.</summary>
        private bool IsBuilt => _foot != null;

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            _foot = null;
            _viewPanel = null;
            root.AddToClassList("pe-root");
            root.EnableInClassList("pe-light", !PoseColors.IsDark);
            string folder = FolderOf(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this)));
            foreach (string file in new[] { "/PoseGraphics.uss", "/PoseEditor.uss" })
            {
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(folder + file);
                if (sheet != null && !root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);
            }

            root.Add(new YanKHeader(kTitle));
            root.Add(Box("pe-head", BuildCharacters(), BuildClip(), BuildModes()));
            BuildTabs(root);
            _pages = Box("pe-pages");
            _pageViews = new[] { BuildBody(), BuildHands(), BuildFace() };
            foreach (var page in _pageViews) _pages.Add(page);
            _pages.Add(BuildEmpty());
            // Over the pages, not in them: it can be used while they can't.
            root.Add(Box("pe-pages", _pages, BuildNotice()));
            _foot = BuildFoot();
            root.Add(_foot);

            RegisterOnce(root);
            SetWide(root.layout.width >= kWide);
            ShowPage(_page);
            RefreshTools();
            RefreshState();
        }

        /// <summary>The root outlives a rebuild, so it is only listened to once.</summary>
        private void RegisterOnce(VisualElement root)
        {
            if (root.ClassListContains("pe-ready")) return;
            root.AddToClassList("pe-ready");
            // Copy and paste go to what has the focus.
            root.focusable = true;
            root.RegisterCallback<GeometryChangedEvent>(e =>
            {
                SetWide(e.newRect.width >= kWide);
                FitFoot();
                FitModes();
            });
            // What is typed counts for what it was typed for, whatever this press chooses.
            root.RegisterCallback<PointerDownEvent>(e =>
                (root.focusController?.focusedElement as VisualElement)?.GetFirstAncestorOfType<PoseRow>()?.Take(e.target as VisualElement), TrickleDown.TrickleDown);
            RegisterDrops(root);
            RegisterCommands(root);
        }

        private void SetWide(bool wide)
        {
            foreach (var page in _pageViews) page.Wide = wide;
        }

        /// <summary>All texts anew. A problem was told in the language before.</summary>
        private void OnLanguage()
        {
            _problem = null;
            if (IsBuilt) CreateGUI();
        }

        // ── Pieces ──

        private static VisualElement Box(string className, params VisualElement[] children)
        {
            var box = new VisualElement();
            box.AddToClassList(className);
            foreach (var child in children) box.Add(child);
            return box;
        }

        private static VisualElement Space() => Box("pe-space");

        private static Label Text(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            return label;
        }

        /// <summary>A button with a picture, a text, or both.</summary>
        private static Button MakeButton(string icon, string text, Action clicked, string tip = null, float size = 13f)
        {
            var button = new Button(clicked) { tooltip = tip };
            button.AddToClassList("pe-button");
            if (icon != null) button.Add(new PoseIcon(icon, size));
            if (text == null) return button;
            var label = Text(text, "pe-button__text");
            label.EnableInClassList("pe-button__after", icon != null);
            button.Add(label);
            return button;
        }

        /// <summary>At the end of a button that opens something.</summary>
        private static PoseIcon Arrow()
        {
            var arrow = new PoseIcon("down", 9f);
            arrow.AddToClassList("pe-button__arrow");
            return arrow;
        }

        /// <summary>Only a picture, with no frame until the mouse is on it.</summary>
        private static Button Flat(string icon, Action clicked, string tip, float size = 13f)
        {
            var button = MakeButton(icon, null, clicked, tip, size);
            button.AddToClassList("pe-button--flat");
            return button;
        }

        /// <summary>Unity's own picture of an eye: the drawn ones have none.</summary>
        private static Image Eye(bool open = true) => new Image { image = EditorGUIUtility.IconContent(open ? "animationvisibilitytoggleon" : "animationvisibilitytoggleoff").image, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };

        /// <summary>Buttons that stand together as one.</summary>
        private static VisualElement Segment(params Button[] buttons)
        {
            var segment = Box("pe-segment", buttons);
            buttons[0].AddToClassList("pe-segment__first");
            buttons[buttons.Length - 1].AddToClassList("pe-segment__last");
            return segment;
        }

        private static void SetOn(VisualElement button, bool on)
        {
            // Asked with every change of a pose.
            if (button.ClassListContains("pe-on") == on) return;
            button.EnableInClassList("pe-on", on);
            // They are painted in the colour of the text.
            button.Query<PoseIcon>().ForEach(icon => icon.MarkDirtyRepaint());
        }

        private static void Show(VisualElement element, bool on) => element.EnableInClassList("pe-hidden", !on);

        /// <summary>Gets the menus in place of the user, for tests: an open menu stops the whole editor.</summary>
        internal static Action<GenericMenu> MenuTaker = null;

        internal static void Drop(GenericMenu menu, VisualElement under) => Drop(menu, under.worldBound);
        private static void Drop(GenericMenu menu, Vector2 at) => Drop(menu, new Rect(at, Vector2.zero));

        private static void Drop(GenericMenu menu, Rect place)
        {
            if (MenuTaker != null) MenuTaker(menu);
            else menu.DropDown(place);
        }

        /// <summary>A name in a menu: a slash would open another menu.</summary>
        private static GUIContent Item(string path, string name = null) => new GUIContent(name == null ? path : path + name.Replace('/', '∕'));

        private static void Add(GenericMenu menu, GUIContent item, Action chosen, bool enabled = true, bool on = false)
        {
            if (enabled) menu.AddItem(item, on, () => chosen());
            else menu.AddDisabledItem(item, on);
        }

        // ── Above the pages ──

        private VisualElement BuildClip()
        {
            _clipField = new PoseField(typeof(AnimationClip), false, T("ypeNoClip", "No Clip"));
            _clipField.RegisterValueChangedCallback(e => PickClip(e.newValue as AnimationClip));
            _clipField.RegisterCallback<ExecuteCommandEvent>(e =>
            {
                if (e.commandName == "ObjectSelectorCanceled") DropPickedClip();
            });
            // The last field took what it waited for along.
            _picks = false;
            _frameBox = new FrameBox();
            _frameBox.Picked += LoadFrame;
            _frameBox.Ended += () => _stage?.End();
            _starts = MakeButton("reset", T("ypeReset", "Reset"), () => DropResetMenu(_starts));
            _starts.Add(Arrow());
            return Top(_clipField, _frameBox, _starts);
        }

        private VisualElement BuildModes()
        {
            _editButton = MakeButton("power", T("ypeEdit", "Edit"), () => SetEditing(!HasScene), T("ypeEditTip", "Pose the avatar in the Scene view. Off, it stands as in the scene."));
            _toolButtons = new[]
            {
                MakeButton(null, T("ypeIk", "IK"), () => Use(Tool.Move), T("ypeIkTip", "Drag joints: hands, feet, elbows, knees, hips, chest, head, fingertips (W)")),
                MakeButton(null, T("ypeFk", "FK"), () => Use(Tool.Rotate), T("ypeFkTip", "Turn joints (E)")),
                MakeButton(null, T("ypeBoth", "Both"), () => Use(Tool.Transform), T("ypeBothTip", "Both (Y)")),
            };
            _symmetryButton = MakeButton("symmetry", T("ypeSymmetry", "Symmetry"), () => PoseView.Symmetry = !PoseView.Symmetry, T("ypeSymmetryTip", "The other arm or leg does the same"));
            Button camera = null;
            camera = MakeButton("camera", null, () => Drop(CameraMenu(), camera), T("ypeCameraTip", "Look from…"));
            camera.Add(Arrow());
            return BuildKeys(_editButton, Segment(_toolButtons), Space(), camera, _symmetryButton);
        }

        private static VisualElement Top(params VisualElement[] parts)
        {
            var line = Box("pe-line", parts);
            line.AddToClassList("pe-line--top");
            return line;
        }

        private void Use(Tool tool)
        {
            Tools.current = tool;
            RefreshTools();
        }

        private void ToggleViewPanel()
        {
            if (_viewPanel != null)
            {
                _viewPanel.RemoveFromHierarchy();
                _viewPanel = null;
            }
            else
            {
                _viewPanel = new PoseViewPanel(_viewButton, OnlySwitch, StartSwitch, GameSwitch);
                _viewPanel.Closed += ToggleViewPanel;
                rootVisualElement.Add(_viewPanel);
            }
            SetOn(_viewButton, _viewPanel != null);
        }

        // ── The line that says something ──

        private VisualElement BuildNotice()
        {
            _noticeText = Text(null, "pe-notice__text");
            _noticeButton = MakeButton(null, string.Empty, OnNotice);
            _notice = Box("pe-notice", _noticeText, _noticeButton, Flat("plus", Dismiss, T("ypeDismiss", "Dismiss"), 11f));
            _notice[2].AddToClassList("pe-notice__close");
            // The pages can be scrolled out from under it. This is told as well when it comes and goes.
            _notice.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                float height = _notice.ClassListContains("pe-hidden") ? 0f : HeightOf(_notice);
                foreach (var page in _pageViews) page.Covered = height;
            });
            return _notice;
        }

        /// <summary>Tells the user of a problem, until the next thing that works or until they close it; null takes it away.</summary>
        private void Say(string problem)
        {
            _problem = problem;
            _toldMeanwhile = problem != null && Comparing;
            RefreshNotice();
        }

        /// <summary>The line says that the loaded poses are showing: over all it said before, but not over a problem that came up since. Not while a key or button is held for them.</summary>
        private bool TellsOfStart => Comparing && !_held && !(_toldMeanwhile && _problem != null);

        /// <summary>A pose whose clip brought the distance to the first character along is that far off twice, and the user hasn't said yet that it should be.</summary>
        private bool CountsTwice => Actor != null && !FollowsClip && _leftTwice != (Data.id, Data.clip) && _stage.CountsTwice(Actor);
        [NonSerialized] private (int id, AnimationClip clip) _leftTwice;

        private void RefreshNotice()
        {
            if (!IsBuilt) return;
            var button = _noticeButton.Q<Label>();
            bool start = TellsOfStart;
            // Then the line stays as it was, and can't be used either.
            _notice.SetEnabled(!Comparing || !_held);
            // Closing it would only hide why nothing can be used.
            Show(_notice[2], !start);
            if (start)
            {
                Show(_notice, true);
                _notice.RemoveFromClassList("pe-notice--problem");
                Show(_noticeButton, true);
                _noticeText.text = T("ypeShowingLoaded", "Showing the loaded pose");
                button.text = T("ypeBackToEdit", "Back");
                _notice.tooltip = null;
                return;
            }
            bool plain = _problem == null && _left == null && Actor != null && !_adding, twice = plain && CountsTwice, lost = plain && !twice && Actor.HasLost;
            Show(_notice, _problem != null || _left != null || twice || lost);
            _notice.EnableInClassList("pe-notice--problem", _problem != null);
            Show(_noticeButton, _problem == null);
            if (_problem != null) _noticeText.text = _problem;
            else if (_left is PoseAutosave.LeftOver left)
            {
                _noticeText.text = string.Format(T("ypeLeftOver", "Unsaved poses, {0}"), TimeOf(left));
                button.text = T("ypeRestore", "Restore");
            }
            else if (twice)
            {
                _noticeText.text = T("ypeCountsTwice", "The clip includes the distance between characters: it counts twice");
                button.text = T("ypeCountOnce", "Count Once");
            }
            else if (lost)
            {
                _noticeText.text = T("ypeLostPose", "The last pose wasn't saved");
                button.text = T("ypeBringBack", "Bring Back");
            }
            _notice.tooltip = _problem ?? (_left is PoseAutosave.LeftOver over ? string.Join("\n", over.Names) : null);
        }

        /// <summary>When the poses a crash left were written; today only the hour.</summary>
        private static string TimeOf(PoseAutosave.LeftOver left) => left.Saved.ToString(left.Saved.Date == DateTime.Today ? "t" : "g");

        private void OnNotice()
        {
            LeaveNotice();
            if (TellsOfStart) Compare(false);
            else if (_left != null) RestoreLeft();
            else if (CountsTwice) _stage.CountOnce(Actor);
            else if (Actor != null && Actor.HasLost) Actor.BringBack();
        }

        /// <summary>The button that was pressed has the focus and goes away with the line: Esc, copy and paste would reach nothing then.</summary>
        private void LeaveNotice() => rootVisualElement.Focus();

        /// <summary>The poses a crash left take the place of all that are here. A step of its own: Undo brings those back, unsaved ones too.</summary>
        private void RestoreLeft()
        {
            _left = null;
            _problem = null;
            _adding = _emptied = false;
            // Others may be unsaved.
            _unsaved = null;
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(_doc, "Restore Poses");
            PoseAutosave.Restore(_doc);
            _editing = true;
            if (_stage != null) _stage.Sync();
            else StartStage();
            RefreshState();
            // Their file is gone. Without an avatar there is no stage to tell of the change.
            _autosave.Touch();
        }

        private void Dismiss()
        {
            LeaveNotice();
            if (_problem != null) _problem = null;
            else if (_left != null)
            {
                _left = null;
                PoseAutosave.Decline();
            }
            else if (CountsTwice) _leftTwice = (Data.id, Data.clip);
            else Actor?.ForgetLost();
            RefreshNotice();
        }

        // ── The pages ──

        private void BuildTabs(VisualElement root)
        {
            _tabButtons = new[]
            {
                MakeButton("body", T("ypeBody", "Body"), () => ShowPage(PosePage.Body), null, 15f),
                MakeButton("hand", T("ypeHands", "Hands"), () => ShowPage(PosePage.Hands), null, 15f),
                MakeButton("face", T("ypeFace", "Face"), () => ShowPage(PosePage.Face), null, 15f),
            };
            _tabs = Box("pe-tabs", _tabButtons);
            foreach (var tab in _tabButtons)
            {
                tab.AddToClassList("pe-tab");
                tab.RegisterCallback<PointerEnterEvent>(_ => tab.Q<PoseIcon>().MarkDirtyRepaint());
                tab.RegisterCallback<PointerLeaveEvent>(_ => tab.Q<PoseIcon>().MarkDirtyRepaint());
            }
            root.Add(_tabs);
        }

        private void ShowPage(PosePage page)
        {
            _page = page;
            if (_handles != null) _handles.Page = page;
            for (int i = 0; i < kPages.Length; i++)
            {
                SetOn(_tabButtons[i], kPages[i] == page);
                Show(_pageViews[i], kPages[i] == page && !ShowsEmpty);
            }
            RefreshPage();
        }

        // ── Keeping it up to date ──

        private void RefreshTools()
        {
            _shownTool = Tools.current;
            if (_toolButtons == null) return;
            for (int i = 0; i < 3; i++) SetOn(_toolButtons[i], Tools.current == kTools[i]);
            if (_stage != null) SceneView.RepaintAll();
        }

        /// <summary>An option was changed, here, in the eye's panel or by a shortcut.</summary>
        private void RefreshOptions()
        {
            if (!IsBuilt) return;
            SetOn(_symmetryButton, PoseView.Symmetry);
            RefreshKeys();
            _viewPanel?.Refresh();
            _extras?.Refresh();
            RefreshCharacters();
            RefreshPage();
        }

        /// <summary>Who is there, what is switched on and what can be used.</summary>
        private void RefreshState()
        {
            if (!IsBuilt) return;
            if (IsEmpty) _adding = false;
            bool on = Actor != null && HasScene, empty = ShowsEmpty;
            SetOn(_editButton, on);
            _editButton.SetEnabled(Avatar != null && !Playing);
            SetOn(_symmetryButton, PoseView.Symmetry);
            _clipField.SetEnabled(on && !empty);
            _starts.SetEnabled(on && !empty);
            _tabs.SetEnabled(!empty);
            foreach (var page in _pageViews) page.contentContainer.SetEnabled(on);
            for (int i = 0; i < kPages.Length; i++) Show(_pageViews[i], kPages[i] == _page && !empty);
            Show(_empty, empty);
            BuildTabsOfCharacters();
            RefreshFoot();
            TakeBones();
            OnSelected();
            Refresh();
            RefreshKeys();
            RefreshScene();
        }

        /// <summary>A joint picked in the Scene view while the empty page is open: its character is meant.</summary>
        private void OnPicked()
        {
            if (_adding && _stage.Primary != PoseStage.Nothing) SetAdding(false);
            else OnSelected();
        }

        /// <summary>Other joints are selected: what shows them, and the rows of the one picked last.</summary>
        private void OnSelected()
        {
            if (!IsBuilt) return;
            SelectInBody();
            SelectInHands();
            RefreshPage();
        }

        /// <summary>The poses' values in the controls: several times a second while something is dragged, so nothing is built here.</summary>
        private void Refresh()
        {
            hasUnsavedChanges = _doc != null && _doc.Edited;
            if (!IsBuilt) return;
            bool follows = FollowsClip;
            var clip = follows ? Actor.Target.Clip : _adding ? null : Data?.clip;
            if (_clipField.value != clip) _clipField.SetValueWithoutNotify(clip);
            int frames = PoseClip.Frames(clip);
            if (follows) _frameBox.SetTime(Actor.Target.Frame, frames, Actor.Target.CanSetFrame);
            else _frameBox.Set(frames > 0 ? Data.frame : 0, Actor != null ? frames : 0);
            RefreshNotice();
            RefreshCharacters();
            RefreshUnsaved();
            RefreshPage();
        }

        /// <summary>Only the page that shows.</summary>
        private void RefreshPage()
        {
            if (!IsBuilt || Actor == null) return;
            if (_page == PosePage.Hands) RefreshHands();
            else if (_page == PosePage.Face) RefreshFace();
            else RefreshBody();
        }
    }
}
