using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The face's page: where the eyes look, the head, the neck and the jaw. No picture of a face anywhere.</summary>
    public sealed partial class PoseEditorWindow
    {
        private enum GazeMode { Free, Camera, Target }

        [SerializeField] private bool _eyesLinked = true;

        [NonSerialized] private GazeBoard _board;
        [NonSerialized] private Button _eyesLink;
        [NonSerialized] private Button[] _gazeButtons;
        [NonSerialized] private VisualElement _eyesBlock, _neckBlock, _jawBlock;
        [NonSerialized] private PoseField _cameraField, _objectField;
        [NonSerialized] private Button _cameraApply, _targetButton, _headFollows, _toSceneCamera, _toGameCamera;
        [NonSerialized] private PoseRow _headFollowsBy;
        [NonSerialized] private Action _refreshFace;

        private PosePageView BuildFace()
        {
            _refreshFace = null;
            _board = new GazeBoard(Picture);
            _board.SetLinked(_eyesLinked);
            _board.Dragged += side => Actor?.SetGaze(side, _board.Gaze(side));
            _board.DragEnded += _ => EndDrag();
            _board.DragCancelled += () => _stage?.Cancel();
            _eyesLink = MakeButton("link", null, () =>
            {
                _eyesLinked = !_eyesLinked;
                _board.SetLinked(_eyesLinked);
                SetOn(_eyesLink, _eyesLinked);
            }, T("ypeLinkEyes", "Both eyes together"));
            _eyesLink.AddToClassList("pe-link");
            SetOn(_eyesLink, _eyesLinked);
            _gazeButtons = new[]
            {
                MakeButton("move", T("ypeGazeFree", "Free"), () => SetGazeMode(GazeMode.Free), T("ypeGazeFreeTip", "The eyes stay as they are in the head")),
                MakeButton("camera", T("ypeGazeCamera", "Camera"), () => SetGazeMode(GazeMode.Camera), T("ypeGazeCameraTip", "The eyes look at the camera, wherever it goes")),
                MakeButton("target", T("ypeGazeTarget", "Target"), () => SetGazeMode(GazeMode.Target), T("ypeGazeTargetTip", "The eyes look at a point in the Scene view, an object or another character")),
            };
            var modes = Segment(_gazeButtons);
            modes.AddToClassList("pe-segment--wide");

            // Looks at where a camera is now, and stays free.
            _toSceneCamera = MakeButton("camera", T("ypeGazeToScene", "Move to Scene Camera"), () => LookAt(PoseActor.SceneCamera));
            _toGameCamera = MakeButton("camera", T("ypeGazeToGame", "Move to Game Camera"), () => LookAt(GameCamera));
            var cameras = Box("pe-line", _toSceneCamera, _toGameCamera);
            cameras.AddToClassList("pe-line--wrap");
            // Cameras come and go without a word.
            cameras.schedule.Execute(RefreshCameras).Every(300);

            // Whose camera, which target: only where there is something to choose.
            _cameraField = new PoseField(typeof(Camera), true, T("ypeSceneCamera", "Scene View Camera"));
            _cameraField.AddToClassList("pe-takes-drops");
            _cameraField.RegisterValueChangedCallback(e => Actor?.AimAtCamera(e.newValue as Camera));
            _cameraApply = MakeButton(null, T("ypeApply", "Apply"), () => Actor?.FixEyeTarget(), T("ypeGazeApplyTip", "The eyes keep looking at where the camera is now"));
            _targetButton = MakeButton(null, string.Empty, () => Drop(TargetMenu(), _targetButton));
            _targetButton.AddToClassList("pe-mix__source");
            _targetButton.Add(Space());
            _targetButton.Add(Arrow());
            _objectField = new PoseField(typeof(Transform), true, T("ypeNoObject", "No Object"));
            _objectField.AddToClassList("pe-takes-drops");
            _objectField.RegisterValueChangedCallback(e =>
            {
                if (Actor == null) return;
                if (e.newValue is Transform target) Actor.AimAt(target);
                else Actor.SetAim(true);
            });

            // How far only while it is on.
            _headFollows = MakeButton(null, PoseView.HeadFollowsBy.Label, () => PoseView.HeadFollows = !PoseView.HeadFollows);
            var by = PoseView.HeadFollowsBy;
            _headFollowsBy = new PoseRow(new VisualElement(), null, by.Min, by.Max, by.Min, new NumberStyle(1f, 0f, 0, by.Unit));
            _headFollowsBy.AddToClassList("pe-panel__slide");
            _headFollowsBy.AddToClassList("pe-line__slide");
            _headFollowsBy.Changed += value => by.Value = Mathf.Round(value);
            _headFollowsBy.ResetRequested += by.Reset;

            _eyesBlock = Block(Title(null, T("ypeEyes", "Eyes"), () => Actor?.Reset(PoseMask.Of(BodyPart.Eyes))), _board, Box("pe-line", _eyesLink, modes), cameras, Box("pe-line", _cameraField, _cameraApply, _targetButton, _objectField), Box("pe-line", _headFollows, _headFollowsBy));
            // Free, until there is a character to tell.
            Show(_cameraField.parent, false);
            _eyesBlock.AddToClassList("pe-block--eyes");
            _eyesBlock.AddToClassList("pe-block--first");

            var page = new PosePageView { Fit = (width, height, wide) => wide ? Mathf.Max(HeightOf(_eyesBlock), FaceRows()) : HeightOf(_eyesBlock) + FaceRows() };
            page.Left.Add(_eyesBlock);
            var head = MuscleBlock(HumanBodyBones.Head, BodyPart.Head);
            head.AddToClassList("pe-block--top");
            page.Right.Add(head);
            page.Right.Add(_neckBlock = MuscleBlock(HumanBodyBones.Neck, BodyPart.Neck));
            page.Right.Add(_jawBlock = MuscleBlock(HumanBodyBones.Jaw, BodyPart.Jaw));
            if (BlendshapeLink.IsHere)
                page.Right.Add(Block(Box("pe-tools", MakeButton(null, T("ypeBlendshapes", "Blendshape Editor"), () => BlendshapeLink.Open(Actor?.Rig.Animator.gameObject)))));
            return page.Watch();
        }

        /// <summary>Not the column's height: beside the eyes that is the page's.</summary>
        private float FaceRows() => Page(PosePage.Face).Right.Children().Sum(HeightOf);

        private VisualElement Title(SideDots dots, string text, Action reset)
        {
            var title = Box("pe-title");
            if (dots != null) title.Add(dots);
            title.Add(Text(text, "pe-title__text"));
            title.Add(Flat("reset", reset, T("ypeResetBoneTip", "Back to how it was loaded")));
            return title;
        }

        private VisualElement MuscleBlock(HumanBodyBones bone, BodyPart part)
        {
            var dots = new SideDots();
            dots.Set(-1, false);
            var block = Block(Title(dots, Bone(bone), () => Actor?.Reset(PoseMask.Of(part))));
            AddMuscles(block, bone, ref _refreshFace);
            _refreshFace += () => dots.Set(-1, false);
            return block;
        }

        private void TakeFace(PoseRig rig)
        {
            Show(_eyesBlock, rig == null || rig.HasEyes);
            Show(_neckBlock, rig == null || rig[HumanBodyBones.Neck] != null);
            Show(_jawBlock, rig == null || rig[HumanBodyBones.Jaw] != null);
            Page(PosePage.Face).Arrange();
        }

        private GazeMode Mode => !Data.aimEyes ? GazeMode.Free : Data.eyeAim == EyeAim.Camera ? GazeMode.Camera : GazeMode.Target;

        private void SetGazeMode(GazeMode mode)
        {
            if (Actor == null || Mode == mode) return;
            if (mode == GazeMode.Camera) Actor.AimAtCamera();
            else Actor.SetAim(mode == GazeMode.Target);
        }

        private void LookAt(Camera camera)
        {
            if (Actor != null && camera != null) Actor.LookAt(Actor.ToAvatar(camera.transform.position));
        }

        /// <summary>The main camera, or without one the first that draws on the screen; null without any.</summary>
        private static Camera GameCamera
        {
            get
            {
                var main = Camera.main;
                return main != null ? main : Array.Find(Camera.allCameras, c => c.targetTexture == null && c.cameraType == CameraType.Game);
            }
        }

        private void RefreshCameras()
        {
            _toSceneCamera.SetEnabled(PoseActor.SceneCamera != null);
            _toGameCamera.SetEnabled(GameCamera != null);
        }

        private string TargetName()
        {
            if (Data.eyeAim == EyeAim.Object) return T("ypeTargetObject", "Object");
            if (Data.eyeAim == EyeAim.Actor && _doc.Find(Data.eyeActor) is PoseActorData other) return NameOf(other);
            return T("ypeTargetPoint", "Point");
        }

        private GenericMenu TargetMenu()
        {
            var menu = new GenericMenu();
            if (Actor == null) return menu;
            Add(menu, Item(T("ypeTargetPoint", "Point")), () => Actor?.SetAim(true), true, Data.eyeAim == EyeAim.Point);
            foreach (var other in _stage.Actors.Where(a => a != Actor))
                Add(menu, Item(string.Empty, NameOf(other.Data)), () => Actor?.AimAt(other), true, Data.eyeAim == EyeAim.Actor && Data.eyeActor == other.Id);
            menu.AddSeparator(string.Empty);
            // What is selected in the Hierarchy; anything else goes into the field that then shows.
            var selected = UnityEditor.Selection.activeTransform;
            bool own = selected != null && _stage.Owner(selected) == Actor;
            if (selected != null && !own && !EditorUtility.IsPersistent(selected))
                Add(menu, Item(string.Empty, selected.name), () => Actor?.AimAt(selected), true, Data.eyeAim == EyeAim.Object && Data.eyeObject == selected);
            else menu.AddDisabledItem(Item(T("ypeTargetSelected", "Object Selected in the Hierarchy")));
            return menu;
        }

        private void RefreshFace()
        {
            _board.SetRange(Actor.GazeRange(0), Actor.GazeRange(1));
            _board.SetGaze(Actor.GazeOf(0), Actor.GazeOf(1));
            var mode = Mode;
            for (int i = 0; i < 3; i++) SetOn(_gazeButtons[i], i == (int)mode);
            bool changed = _cameraField.ClassListContains("pe-hidden") == (mode == GazeMode.Camera) || _targetButton.ClassListContains("pe-hidden") == (mode == GazeMode.Target);
            // In one another's place.
            Show(_toSceneCamera.parent, mode == GazeMode.Free);
            Show(_cameraField.parent, mode != GazeMode.Free);
            RefreshCameras();
            Show(_cameraField, mode == GazeMode.Camera);
            Show(_cameraApply, mode == GazeMode.Camera);
            Show(_targetButton, mode == GazeMode.Target);
            Show(_objectField, mode == GazeMode.Target);
            Show(_headFollowsBy, PoseView.HeadFollows);
            SetOn(_headFollows, PoseView.HeadFollows);
            _headFollowsBy.Set(PoseView.HeadFollowsBy.Value);
            if (mode == GazeMode.Camera) _cameraField.SetValueWithoutNotify(Data.eyeObject != null ? Data.eyeObject.GetComponent<Camera>() : null);
            if (mode == GazeMode.Target)
            {
                _targetButton.Q<Label>().text = TargetName();
                _objectField.SetValueWithoutNotify(Data.eyeAim == EyeAim.Object ? Data.eyeObject : null);
            }
            _refreshFace?.Invoke();
            if (changed) Page(PosePage.Face).Arrange();
        }
    }
}
