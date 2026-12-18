using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Mixing parts of another pose in. While it is open the figure picks parts instead of bones: a click takes one in or out, a
    /// double-click all of that limb, Ctrl several; the slider says how much. The character keeps the mix
    /// (<see cref="PoseActor.Mix(BodyPart, float)"/>).
    /// </summary>
    public sealed partial class PoseEditorWindow
    {
        [SerializeField] private bool _mixOpen;
        [SerializeField] private SourceKind _mixFrom = SourceKind.Clip;
        [SerializeField] private AnimationClip _mixClip;
        [SerializeField] private int _mixFrame;
        [SerializeField] private int _mixActor = -1;
        [SerializeField] private bool _mixMirrored;

        /// <summary>The source of the mix as the controls show it: Undo and a script reload may have brought another one back.</summary>
        [NonSerialized] private SourceTag _mixTag;
        /// <summary>The parts the slider is for.</summary>
        [NonSerialized] private BodyPart _mixParts;
        [NonSerialized] private VisualElement _mixBlock, _mixBody;
        [NonSerialized] private PoseIcon _mixFold, _mixFolded;
        [NonSerialized] private Button _mixSource, _mixMirror, _mixReset;
        [NonSerialized] private PoseField _mixField;
        [NonSerialized] private FrameBox _mixFrameBox;
        [NonSerialized] private PoseRow _mixRow;
        private readonly List<(Button button, BodyPart parts)> _mixChips = new List<(Button, BodyPart)>();
        private readonly Dictionary<HumanBodyBones, float> _mixAmounts = new Dictionary<HumanBodyBones, float>();

        private VisualElement BuildMix()
        {
            var opener = new Button(() => OpenMix(!_mixOpen));
            opener.AddToClassList("pose-extras__opener");
            opener.Add(_mixFold = new PoseIcon("down", 11f));
            opener.Add(_mixFolded = new PoseIcon("right", 11f));
            opener.Add(Text(T("ypeMix", "Mix"), "pose-extras__title"));
            _mixMirror = Flat("symmetry", MirrorMix, T("ypeMixMirrorTip", "Takes the other pose left to right."));
            _mixReset = Flat("reset", () => Actor?.CancelMix(), T("ypeMixResetTip", "Back to the pose before mixing"));

            _mixSource = MakeButton(null, string.Empty, () => Drop(SourceMenu(), _mixSource), T("ypeMixSourceTip", "The pose to mix in"));
            _mixSource.AddToClassList("pe-mix__source");
            _mixSource.Add(Space());
            _mixSource.Add(Arrow());
            _mixField = new PoseField(typeof(AnimationClip), false, T("ypeNoClip", "No Clip"));
            _mixField.AddToClassList("pe-takes-drops");
            _mixField.RegisterValueChangedCallback(e =>
            {
                var last = _mixClip;
                _mixClip = e.newValue as AnimationClip;
                _mixFrame = 0;
                if (_mixClip != null && Actor != null && Source() == null)
                {
                    Say(string.Format(T("ypeNoPoseToMix", "There is no pose in \"{0}\"."), _mixClip.name));
                    _mixClip = last;
                }
                NewSource();
            });
            _mixFrameBox = new FrameBox();
            _mixFrameBox.Picked += frame =>
            {
                _mixFrame = frame;
                NewSource(true);
            };
            _mixFrameBox.Ended += () => _stage?.End();

            var chips = Box("pe-chips");
            _mixChips.Clear();
            void Chip(string text, BodyPart parts)
            {
                var chip = new Button { text = text };
                chip.AddToClassList("pe-chip");
                // Not the button's own click: which keys are held matters.
                chip.RegisterCallback<ClickEvent>(e => PickPart(parts, e.actionKey ? PickMode.Toggle : e.shiftKey ? PickMode.Add : PickMode.Replace));
                _mixChips.Add((chip, parts));
                chips.Add(chip);
            }
            Chip(T("ypeMixAll", "All"), BodyPart.All);
            Chip(T("ypeRightFingers", "Right Fingers"), BodyPart.RightFingers);
            Chip(T("ypeLeftFingers", "Left Fingers"), BodyPart.LeftFingers);
            Chip(T("ypeEyes", "Eyes"), BodyPart.Eyes);
            Chip(T("ypeJaw", "Jaw"), BodyPart.Jaw);
            Chip(T("ypeShowExtraBones", "Extra Bones"), BodyPart.Extras);

            _mixRow = Wide(T("ypeStrength", "Strength"), 0f, 1f, 0f, NumberStyle.Percent, true);
            _mixRow.Changed += value =>
            {
                if (_mixParts != BodyPart.None && EnsureMix()) Actor.Mix(_mixParts, value);
            };
            _mixRow.ResetRequested += () => SetStrength(0f);
            Ends(_mixRow);
            _mixBody = Box("pe-mix__body", Box("pe-line", _mixSource, _mixField, _mixFrameBox), chips, _mixRow);
            _mixBlock = Block(Box("pe-title", opener, _mixMirror, _mixReset), _mixBody);
            ShowMix();
            return _mixBlock;
        }

        private void OpenMix(bool open)
        {
            _mixOpen = open;
            _mixParts = BodyPart.None;
            // Closed, it is done. Opened, whatever is left of an earlier one had another source.
            Actor?.EndMix();
            ShowMix();
            RefreshMixSource();
            SelectInBody();
            RefreshPage();
            Page(PosePage.Body).Arrange();
        }

        private void ShowMix()
        {
            foreach (var part in new VisualElement[] { _mixBody, _mixMirror, _mixReset, _mixFold }) Show(part, _mixOpen);
            Show(_mixFolded, !_mixOpen);
        }

        // ── The source ──

        private GenericMenu SourceMenu()
        {
            var menu = new GenericMenu();
            void Choose(string text, SourceKind from, int actor = -1, bool enabled = true) => Add(menu, Item(string.Empty, text), () =>
            {
                _mixFrom = from;
                _mixActor = actor;
                NewSource();
            }, enabled, _mixFrom == from && _mixActor == actor);
            Choose(T("ypeMixClip", "Clip"), SourceKind.Clip);
            Choose(T("ypeMixClipboard", "Copied Pose"), SourceKind.Copied, -1, PoseClipboard.HasPose);
            if (_stage != null)
                foreach (var actor in _stage.Actors)
                    if (actor != Actor) Choose(NameOf(actor.Data), SourceKind.Character, actor.Id);
            menu.AddSeparator(string.Empty);
            Choose(T("ypeLoadedPose", "Loaded Pose"), SourceKind.Start);
            Choose(T("ypeTPose", "T-Pose"), SourceKind.TPose);
            Choose(T("ypeBindPose", "Bind Pose"), SourceKind.BindPose);
            Choose(T("ypeScenePose", "Scene Pose"), SourceKind.Scene);
            return menu;
        }

        private PoseActor MixActor => _stage?.Find(_mixActor) is PoseActor other && other != Actor ? other : null;

        private bool HasSource => Actor != null && (_mixFrom == SourceKind.Clip ? _mixClip != null : _mixFrom == SourceKind.Copied ? PoseClipboard.HasPose : _mixFrom != SourceKind.Character || MixActor != null);

        /// <summary>The pose chosen, as it is now; null when there is none.</summary>
        private PoseSource Source()
        {
            if (!HasSource) return null;
            switch (_mixFrom)
            {
                case SourceKind.Clip: return PoseSource.Of(Actor, _mixClip, _mixFrame);
                case SourceKind.Copied: return PoseClipboard.Read(Actor);
                case SourceKind.Character: return PoseSource.Of(MixActor);
                case SourceKind.TPose: return PoseSource.Of(Actor, PoseOrigin.TPose);
                case SourceKind.BindPose: return PoseSource.Of(Actor, PoseOrigin.BindPose);
                case SourceKind.Scene: return PoseSource.Of(Actor, PoseOrigin.Scene);
                default: return PoseSource.Of(Actor, PoseOrigin.Start);
            }
        }

        /// <summary>The parts and how much of them stay, taken from the source chosen now. While a frame is dragged it is one edit.</summary>
        private void NewSource(bool dragging = false)
        {
            if (Actor != null && Actor.IsMixing && Source() is PoseSource source)
            {
                _mixTag = source.Tag;
                Actor.ChangeSource(source);
                if (!dragging) _stage.End();
            }
            RefreshMixSource();
            RefreshPage();
        }

        /// <summary>The source as the character has it.</summary>
        private void TakeSource(SourceTag tag)
        {
            if (tag.kind == _mixTag.kind && tag.clip == _mixTag.clip && tag.frame == _mixTag.frame && tag.actor == _mixTag.actor) return;
            _mixTag = tag;
            if (tag.kind == SourceKind.Other) return;
            _mixFrom = tag.kind;
            if (tag.kind == SourceKind.Character) _mixActor = tag.actor;
            if (tag.kind == SourceKind.Clip)
            {
                _mixClip = tag.clip;
                _mixFrame = tag.frame;
            }
            RefreshMixSource();
        }

        private void RefreshMixSource()
        {
            if (_mixBlock == null) return;
            bool clip = _mixFrom == SourceKind.Clip;
            string Name()
            {
                switch (_mixFrom)
                {
                    case SourceKind.Clip: return T("ypeMixClip", "Clip");
                    case SourceKind.Copied: return T("ypeMixClipboard", "Copied Pose");
                    case SourceKind.TPose: return T("ypeTPose", "T-Pose");
                    case SourceKind.BindPose: return T("ypeBindPose", "Bind Pose");
                    case SourceKind.Scene: return T("ypeScenePose", "Scene Pose");
                    case SourceKind.Character: return MixActor != null ? NameOf(MixActor.Data) : T("ypeChoose", "Choose…");
                    default: return T("ypeLoadedPose", "Loaded Pose");
                }
            }
            _mixSource.Q<Label>().text = Name();
            _mixSource.EnableInClassList("pe-mix__source--clip", clip);
            Show(_mixField, clip);
            Show(_mixFrameBox, clip);
            _mixField.SetValueWithoutNotify(_mixClip);
            _mixFrameBox.Set(_mixFrame, PoseClip.Frames(_mixClip));
            SetOn(_mixMirror, _mixMirrored);
        }

        /// <summary>Sees to it that a mix is under way: any other edit has ended the last one.</summary>
        private bool EnsureMix()
        {
            if (Actor == null) return false;
            if (Actor.IsMixing) return true;
            var source = Source();
            if (source == null) return false;
            _mixTag = source.Tag;
            return Actor.StartMix(source, _mixMirrored);
        }

        private void MirrorMix()
        {
            _mixMirrored = !_mixMirrored;
            if (Actor != null && Actor.IsMixing) Actor.MirrorMix(_mixMirrored);
            SetOn(_mixMirror, _mixMirrored);
        }

        // ── The parts ──

        private static readonly BodyPart[] kWholes =
        {
            BodyPart.WholeHead, BodyPart.Torso, BodyPart.Hips, BodyPart.WholeLeftArm | BodyPart.LeftFingers, BodyPart.WholeRightArm | BodyPart.RightFingers,
            BodyPart.WholeLeftLeg, BodyPart.WholeRightLeg,
        };

        private void PickPart(HumanBodyBones bone, PickMode how)
        {
            if (bone != HumanBodyBones.LastBone) PickPart(PoseMask.PartOf(bone), how);
            else
            {
                _mixParts = BodyPart.None;
                RefreshMix();
            }
        }

        /// <summary>All of the limb, or of the head or torso, that a bone of the figure belongs to.</summary>
        private void PickWhole(HumanBodyBones bone)
        {
            var part = PoseMask.PartOf(bone);
            _mixParts = Array.Find(kWholes, whole => (whole & part) != 0) | part;
            SetStrength(1f);
            RefreshMix();
        }

        /// <summary>The strength of the one that has the least: 0 when not all of the parts are in.</summary>
        private float Least(BodyPart parts)
        {
            if (!Actor.IsMixing) return 0f;
            float least = 1f;
            // The extra bones are the highest bit.
            for (uint bit = 1; bit != 0; bit <<= 1)
                if (((uint)parts & bit) != 0) least = Mathf.Min(least, Actor.MixStrength.Get((BodyPart)bit));
            return least;
        }

        private void PickPart(BodyPart part, PickMode how)
        {
            if (Actor == null) return;
            var before = _mixParts;
            bool had = (before & part) == part;
            float now = Least(part), last = _mixRow.Value;
            _mixParts = part;
            if (how == PickMode.Replace)
            {
                // The first click takes it in, the next one out; one that is in already is first picked for the slider.
                if (had && before == part && now > 0f) SetStrength(0f);
                else if (now == 0f) SetStrength(1f);
            }
            else if (had)
            {
                SetStrength(0f);
                _mixParts = before & ~part;
            }
            else
            {
                if (now == 0f) SetStrength(before != BodyPart.None && last > 0f ? last : 1f);
                _mixParts = before | part;
            }
            RefreshMix();
        }

        private void SetStrength(float value)
        {
            if (_mixParts == BodyPart.None || Actor == null || value == 0f && !Actor.IsMixing || !EnsureMix()) return;
            _stage.End();
            Actor.Mix(_mixParts, value);
            _stage.End();
        }

        private void RefreshMix()
        {
            if (!_mixOpen || Actor == null)
            {
                _map.SetAmounts(null);
                return;
            }
            // Read anew each time: Undo puts another one in its place.
            var strength = Actor.IsMixing ? Actor.MixStrength : null;
            if (strength != null) TakeSource(Actor.MixSource);
            _mixAmounts.Clear();
            strength?.Amounts(_mixAmounts);
            _map.SetAmounts(_mixAmounts);
            _bones.Clear();
            for (int b = 0; b < Humanoid.BoneCount; b++)
                if ((PoseMask.PartOf((HumanBodyBones)b) & _mixParts) != 0) _bones.Add((HumanBodyBones)b);
            _map.SetSelection(_bones, HumanBodyBones.LastBone);
            foreach (var (button, parts) in _mixChips)
            {
                bool all = parts == BodyPart.All;
                button.EnableInClassList("pe-chip--in", strength != null && (all ? strength.IsWhole : strength.Get(parts) > 0f));
                button.EnableInClassList("pe-chip--picked", all ? _mixParts == parts : (_mixParts & parts) == parts);
            }
            _mixRow.SetEnabled(_mixParts != BodyPart.None && HasSource);
            _mixRow.Set(strength != null && _mixParts != BodyPart.None ? strength.Get(_mixParts) : 0f);
            _mixReset.SetEnabled(strength != null && !strength.IsEmpty);
            if (strength == null) return;
            // As Undo left it.
            if (Actor.IsMixMirrored != _mixMirrored) SetOn(_mixMirror, _mixMirrored = Actor.IsMixMirrored);
        }
    }
}
