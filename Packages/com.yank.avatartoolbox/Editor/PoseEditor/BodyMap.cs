using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>The avatar seen from the front: click an area to select its bone, a pin to hold a hand or foot in place.</summary>
    internal sealed class BodyMap : PoseGraphic
    {
        private const int kNone = -1, kPins = 1000;
        /// <summary>Above and below the figure together, and from a hand's pin to the side.</summary>
        private const float kAround = 34f, kBeside = 13f;
        private static readonly string[] kPinned = { "Left Hand", "Right Hand", "Left Foot", "Right Foot" };

        private readonly struct Area
        {
            public readonly HumanBodyBones Bone;
            public readonly PosePath Path;
            public readonly int Side;
            public readonly bool Present;

            public Area(HumanBodyBones bone, PosePath path, int side, bool present)
            {
                Bone = bone;
                Path = path;
                Side = side;
                Present = present;
            }

            public PoseFrame In(in PoseFrame frame) => Side == 1 ? frame.Mirrored : frame;
        }

        private readonly List<Area> _areas = new List<Area>();
        private readonly HashSet<HumanBodyBones> _selected = new HashSet<HumanBodyBones>();
        private readonly bool[] _pins = new bool[4], _hasPin = new bool[4];
        private readonly Label _left, _right;
        private HumanBodyBones _primary = HumanBodyBones.LastBone;
        private Dictionary<HumanBodyBones, float> _amounts;
        private bool _twoChests;
        /// <summary>A bone, kPins + a limb, or kNone.</summary>
        private int _hovered = kNone;
        /// <summary>The areas in the box that is being drawn from beside the figure.</summary>
        private readonly List<HumanBodyBones> _boxed = new List<HumanBodyBones>();
        private bool _pressed, _boxing;
        private Vector2 _from, _to;
        private float _highest = float.PositiveInfinity;

        /// <summary>A bone's area was clicked; LastBone = the empty space.</summary>
        public event Action<HumanBodyBones, PickMode> Picked;
        /// <summary>Double-click: the bone with everything that hangs on it.</summary>
        public event Action<HumanBodyBones> ChainPicked;
        /// <summary>A box drawn from the empty space, with the middles of these areas in it; none only where that takes the selection away.</summary>
        public event Action<IReadOnlyList<HumanBodyBones>, PickMode> Boxed;
        /// <summary>0 left hand, 1 right hand, 2 left foot, 3 right foot.</summary>
        public event Action<int> PinClicked;
        /// <summary>Right-click: the bone (or LastBone), the pin (or −1) and the place in the window.</summary>
        public event Action<HumanBodyBones, int, Vector2> MenuRequested;

        /// <param name="text">Turns an English text into the user's language; null = English.</param>
        public BodyMap(Func<string, string> text = null) : base(text)
        {
            AddToClassList("pose-stage");
            AddToClassList("pose-body");
            Add(_right = SideLabel(1, "pose-side--right"));
            Add(_left = SideLabel(0, "pose-side--left"));
            SetBones(bone => bone != HumanBodyBones.UpperChest);

            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_pressed) DragBox(e.localPosition);
                else Hover(Find(e.localPosition));
            });
            RegisterCallback<PointerLeaveEvent>(_ => Hover(kNone));
            RegisterCallback<PointerDownEvent>(Press);
            RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.button == 0 && _pressed) Release(e);
                else if (e.button == 1) Menu(Find(e.localPosition), e.position);
            });
            RegisterCallback<PointerCaptureOutEvent>(_ => DropBox());
            RegisterCallback<KeyDownEvent>(Key);
            RegisterCallback<BlurEvent>(_ => Hover(kNone));
        }

        // ── State, set from outside ──

        /// <summary>Which bones the avatar has. Asked once, now: call it again for another avatar.</summary>
        public void SetBones(Predicate<HumanBodyBones> has)
        {
            _areas.Clear();
            _twoChests = has(HumanBodyBones.UpperChest);
            void Middle(HumanBodyBones bone, PosePath path) => _areas.Add(new Area(bone, path, -1, has(bone)));
            Middle(HumanBodyBones.Head, PoseShapes.Head);
            Middle(HumanBodyBones.Chest, _twoChests ? PoseShapes.ChestLower : PoseShapes.Chest);
            if (_twoChests) Middle(HumanBodyBones.UpperChest, PoseShapes.ChestUpper);
            foreach (var (bone, path) in PoseShapes.Middle) Middle(bone, path);
            foreach (var (bone, path) in PoseShapes.Sided)
                for (int side = 0; side < 2; side++) _areas.Add(new Area(bone + side, path, side, has(bone + side)));
            for (int limb = 0; limb < 4; limb++) _hasPin[limb] = has((limb < 2 ? HumanBodyBones.LeftHand : HumanBodyBones.LeftFoot) + (limb & 1));
            _hovered = kNone;
            MarkDirtyRepaint();
        }

        /// <summary>Bones without an area (fingers, eyes, jaw) are left out.</summary>
        public void SetSelection(IEnumerable<HumanBodyBones> bones, HumanBodyBones primary)
        {
            _selected.Clear();
            if (bones != null) _selected.UnionWith(bones);
            _primary = primary;
            MarkDirtyRepaint();
        }

        /// <summary>0 left hand, 1 right hand, 2 left foot, 3 right foot.</summary>
        public void SetPin(int limb, bool on)
        {
            if (_pins[limb] == on) return;
            _pins[limb] = on;
            MarkDirtyRepaint();
        }

        /// <summary>How strongly each bone takes part (0 … 1), shown as the depth of its colour; null = off.</summary>
        public void SetAmounts(IReadOnlyDictionary<HumanBodyBones, float> amounts)
        {
            _amounts = amounts == null ? null : new Dictionary<HumanBodyBones, float>();
            if (amounts != null)
                foreach (var pair in amounts) _amounts[pair.Key] = pair.Value;
            MarkDirtyRepaint();
        }

        // ── Layout ──

        /// <summary>The height in which the figure just fills a place this wide: a higher one leaves it as it is.</summary>
        public static float HeightFor(float width) => kAround + (width / 2f - kBeside) / PoseShapes.HandPin.x;
        /// <summary>The width the figure needs in a place this high.</summary>
        public static float WidthFor(float height) => 2f * (kBeside + (height - kAround) * PoseShapes.HandPin.x);

        /// <summary>The figure is no larger than in a place this high, however much room there is.</summary>
        public float Highest
        {
            set
            {
                if (_highest == value) return;
                _highest = value;
                MarkDirtyRepaint();
            }
        }

        /// <summary>As large as fits, with room for the pins at the sides.</summary>
        private PoseFrame Frame
        {
            get
            {
                float w = contentRect.width, h = contentRect.height;
                float scale = Mathf.Min(h, _highest, HeightFor(w)) - kAround;
                return new PoseFrame(contentRect.position + new Vector2(w / 2f, (h - scale) / 2f), scale);
            }
        }

        private static float PinRadius(in PoseFrame frame) => 10f * Mathf.Clamp(frame.Scale / 280f, 0.6f, 1f);

        private static Vector2 PinAt(in PoseFrame frame, int limb) =>
            ((limb & 1) == 1 ? frame.Mirrored : frame).ToPixels(limb < 2 ? PoseShapes.HandPin : PoseShapes.FootPin);

        private Rect RectOf(int target)
        {
            var frame = Frame;
            if (target >= kPins)
            {
                float r = PinRadius(frame);
                return new Rect(PinAt(frame, target - kPins) - Vector2.one * r, Vector2.one * (2f * r));
            }
            foreach (var area in _areas)
                if ((int)area.Bone == target) return area.In(frame).ToPixels(area.Path.Bounds);
            return contentRect;
        }

        // ── Pointer and keys ──

        private int Find(Vector2 at)
        {
            var frame = Frame;
            for (int limb = 0; limb < 4; limb++)
                if (_hasPin[limb] && (PinAt(frame, limb) - at).magnitude <= PinRadius(frame) + 1f) return kPins + limb;
            foreach (var area in _areas)
                if (area.Present && area.Path.Contains(area.In(frame).ToShape(at))) return (int)area.Bone;
            return kNone;
        }

        private void Hover(int target)
        {
            if (_hovered == target) return;
            _hovered = target;
            MarkDirtyRepaint();
        }

        private void Press(PointerDownEvent e)
        {
            if (e.button != 0) return;
            int target = Find(e.localPosition);
            Hover(target);
            // A click there or the beginning of a box: that shows later.
            if (target == kNone)
            {
                DropBox();
                this.CapturePointer(e.pointerId);
                _from = _to = e.localPosition;
                _pressed = true;
            }
            else if (target >= 0 && target < kPins && e.clickCount == 2 && !e.actionKey && !e.shiftKey) ChainPicked?.Invoke((HumanBodyBones)target);
            else Click(target, ModeOf(e.actionKey, e.shiftKey));
            e.StopPropagation();
        }

        private void DragBox(Vector2 to)
        {
            if (!_boxing && !PoseBox.Began(_from, to)) return;
            _boxing = true;
            _to = to;
            _boxed.Clear();
            var box = PoseBox.Of(_from, _to);
            foreach (var area in _areas)
                if (area.Present && PoseBox.Has(box, RectOf((int)area.Bone).center)) _boxed.Add(area.Bone);
            MarkDirtyRepaint();
        }

        private void Release(PointerUpEvent e)
        {
            bool boxing = _boxing;
            var boxed = _boxed.ToArray();
            DropBox();
            this.ReleasePointer(e.pointerId);
            e.StopPropagation();
            var mode = ModeOf(e.actionKey, e.shiftKey);
            if (!boxing) Click(kNone, mode);
            else if (boxed.Length > 0 || mode == PickMode.Replace) Boxed?.Invoke(boxed, mode);
        }

        private void DropBox()
        {
            _pressed = _boxing = false;
            _boxed.Clear();
            MarkDirtyRepaint();
        }

        private void Click(int target, PickMode mode)
        {
            if (target >= kPins) PinClicked?.Invoke(target - kPins);
            else if (target >= 0) Picked?.Invoke((HumanBodyBones)target, mode);
            else if (mode == PickMode.Replace) Picked?.Invoke(HumanBodyBones.LastBone, mode);
        }

        private void Menu(int target, Vector2 at) =>
            MenuRequested?.Invoke(target >= 0 && target < kPins ? (HumanBodyBones)target : HumanBodyBones.LastBone, target >= kPins ? target - kPins : -1, at);

        private void Key(KeyDownEvent e)
        {
            if (_pressed)
            {
                // Until the button comes up nothing more happens.
                if (e.keyCode != KeyCode.Escape) return;
                DropBox();
                this.ReleasePointer(PointerId.mousePointerId);
                e.StopPropagation();
                return;
            }
            Vector2 way = WayOf(e.keyCode);
            if (way != Vector2.zero) Hover(Next(way));
            else if (_hovered != kNone && IsEnter(e.keyCode)) Click(_hovered, ModeOf(e.actionKey, e.shiftKey));
            else if (_hovered != kNone && e.keyCode == KeyCode.Menu) Menu(_hovered, this.LocalToWorld(RectOf(_hovered).center));
            else return;
            e.StopPropagation();
        }

        /// <summary>The nearest area or pin that way. The first press starts from what is selected.</summary>
        private int Next(Vector2 way)
        {
            int from = _hovered;
            if (from == kNone) return IsOn(_primary) ? (int)_primary : (int)HumanBodyBones.Hips;
            Vector2 start = RectOf(from).center;
            float nearest = float.PositiveInfinity;
            int next = from;
            void Try(int target)
            {
                Vector2 off = RectOf(target).center - start;
                float along = Vector2.Dot(off, way), far = along + 2f * Mathf.Abs(off.x * way.y - off.y * way.x);
                if (along < 2f || far >= nearest) return;
                nearest = far;
                next = target;
            }
            foreach (var area in _areas)
                if (area.Present) Try((int)area.Bone);
            for (int limb = 0; limb < 4; limb++)
                if (_hasPin[limb]) Try(kPins + limb);
            return next;
        }

        private bool IsOn(HumanBodyBones bone) => _selected.Contains(bone) && _areas.Exists(area => area.Bone == bone && area.Present);

        protected override string Tip(out Rect area)
        {
            area = default;
            if (_hovered == kNone) return null;
            area = RectOf(_hovered);
            return Text(_hovered >= kPins ? "Pin " + kPinned[_hovered - kPins] : Humanoid.Label((HumanBodyBones)_hovered));
        }

        // ── Drawing ──

        protected override void Recolor()
        {
            _left.style.color = PoseColors.Of(0);
            _right.style.color = PoseColors.Of(1);
            base.Recolor();
        }

        private Color ColorOf(in Area area)
        {
            Color color = PoseColors.Of(area.Side), rest = area.Side < 0 ? PoseColors.MiddleArea : Color.Lerp(PoseColors.SideArea, color, 0.22f);
            if (!area.Present)
            {
                rest.a = 0.35f;
                return rest;
            }
            float depth = 0f;
            if (_amounts != null) _amounts.TryGetValue(area.Bone, out depth);
            else if (_selected.Contains(area.Bone)) depth = 1f;
            return Color.Lerp(rest, color, (int)area.Bone == _hovered || _boxed.Contains(area.Bone) ? Mathf.Max(0.42f, depth * 0.9f) : depth);
        }

        private void DrawBox(Painter2D painter)
        {
            var box = PoseBox.Of(Vector2.Max(contentRect.min, Vector2.Min(contentRect.max, _from)), Vector2.Max(contentRect.min, Vector2.Min(contentRect.max, _to)));
            Color fill = PoseColors.Selected, edge = fill;
            fill.a *= 0.1f;
            edge.a *= 0.7f;
            painter.fillColor = fill;
            painter.strokeColor = edge;
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(box.min);
            painter.LineTo(new Vector2(box.xMax, box.yMin));
            painter.LineTo(box.max);
            painter.LineTo(new Vector2(box.xMin, box.yMax));
            painter.ClosePath();
            painter.Fill();
            painter.Stroke();
        }

        protected override void Draw(Painter2D painter)
        {
            var frame = Frame;
            var other = frame.Mirrored;
            void Both(PosePath path, Color color, float width)
            {
                painter.StrokePath(path, frame, color, width);
                painter.StrokePath(path, other, color, width);
            }

            foreach (var area in _areas) painter.FillPath(area.Path, area.In(frame), ColorOf(area));
            foreach (var path in PoseShapes.BodySeams) Both(path, PoseColors.Seam, 1f);
            foreach (var path in PoseShapes.BodyMiddleSeams) painter.StrokePath(path, frame, PoseColors.Seam, 1f);
            if (_twoChests) painter.StrokePath(PoseShapes.ChestSeam, frame, PoseColors.Seam, 1f);

            float line = 1.7f * Mathf.Max(1f, frame.Scale / 380f);
            foreach (var path in PoseShapes.BodyOutline) Both(path, PoseColors.Line, line);
            painter.StrokePath(PoseShapes.Head, frame, PoseColors.Line, line);

            foreach (var area in _areas)
                if (_selected.Contains(area.Bone) && area.Bone != _primary) painter.StrokePath(area.Path, area.In(frame), PoseColors.Selected, 1.4f);
            foreach (var area in _areas)
                if (area.Bone == _primary && _selected.Contains(_primary) || Keys && (int)area.Bone == _hovered)
                    painter.StrokePath(area.Path, area.In(frame), PoseColors.Selected, area.Bone == _primary ? 2.2f : 1.4f);

            float radius = PinRadius(frame);
            for (int limb = 0; limb < 4; limb++)
            {
                if (!_hasPin[limb]) continue;
                Vector2 at = PinAt(frame, limb);
                bool hot = _hovered == kPins + limb;
                if (hot) painter.Dot(at, radius + (_pins[limb] ? 1.5f : 0f), _pins[limb] ? PoseColors.Selected : PoseColors.PinDisc);
                if (_pins[limb]) painter.Dot(at, radius, PoseColors.Of(limb & 1));
                painter.Icon("pin", at, radius * 1.3f, _pins[limb] ? PoseColors.PinOn : hot ? PoseColors.PinHot : PoseColors.PinOff);
            }
            if (_boxing) DrawBox(painter);
        }
    }
}
