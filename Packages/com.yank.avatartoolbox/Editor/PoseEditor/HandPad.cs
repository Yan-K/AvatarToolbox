using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>The sliders on a hand: how straight each finger is, how far the four fingers and the thumb are spread.</summary>
    internal enum HandSlider { Thumb, Index, Middle, Ring, Little, Spread, ThumbSpread }

    /// <summary>The sliders of one hand that move or go back together.</summary>
    internal readonly struct HandPart
    {
        /// <summary>0 left, 1 right: the hand under the mouse.</summary>
        public readonly int Side;
        /// <summary>The hands are linked: the other one does the same.</summary>
        public readonly bool Both;
        public readonly IReadOnlyList<HandSlider> Sliders;

        public HandPart(int side, bool both, IReadOnlyList<HandSlider> sliders)
        {
            Side = side;
            Both = both;
            Sliders = sliders;
        }
    }

    /// <summary>
    /// Both hands with the sliders on them. Drag a finger along itself, the palm for the whole hand, several selected fingers
    /// together; Shift drags finely, Esc takes the drag back. Double-click asks for a reset. Values run from −1 to 1 as the
    /// muscles do: a finger −1 bent in, 1 straight; the thumb's spread 1 next to the index finger.
    /// </summary>
    internal sealed class HandPad : PoseGraphic
    {
        private const int kNone = -1, kPalm = 7, kSliders = 7;
        private const float kWidest = 300f, kEdge = 26f, kTop = 30f, kBottom = 16f;
        private static readonly HandSlider[] kFingers = { HandSlider.Thumb, HandSlider.Index, HandSlider.Middle, HandSlider.Ring, HandSlider.Little };
        private static readonly HandSlider[] kAll = { HandSlider.Thumb, HandSlider.Index, HandSlider.Middle, HandSlider.Ring, HandSlider.Little, HandSlider.Spread, HandSlider.ThumbSpread };
        /// <summary>The left hand from left to right, for the arrow keys. The right hand is the same backwards.</summary>
        private static readonly int[] kAcross = { (int)HandSlider.Thumb, (int)HandSlider.ThumbSpread, (int)HandSlider.Index, (int)HandSlider.Middle, (int)HandSlider.Ring, (int)HandSlider.Little, (int)HandSlider.Spread, kPalm };

        /// <summary>What is under the mouse.</summary>
        private readonly struct Hit : IEquatable<Hit>
        {
            public static readonly Hit None = new Hit(0, kNone);
            public readonly int Side;
            /// <summary>A HandSlider, kPalm or kNone.</summary>
            public readonly int What;
            /// <summary>The joint of a finger; −1 = its knob.</summary>
            public readonly int Joint;

            public Hit(int side, int what, int joint = -1)
            {
                Side = side;
                What = what;
                Joint = joint;
            }

            public bool IsNone => What == kNone;
            public bool IsFinger => What >= 0 && What < 5;
            public bool Equals(Hit other) => Side == other.Side && What == other.What && Joint == other.Joint;
        }

        private readonly float[,] _values = new float[2, kSliders], _from = new float[2, kSliders];
        private readonly HashSet<HumanBodyBones> _selected = new HashSet<HumanBodyBones>();
        private readonly Label _left, _right;
        private readonly VisualElement _middle;
        private readonly VisualElement[] _resets = new VisualElement[2];
        private readonly PoseIcon _linkIcon;
        private readonly Button _link;
        private HumanBodyBones _primary = HumanBodyBones.LastBone;
        private bool _linked;
        private Hit _hovered = Hit.None, _pressed = Hit.None;
        private HandPart _drag;
        private Vector2 _pressedAt, _last;
        private float _travel;
        private bool _dragging, _pickOnRelease, _byKey;

        /// <summary>How high it makes itself at a width.</summary>
        public static float HeightFor(float width) => Mathf.Min(kWidest, (width - kEdge) / 2f / (PoseShapes.HandMax - PoseShapes.HandMin)) + kTop + kBottom;

        /// <summary>A joint was clicked, or the palm (LeftHand, RightHand); LastBone = the empty space.</summary>
        public event Action<HumanBodyBones, PickMode> Picked;
        /// <summary>One drag, or one arrow key held down: started, moved (read <see cref="Value"/>), ended. One step to undo.</summary>
        public event Action<HandPart> DragStarted, Dragged, DragEnded;
        /// <summary>Esc during a drag, in place of DragEnded: the values are as before it.</summary>
        public event Action DragCancelled;
        /// <summary>Double-click on a finger, a slider or the palm, or the button on the wrist. The pad changes nothing itself.</summary>
        public event Action<HandPart> ResetRequested;
        /// <summary>An arrow between the hands: copy from this side (0 left, 1 right) to the other.</summary>
        public event Action<int> CopyRequested;
        /// <summary>The chain between the hands, with what it should become.</summary>
        public event Action<bool> LinkRequested;
        /// <summary>Right-click: the bone (or LastBone) and the place in the window.</summary>
        public event Action<HumanBodyBones, Vector2> MenuRequested;

        /// <param name="text">Turns an English text into the user's language; null = English.</param>
        public HandPad(Func<string, string> text = null) : base(text)
        {
            AddToClassList("pose-stage");
            AddToClassList("pose-hands");
            // As high as the hands are at this width: a percentage here is one of the width.
            var height = new VisualElement { pickingMode = PickingMode.Ignore };
            float half = 1f / (2f * (PoseShapes.HandMax - PoseShapes.HandMin));
            height.style.flexShrink = 0f;
            height.style.marginTop = kTop + kBottom - kEdge * half;
            height.style.paddingTop = Length.Percent(100f * half);
            style.maxHeight = kWidest + kTop + kBottom;
            Add(height);

            Add(_right = SideLabel(1, "pose-side--right"));
            Add(_left = SideLabel(0, "pose-side--left"));

            _middle = new VisualElement { pickingMode = PickingMode.Ignore };
            _middle.AddToClassList("pose-hands__middle");
            var buttons = new VisualElement();
            buttons.AddToClassList("pose-segment");
            var toLeft = IconButton(new PoseIcon("toLeft", 13f, 1), "Left to Right", () => CopyRequested?.Invoke(0));
            var toRight = IconButton(new PoseIcon("toRight", 13f, 0), "Right to Left", () => CopyRequested?.Invoke(1));
            toLeft.AddToClassList("pose-segment__first");
            toRight.AddToClassList("pose-segment__last");
            buttons.Add(toLeft);
            buttons.Add(_link = IconButton(_linkIcon = new PoseIcon("link", 13f), "Link Hands", () => LinkRequested?.Invoke(!_linked)));
            buttons.Add(toRight);
            _middle.Add(buttons);
            Add(_middle);
            for (int side = 1; side >= 0; side--)
            {
                int hand = side;
                _resets[side] = IconButton(new PoseIcon("reset", 13f), side == 0 ? "Reset Left Hand" : "Reset Right Hand",
                    () => ResetRequested?.Invoke(new HandPart(hand, _linked, kAll)));
                _resets[side].AddToClassList("pose-hands__reset");
                Add(_resets[side]);
            }

            RegisterCallback<GeometryChangedEvent>(_ => Place());
            RegisterCallback<PointerDownEvent>(Press);
            RegisterCallback<PointerMoveEvent>(Move);
            RegisterCallback<PointerUpEvent>(Release);
            RegisterCallback<PointerCaptureOutEvent>(_ => End());
            RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (_pressed.IsNone) Hover(Hit.None);
            });
            RegisterCallback<KeyDownEvent>(Key);
            RegisterCallback<KeyUpEvent>(e =>
            {
                if (_byKey && WayOf(e.keyCode).y != 0f) End();
            });
            RegisterCallback<BlurEvent>(_ =>
            {
                if (_byKey) End();
                if (!_dragging) Hover(Hit.None);
            });
            RegisterCallback<DetachFromPanelEvent>(_ => End());
        }

        private Button IconButton(PoseIcon icon, string english, Action clicked)
        {
            var button = new Button(clicked);
            button.AddToClassList("pose-button");
            button.Add(icon);
            button.RegisterCallback<TooltipEvent>(e =>
            {
                e.tooltip = Text(english);
                e.rect = button.worldBound;
                e.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            return button;
        }

        // ── State, set from outside ──

        public float Value(int side, HandSlider slider) => _values[side, (int)slider];

        public void SetValue(int side, HandSlider slider, float value)
        {
            if (_values[side, (int)slider] == value) return;
            _values[side, (int)slider] = value;
            MarkDirtyRepaint();
        }

        /// <summary>Bones that are not in a hand are left out.</summary>
        public void SetSelection(IEnumerable<HumanBodyBones> bones, HumanBodyBones primary)
        {
            _selected.Clear();
            if (bones != null) _selected.UnionWith(bones);
            _primary = primary;
            MarkDirtyRepaint();
        }

        /// <summary>Both hands show and take the same.</summary>
        public void SetLinked(bool linked)
        {
            _linked = linked;
            _link.EnableInClassList("pose-on", linked);
            _linkIcon.MarkDirtyRepaint();
            MarkDirtyRepaint();
        }

        // ── Layout ──

        private PoseFrame FrameOf(int side)
        {
            float w = contentRect.width, h = contentRect.height, across = PoseShapes.HandMax - PoseShapes.HandMin;
            float scale = Mathf.Max(1f, Mathf.Min((w - kEdge) / 2f / across, kWidest, h - kTop - kBottom));
            float gap = 8f + Mathf.Max(0f, w - kEdge - 2f * across * scale) * 0.3f, off = gap / 2f - PoseShapes.HandMin * scale;
            float top = kTop + Mathf.Max(0f, h - kTop - kBottom - scale) / 2f;
            return new PoseFrame(contentRect.position + new Vector2(w / 2f + (side == 0 ? off : -off), top), scale, side == 1);
        }

        private static float Grow(in PoseFrame frame) => Mathf.Sqrt(frame.Scale / 220f);

        private void Place()
        {
            for (int side = 0; side < 2; side++)
            {
                Vector2 wrist = FrameOf(side).ToPixels(new Vector2(0f, 0.93f));
                _resets[side].style.left = wrist.x - 11f;
                _resets[side].style.top = _middle.style.top = wrist.y - 20f;
            }
        }

        private static float Share(float value) => Mathf.Clamp01(value / 2f + 0.5f);

        private static PoseArc ArcOf(int slider) => slider == (int)HandSlider.Spread ? PoseShapes.Spread : PoseShapes.ThumbSpread;

        /// <summary>A knob's place in the shape, t from 0 to 1.</summary>
        private static Vector2 KnobAt(int slider, float t)
        {
            if (slider >= 5) return ArcOf(slider).At(t);
            var (from, to) = PoseShapes.Curl[slider];
            return Vector2.Lerp(from, to, 0.1f + 0.9f * t);
        }

        private Vector2 KnobOf(int side, int slider) => FrameOf(side).ToPixels(KnobAt(slider, Share(_values[side, slider])));

        /// <summary>Where a point is along a slider: 1 further is the slider's whole length.</summary>
        private static float Along(int slider, in PoseFrame frame, Vector2 at)
        {
            Vector2 p = frame.ToShape(at);
            if (slider == (int)HandSlider.Spread || slider == (int)HandSlider.ThumbSpread) return ArcOf(slider).Along(p);
            var (from, to) = PoseShapes.Curl[slider == kPalm ? (int)HandSlider.Middle : slider];
            // The whole hand: straight up and down.
            if (slider == kPalm) return -p.y / ((to - from).magnitude * 0.9f);
            return Vector2.Dot(p - from, to - from) / ((to - from).sqrMagnitude * 0.9f);
        }

        private Hit Find(Vector2 at)
        {
            var hit = Hit.None;
            float nearest = Mathf.Max(9f, 8f * Grow(FrameOf(0)));
            for (int side = 0; side < 2; side++)
                for (int slider = 0; slider < kSliders; slider++)
                {
                    float far = (KnobOf(side, slider) - at).magnitude;
                    if (far >= nearest) continue;
                    nearest = far;
                    hit = new Hit(side, slider);
                }
            if (!hit.IsNone) return hit;
            for (int side = 0; side < 2; side++)
            {
                var frame = FrameOf(side);
                Vector2 p = frame.ToShape(at);
                for (int slider = 5; slider < kSliders; slider++)
                    if (ArcOf(slider).Distance(p) * frame.Scale <= 6f) return new Hit(side, slider);
                for (int finger = 0; finger < 5; finger++)
                    for (int joint = 0; joint < 3; joint++)
                        if (PoseShapes.Fingers[finger][joint].Contains(p)) return new Hit(side, finger, joint);
                if (PoseShapes.Palm.Contains(p)) return new Hit(side, kPalm);
            }
            return Hit.None;
        }

        // ── Selection ──

        private bool IsSelected(HumanBodyBones bone, HumanBodyBones partner) => _selected.Contains(bone) || _linked && _selected.Contains(partner);
        private bool HasHand(int side) => IsSelected(HumanBodyBones.LeftHand + side, HumanBodyBones.LeftHand + 1 - side);
        private bool HasJoint(int side, int finger, int joint) => IsSelected(Humanoid.Finger(side, finger, joint), Humanoid.Finger(1 - side, finger, joint));
        private bool HasFinger(int side, int finger) => HasJoint(side, finger, 0) || HasJoint(side, finger, 1) || HasJoint(side, finger, 2);

        private bool IsSelected(in Hit hit) => hit.What == kPalm ? HasHand(hit.Side) : hit.IsFinger && (hit.Joint < 0 ? HasFinger(hit.Side, hit.What) : HasJoint(hit.Side, hit.What, hit.Joint));

        /// <summary>The bone a click selects. On a knob: the joint that is selected already, or the middle one.</summary>
        private HumanBodyBones BoneOf(in Hit hit)
        {
            if (hit.What == kPalm) return HumanBodyBones.LeftHand + hit.Side;
            if (!hit.IsFinger) return HumanBodyBones.LastBone;
            int joint = hit.Joint;
            for (int i = 0; i < 3 && joint < 0; i++)
                if (_selected.Contains(Humanoid.Finger(hit.Side, hit.What, i))) joint = i;
            return Humanoid.Finger(hit.Side, hit.What, joint < 0 ? 1 : joint);
        }

        /// <summary>What a drag there moves: the slider, every finger from the palm, or all selected fingers from one of them.</summary>
        private HandPart PartOf(Hit hit, bool together)
        {
            if (hit.What == kPalm) return new HandPart(hit.Side, _linked, kFingers);
            if (together && hit.IsFinger && HasFinger(hit.Side, hit.What))
                return new HandPart(hit.Side, _linked, Array.FindAll(kFingers, finger => HasFinger(hit.Side, (int)finger)));
            return new HandPart(hit.Side, _linked, new[] { (HandSlider)hit.What });
        }

        // ── Pointer ──

        private void Hover(Hit hit)
        {
            if (_hovered.Equals(hit)) return;
            _hovered = hit;
            MarkDirtyRepaint();
        }

        private void Press(PointerDownEvent e)
        {
            if (e.button != 0 || e.target != this) return;
            End();
            var hit = Find(e.localPosition);
            var mode = ModeOf(e.actionKey, e.shiftKey);
            Hover(hit);
            e.StopPropagation();
            if (hit.IsNone)
            {
                if (mode == PickMode.Replace) Picked?.Invoke(HumanBodyBones.LastBone, mode);
                return;
            }
            if (e.clickCount == 2 && mode == PickMode.Replace)
            {
                Reset(hit);
                return;
            }
            // The fingers that are selected now move together; a click without a drag then keeps only this one.
            _drag = PartOf(hit, mode == PickMode.Replace);
            _pickOnRelease = mode == PickMode.Replace && IsSelected(hit);
            _pressed = hit;
            _pressedAt = e.localPosition;
            this.CapturePointer(e.pointerId);
            if (!_pickOnRelease) Pick(hit, mode);
        }

        private void Move(PointerMoveEvent e)
        {
            Vector2 at = e.localPosition;
            if (_pressed.IsNone || !this.HasPointerCapture(e.pointerId))
            {
                if (!_byKey) Hover(Find(at));
                return;
            }
            if (!_dragging)
            {
                if ((at - _pressedAt).magnitude < 3f) return;
                Begin(_drag);
                _last = at;
            }
            var frame = FrameOf(_pressed.Side);
            _travel += 2f * (Along(_pressed.What, frame, at) - Along(_pressed.What, frame, _last)) * (e.shiftKey ? 0.2f : 1f);
            _last = at;
            Apply();
        }

        private void Release(PointerUpEvent e)
        {
            if (e.button == 1)
            {
                var hit = Find(e.localPosition);
                MenuRequested?.Invoke(BoneOf(hit), e.position);
                return;
            }
            if (e.button != 0 || !this.HasPointerCapture(e.pointerId)) return;
            if (!_dragging && _pickOnRelease) Pick(_pressed, PickMode.Replace);
            this.ReleasePointer(e.pointerId);
            End();
            Hover(Find(e.localPosition));
            e.StopPropagation();
        }

        private void Pick(Hit hit, PickMode mode)
        {
            var bone = BoneOf(hit);
            if (bone != HumanBodyBones.LastBone) Picked?.Invoke(bone, mode);
        }

        private void Reset(Hit hit) => ResetRequested?.Invoke(hit.What == kPalm ? new HandPart(hit.Side, _linked, kAll) : PartOf(hit, false));

        // ── Drag ──

        private void Begin(HandPart part)
        {
            _drag = part;
            _travel = 0f;
            _dragging = true;
            Array.Copy(_values, _from, _values.Length);
            DragStarted?.Invoke(part);
        }

        private void Apply()
        {
            foreach (var slider in _drag.Sliders)
            {
                float from = _from[_drag.Side, (int)slider];
                // What was past the muscle's range stays there until it is moved back.
                float value = Mathf.Clamp(from + _travel, Mathf.Min(-1f, from), Mathf.Max(1f, from));
                _values[_drag.Side, (int)slider] = value;
                if (_drag.Both) _values[1 - _drag.Side, (int)slider] = value;
            }
            MarkDirtyRepaint();
            Dragged?.Invoke(_drag);
        }

        private void End()
        {
            _pressed = Hit.None;
            _byKey = false;
            if (!_dragging) return;
            _dragging = false;
            MarkDirtyRepaint();
            DragEnded?.Invoke(_drag);
        }

        private void Cancel()
        {
            foreach (var slider in _drag.Sliders)
                for (int side = 0; side < 2; side++) _values[side, (int)slider] = _from[side, (int)slider];
            _dragging = false;
            End();
            MarkDirtyRepaint();
            DragCancelled?.Invoke();
        }

        // ── Keys: left and right choose, up and down move, Enter selects, Delete resets ──

        private void Key(KeyDownEvent e)
        {
            if (e.target != this) return;
            Vector2 way = WayOf(e.keyCode);
            if (_dragging && e.keyCode == KeyCode.Escape) Cancel();
            else if (!_pressed.IsNone) return;
            else if (way.x != 0f || way.y != 0f && _hovered.IsNone)
            {
                if (_byKey) End();
                Hover(Next((int)way.x));
            }
            else if (_hovered.IsNone) return;
            else if (way.y != 0f)
            {
                if (!_dragging)
                {
                    Begin(PartOf(_hovered, true));
                    _byKey = true;
                }
                _travel -= way.y * (e.shiftKey ? 0.01f : 0.05f);
                KeepTravel();
                Apply();
            }
            else if (IsEnter(e.keyCode)) Pick(_hovered, ModeOf(e.actionKey, e.shiftKey));
            else if (IsDelete(e.keyCode)) Reset(_hovered);
            else return;
            e.StopPropagation();
        }

        /// <summary>A held key stops at the end, so that the first press back already moves.</summary>
        private void KeepTravel()
        {
            float least = 0f, most = 0f;
            foreach (var slider in _drag.Sliders)
            {
                float from = _from[_drag.Side, (int)slider];
                least = Mathf.Min(least, -1f - from);
                most = Mathf.Max(most, 1f - from);
            }
            _travel = Mathf.Clamp(_travel, least, most);
        }

        private Hit Next(int way)
        {
            int count = kAcross.Length;
            if (_hovered.IsNone)
            {
                for (int side = 0; side < 2; side++)
                    for (int finger = 0; finger < 5; finger++)
                        if (_selected.Contains(_primary) && HasFinger(side, finger)) return new Hit(side, finger);
                return new Hit(0, (int)HandSlider.Index);
            }
            // The right hand backwards, then the left hand.
            int at = Array.IndexOf(kAcross, _hovered.What);
            at = Mathf.Clamp((_hovered.Side == 1 ? count - 1 - at : count + at) + way, 0, 2 * count - 1);
            return at < count ? new Hit(1, kAcross[count - 1 - at]) : new Hit(0, kAcross[at - count]);
        }

        protected override string Tip(out Rect area)
        {
            area = default;
            if (_hovered.IsNone) return null;
            var frame = FrameOf(_hovered.Side);
            if (_hovered.What == kPalm) area = frame.ToPixels(PoseShapes.Palm.Bounds);
            else if (_hovered.Joint >= 0) area = frame.ToPixels(PoseShapes.Fingers[_hovered.What][_hovered.Joint].Bounds);
            else area = new Rect(KnobOf(_hovered.Side, _hovered.What) - Vector2.one * 9f, Vector2.one * 18f);
            if (_hovered.What == (int)HandSlider.Spread) return Text("Spread");
            if (_hovered.What == (int)HandSlider.ThumbSpread) return Text("Thumb Spread");
            if (_hovered.What == kPalm) return Text(Humanoid.Label(HumanBodyBones.LeftHand + _hovered.Side));
            return Text(_hovered.Joint >= 0 ? Humanoid.Label(BoneOf(_hovered)) : (_hovered.Side == 0 ? "Left " : "Right ") + Humanoid.Fingers[_hovered.What]);
        }

        // ── Drawing ──

        protected override void Recolor()
        {
            _left.style.color = PoseColors.Of(0);
            _right.style.color = PoseColors.Of(1);
            _middle.Query<PoseIcon>().ForEach(icon => icon.MarkDirtyRepaint());
            base.Recolor();
        }

        protected override void Draw(Painter2D painter)
        {
            DrawHand(painter, 1);
            DrawHand(painter, 0);
        }

        private void DrawHand(Painter2D painter, int side)
        {
            var frame = FrameOf(side);
            Color color = PoseColors.Of(side), rest = Color.Lerp(PoseColors.SideArea, color, 0.18f);
            bool here = !_hovered.IsNone && (_hovered.Side == side || _linked), palm = here && _hovered.What == kPalm, hand = HasHand(side);
            Color Tint(float depth) => Color.Lerp(rest, color, depth);

            painter.FillPath(PoseShapes.Palm, frame, Tint(hand ? 0.4f : palm ? 0.18f : 0f));
            for (int finger = 0; finger < 5; finger++)
            {
                bool on = HasFinger(side, finger), hot = palm || here && _hovered.What == finger;
                for (int joint = 0; joint < 3; joint++)
                    painter.FillPath(PoseShapes.Fingers[finger][joint], frame, Tint(on ? HasJoint(side, finger, joint) ? 0.5f : 0.2f : hand ? 0.2f : hot ? 0.18f : 0f));
            }
            foreach (var path in PoseShapes.HandSeams) painter.StrokePath(path, frame, PoseColors.Seam, 1f);
            foreach (var path in PoseShapes.HandOutline) painter.StrokePath(path, frame, PoseColors.Line, 1.7f * Mathf.Max(1f, frame.Scale / 245f));

            float grow = Grow(frame), width = 4f * grow;
            bool Hot(int slider) => here && _hovered.What == slider && (Keys || _hovered.Joint < 0);
            for (int finger = 0; finger < 5; finger++)
            {
                Vector2 from = frame.ToPixels(KnobAt(finger, 0f)), at = KnobOf(side, finger);
                painter.Line(from, frame.ToPixels(KnobAt(finger, 1f)), PoseColors.Groove, width);
                painter.Line(from, at, color, width);
                painter.Knob(at, (Hot(finger) ? 6.4f : 5.6f) * grow, Hot(finger), HasFinger(side, finger) ? color : (Color?)null);
            }
            for (int slider = 5; slider < kSliders; slider++)
            {
                var arc = ArcOf(slider);
                float t = Share(_values[side, slider]);
                bool fingers = slider == (int)HandSlider.Spread;
                painter.ArcLine(arc, frame, 0f, 1f, fingers ? PoseColors.Groove : PoseColors.GrooveOutside, width);
                if (fingers) painter.ArcLine(arc, frame, Mathf.Min(0.5f, t), Mathf.Max(0.5f, t), color, width);
                else painter.ArcLine(arc, frame, t, 1f, color, width);
                painter.Knob(KnobOf(side, slider), (Hot(slider) ? 5.6f : 4.8f) * grow, Hot(slider), null);
            }
        }
    }
}
