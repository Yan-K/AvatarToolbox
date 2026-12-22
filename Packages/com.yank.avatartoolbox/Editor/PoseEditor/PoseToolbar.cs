using System;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The window's main switches in the Scene view, only while Edit is on. Where it is and how it lies is Unity's to keep, with the
    /// layout; a transient overlay can't be closed in Unity's own menu, so that is a switch of ours.
    /// </summary>
    [Overlay(typeof(SceneView), "YanK.PoseEditor.Toolbar", "Pose Editor", true, defaultDockZone = DockZone.LeftColumn, defaultDockPosition = DockPosition.Bottom, defaultLayout = Layout.HorizontalToolbar)]
    internal sealed class PoseToolbar : ToolbarOverlay, ITransientOverlay
    {
        /// <summary>The user's switch. Not among <see cref="PoseView.All"/>: <see cref="PoseView.ResetAll"/> doesn't bring a closed toolbar back.</summary>
        public static readonly PoseToggle Shown = new PoseToggle(PoseSettingGroup.View, "SceneToolbar", true, () => T("ypeShowSceneToolbar", "Scene Toolbar"));

        public PoseToolbar() : base(PoseEditTool.Id, PoseModeTool.Id, PoseSymmetryTool.Id, PoseResetTool.Id, PoseStartTool.Id, PoseOnlyTool.Id, PoseViewTool.Id) { }

        /// <summary>Asked by the Scene view with every event.</summary>
        public bool visible => Shown.Value && PoseEditorWindow.Editing != null;

        /// <summary>Keeps an element up to date for as long as it is there.</summary>
        internal static void Follow(VisualElement element, Action refresh)
        {
            element.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                PoseEditorWindow.SceneChanged += refresh;
                PoseView.Changed += refresh;
                ToolManager.activeToolChanged += refresh;
                refresh();
            });
            element.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                PoseEditorWindow.SceneChanged -= refresh;
                PoseView.Changed -= refresh;
                ToolManager.activeToolChanged -= refresh;
            });
        }
    }

    /// <summary>One of the window's switches, with the window's picture of it.</summary>
    internal class PoseSwitchTool : EditorToolbarToggle
    {
        private readonly PoseSwitch _switch;
        private readonly PoseIcon _icon;

        protected PoseSwitchTool(PoseSwitch of)
        {
            _switch = of;
            style.minWidth = 28f;
            // Over the toggle, whose own picture has to be a texture.
            Add(_icon = new PoseIcon(of.Icon));
            _icon.style.position = Position.Absolute;
            _icon.style.left = _icon.style.right = _icon.style.top = _icon.style.bottom = 0f;
            _icon.style.width = _icon.style.height = StyleKeyword.Auto;
            _icon.style.paddingTop = _icon.style.paddingBottom = _icon.style.paddingLeft = _icon.style.paddingRight = 3f;
            this.RegisterValueChangedCallback(e =>
            {
                _switch.Set(e.newValue);
                Refresh();
            });
            PoseToolbar.Follow(this, Refresh);
        }

        protected void Refresh()
        {
            SetValueWithoutNotify(_switch.IsOn);
            SetEnabled(_switch.CanSet);
            tooltip = _switch.Label + "\n" + _switch.Tip;
            _icon.MarkDirtyRepaint();
        }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseEditTool : PoseSwitchTool
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Edit";
        public PoseEditTool() : base(PoseEditorWindow.EditSwitch) { }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseSymmetryTool : PoseSwitchTool
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Symmetry";
        public PoseSymmetryTool() : base(PoseEditorWindow.SymmetrySwitch) { }
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseOnlyTool : PoseSwitchTool
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Only";
        public PoseOnlyTool() : base(PoseEditorWindow.OnlySwitch) { }
    }

    /// <summary>The starting poses show for as long as the mouse is held down on it.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseStartTool : VisualElement
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Start";

        private sealed class Look : PoseSwitchTool
        {
            public Look() : base(PoseEditorWindow.StartSwitch) { }
        }

        public PoseStartTool()
        {
            // Only the looks of a toggle: the mouse is for this one, which has to know when it is let go.
            var look = new Look();
            Add(look);
            look.pickingMode = PickingMode.Ignore;
            look.Query<VisualElement>().ForEach(each => each.pickingMode = PickingMode.Ignore);
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                this.CapturePointer(e.pointerId);
                PoseEditorWindow.Editing?.Compare(true, held: true);
                e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e =>
            {
                if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId);
            });
            // Let go, or taken away.
            RegisterCallback<PointerCaptureOutEvent>(_ => PoseEditorWindow.Editing?.Compare(false));
            PoseToolbar.Follow(this, () => tooltip = PoseEditorWindow.StartSwitch.Label + "\n" + PoseEditorWindow.HoldTip);
        }
    }

    /// <summary>IK, FK or both: Unity's own Move, Rotate and Transform tools.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseModeTool : VisualElement
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Mode";
        private static readonly Tool[] kTools = { Tool.Move, Tool.Rotate, Tool.Transform };
        private readonly EditorToolbarToggle[] _modes = new EditorToolbarToggle[3];

        public PoseModeTool()
        {
            for (int i = 0; i < 3; i++)
            {
                var tool = kTools[i];
                Add(_modes[i] = new EditorToolbarToggle());
                _modes[i].RegisterValueChangedCallback(_ =>
                {
                    Tools.current = tool;
                    Refresh();
                });
                // Unity puts its own text there when the toolbar is laid out.
                int each = i;
                _modes[i].RegisterCallback<GeometryChangedEvent>(_ => ShowWhole(each));
            }
            EditorToolbarUtility.SetupChildrenAsButtonStrip(this);
            PoseToolbar.Follow(this, Refresh);
        }

        private void Refresh()
        {
            Name(0, T("ypeIk", "IK"), T("ypeIkTip", "Drag joints: hands, feet, elbows, knees, hips, chest, head, fingertips (W)"));
            Name(1, T("ypeFk", "FK"), T("ypeFkTip", "Turn joints (E)"));
            Name(2, T("ypeBoth", "Both"), T("ypeBothTip", "Both (Y)"));
            for (int i = 0; i < 3; i++) _modes[i].SetValueWithoutNotify(Tools.current == kTools[i]);
        }

        private void Name(int i, string text, string tip)
        {
            if (_modes[i].text != text) _modes[i].text = text;
            _modes[i].tooltip = tip;
            ShowWhole(i);
        }

        private void ShowWhole(int i)
        {
#if UNITY_6000_0_OR_NEWER
            string text = _modes[i].text;
            // An upright toolbar would show its first two letters only.
            var brief = _modes[i].Q<TextElement>(className: "unity-editor-toolbar-element__text-icon");
            if (brief != null && brief.text != text) brief.text = text;
#else
            // Left to itself the word stands on the left, and isn't there at all in an upright toolbar.
            var word = _modes[i].Q<TextElement>(className: "unity-editor-toolbar-element__label");
            if (word == null) return;
            word.style.display = DisplayStyle.Flex;
            word.style.unityTextAlign = TextAnchor.MiddleCenter;
            // What the place for a picture takes off it on the right.
            var picture = _modes[i].Q(className: "unity-toggle__input");
            if (picture != null) picture.style.display = DisplayStyle.None;
#endif
        }
    }

    /// <summary>Back to one of the poses it can start in, all of it or a part: the window's menu.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseResetTool : EditorToolbarDropdown
    {
        public const string Id = "YanK.PoseEditor.Toolbar/Reset";

        public PoseResetTool()
        {
            // Its own picture would have to be a texture. Before the arrow.
            var picture = new PoseIcon("reset", 16f);
            picture.style.flexShrink = 0f;
            picture.style.alignSelf = Align.Center;
            Insert(0, picture);
            clicked += () => PoseEditorWindow.Editing?.DropResetMenu(this);
            PoseToolbar.Follow(this, () =>
            {
                tooltip = T("ypeReset", "Reset");
                SetEnabled(PoseEditorWindow.Editing != null && PoseEditorWindow.Editing.CanReset);
                picture.MarkDirtyRepaint();
            });
        }
    }

    /// <summary>The looks and what shows.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PoseViewTool : EditorToolbarDropdown
    {
        public const string Id = "YanK.PoseEditor.Toolbar/View";

        public PoseViewTool()
        {
            // As in the window: Unity's own picture.
            icon = EditorGUIUtility.IconContent("animationvisibilitytoggleon").image as Texture2D;
            clicked += () => PoseEditorWindow.Editing?.DropViewMenu(this);
            PoseToolbar.Follow(this, () => tooltip = T("ypeViewTip", "What shows in the Scene view"));
        }
    }
}
