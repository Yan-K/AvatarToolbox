using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The hands' page: both hands to drag, the rows of the selected finger, and the fingers of a clip.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const int kAllFingers = -1;
        private const BodyPart kFingers = BodyPart.LeftFingers | BodyPart.RightFingers;
        private static readonly HandSlider[] kBending = { HandSlider.Thumb, HandSlider.Index, HandSlider.Middle, HandSlider.Ring, HandSlider.Little };
        private static readonly HandSlider[][] kHandRows = { kBending, new[] { HandSlider.Spread }, new[] { HandSlider.ThumbSpread } };

        [SerializeField] private bool _handsLinked = true;
        /// <summary>The finger the rows are for, or <see cref="kAllFingers"/>; the side of it, and the joint picked.</summary>
        [SerializeField] private int _finger = kAllFingers;
        [SerializeField] private int _handSide = 1;
        /// <summary>The last clip that fingers were taken from, its frame, and whether each hand takes those of the other one.</summary>
        [SerializeField] private AnimationClip _fingerClip;
        [SerializeField] private int _fingerFrame;
        [SerializeField] private bool _fingerFlip;

        [NonSerialized] private HandPad _pad;
        [NonSerialized] private VisualElement _fingerBlock, _clipBlock, _fingerApply, _noFingers;
        [NonSerialized] private PoseField _fingerField;
        [NonSerialized] private FrameBox _fingerFrames;
        [NonSerialized] private Button _fingerMirror;
        [NonSerialized] private FrameCount _fingerCount;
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

            var page = new PosePageView
            {
                Fit = (width, height, wide) =>
                {
                    if (_pad.ClassListContains("pe-hidden")) return 0f;
                    float hands = HandPad.HeightFor(wide ? width / 2f : width), blocks = HeightOf(_fingerBlock) + HeightOf(_clipBlock);
                    return wide ? Mathf.Max(hands, blocks) : hands + blocks;
                },
            };
            _noFingers = Nothing("hand", T("ypeNoFingers", "This avatar has no finger bones"));
            page.Left.Add(_pad);
            page.Left.Add(_noFingers);
            page.Right.Add(_fingerBlock);
            page.Right.Add(BuildFingerClip());
            return page.Watch();
        }

        // ── The fingers of a clip ──

        private VisualElement BuildFingerClip()
        {
            _fingerField = new PoseField(typeof(AnimationClip), false, T("ypeFingerClip", "Finger Clip"));
            _fingerField.RegisterValueChangedCallback(e => SetFingerClip(e.newValue as AnimationClip));
            _fingerFrames = new FrameBox();
            _fingerFrames.Picked += frame => _fingerFrame = frame;
            _fingerMirror = Flat("symmetry", () =>
            {
                _fingerFlip = !_fingerFlip;
                SetOn(_fingerMirror, _fingerFlip);
            }, T("ypeFingerFlipTip", "Each hand takes the fingers of the clip's other one."));

            // As the hands above lie: the right one on the left.
            VisualElement Hands(string text, Action<int> clicked)
            {
                var hands = Segment(MakeButton(null, T("ypeRight", "Right"), () => clicked(1)), MakeButton(null, T("ypeBoth", "Both"), () => clicked(-1)), MakeButton(null, T("ypeLeft", "Left"), () => clicked(0)));
                hands.AddToClassList("pe-segment--wide");
                return Box("pe-line", Text(text, "pe-fingers__label"), hands);
            }
            _fingerApply = Hands(T("ypeApply", "Apply"), TakeFingers);
            _clipBlock = Block(Box("pe-line", _fingerField, _fingerFrames, _fingerMirror), _fingerApply, Hands(T("ypeSave", "Save"), SaveFingers));
            _clipBlock.AddToClassList("pe-block--finger-clip");
            TakeDrops(_clipBlock, clips => SetFingerClip(clips[0]));
            return _clipBlock;
        }

        /// <summary>One without any fingers isn't taken, and that is said.</summary>
        private void SetFingerClip(AnimationClip clip)
        {
            bool empty = clip != null && Actor != null && !(PoseSource.Of(Actor, clip) is PoseSource source && source.Has.Get(kFingers) > 0f);
            Say(empty ? NoFingersIn(clip) : null);
            if (!empty)
            {
                _fingerClip = clip;
                _fingerFrame = 0;
            }
            RefreshFingerClip();
        }

        private static string NoFingersIn(AnimationClip clip) => string.Format(T("ypeNoFingersInClip", "There are no fingers in \"{0}\"."), clip.name);

        /// <summary>Onto the right hand (1), the left one (0) or both (−1): the one clicked, whatever Link Hands and Symmetry say.</summary>
        private void TakeFingers(int side)
        {
            if (Actor == null || _fingerClip == null) return;
            Say(Actor.TakeFingers(PoseSource.Of(Actor, _fingerClip, _fingerFrame), side, _fingerFlip) ? null : NoFingersIn(_fingerClip));
        }

        /// <summary>A clip with nothing in it but these fingers.</summary>
        private void SaveFingers(int side) => SaveParts(PoseMask.Of(side == 0 ? BodyPart.LeftFingers : side == 1 ? BodyPart.RightFingers : kFingers),
            side == 0 ? T("ypeLeftFingers", "Left Fingers") : side == 1 ? T("ypeRightFingers", "Right Fingers") : T("ypePartsFingers", "Fingers"));

        private void RefreshFingerClip()
        {
            // It may have been deleted meanwhile, too.
            _fingerField.SetValueWithoutNotify(_fingerClip);
            int frames = _fingerCount.Of(_fingerClip);
            Show(_fingerFrames, frames > 0);
            _fingerFrames.Set(_fingerFrame, frames);
            SetOn(_fingerMirror, _fingerFlip);
            _fingerApply.SetEnabled(_fingerClip != null);
        }

        /// <summary>In place of what the avatar has no bones for.</summary>
        private static VisualElement Nothing(string icon, string text) => Box("pe-nothing", new PoseIcon(icon, 40f), Text(text, "pe-empty__text"));

        private float HandValue(int side, HandSlider slider) => _handValue;

        private void TakeHands(PoseRig rig)
        {
            bool has = rig == null;
            for (int side = 0; side < 2 && !has; side++)
                for (int finger = 0; finger < 5; finger++) has |= rig[Humanoid.Finger(side, finger, 0)] != null;
            foreach (var part in new[] { _pad, _fingerBlock, _clipBlock }) Show(part, has);
            _clipBlock.EnableInClassList("pe-takes-drops", rig != null);
            RefreshFingerClip();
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
            RefreshFingerClip();
        }
    }
}
