using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Mixing other poses in: a list of clips and the like, each on top of those above it. With any in it the figure picks the parts
    /// the chosen one is for instead of bones; the slider says how much of it. The character keeps the mix
    /// (<see cref="PoseActor.MixLayers"/>), so Undo and a script reload bring all of it back. Folding the block only hides it.
    /// </summary>
    public sealed partial class PoseEditorWindow
    {
        private const float kMixRow = 22f;
        /// <summary>With more rows the list scrolls.</summary>
        private const int kMixRows = 5;

        [SerializeField] private bool _mixOpen;
        /// <summary>The row that the figure, the parts and the slider are for.</summary>
        [SerializeField] private int _mixLayer;

        /// <summary>Whether the character had a mix when the page was last brought up to date; and whether the figure shows its parts.</summary>
        [NonSerialized] private bool _wasMixing, _mixOnMap;
        [NonSerialized] private VisualElement _mixBlock, _mixBody, _mixChosen;
        [NonSerialized] private Label _mixTitle;
        [NonSerialized] private PoseIcon _mixFold, _mixFolded;
        [NonSerialized] private ListView _mixList;
        [NonSerialized] private PoseField _mixField;
        [NonSerialized] private PoseRow _mixRow;
        /// <summary>What the list shows a row for: only how many matters, the rows ask the character.</summary>
        private readonly List<int> _mixItems = new List<int>();
        /// <summary>What each row shows now, the clip's by how often it was changed. Empty: the rows have to be filled again.</summary>
        private readonly List<(string name, AnimationClip clip, int at, int frame, bool mirrored, float weight)> _mixShown = new List<(string, AnimationClip, int, int, bool, float)>();
        private readonly List<(Button button, BodyPart parts)> _mixChips = new List<(Button, BodyPart)>();
        /// <summary>What the figure shows, while <see cref="_mixMapped"/>; and the one that is made next.</summary>
        private Dictionary<HumanBodyBones, float> _mixAmounts = new Dictionary<HumanBodyBones, float>(), _mixNext = new Dictionary<HumanBodyBones, float>();
        [NonSerialized] private bool _mixMapped;

        /// <summary>The figure picks parts of the mix, not bones.</summary>
        private bool MixPicks => _mixOpen && Actor != null && Actor.MixLayers.Count > 0;

        private VisualElement BuildMix()
        {
            var opener = new Button(() => OpenMix(!_mixOpen));
            opener.AddToClassList("pose-extras__opener");
            opener.Add(_mixFold = new PoseIcon("down", 11f));
            opener.Add(_mixFolded = new PoseIcon("right", 11f));
            opener.Add(_mixTitle = Text(null, "pose-extras__title"));

            _mixItems.Clear();
            _mixList = new ListView(_mixItems, kMixRow, () => new MixRow(this), (row, i) => ((MixRow)row).Set(i))
            {
                selectionType = SelectionType.Single, virtualizationMethod = CollectionVirtualizationMethod.FixedHeight, horizontalScrollingEnabled = false,
                reorderable = true, reorderMode = ListViewReorderMode.Animated,
            };
            _mixList.AddToClassList("pe-mix__list");
            _mixList.selectionChanged += _ =>
            {
                if (_mixList.selectedIndex >= 0) ChooseMix(_mixList.selectedIndex);
                // By Esc, or for a moment while a row is taken hold of: one is always chosen.
                else _mixList.schedule.Execute(MarkMixRow);
            };
            _mixList.itemIndexChanged += (from, to) =>
            {
                _mixLayer = to;
                Actor?.MoveMix(from, to);
                // Whatever came of it, once the list has let go: the rows are others now, also where they show the same.
                _mixList.schedule.Execute(() =>
                {
                    _mixShown.Clear();
                    RefreshMix();
                });
            };

            _mixField = new PoseField(typeof(AnimationClip), false, T("ypeMixAdd", "Add Clip"));
            _mixField.RegisterValueChangedCallback(_ => TakePicked());
            _mixField.RegisterCallback<ExecuteCommandEvent>(e =>
            {
                if (e.commandName == "ObjectSelectorCanceled") _mixField.SetValueWithoutNotify(null);
            });
            Button more = null;
            more = MakeButton(null, null, () => Drop(SourceMenu(), more), T("ypeMixSourceTip", "The pose to mix in"));
            more.Add(Arrow());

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
            _mixRow.Changed += value => Actor?.SetMixWeight(_mixLayer, value);
            _mixRow.ResetRequested += () =>
            {
                _stage?.End();
                Actor?.SetMixWeight(_mixLayer, 1f);
                EndDrag();
            };
            Ends(_mixRow);
            var apply = MakeButton(null, T("ypeApply", "Apply"), () => CloseMix(true));
            apply.AddToClassList("pe-primary");
            _mixChosen = Box("pe-mix__chosen", chips, _mixRow, Box("pe-line", Space(), MakeButton(null, T("ypeCancel", "Cancel"), () => CloseMix(false), T("ypeMixResetTip", "Back to the pose before mixing")), apply));
            _mixBody = Box("pe-mix__body", _mixList, Box("pe-line", _mixField, more), _mixChosen);
            _mixBlock = Block(Box("pe-title", opener), _mixBody);
            TakeDrops(_mixBlock, AddClips);
            ShowMix();
            return _mixBlock;
        }

        private void OpenMix(bool open)
        {
            _mixOpen = open;
            ShowMix();
            SelectInBody();
            RefreshPage();
            Page(PosePage.Body).Arrange();
        }

        private void ShowMix()
        {
            Show(_mixBody, _mixOpen);
            Show(_mixFold, _mixOpen);
            Show(_mixFolded, !_mixOpen);
            NameMix();
            // A list that didn't show may not have filled all of its rows.
            _mixShown.Clear();
        }

        /// <summary>Folded, the title says how many are in it.</summary>
        private void NameMix()
        {
            int count = !_mixOpen && Actor != null ? Actor.MixLayers.Count : 0;
            _mixTitle.text = count > 0 ? T("ypeMix", "Mix") + " " + count : T("ypeMix", "Mix");
        }

        /// <summary>Done: what was mixed stays, or all goes back to before it. Undo brings the list back either way.</summary>
        private void CloseMix(bool keep)
        {
            if (keep) Actor?.ApplyMix();
            else Actor?.CancelMix();
            OpenMix(false);
        }

        /// <summary>How many frames a clip has, counted once: <see cref="PoseClip.Frames"/> only knows the last one it was asked for.</summary>
        private struct FrameCount
        {
            private AnimationClip _clip;
            private int _at, _frames;

            public int Of(AnimationClip clip)
            {
                if (clip == null) return 0;
                int at = EditorUtility.GetDirtyCount(clip);
                if (clip == _clip && at == _at) return _frames;
                _clip = clip;
                _at = at;
                return _frames = PoseClip.Frames(clip);
            }
        }

        /// <summary>One row: a source, what of it is taken, and how much.</summary>
        private sealed class MixRow : VisualElement
        {
            private readonly PoseEditorWindow _window;
            private readonly Label _name = Text(null, "pe-name"), _amount = Text(null, "pe-mix__amount");
            private readonly FrameBox _frames = new FrameBox();
            private readonly Button _mirror;
            private FrameCount _count;
            private int _index;

            public MixRow(PoseEditorWindow window)
            {
                _window = window;
                AddToClassList("pe-mix__row");
                _frames.Picked += frame => _window.SetMixFrame(_index, frame);
                _frames.Ended += _window.EndDrag;
                // Its number is dragged too: that isn't for the order.
                _frames.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
                _mirror = Flat("symmetry", () => _window.MirrorMix(_index), T("ypeMixMirrorTip", "Mirrors the pose that is mixed in"));
                var remove = Flat("plus", () => _window.RemoveMix(_index), T("ypeRemove", "Remove"), 11f);
                remove.AddToClassList("pe-notice__close");
                foreach (var piece in new VisualElement[] { _name, _frames, _mirror, _amount, remove }) Add(piece);
            }

            public void Set(int index)
            {
                var layers = _window.Actor?.MixLayers;
                if (layers == null || index >= layers.Count) return;
                _index = index;
                var layer = layers[index];
                _name.text = _name.tooltip = _window.NameOf(layer.tag);
                int frames = layer.tag.kind == SourceKind.Clip ? _count.Of(layer.tag.clip) : 0;
                Show(_frames, frames > 0);
                _frames.Set(layer.tag.frame, frames);
                SetOn(_mirror, layer.mirrored);
                _amount.text = NumberStyle.Percent.Write(layer.weight);
            }
        }

        // ── What is in the list ──

        private string NameOf(SourceTag tag)
        {
            switch (tag.kind)
            {
                case SourceKind.Clip: return tag.clip != null ? tag.clip.name : T("ypeMissingClip", "Missing Clip");
                case SourceKind.Copied: return T("ypeMixClipboard", "Copied Pose");
                case SourceKind.TPose: return T("ypeTPose", "T-Pose");
                case SourceKind.BindPose: return T("ypeBindPose", "Bind Pose");
                case SourceKind.Scene: return T("ypeScenePose", "Scene Pose");
                case SourceKind.Character: return _doc.Find(tag.actor) is PoseActorData other ? NameOf(other) : T("ypeMissingAvatar", "Missing Avatar");
                default: return T("ypeLoadedPose", "Loaded Pose");
            }
        }

        /// <summary>What can be mixed in besides clips, as it is now.</summary>
        private GenericMenu SourceMenu()
        {
            var menu = new GenericMenu();
            void Choose(string text, Func<PoseSource> source, bool enabled = true) => Add(menu, Item(string.Empty, text), () =>
            {
                if (Actor != null && source() is PoseSource pose) AddSources(new[] { pose });
            }, enabled && Actor != null);
            Choose(T("ypeMixClipboard", "Copied Pose"), () => PoseClipboard.Read(Actor), PoseClipboard.HasPose);
            if (_stage != null)
                foreach (var actor in _stage.Actors)
                {
                    int id = actor.Id;
                    if (actor != Actor) Choose(NameOf(actor.Data), () => PoseSource.Of(_stage.Find(id)));
                }
            menu.AddSeparator(string.Empty);
            Choose(T("ypeLoadedPose", "Loaded Pose"), () => PoseSource.Of(Actor, PoseOrigin.Start));
            Choose(T("ypeTPose", "T-Pose"), () => PoseSource.Of(Actor, PoseOrigin.TPose));
            Choose(T("ypeBindPose", "Bind Pose"), () => PoseSource.Of(Actor, PoseOrigin.BindPose));
            Choose(T("ypeScenePose", "Scene Pose"), () => PoseSource.Of(Actor, PoseOrigin.Scene));
            return menu;
        }

        /// <summary>Unity's object picker, or the search window in its place, is being used.</summary>
        private static bool IsPicking => focusedWindow != null && (focusedWindow.GetType().Name == "ObjectSelector" || focusedWindow.GetType().Namespace == "UnityEditor.Search");

        /// <summary>The clip chosen in the field, which is empty again after it. The picker tells every one that is only looked at: meant is the one it is closed on.</summary>
        private void TakePicked()
        {
            if (!(_mixField.value is AnimationClip clip)) return;
            if (IsPicking)
            {
                _mixField.schedule.Execute(TakePicked).StartingIn(100);
                return;
            }
            _mixField.SetValueWithoutNotify(null);
            AddClips(new[] { clip });
        }

        /// <summary>Clips without a pose are left out, and said.</summary>
        private void AddClips(IReadOnlyList<AnimationClip> clips)
        {
            if (Actor == null) return;
            var sources = new List<PoseSource>();
            var without = new List<string>();
            foreach (var clip in clips)
                if (PoseSource.Of(Actor, clip) is PoseSource source) sources.Add(source);
                else without.Add(clip.name);
            Say(without.Count > 0 ? string.Format(T("ypeNoPoseToMix", "No pose in: {0}"), string.Join(", ", without)) : null);
            AddSources(sources);
        }

        private void AddSources(IReadOnlyList<PoseSource> sources)
        {
            if (sources.Count == 0) return;
            if (!_mixOpen) OpenMix(true);
            Actor.AddMix(sources);
            _mixLayer = Actor.MixLayers.Count - 1;
            RefreshMix();
            // Once it is as high as it has to be.
            _mixList.schedule.Execute(() => _mixList.ScrollToItem(_mixLayer));
        }

        private void ChooseMix(int layer)
        {
            if (_mixLayer == layer) return;
            _mixLayer = layer;
            MarkMixRow();
            RefreshMixParts();
        }

        private void MarkMixRow()
        {
            if (_mixLayer < _mixItems.Count && _mixList.selectedIndex != _mixLayer) _mixList.SetSelectionWithoutNotify(new[] { _mixLayer });
        }

        private void SetMixFrame(int layer, int frame)
        {
            if (Actor == null || layer >= Actor.MixLayers.Count) return;
            ChooseMix(layer);
            Actor.ChangeSource(PoseSource.Of(Actor, Actor.MixLayers[layer].tag.clip, frame), layer);
        }

        private void MirrorMix(int layer)
        {
            if (Actor == null || layer >= Actor.MixLayers.Count) return;
            ChooseMix(layer);
            Actor.MirrorMix(!Actor.MixLayers[layer].mirrored, layer);
        }

        private void RemoveMix(int layer)
        {
            // The same one stays chosen; in place of itself the one after it.
            if (layer < _mixLayer) _mixLayer--;
            Actor?.RemoveMix(layer);
        }

        // ── Dropping clips ──

        /// <summary>Has a block take clips dropped anywhere on it for itself, several too. Avatars are for the window, as everywhere.</summary>
        private void TakeDrops(VisualElement block, Action<IReadOnlyList<AnimationClip>> dropped)
        {
            void Take(EventBase e, bool drop)
            {
                // Without Edit the window has it.
                if (!block.ClassListContains("pe-takes-drops")) return;
                bool takes = TakesDrop(out var avatars, out _), clips = takes && avatars.Count == 0;
                block.EnableInClassList("pe-drop-here", clips && !drop);
                rootVisualElement.EnableInClassList("pe-drop", takes && !clips && !drop);
                e.StopPropagation();
                if (!drop)
                {
                    DragAndDrop.visualMode = takes ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                    return;
                }
                if (!takes) return;
                DragAndDrop.AcceptDrag();
                if (clips) dropped(DragAndDrop.objectReferences.OfType<AnimationClip>().ToList());
                else AddCharacters(avatars);
            }
            // Before a field in it takes the first one.
            block.RegisterCallback<DragUpdatedEvent>(e => Take(e, false), TrickleDown.TrickleDown);
            block.RegisterCallback<DragPerformEvent>(e => Take(e, true), TrickleDown.TrickleDown);
            block.RegisterCallback<DragLeaveEvent>(_ => block.RemoveFromClassList("pe-drop-here"));
            block.RegisterCallback<DragExitedEvent>(_ => block.RemoveFromClassList("pe-drop-here"));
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
        }

        /// <summary>All of the limb, or of the head or torso, that a bone of the figure belongs to.</summary>
        private void PickWhole(HumanBodyBones bone)
        {
            var part = PoseMask.PartOf(bone);
            PickPart(Array.Find(kWholes, whole => (whole & part) != 0) | part, PickMode.Replace);
        }

        /// <summary>The chosen source is for these parts only, or with Ctrl and Shift for them too, or not any more. Of none nothing changes, nor of those it says nothing about.</summary>
        private void PickPart(BodyPart parts, PickMode how)
        {
            if (!MixPicks) return;
            var layer = Actor.MixLayers[_mixLayer];
            if (layer.goal.has.Get(parts) == 0f) return;
            var mask = how == PickMode.Replace ? new PoseMask() : layer.strength.Clone();
            mask.Set(parts, how == PickMode.Toggle && All(p => layer.strength.Get(p) > 0f, parts) ? 0f : 1f);
            if (!All(p => layer.strength.Get(p) == mask.Get(p), BodyPart.All)) Actor.SetMixParts(_mixLayer, mask);
        }

        private static bool All(Predicate<BodyPart> has, BodyPart parts)
        {
            // The extra bones are the highest bit.
            for (uint bit = 1; bit != 0; bit <<= 1)
                if (((uint)parts & bit) != 0 && !has((BodyPart)bit)) return false;
            return true;
        }

        // ── Keeping it up to date ──

        private void RefreshMix()
        {
            if (_mixBlock == null) return;
            _mixBlock.EnableInClassList("pe-takes-drops", Actor != null);
            _wasMixing = Actor != null && Actor.IsMixing;
            int count = Actor != null ? Actor.MixLayers.Count : 0;
            // Without Edit there is nothing to choose from; the choice is for when it is on again.
            if (Actor != null) _mixLayer = Mathf.Clamp(_mixLayer, 0, Mathf.Max(0, count - 1));
            NameMix();
            Show(_mixList, count > 0);
            Show(_mixChosen, count > 0);
            // A row in the hand is the list's own, until it is let go.
            if (!_mixList.HasPointerCapture(PointerId.mousePointerId))
            {
                bool changed = _mixItems.Count != count;
                if (changed)
                {
                    _mixItems.Clear();
                    for (int i = 0; i < count; i++) _mixItems.Add(i);
                    _mixList.style.height = Mathf.Min(count, kMixRows) * kMixRow;
                }
                if (TakeShown(count) || changed) _mixList.RefreshItems();
                MarkMixRow();
            }
            RefreshMixParts();
        }

        /// <summary>Notes what the rows have to show, and returns whether that is something else than before.</summary>
        private bool TakeShown(int count)
        {
            bool changed = _mixShown.Count > count;
            if (changed) _mixShown.RemoveRange(count, _mixShown.Count - count);
            for (int i = 0; i < count; i++)
            {
                var layer = Actor.MixLayers[i];
                var clip = layer.tag.kind == SourceKind.Clip ? layer.tag.clip : null;
                var now = (NameOf(layer.tag), clip, clip != null ? EditorUtility.GetDirtyCount(clip) : 0, layer.tag.frame, layer.mirrored, layer.weight);
                if (i == _mixShown.Count) _mixShown.Add(now);
                else if (_mixShown[i].Equals(now)) continue;
                else _mixShown[i] = now;
                changed = true;
            }
            return changed;
        }

        /// <summary>The figure, the parts and the slider, for the row chosen.</summary>
        private void RefreshMixParts()
        {
            if (!MixPicks)
            {
                if (!_mixOnMap) return;
                // It is for the bones again.
                _mixOnMap = _mixMapped = false;
                _map.SetAmounts(null);
                var primary = SelectedBones();
                _map.SetSelection(_bones, primary);
                return;
            }
            _mixOnMap = true;
            // Read anew each time: Undo puts another one in its place.
            var layer = Actor.MixLayers[_mixLayer];
            PoseMask strength = layer.strength, has = layer.goal.has;
            _mixNext.Clear();
            _bones.Clear();
            for (int b = 0; b < Humanoid.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                float amount = strength.Get(bone) * has.Get(bone);
                if (amount == 0f) continue;
                _bones.Add(bone);
                _mixNext[bone] = amount * layer.weight;
            }
            if (!_mixMapped || !Same(_mixNext, _mixAmounts))
            {
                _mixMapped = true;
                (_mixAmounts, _mixNext) = (_mixNext, _mixAmounts);
                _map.SetAmounts(_mixAmounts);
                _map.SetSelection(_bones, HumanBodyBones.LastBone);
            }
            foreach (var (button, parts) in _mixChips)
            {
                bool there = has.Get(parts) > 0f;
                button.SetEnabled(there);
                button.EnableInClassList("pe-chip--in", there && (parts == BodyPart.All ? strength.IsWhole : strength.Get(parts) > 0f));
            }
            _mixRow.Set(layer.weight);
        }

        private static bool Same(Dictionary<HumanBodyBones, float> one, Dictionary<HumanBodyBones, float> other)
        {
            if (one.Count != other.Count) return false;
            foreach (var pair in one)
                if (!other.TryGetValue(pair.Key, out float amount) || amount != pair.Value) return false;
            return true;
        }
    }
}
