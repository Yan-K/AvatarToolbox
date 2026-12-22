using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The body's page: the figure, the selected bone, what goes from one side to the other, and the extra bones. Mixing is in Mix.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kExtrasKey = "YanK.PoseEditor.ExtrasOpen", kHeightKey = "YanK.PoseEditor.FigureHeight", kWidthKey = "YanK.PoseEditor.FigureWidth";
        /// <summary>The figure at its smallest, how high it would like to be above an open list, and how small the user can drag it: each of its parts can still be clicked.</summary>
        private const float kFigure = 260f, kFigureGood = 340f, kFigureLow = 200f;
        /// <summary>The least width for what stands beside the figure: half of the narrowest page that has both side by side.</summary>
        private const float kBeside = kWide / 2f;
        /// <summary>In a lower window the extra bones are closed until the user opens them.</summary>
        private const float kTall = 760f;
        /// <summary>Beside the figure they are open as soon as there is room for a few of them.</summary>
        private const float kRoom = 150f;
        /// <summary>The list's title with the block's line and padding.</summary>
        private const float kExtrasHead = 24f + 9f;

        [NonSerialized] private BodyMap _map;
        [NonSerialized] private VisualElement _selectedBlock, _selectedRows, _toolsBlock, _extrasBlock, _split;
        /// <summary>From right to left and from left to right.</summary>
        [NonSerialized] private Button[] _sideButtons;
        [NonSerialized] private SideDots _selectedDots;
        [NonSerialized] private Label _selectedTitle;
        [NonSerialized] private Button _selectedReset, _selectedPin, _selectedHold, _selectedFlat;
        [NonSerialized] private PoseRow _more;
        [NonSerialized] private ExtraList _extras;
        [NonSerialized] private ExtraGroups _groups;
        /// <summary>Brings the selected bone's rows up to date.</summary>
        [NonSerialized] private Action _refreshSelected;
        /// <summary>The joint the rows were made for. Undo and other avatars put new ones in its place.</summary>
        [NonSerialized] private Link _rowsOf;
        private readonly List<HumanBodyBones> _bones = new List<HumanBodyBones>();
        /// <summary>The limits of the character worked on.</summary>
        [NonSerialized] private MuscleAngles _angles;

        private PosePageView BuildBody()
        {
            _map = new BodyMap(Picture);
            _mixMapped = false;
            _map.Picked += (bone, how) =>
            {
                if (MixPicks) PickPart(bone, how);
                else Pick(bone, how);
            };
            _map.ChainPicked += bone =>
            {
                if (MixPicks) PickWhole(bone);
                else if (Actor?.Rig.LinkOf(bone) is Link link) _stage.SelectChain(Actor, link.Index);
            };
            _map.Boxed += PickBoxed;
            _map.PinClicked += TogglePin;
            _map.MenuRequested += JointMenu;

            var page = new PosePageView { Fit = FitBody };
            page.Left.Add(_map);
            page.Right.Add(BuildSelected());
            page.Right.Add(BuildTools());
            page.Right.Add(BuildMix());
            page.Right.Add(BuildExtras());
            page.Right.Add(_split = BuildSplit());
            return page.Watch();
        }

        /// <summary>
        /// How large the user has dragged the figure: its height with the rest below it, its part of the page's width with the
        /// rest beside it. 0: not at all, then it is worked out.
        /// </summary>
        [NonSerialized] private float _figureHeight, _figureWidth;
        /// <summary>What figure and list were given last, and for which page. Beside the rest the figure has a column of its own, and may be smaller than that is high.</summary>
        [NonSerialized] private (float width, float height, bool wide, float figure, float list, float column, float size) _shared;

        /// <summary>
        /// The figure is as large as the user has dragged it, or takes what the rest leaves. The list of extra bones has what is
        /// left then, no more than it needs with all of its groups open, so that opening one moves nothing. With too little room
        /// for both the page scrolls.
        /// </summary>
        private float FitBody(float width, float height, bool wide)
        {
            float others = HeightOf(_selectedBlock) + HeightOf(_toolsBlock) + HeightOf(_mixBlock);
            bool open = !_mixOpen && (ExtrasWanted ?? (wide ? height - others >= kRoom : position.height >= kTall));
            if (_extras.Open != open) _extras.Open = open;
            // With Edit off there are no extra bones to list; nothing moves for that.
            if (_groups == null && _shared.width == width && _shared.height == height && _shared.wide == wide) return Share();
            bool listed = !_extrasBlock.ClassListContains("pe-hidden");
            float rows = open ? _extras.FullHeight : 0f, head = listed ? kExtrasHead : 0f;
            float all = listed ? head + rows : 0f, least = listed ? head + Mathf.Min(rows, 60f) : 0f, room = height - others;
            float figure, list, column = width, size = float.PositiveInfinity;
            if (wide)
            {
                // It grows and shrinks with its column, from how it stands in half of the page.
                float half = width / 2f, usual = Mathf.Min(Mathf.Max(kFigure, height), BodyMap.HeightFor(half));
                float narrowest = Mathf.Max(BodyMap.WidthFor(kFigureLow), half * kFigureLow / usual);
                column = _figureWidth > 0f ? Mathf.Clamp(_figureWidth * width, narrowest, Mathf.Max(half, width - kBeside)) : half;
                size = Mathf.Min(usual * column / half, BodyMap.HeightFor(column));
                figure = Mathf.Max(height, size);
                list = Mathf.Clamp(room, least, all);
            }
            else if (_figureHeight > 0f)
            {
                // Higher than the width allows it only gets where there would be nothing else.
                figure = Mathf.Clamp(_figureHeight, kFigureLow, Mathf.Max(BodyMap.HeightFor(width), room - least));
                list = Mathf.Clamp(room - figure, least, all);
            }
            else
            {
                list = Mathf.Clamp(room - kFigureGood, least, all);
                figure = Mathf.Max(kFigure, room - list);
            }
            _shared = (width, height, wide, figure, list, column, size);
            return Share();

            float Share()
            {
                var page = Page(PosePage.Body);
                page.Left.style.flexGrow = wide ? _shared.column : new StyleFloat(StyleKeyword.Null);
                page.Right.style.flexGrow = wide ? width - _shared.column : new StyleFloat(StyleKeyword.Null);
                _map.Highest = _shared.size;
                _map.style.height = _shared.figure;
                _extrasBlock.style.height = _shared.list;
                return wide ? Mathf.Max(_shared.figure, others + _shared.list) : _shared.figure + others + _shared.list;
            }
        }

        private static float HeightOf(VisualElement element) => float.IsNaN(element.layout.height) ? 0f : element.layout.height;

        /// <summary>The line between the figure and the rest, below it or beside it: dragged it makes the figure larger or smaller; a double-click has its size worked out again.</summary>
        private VisualElement BuildSplit()
        {
            _figureHeight = EditorPrefs.GetFloat(kHeightKey, 0f);
            _figureWidth = EditorPrefs.GetFloat(kWidthKey, 0f);
            // The line above the extra bones there was before this one.
            EditorPrefs.DeleteKey("YanK.PoseEditor.ExtrasShare");
            Vector2 from = default;
            float start = 0f;
            bool dragging = false;
            var split = Box("pe-split", Box("pe-split__grip"));
            split[0].pickingMode = PickingMode.Ignore;
            float Size() => _shared.wide ? _shared.column / _shared.width : _shared.figure;
            void Take(float size)
            {
                if (_shared.wide) _figureWidth = size;
                else _figureHeight = size;
                Page(PosePage.Body).Arrange();
            }
            split.RegisterCallback<PointerDownEvent>(e =>
            {
                // With Edit off all stays as it is.
                if (e.button != 0 || _groups == null) return;
                e.StopPropagation();
                if (e.clickCount == 2)
                {
                    EditorPrefs.DeleteKey(_shared.wide ? kWidthKey : kHeightKey);
                    Take(0f);
                    return;
                }
                split.CapturePointer(e.pointerId);
                from = e.position;
                start = Size();
                dragging = false;
            });
            split.RegisterCallback<PointerMoveEvent>(e =>
            {
                float way = _shared.wide ? e.position.x - from.x : e.position.y - from.y;
                if (!split.HasPointerCapture(e.pointerId) || !dragging && Mathf.Abs(way) < 3f) return;
                dragging = true;
                Take(Mathf.Max(0.001f, start + (_shared.wide ? way / _shared.width : way)));
            });
            split.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!split.HasPointerCapture(e.pointerId)) return;
                e.StopPropagation();
                split.ReleasePointer(e.pointerId);
            });
            split.RegisterCallback<PointerCaptureOutEvent>(_ =>
            {
                if (!dragging) return;
                dragging = false;
                // Where the line is: the mouse may have gone on further than it could.
                Take(Size());
                EditorPrefs.SetFloat(_shared.wide ? kWidthKey : kHeightKey, Size());
            });
            return split;
        }

        // ── The selected bone ──

        private VisualElement BuildSelected()
        {
            _selectedDots = new SideDots();
            _selectedTitle = Text(null, "pe-title__text");
            _selectedPin = Flat("pin", () => TogglePin(SelectedLimb), T("ypePinTip", "Keeps the hand or foot in place while the body moves"));
            _selectedHold = Flat("down", () =>
            {
                if (Actor == null || SelectedLimb < 0) return;
                var menu = new GenericMenu();
                HoldItems(menu, SelectedLimb, string.Empty);
                Drop(menu, _selectedHold);
            }, null, 9f);
            _selectedHold.AddToClassList("pe-title__arrow");
            _selectedFlat = Flat("ground", () =>
            {
                if (SelectedLimb >= 2) Actor.FlattenFoot(SelectedLimb);
            }, T("ypeFlatFootTip", "Foot flat on the ground"));
            _selectedReset = Flat("reset", () => Actor?.Reset(_stage.SelectedParts), T("ypeResetBoneTip", "Back to how it was loaded"));
            _selectedRows = Box("pe-selected__rows");
            _more = new PoseRow(new Label(T("ypeStart", "Loaded")), new Label(T("ypeMore", "More")), -1f, 1f, 0f, NumberStyle.Amount, true, true) { tooltip = T("ypeMoreTip", "Nearer to the loaded pose, or further away from it") };
            _more.AddToClassList("pe-more");
            _more.Changed += value => Actor?.Exaggerate(_stage.SelectedParts, value);
            Ends(_more);
            _selectedBlock = Block(Box("pe-title", _selectedDots, _selectedTitle, _selectedPin, _selectedHold, _selectedFlat, _selectedReset), _selectedRows, _more);
            _selectedBlock.AddToClassList("pe-block--first");
            return _selectedBlock;
        }

        private static VisualElement Block(params VisualElement[] children) => Box("pe-block", children);

        /// <summary>The limb of the bone picked last, or −1.</summary>
        private int SelectedLimb => _stage?.PrimaryLink is Link link && link.IsHuman ? Humanoid.LimbOf(link.Bone) : -1;

        /// <summary>The end of a row's drag is the end of the edit; Esc takes it back.</summary>
        private void Ends(PoseRow row)
        {
            row.Ended += EndDrag;
            row.Cancelled += () => _stage?.Cancel();
        }

        private void EndDrag()
        {
            _stage?.End();
            // The controls keep what the user asked for while it is dragged; the joints may not have gone that far.
            RefreshPage();
        }

        private void Pick(HumanBodyBones bone, PickMode how)
        {
            if (_stage == null) return;
            if (bone == HumanBodyBones.LastBone) _stage.ClearSelection();
            else _stage.Select(Actor, bone, HowOf(how));
        }

        private static Picking HowOf(PickMode how) => how == PickMode.Toggle ? Picking.Toggle : how == PickMode.Add ? Picking.Add : Picking.Only;

        /// <summary>The areas in a box drawn on the figure; none of them: nothing is picked any more.</summary>
        private void PickBoxed(IReadOnlyList<HumanBodyBones> bones, PickMode how)
        {
            if (Actor == null) return;
            if (!MixPicks)
            {
                _stage.Select(Actor, PoseBox.Pick(_stage.Selection, bones.Select(b => Actor.Rig.LinkOf(b)).Where(l => l != null).Select(l => l.Index).ToList(), HowOf(how)));
                return;
            }
            var parts = BodyPart.None;
            foreach (var bone in bones) parts |= PoseMask.PartOf(bone);
            if (parts == BodyPart.None) PickPart(HumanBodyBones.LastBone, how);
            else PickPart(parts, how);
        }

        private void TogglePin(int limb)
        {
            if (Actor != null && limb >= 0) Actor.SetPin(limb, !Data.pins[limb].on);
        }

        /// <summary>Lists the humanoid ones of the selected joints in <see cref="_bones"/>, for the pictures. Returns the one picked last.</summary>
        private HumanBodyBones SelectedBones()
        {
            _bones.Clear();
            if (Actor == null) return HumanBodyBones.LastBone;
            foreach (int index in _stage.Selection)
                if (index >= 0 && Actor.Rig.Links[index].IsHuman) _bones.Add(Actor.Rig.Links[index].Bone);
            return _stage.PrimaryLink is Link link ? link.Bone : HumanBodyBones.LastBone;
        }

        private void SelectInBody()
        {
            var primary = SelectedBones();
            if (!MixPicks)
            {
                _map.SetSelection(_bones, primary);
                _mixMapped = false;
            }
            if (_stage != null) _extras.SetSelection(_stage.Selection);
            foreach (var button in _sideButtons) button.SetEnabled(_stage == null || _stage.HasSides);

            _selectedRows.Clear();
            _refreshSelected = null;
            var link = _rowsOf = _stage?.PrimaryLink;
            bool target = _stage != null && _stage.Primary == PoseStage.EyeTarget;
            int limb = SelectedLimb, more = _stage != null ? _stage.Selection.Count - 1 : 0;
            _selectedTitle.text = link != null ? link.Label + (more > 0 ? " +" + more : string.Empty) : target ? T("ypeEyeTarget", "Eye Target") : T("ypeWholeBody", "Whole Body");
            Show(_selectedPin, limb >= 0);
            Show(_selectedHold, limb >= 0);
            Show(_selectedFlat, limb >= 2 && link.Bone == Humanoid.Limbs[limb].End);
            Show(_selectedReset, !target);
            _more.SetEnabled(!target);
            ColorSelected();

            if (Actor != null && _stage.Primary == PoseStage.Nothing) AddWhole();
            else if (target) AddVector(T("ypePosition", "Position"), () => Data.eyeTarget, v => Actor.MoveEyeTarget(v));
            else if (link != null && !link.IsHuman)
            {
                AddVector(T("ypeRotation", "Rotation"), () => Signed(link.Copy.localRotation), v => Actor.Rotate(link, (link.Copy.parent.rotation * Quaternion.Euler(v)).normalized));
                if (Actor.CanMove(link)) AddPull();
            }
            else if (link != null && link.Bone == HumanBodyBones.Hips)
            {
                // The body's frame: upright is 0, whichever way the rig's bone points.
                AddVector(T("ypePosition", "Position"), () => link.Copy.position, v => Actor.Move(HumanBodyBones.Hips, v));
                AddVector(T("ypeRotation", "Rotation"), () => Signed(Data.pose.bodyRotation),
                    v => Actor.Rotate(link, (Quaternion.Euler(v) * Quaternion.Inverse(Data.pose.bodyRotation) * link.Copy.rotation).normalized));
            }
            else if (link != null) AddMuscles(_selectedRows, link.Bone, ref _refreshSelected);
            if (limb >= 0) AddLimbRow(limb, link.Bone);
            _refreshSelected?.Invoke();
        }

        /// <summary>All of the body with its pins: where the hips are, and which way it faces.</summary>
        private void AddWhole()
        {
            // While a letter is dragged every value is for the pose the drag began on.
            Vector3 hips = default;
            Quaternion turn = default;
            void Move(Func<(Vector3 to, Quaternion turn)> way)
            {
                if (!_stage.IsUnderWay(Actor, "body"))
                {
                    hips = Actor.Rig.Hips.position;
                    turn = Data.pose.bodyRotation;
                }
                var (to, by) = way();
                Actor.MoveBody(to, by);
            }
            AddVector(T("ypePosition", "Position"), () => Actor.Rig.Hips.position, v => Move(() => (new Vector3(v.x, v.y - hips.y, v.z), Quaternion.identity)));
            AddVector(T("ypeRotation", "Rotation"), () => Signed(Data.pose.bodyRotation), v => Move(() => (new Vector3(hips.x, 0f, hips.z), (Quaternion.Euler(v) * Quaternion.Inverse(turn)).normalized)));
        }

        /// <summary>How a strand bends when it is pulled, and whether those beside it come along: the same two options as in the eye's panel.</summary>
        private void AddPull()
        {
            var softness = PoseView.SoftnessBy;
            var row = Wide(softness.Label, softness.Min, softness.Max, softness.Min, new NumberStyle(1f, 0f, 0, softness.Unit));
            row.Changed += value => softness.Value = Mathf.Round(value);
            row.ResetRequested += softness.Reset;
            _selectedRows.Add(row);
            var follow = PoseView.ChainsFollowing;
            var box = new Toggle { text = follow.Label };
            box.AddToClassList("pe-selected__toggle");
            box.RegisterValueChangedCallback(e => follow.Value = e.newValue);
            _selectedRows.Add(box);
            _refreshSelected += () =>
            {
                row.Set(softness.Value);
                box.SetValueWithoutNotify(follow.Value);
            };
        }

        /// <summary>Both sides' dots where Symmetry makes the rows below work on both.</summary>
        private void ColorSelected()
        {
            var link = _stage?.PrimaryLink;
            int one = link != null && link.IsHuman && PoseView.Symmetry ? Humanoid.SideOf(link.Bone) : -1;
            ColorReset(_selectedReset, one);
            if (link == null) _selectedDots.Hide();
            else if (!link.IsHuman) _selectedDots.Set(link.Chain?.Group != null ? PoseView.ExtraColor(link.Chain.Group.Color) : PoseView.Extra);
            else
            {
                int side = Humanoid.SideOf(link.Bone);
                _selectedDots.Set(side, side >= 0 && PoseView.Symmetry);
            }
        }

        /// <summary>A reset is for one side also where the sliders below move both: then it has that side's colour. −1: the usual one.</summary>
        private static void ColorReset(Button reset, int side)
        {
            var color = side >= 0 ? PoseColors.Of(side) : new StyleColor(StyleKeyword.Null);
            // Asked with every change of a pose. The colour, not the side: the user can choose others.
            if (reset.style.color == color) return;
            reset.style.color = color;
            reset.Q<PoseIcon>().MarkDirtyRepaint();
        }

        /// <summary>What a limb's bones have besides their muscles: which way the elbow or knee points, the collarbone, heel and toes.</summary>
        private void AddLimbRow(int which, HumanBodyBones bone)
        {
            var limb = Humanoid.Limbs[which];
            if (bone == limb.Upper || bone == limb.Lower)
            {
                if (!Actor.PointerOf(which, out _)) return;
                var row = Wide(limb.Leg ? T("ypeKneeWay", "Knee Direction") : T("ypeElbowWay", "Elbow Direction"), -180f, 180f, 0f, NumberStyle.Degrees);
                row.Changed += value => Actor?.SetPointing(which, value);
                row.ResetRequested += () => Actor?.PointTo(which, PointWay.Start);
                Ends(row);
                _selectedRows.Add(row);
                _refreshSelected += () =>
                {
                    if (Actor.PointerOf(which, out var pointer)) row.Set(Mathf.DeltaAngle(0f, pointer.Angle));
                };
            }
            else if (bone == limb.End && limb.Leg)
            {
                var row = new PoseRow(new Label(T("ypeHeel", "Heel")), new Label(T("ypeToes", "Toes")), -45f, 60f, 0f, NumberStyle.Degrees) { tooltip = T("ypeFootRollTip", "Rolls the foot onto its heel or its toes") };
                row.Changed += value => Actor?.SetFootRoll(which, value);
                row.ResetRequested += () => Actor?.FlattenFoot(which);
                Ends(row);
                _selectedRows.Add(row);
                _refreshSelected += () => row.Set(Actor.FootRoll(which));
            }
            else if (bone == limb.End)
            {
                var row = Wide(T("ypeShoulderFollow", "Shoulder Follows"), 0f, 1f, 0f, NumberStyle.Percent);
                row.tooltip = T("ypeShoulderFollowTip", "How far the shoulder goes along when the hand is moved");
                row.Changed += value => PoseView.ShouldersFollow = value;
                row.ResetRequested += PoseView.ResetShouldersFollow;
                _selectedRows.Add(row);
                _refreshSelected += () => row.Set(PoseView.ShouldersFollow);
            }
        }

        /// <summary>A row with one long name in place of its two ends.</summary>
        private static PoseRow Wide(string text, float min, float max, float rest, NumberStyle style, bool mix = false)
        {
            var label = new Label(text);
            label.AddToClassList("pe-slide__end--wide");
            return new PoseRow(label, null, min, max, rest, style, false, mix);
        }

        private static Vector3 Signed(Quaternion rotation)
        {
            Vector3 euler = rotation.eulerAngles;
            return new Vector3(Mathf.DeltaAngle(0f, euler.x), Mathf.DeltaAngle(0f, euler.y), Mathf.DeltaAngle(0f, euler.z));
        }

        /// <summary>A row for each muscle of a bone: nodding and swinging first, twisting last.</summary>
        private void AddMuscles(VisualElement rows, HumanBodyBones bone, ref Action refresh)
        {
            var muscles = new List<int>(Humanoid.MusclesOf(bone));
            int Order(int muscle)
            {
                string name = Humanoid.ShortName(muscle);
                return name == "Twist" ? 4 : name == "Tilt" ? 3 : name == "Turn" || name == "In-Out" || name == "Left-Right" ? 2 : name == "Front-Back" ? 1 : 0;
            }
            muscles.Sort((a, b) => Order(a).CompareTo(Order(b)));
            foreach (int muscle in muscles)
            {
                var row = MuscleRow(muscle);
                rows.Add(row);
                int each = muscle, sign = EndsOf(muscle).sign;
                refresh += () =>
                {
                    row.Restyle(PoseView.Degrees && _angles != null ? _angles.StyleOf(each, sign) : NumberStyle.Percent);
                    row.Set(sign * Data.pose.muscles[each]);
                };
            }
        }

        private PoseRow MuscleRow(int muscle)
        {
            var (left, right, sign) = EndsOf(muscle);
            VisualElement End(string text, string icon) => text != null ? new Label(text) : Box("pe-slide__icon", new PoseIcon(icon, 13f));
            // A joint can stand past its limits: the number says so, and takes it too. The eyes' own are so narrow that their slider goes past them.
            bool wide = Humanoid.IsEye(Humanoid.BoneOf(muscle)) && Actor != null && !PoseView.Limits;
            var (low, high) = wide ? Actor.Solver.Angles.RangeOf(muscle, MuscleAngles.EyesTyped) : (-2f, 2f);
            float end = wide ? Mathf.Min(-low, high) : 1f;
            var row = new PoseRow(End(left, "twistL"), End(right, "twistR"), -end, end, 0f, NumberStyle.Percent, reach: (Mathf.Max(-low, high) / end - 1f) / 2f);
            row.Changed += value => Actor?.SetMuscle(muscle, Mathf.Clamp(sign * value, low, high));
            if (Humanoid.IsEye(Humanoid.BoneOf(muscle)))
            {
                bool limits = PoseView.Limits;
                _refreshSelected += () =>
                {
                    if (row.parent != null && limits != PoseView.Limits) SelectInBody();
                };
            }
            row.ResetRequested += () =>
            {
                if (Actor == null) return;
                var parts = new PoseMask();
                parts[muscle] = 1f;
                Actor.Reset(parts);
            };
            Ends(row);
            return row;
        }

        private void AddVector(string label, Func<Vector3> get, Action<Vector3> set)
        {
            var field = new Vector3Field(label);
            field.AddToClassList("pe-vector");
            field.RegisterValueChangedCallback(e =>
            {
                if (Actor != null) set(e.newValue);
            });
            // After dragging a letter, and after typing.
            field.RegisterCallback<PointerUpEvent>(_ => _stage?.End(), TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(_ => _stage?.End());
            _selectedRows.Add(field);
            _refreshSelected += () =>
            {
                // Not under the user's fingers while it is typed in.
                if (field.focusController?.focusedElement is VisualElement focused && field.Contains(focused)) return;
                Vector3 v = get();
                field.SetValueWithoutNotify(new Vector3(Round(v.x), Round(v.y), Round(v.z)));
            };
        }

        private static float Round(float v) => Mathf.Round(v * 1000f) / 1000f;

        private void RefreshBody()
        {
            for (int limb = 0; limb < 4; limb++) _map.SetPin(limb, Data.pins[limb].on);
            if (SelectedLimb >= 0) SetOn(_selectedPin, Data.pins[SelectedLimb].on);
            if (_rowsOf != _stage.PrimaryLink) SelectInBody();
            else
            {
                ColorSelected();
                _refreshSelected?.Invoke();
            }
            RefreshMix();
            if (_groups != null && _groups == Actor.Rig.Groups && _groups.ReadEdited(Actor.Pose)) _extras.Refresh();
        }

        // ── From side to side, ground ──

        private VisualElement BuildTools()
        {
            // The avatar's right is on the left, as on the figure: only the arrow turns.
            Button Side(int from)
            {
                var button = MakeButton(null, null, () => CopySide(from), from == 0 ? T("ypeLeftToRightTip", "The left side to the right: what is selected, or everything") : T("ypeRightToLeftTip", "The right side to the left: what is selected, or everything"));
                var first = Text(T("ypeR", "R"), "pe-side");
                var last = Text(T("ypeL", "L"), "pe-side");
                void Recolor()
                {
                    first.style.color = PoseColors.Of(1);
                    last.style.color = PoseColors.Of(0);
                }
                button.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    PoseColors.Changed += Recolor;
                    Recolor();
                });
                button.RegisterCallback<DetachFromPanelEvent>(_ => PoseColors.Changed -= Recolor);
                button.Add(first);
                button.Add(new PoseIcon(from == 0 ? "toLeft" : "toRight", 12f));
                button.Add(last);
                OnRight(button, () => Drop(SideMenu(from), button));
                return button;
            }

            var ground = MakeButton("ground", T("ypeGround", "Ground"), () => Actor?.Ground(), T("ypeGroundTip", "Puts the lowest part of the body on the ground"));
            OnRight(ground, () => Drop(GroundMenu(), ground));
            _sideButtons = new[] { Side(1), Side(0) };
            return _toolsBlock = Block(Box("pe-tools", MakeButton("symmetry", T("ypeMirror", "Mirror"), () => Actor?.Mirror(), T("ypeMirrorTip", "Turns the whole pose left to right")),
                _sideButtons[0], _sideButtons[1], ground));
        }

        private GenericMenu GroundMenu()
        {
            var menu = new GenericMenu();
            Add(menu, Item(T("ypeGroundBody", "Lowest Part of the Body")), () => Actor?.Ground(), Actor != null);
            Add(menu, Item(T("ypeGroundSoles", "Soles")), () => Actor?.Ground(GroundBy.Soles), Actor != null);
            return menu;
        }

        private static void OnRight(VisualElement element, Action clicked) => element.RegisterCallback<PointerUpEvent>(e =>
        {
            if (e.button != 1) return;
            e.StopPropagation();
            clicked();
        });

        // ── The extra bones ──

        /// <summary>The list as the user left it; null: by the window's height.</summary>
        private static bool? ExtrasWanted
        {
            get => EditorPrefs.HasKey(kExtrasKey) ? EditorPrefs.GetBool(kExtrasKey) : (bool?)null;
            set => EditorPrefs.SetBool(kExtrasKey, value == true);
        }

        private VisualElement BuildExtras()
        {
            _extras = new ExtraList();
            _extras.OpenChanged += open =>
            {
                ExtrasWanted = open;
                // One of the two at a time.
                if (open && _mixOpen) OpenMix(false);
                else Page(PosePage.Body).Arrange();
            };
            _extras.ShownRequested += (chains, shown) => _groups?.SetShown(chains, shown);
            _extras.OnlyRequested += group => _groups?.ShowOnly(group);
            _extras.Picked += chains =>
            {
                if (Actor != null) _stage.Select(Actor, ExtraGroups.Joints(chains));
            };
            _extras.ViewRequested += button => Drop(ExtraViewMenu(), button);
            _extras.MenuRequested += ExtraMenu;
            // Below the last row is empty space like beside the figure.
            _extras.RegisterCallback<PointerDownEvent>(e =>
            {
                if (_stage == null || e.button != 0 || e.actionKey || e.shiftKey) return;
                for (var at = e.target as VisualElement; at != null && at != _extras; at = at.hierarchy.parent)
                    if (at is Scroller || at.ClassListContains("pose-extras__head") || at.ClassListContains(BaseVerticalCollectionView.itemUssClassName)) return;
                _stage.ClearSelection();
            }, TrickleDown.TrickleDown);
            _extrasBlock = Block(_extras);
            _extrasBlock.AddToClassList("pe-block--extras");
            return _extrasBlock;
        }

        private PosePageView Page(PosePage page) => _pageViews[Array.IndexOf(kPages, page)];

        /// <summary>Which bones the character worked on has.</summary>
        private void TakeBones()
        {
            var rig = Actor?.Rig;
            _map.SetBones(bone => rig != null && rig[bone] != null);
            _angles = rig != null ? MuscleAngles.Of(rig.Avatar) : null;
            TakeGroups(rig?.Groups);
            TakeHands(rig);
            TakeFace(rig);
            RefreshMix();
        }

        private void TakeGroups(ExtraGroups groups)
        {
            if (_groups != null) _groups.Changed -= OnGroups;
            _groups = groups;
            if (_groups != null) _groups.Changed += OnGroups;
            if (!IsBuilt) return;
            if (_groups != null && Actor != null) _groups.ReadEdited(Actor.Pose);
            _extras.SetGroups(_groups);
            Show(_extrasBlock, _groups == null || _groups.Chains.Count > 0);
            Page(PosePage.Body).Arrange();
        }

        private void OnGroups()
        {
            _extras.Refresh();
            ColorSelected();
            Page(PosePage.Body).Arrange();
        }

        private GenericMenu ExtraViewMenu()
        {
            var menu = new GenericMenu();
            var worn = (PoseToggle)Find("ExtrasWorn");
            Add(menu, Item(worn.Label), () => worn.Value = !worn.Value, true, worn.Value);
            Add(menu, Item(T("ypeExtraForget", "Reset Shown Bones")), () => _groups.Forget(), _groups != null && !_groups.IsForgotten);
            return menu;
        }

        private static PoseSetting Find(string key)
        {
            foreach (var setting in PoseView.All)
                if (setting.Key == key) return setting;
            return null;
        }
    }
}
