using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The window's frame: the header, the avatar and its clip, the tools, and what keeps it all up to date.</summary>
    public sealed partial class PoseEditorWindow
    {
        private static readonly Tool[] kTools = { Tool.Move, Tool.Rotate, Tool.Transform };

        // Built anew by CreateGUI, so never kept over a script reload.
        [NonSerialized] private ObjectField _avatarField, _clipField;
        [NonSerialized] private SliderInt _frameField;
        [NonSerialized] private Label _message;
        [NonSerialized] private Button _editButton, _symmetryButton;
        [NonSerialized] private Button[] _toolButtons;
        [NonSerialized] private VisualElement _starts, _body;
        [NonSerialized] private Tool _shownTool = Tool.None;

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.AddToClassList("pe-root");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(FolderOf(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this))) + "/PoseEditor.uss");
            if (sheet != null && !root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);

            saveChangesMessage = T("ypeUnsaved", "The pose has changes that are not saved to a clip.");
            root.Add(new YanKHeader(kTitle));
            BuildAvatar(root);
            BuildTools(root);
            _body = new ScrollView(ScrollViewMode.Vertical);
            _body.AddToClassList("pe-scroll");
            root.Add(_body);
            BuildBody(_body);
            BuildHands(_body);
            BuildEyes(_body);
            BuildFooter(root);
            OnBoneSelected();
            RefreshTools();
            RefreshState();
        }

        /// <summary>All texts anew.</summary>
        private void OnLanguage()
        {
            if (_saves != null) CreateGUI();
        }

        private static VisualElement Box(string className, params VisualElement[] children)
        {
            var box = new VisualElement();
            box.AddToClassList(className);
            foreach (var child in children) box.Add(child);
            return box;
        }

        private static Button TextButton(string text, Action clicked, string tip = null)
        {
            var button = new Button(clicked) { text = text, tooltip = tip };
            button.AddToClassList("pe-button");
            return button;
        }

        private static Button IconButton(string icon, string text, Action clicked, string tip)
        {
            var button = new Button(clicked) { tooltip = tip };
            button.AddToClassList("pe-icon-button");
            button.Add(new Image { image = EditorGUIUtility.IconContent(icon).image, scaleMode = ScaleMode.ScaleToFit });
            if (text != null) button.Add(new Label(text));
            return button;
        }

        // ── The avatar and its clip ──

        private void BuildAvatar(VisualElement root)
        {
            var header = Box("pe-header");
            _avatarField = new ObjectField(T("ypeAvatar", "Avatar")) { objectType = typeof(Animator), allowSceneObjects = true };
            _avatarField.AddToClassList("pe-field");
            _avatarField.RegisterValueChangedCallback(e => SetAvatar(e.newValue as Animator));
            header.Add(Box("pe-row", _avatarField));

            _clipField = new ObjectField(T("ypePose", "Pose")) { objectType = typeof(AnimationClip), allowSceneObjects = false };
            _clipField.AddToClassList("pe-field");
            _clipField.RegisterValueChangedCallback(e => LoadClip(e.newValue as AnimationClip));
            header.Add(Box("pe-row", _clipField));

            _frameField = new SliderInt(T("ypeFrame", "Frame"), 0, 1) { showInputField = true };
            _frameField.AddToClassList("pe-field");
            _frameField.RegisterValueChangedCallback(e => LoadFrame(e.newValue));
            header.Add(_frameField);

            _starts = Box("pe-row",
                TextButton(T("ypeScenePose", "Scene Pose"), () => Actor?.LoadScene(), T("ypeScenePoseTip", "Start from the avatar as it stands in the scene.")),
                TextButton(T("ypeBindPose", "Bind Pose"), () => Actor?.LoadBind(), T("ypeBindPoseTip", "Start from the pose the meshes were skinned in.")),
                TextButton(T("ypeTPose", "T-Pose"), () => Actor?.LoadTPose(), T("ypeTPoseTip", "Start from the avatar asset's T-pose.")));
            _starts.AddToClassList("pe-starts");
            foreach (var button in _starts.Children()) button.AddToClassList("pe-button--grow");
            _starts[2].AddToClassList("pe-button--last");
            header.Add(_starts);

            _message = new Label();
            _message.AddToClassList("pe-message");
            header.Add(_message);
            root.Add(header);
        }

        // ── Tools ──

        private void BuildTools(VisualElement root)
        {
            _editButton = new Button(() => SetEditing(_stage == null)) { text = T("ypeEdit", "Edit"), tooltip = T("ypeEditTip", "Pose the avatar in the Scene view. Off, it stands as in the scene.") };
            _editButton.AddToClassList("pe-edit");
            _toolButtons = new[]
            {
                IconButton("MoveTool", T("ypeIk", "IK"), () => Tools.current = Tool.Move, T("ypeIkTip", "Drag joints: hands, feet, elbows, knees, hips, chest, head, fingertips. (W)")),
                IconButton("RotateTool", T("ypeFk", "FK"), () => Tools.current = Tool.Rotate, T("ypeFkTip", "Turn joints. (E)")),
                IconButton("TransformTool", null, () => Tools.current = Tool.Transform, T("ypeBothTip", "Both. (Y)")),
            };
            _toolButtons[0].AddToClassList("pe-segment__first");
            _toolButtons[2].AddToClassList("pe-segment__last");
            _symmetryButton = TextButton(T("ypeSymmetry", "Symmetry"), () =>
            {
                PoseView.Symmetry = !PoseView.Symmetry;
                if (_stage != null) _stage.Symmetry = PoseView.Symmetry;
                RefreshState();
            }, T("ypeSymmetryTip", "The other arm or leg does the same."));
            var view = IconButton("animationvisibilitytoggleon", null, ShowViewMenu, T("ypeViewTip", "What shows in the Scene view"));
            root.Add(Box("pe-tools", _editButton, Box("pe-segment", _toolButtons), _symmetryButton, Box("pe-space"), view));
        }

        private void ShowViewMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(T("ypeShowSkeleton", "Skeleton")), PoseView.Skeleton, () => PoseView.Skeleton = !PoseView.Skeleton);
            menu.AddItem(new GUIContent(T("ypeShowFingers", "Fingers")), PoseView.Fingers, () => PoseView.Fingers = !PoseView.Fingers);
            menu.AddItem(new GUIContent(T("ypeShowExtras", "Extra Bones (Hair, Ears, Tail …)")), PoseView.Extras, () => PoseView.Extras = !PoseView.Extras);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T("ypeLimits", "Keep Within Muscle Limits")), PoseView.Limits, () =>
            {
                PoseView.Limits = !PoseView.Limits;
                if (_stage != null) _stage.Limits = PoseView.Limits;
            });
            menu.ShowAsContext();
        }

        // ── Keeping it up to date ──

        private void RefreshTools()
        {
            _shownTool = Tools.current;
            if (_toolButtons == null) return;
            for (int i = 0; i < 3; i++) _toolButtons[i].EnableInClassList("pe-on", Tools.current == kTools[i]);
            if (_stage != null) SceneView.RepaintAll();
        }

        /// <summary>What is switched on and what can be used.</summary>
        private void RefreshState()
        {
            if (_saves == null) return;
            bool on = Actor != null, playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _avatarField.SetValueWithoutNotify(Avatar);
            _editButton.EnableInClassList("pe-on", on);
            _editButton.SetEnabled(Avatar != null && !playing);
            _symmetryButton.EnableInClassList("pe-on", PoseView.Symmetry);
            foreach (var part in new[] { _clipField, _frameField, _starts, _body, _edits }) part.SetEnabled(on);
            _saves.SetEnabled(HasPose && Avatar != null && !playing);
            _message.text = _error;
            _message.EnableInClassList("pe-hidden", string.IsNullOrEmpty(_error));
            _eyes.EnableInClassList("pe-hidden", on && !Actor.Rig.HasEyes);
            Refresh();
        }

        /// <summary>The pose's values in the controls.</summary>
        private void Refresh()
        {
            hasUnsavedChanges = _doc != null && _doc.Edited;
            if (_saves == null) return;
            var clip = Data?.clip;
            _clipField.SetValueWithoutNotify(clip);
            int frames = PoseClip.Frames(clip);
            _frameField.EnableInClassList("pe-hidden", frames == 0);
            if (frames > 0)
            {
                _frameField.highValue = frames;
                _frameField.SetValueWithoutNotify(Data.frame);
            }
            _saveButton.SetEnabled(PoseClip.CanOverwrite(clip));
            if (Actor == null) return;
            RefreshHands();
            RefreshEyes();
            _refreshSelected?.Invoke();
            _picker.MarkDirtyRepaint();
        }
    }
}
