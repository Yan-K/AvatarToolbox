using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The hands' page: both hands to drag, the rows of the selected finger, and the ready-made hands.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const int kAllFingers = -1;
        private static readonly HandSlider[] kBending = { HandSlider.Thumb, HandSlider.Index, HandSlider.Middle, HandSlider.Ring, HandSlider.Little };
        private static readonly HandSlider[][] kHandRows = { kBending, new[] { HandSlider.Spread }, new[] { HandSlider.ThumbSpread } };

        [SerializeField] private bool _handsLinked = true;
        /// <summary>The finger the rows are for, or <see cref="kAllFingers"/>; the side of it, and the joint picked.</summary>
        [SerializeField] private int _finger = kAllFingers;
        [SerializeField] private int _handSide = 1;

        [NonSerialized] private HandPad _pad;
        [NonSerialized] private HandShapeGrid _shapes;
        [NonSerialized] private VisualElement _fingerBlock, _shapesBlock, _noFingers;
        [NonSerialized] private SideDots _fingerDots;
        [NonSerialized] private Button _fingerReset;
        [NonSerialized] private Label _fingerTitle;
        /// <summary>Base, middle, tip and spread of one finger; bending, spread and the thumb's of all of them.</summary>
        [NonSerialized] private PoseRow[] _fingerRows, _handRows;
        [NonSerialized] private float _handValue;
        [NonSerialized] private Func<int, HandSlider, float> _padValue;

        private PosePageView BuildHands()
        {
            _pad = new HandPad(Picture);
            _padValue = _pad.Value;
            _pad.SetLinked(_handsLinked);
            _pad.Picked += Pick;
            _pad.Dragged += part => Actor?.SetHands(part, _padValue);
            _pad.DragEnded += _ => EndDrag();
            _pad.DragCancelled += () => _stage?.Cancel();
            _pad.ResetRequested += part => Actor?.Reset(PoseMask.Of(part));
            _pad.CopyRequested += from => Actor?.CopySide(from, PoseMask.Of(BodyPart.LeftFingers));
            _pad.LinkRequested += linked =>
            {
                _handsLinked = linked;
                _pad.SetLinked(linked);
                RefreshPage();
            };
            _pad.MenuRequested += (bone, at) => JointMenu(bone, -1, at);

            _fingerDots = new SideDots();
            _fingerTitle = Text(null, "pe-title__text");
            _fingerRows = new PoseRow[4];
            string[] names = { T("ypeFingerBase", "Base"), T("ypeFingerMiddleJoint", "Middle"), T("ypeFingerTip", "Tip"), T("ypeSpread", "Spread") };
            for (int i = 0; i < 4; i++)
            {
                int part = i;
                var row = _fingerRows[i] = new PoseRow(new Label(names[i]), null, -1f, 1f, 0f, NumberStyle.Plain, reach: 0.5f);
                row.Changed += value => Actor?.SetFinger(_handSide, _finger, part, value, _handsLinked);
                row.ResetRequested += () => Actor?.Reset(FingerMask(part));
                Ends(row);
            }
            string[] whole = { T("ypeBendAll", "Fingers"), T("ypeSpread", "Spread"), T("ypeThumb", "Thumb") };
            _handRows = new PoseRow[3];
            for (int i = 0; i < 3; i++)
            {
                var sliders = kHandRows[i];
                var row = _handRows[i] = new PoseRow(new Label(whole[i]), null, -1f, 1f, 0f, NumberStyle.Plain);
                row.Changed += value =>
                {
                    _handValue = value;
                    Actor?.SetHands(new HandPart(_handSide, _handsLinked, sliders), HandValue);
                };
                row.ResetRequested += () => Actor?.Reset(PoseMask.Of(new HandPart(_handSide, _handsLinked, sliders)));
                Ends(row);
            }
            var rows = Box("pe-selected__rows");
            foreach (var row in _fingerRows) rows.Add(row);
            foreach (var row in _handRows) rows.Add(row);
            _fingerBlock = Block(Box("pe-title", _fingerDots, _fingerTitle, _fingerReset = Flat("reset", () => Actor?.Reset(FingerMask(-1)), T("ypeResetBoneTip", "Back to how it was loaded."))), rows);
            _fingerBlock.AddToClassList("pe-block--fingers");
            _fingerBlock.AddToClassList("pe-block--first");

            _shapes = new HandShapeGrid(HandShapes.Names, Picture);
            _shapes.Picked += shape => Actor?.SetHand(_handSide, shape, _handsLinked);
            _shapesBlock = Block(_shapes);

            var page = new PosePageView
            {
                Fit = (width, height, wide) =>
                {
                    if (_pad.ClassListContains("pe-hidden")) return 0f;
                    // 17: the block's line and padding.
                    float hands = HandPad.HeightFor(wide ? width / 2f : width), rowsHigh = HeightOf(_fingerBlock), room = height - rowsHigh - (wide ? 0f : hands) - 17f;
                    float grid = Mathf.Clamp(room, 168f, 300f);
                    _shapes.style.height = grid;
                    return wide ? Mathf.Max(hands, rowsHigh + grid + 17f) : hands + rowsHigh + grid + 17f;
                },
            };
            _noFingers = Nothing("hand", T("ypeNoFingers", "This avatar has no finger bones"));
            page.Left.Add(_pad);
            page.Left.Add(_noFingers);
            page.Right.Add(_fingerBlock);
            page.Right.Add(_shapesBlock);
            return page.Watch();
        }

        /// <summary>In place of what the avatar has no bones for.</summary>
        private static VisualElement Nothing(string icon, string text) => Box("pe-nothing", new PoseIcon(icon, 40f), Text(text, "pe-empty__text"));

        private float HandValue(int side, HandSlider slider) => _handValue;

        private void TakeHands(PoseRig rig)
        {
            bool has = rig == null;
            for (int side = 0; side < 2 && !has; side++)
                for (int finger = 0; finger < 5; finger++) has |= rig[Humanoid.Finger(side, finger, 0)] != null;
            foreach (var part in new[] { _pad, _fingerBlock, _shapesBlock }) Show(part, has);
            Show(_noFingers, !has);
            Page(PosePage.Hands).Arrange();
        }

        /// <summary>The rows follow the finger picked last; with a palm or nothing in a hand they are for all fingers.</summary>
        private void SelectInHands()
        {
            var primary = SelectedBones();
            _pad.SetSelection(_bones, primary);
            int joint = -1;
            _finger = kAllFingers;
            if (Humanoid.IsFinger(primary))
            {
                int at = primary - HumanBodyBones.LeftThumbProximal;
                _handSide = at / 15;
                _finger = at % 15 / 3;
                joint = at % 3;
            }
            else if (primary == HumanBodyBones.LeftHand || primary == HumanBodyBones.RightHand) _handSide = primary - HumanBodyBones.LeftHand;
            for (int i = 0; i < _fingerRows.Length; i++)
            {
                Show(_fingerRows[i], _finger >= 0);
                _fingerRows[i].Emphasize(i == joint);
            }
            foreach (var row in _handRows) Show(row, _finger < 0);
            _fingerTitle.text = _finger >= 0 ? Finger(_finger) : T("ypeAllFingers", "All Fingers");
        }

        /// <summary>One row of the finger, all of them (−1), or with no finger all of the hand; on both hands where they are linked.</summary>
        private PoseMask FingerMask(int part)
        {
            var mask = new PoseMask();
            for (int side = 0; side < 2; side++)
            {
                if (side != _handSide && !_handsLinked) continue;
                if (_finger < 0) mask.Set(side == 0 ? BodyPart.LeftFingers : BodyPart.RightFingers, 1f);
                else
                    for (int i = 0; i < 4; i++)
                        if (part < 0 || i == part) mask[Humanoid.FingerMuscle(side, _finger, i)] = 1f;
            }
            return mask;
        }

        private void RefreshHands()
        {
            for (int side = 0; side < 2; side++)
                for (int slider = 0; slider <= (int)HandSlider.ThumbSpread; slider++) _pad.SetValue(side, (HandSlider)slider, Actor.HandValue(side, (HandSlider)slider));
            _fingerDots.Set(_handSide, _handsLinked || PoseView.Symmetry);
            ColorReset(_fingerReset, PoseView.Symmetry && !_handsLinked ? _handSide : -1);
            if (_finger >= 0)
                for (int i = 0; i < 4; i++) _fingerRows[i].Set(Actor.Finger(_handSide, _finger, i));
            else
                for (int i = 0; i < 3; i++)
                {
                    float sum = 0f;
                    foreach (var slider in kHandRows[i]) sum += Actor.HandValue(_handSide, slider);
                    _handRows[i].Set(sum / kHandRows[i].Length);
                }
            _shapes.SetCurrent(ShapeOf(_handSide));
        }

        /// <summary>The ready-made hand a side has now, or −1.</summary>
        private int ShapeOf(int side)
        {
            var muscles = Data.pose.muscles;
            for (int shape = 0; shape < HandShapes.Names.Length; shape++)
            {
                var hand = Shapes.All[shape];
                bool same = true;
                for (int i = 0; i < 20 && same; i++)
                {
                    float want = hand[i / 4][i % 4], has = muscles[Shapes.Muscles[side * 20 + i]];
                    same = Mathf.Abs(has - want) < 0.005f || PoseView.Limits && Mathf.Abs(has - Mathf.Clamp(want, -1f, 1f)) < 0.005f;
                }
                if (same) return shape;
            }
            return -1;
        }

        /// <summary>In a class of its own, made when it is first asked for: Unity answers nothing about muscles while it makes a window.</summary>
        private static class Shapes
        {
            public static readonly float[][][] All = new float[HandShapes.Names.Length][][];
            /// <summary>By side, finger and what it does.</summary>
            public static readonly int[] Muscles = new int[40];

            static Shapes()
            {
                for (int shape = 0; shape < All.Length; shape++) All[shape] = HandShapes.Get(shape);
                for (int i = 0; i < Muscles.Length; i++) Muscles[i] = Humanoid.FingerMuscle(i / 20, i % 20 / 4, i % 4);
            }
        }
    }
}
