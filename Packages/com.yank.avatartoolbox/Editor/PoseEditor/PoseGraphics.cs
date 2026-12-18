using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>A click on a picture: alone, with Ctrl (in or out), with Shift (add).</summary>
    internal enum PickMode { Replace, Toggle, Add }

    /// <summary>The colours of every picture, for the dark and the light editor theme.</summary>
    internal static class PoseColors
    {
        private static Color? s_left, s_right, s_middle, s_selected;

        public static event Action Changed;

        /// <summary>The user's own colours; null = the theme's.</summary>
        public static void Set(Color? left, Color? right, Color? middle, Color? selected)
        {
            s_left = left;
            s_right = right;
            s_middle = middle;
            s_selected = selected;
            Changed?.Invoke();
        }

        /// <summary>Another look than the editor's, to see both without changing it; null = the editor's.</summary>
        internal static bool? DarkLook { get; set; }
        public static bool IsDark => DarkLook ?? EditorGUIUtility.isProSkin;

        private static Color Theme(uint dark, uint light)
        {
            uint c = IsDark ? dark : light;
            return new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
        }

        /// <summary>0 left, 1 right, −1 the middle or both.</summary>
        public static Color Of(int side) =>
            side == 0 ? s_left ?? Theme(0x4C9BE8FF, 0x2B7CC9FF)
            : side == 1 ? s_right ?? Theme(0xEC7A6EFF, 0xCF4F42FF)
            : s_middle ?? Theme(0xF0C45AFF, 0xB98300FF);

        /// <summary>The edge of what is selected.</summary>
        public static Color Selected => s_selected ?? Theme(0xFFFFFFFF, 0x16191DFF);
        public static Color Line => Theme(0xD6DAE0FF, 0x4B5058FF);
        public static Color Seam => Theme(0xD6DAE042, 0x4B50584D);
        /// <summary>An area in the middle, and what the sides' areas are tinted from.</summary>
        public static Color MiddleArea => Theme(0x50545BFF, 0xC6CAD0FF);
        public static Color SideArea => Theme(0x34373CFF, 0xEEF0F2FF);

        public static Color PinOff => Theme(0x7C7C7CFF, 0x8A8F96FF);
        public static Color PinHot => Theme(0xD2D2D2FF, 0x33373DFF);
        public static Color PinDisc => Theme(0x4A4A4AFF, 0xD3D6DBFF);
        public static Color PinOn => Theme(0x1F2226FF, 0xFFFFFFFF);

        /// <summary>A slider's groove on an area, and on the background.</summary>
        public static Color Groove => Theme(0x00000061, 0x00000038);
        public static Color GrooveOutside => Theme(0x4D5157FF, 0xB4B8BEFF);
        public static Color KnobEdge => Theme(0x14161ABF, 0x33373DE6);
        public static Color Knob => Theme(0xE3E6EAFF, 0xF4F5F7FF);
        public static Color KnobHot => Color.white;

        /// <summary>A slider among the window's rows: its line, the part up to the knob, the same where poses are mixed, and the mark of the middle.</summary>
        public static Color Track => Theme(0x232323FF, 0xA6A6A6FF);
        public static Color Fill => Theme(0x4A86C0FF, 0x3A79BBFF);
        public static Color FillMix => Theme(0x4FAE93FF, 0x2F9377FF);
        public static Color Tick => Theme(0x6A6A6AFF, 0x7D7D7DFF);

        public static Color Grid => Theme(0x343434FF, 0xDEDEDEFF);
        public static Color Cross => Theme(0x565656FF, 0xACACACFF);

        public static Color HandArea => Theme(0x4A4E55FF, 0xF2F4F6FF);
        public static Color HandAreaOn => Theme(0x4F6F93FF, 0x6F9CCBFF);
        public static Color Prop => Theme(0x5B6067FF, 0xC3C7CCFF);
        public static Color PropEdge => Theme(0x8B9097FF, 0x8B9097FF);
    }

    /// <summary>Where a shape's 0, 0 goes, how many pixels its 1 is, and whether it is mirrored (the right side).</summary>
    internal readonly struct PoseFrame
    {
        public readonly Vector2 Origin;
        public readonly float Scale;
        public readonly bool Flip;

        public PoseFrame(Vector2 origin, float scale, bool flip = false)
        {
            Origin = origin;
            Scale = Mathf.Max(0.001f, scale);
            Flip = flip;
        }

        public PoseFrame Mirrored => new PoseFrame(Origin, Scale, !Flip);
        public Vector2 ToPixels(Vector2 p) => new Vector2(Origin.x + (Flip ? -p.x : p.x) * Scale, Origin.y + p.y * Scale);
        public Vector2 ToShape(Vector2 p) => new Vector2((Flip ? Origin.x - p.x : p.x - Origin.x) / Scale, (p.y - Origin.y) / Scale);

        public Rect ToPixels(Rect r)
        {
            Vector2 a = ToPixels(r.min), b = ToPixels(r.max);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), a.y, Mathf.Max(a.x, b.x), b.y);
        }
    }

    /// <summary>
    /// One path, drawn and hit-tested from the same commands: M x y, L x y, C x1 y1 x2 y2 x y,
    /// A centreX centreY radius from to (degrees, clockwise), Z.
    /// </summary>
    internal sealed class PosePath
    {
        private readonly struct Command
        {
            public readonly char Op;
            public readonly Vector2 A, B, C;

            public Command(char op, List<float> n)
            {
                Vector2 At(int i) => new Vector2(i < n.Count ? n[i] : 0f, i + 1 < n.Count ? n[i + 1] : 0f);
                Op = op;
                A = At(0);
                // An arc: centre, radius, angles.
                B = op == 'A' ? new Vector2(n[2], 0f) : At(2);
                C = op == 'A' ? new Vector2(n[3], n[4]) : At(4);
            }
        }

        private readonly List<Command> _commands = new List<Command>();
        private readonly List<Vector2> _edge = new List<Vector2>();

        public readonly Rect Bounds;

        public PosePath(string data)
        {
            var numbers = new List<float>(6);
            for (int i = 0; i < data.Length;)
            {
                char op = data[i++];
                numbers.Clear();
                while (i < data.Length && !char.IsLetter(data[i]))
                {
                    int start = i;
                    while (i < data.Length && data[i] != ' ' && !char.IsLetter(data[i])) i++;
                    numbers.Add(float.Parse(data.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture));
                    if (i < data.Length && data[i] == ' ') i++;
                }
                Add(new Command(op, numbers));
            }
            Vector2 min = _edge[0], max = min;
            foreach (var p in _edge)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        /// <summary>Keeps the command and walks along it for <see cref="Contains"/>.</summary>
        private void Add(Command c)
        {
            _commands.Add(c);
            switch (c.Op)
            {
                case 'M':
                case 'L':
                    _edge.Add(c.A);
                    break;
                case 'C':
                    Vector2 from = _edge[_edge.Count - 1];
                    for (int i = 1; i <= 10; i++)
                    {
                        float t = i / 10f, u = 1f - t;
                        _edge.Add(u * u * u * from + 3f * u * u * t * c.A + 3f * u * t * t * c.B + t * t * t * c.C);
                    }
                    break;
                case 'A':
                    for (int i = 0; i <= 40; i++) _edge.Add(c.A + c.B.x * PoseArc.Way(Mathf.Lerp(c.C.x, c.C.y, i / 40f)));
                    break;
            }
        }

        public void Trace(Painter2D painter, in PoseFrame frame)
        {
            painter.BeginPath();
            foreach (var c in _commands)
                switch (c.Op)
                {
                    case 'M':
                        painter.MoveTo(frame.ToPixels(c.A));
                        break;
                    case 'L':
                        painter.LineTo(frame.ToPixels(c.A));
                        break;
                    case 'C':
                        painter.BezierCurveTo(frame.ToPixels(c.A), frame.ToPixels(c.B), frame.ToPixels(c.C));
                        break;
                    case 'A':
                        painter.Arc(frame.ToPixels(c.A), c.B.x * frame.Scale, frame.Flip ? 180f - c.C.y : c.C.x, frame.Flip ? 180f - c.C.x : c.C.y);
                        break;
                    default:
                        painter.ClosePath();
                        break;
                }
        }

        /// <summary>A point in the shape's own units: <see cref="PoseFrame.ToShape"/>.</summary>
        public bool Contains(Vector2 p)
        {
            if (!Bounds.Contains(p)) return false;
            bool inside = false;
            for (int i = 0, j = _edge.Count - 1; i < _edge.Count; j = i++)
            {
                Vector2 a = _edge[i], b = _edge[j];
                if (a.y > p.y != b.y > p.y && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }
    }

    /// <summary>A bent slider: 0 at one end, 1 at the other.</summary>
    internal readonly struct PoseArc
    {
        public readonly Vector2 Center;
        public readonly float Radius, From, To;

        public PoseArc(Vector2 center, float radius, float from, float to)
        {
            Center = center;
            Radius = radius;
            From = from;
            To = to;
        }

        public static Vector2 Way(float degrees) => new Vector2(Mathf.Cos(degrees * Mathf.Deg2Rad), Mathf.Sin(degrees * Mathf.Deg2Rad));
        public Vector2 At(float t) => Center + Radius * Way(Mathf.Lerp(From, To, t));

        /// <summary>How far along a point is. Past the ends it goes on below 0 and above 1.</summary>
        public float Along(Vector2 p) => Mathf.DeltaAngle(From, Mathf.Atan2(p.y - Center.y, p.x - Center.x) * Mathf.Rad2Deg) / (To - From);

        public float Distance(Vector2 p)
        {
            float t = Along(p);
            return t >= 0f && t <= 1f ? Mathf.Abs((p - Center).magnitude - Radius) : Mathf.Min((p - At(0f)).magnitude, (p - At(1f)).magnitude);
        }
    }

    /// <summary>A piece of a small hand: a line of a width with round ends, or an area (width 0).</summary>
    internal sealed class PoseStroke
    {
        public readonly PosePath Path;
        public readonly float Width;
        /// <summary>What the hand holds.</summary>
        public readonly bool Prop;

        public PoseStroke(string data, float width, bool prop = false)
        {
            Path = new PosePath(data);
            Width = width;
            Prop = prop;
        }
    }

    internal static class PosePainter
    {
        public static void FillPath(this Painter2D painter, PosePath path, in PoseFrame frame, Color color)
        {
            painter.fillColor = color;
            path.Trace(painter, frame);
            painter.Fill();
        }

        public static void StrokePath(this Painter2D painter, PosePath path, in PoseFrame frame, Color color, float width)
        {
            Pen(painter, color, width);
            path.Trace(painter, frame);
            painter.Stroke();
        }

        private static void Pen(Painter2D painter, Color color, float width)
        {
            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
        }

        public static void Dot(this Painter2D painter, Vector2 at, float radius, Color color)
        {
            painter.fillColor = color;
            painter.BeginPath();
            painter.Arc(at, radius, 0f, 360f);
            painter.Fill();
        }

        public static void Line(this Painter2D painter, Vector2 from, Vector2 to, Color color, float width)
        {
            Pen(painter, color, width);
            painter.BeginPath();
            painter.MoveTo(from);
            painter.LineTo(to);
            painter.Stroke();
        }

        /// <summary>Part of a bent slider, from t to t.</summary>
        public static void ArcLine(this Painter2D painter, in PoseArc arc, in PoseFrame frame, float from, float to, Color color, float width)
        {
            float a = Mathf.Lerp(arc.From, arc.To, from), b = Mathf.Lerp(arc.From, arc.To, to);
            if (Mathf.Abs(a - b) < 0.05f) return;
            Pen(painter, color, width);
            painter.BeginPath();
            painter.Arc(frame.ToPixels(arc.Center), arc.Radius * frame.Scale, frame.Flip ? 180f - b : a, frame.Flip ? 180f - a : b);
            painter.Stroke();
        }

        /// <summary>A slider's knob; with a dot in the side's colour when it is selected.</summary>
        public static void Knob(this Painter2D painter, Vector2 at, float radius, bool hot, Color? dot)
        {
            Dot(painter, at, radius + 1.4f, PoseColors.KnobEdge);
            Dot(painter, at, radius, hot || dot.HasValue ? PoseColors.KnobHot : PoseColors.Knob);
            if (dot.HasValue) Dot(painter, at, radius * 0.45f, dot.Value);
        }

        public static void Icon(this Painter2D painter, string name, Vector2 middle, float size, Color color)
        {
            var (areas, lines) = PoseShapes.Icons[name];
            var frame = new PoseFrame(middle - Vector2.one * (size / 2f), size);
            foreach (var path in areas) FillPath(painter, path, frame, color);
            foreach (var path in lines) StrokePath(painter, path, frame, color, size * 0.088f);
        }

        /// <summary>A ready-made hand in a square. Edges first, then areas, so that a layer's pieces melt into one shape.</summary>
        public static void Gesture(this Painter2D painter, string name, Rect square, bool on)
        {
            var frame = new PoseFrame(square.position, square.width);
            float edge = Mathf.Max(1.3f, square.width * 0.026f);
            foreach (var layer in PoseShapes.Gestures[name])
            {
                foreach (var piece in layer)
                    StrokePath(painter, piece.Path, frame, piece.Prop ? PoseColors.PropEdge : on ? Color.white : PoseColors.Line, piece.Width > 0f ? piece.Width * square.width + edge : edge * 2f);
                foreach (var piece in layer)
                {
                    Color color = piece.Prop ? PoseColors.Prop : on ? PoseColors.HandAreaOn : PoseColors.HandArea;
                    if (piece.Width > 0f) StrokePath(painter, piece.Path, frame, color, piece.Width * square.width - edge);
                    else FillPath(painter, piece.Path, frame, color);
                }
            }
        }
    }

    /// <summary>What the pictures share: focus, tooltips per area and redrawing when the colours change.</summary>
    internal abstract class PoseGraphic : VisualElement
    {
        /// <summary>Turns an English text into the user's language.</summary>
        protected readonly Func<string, string> Text;
        /// <summary>The user is on the keyboard: show where it is.</summary>
        protected bool Keys { get; private set; }

        protected PoseGraphic(Func<string, string> text)
        {
            Text = text ?? (english => english);
            focusable = true;
            AddToClassList("pose-graphic");
            generateVisualContent += context =>
            {
                if (contentRect.width > 1f && contentRect.height > 1f) Draw(context.painter2D);
            };
            RegisterCallback<AttachToPanelEvent>(_ => PoseColors.Changed += Recolor);
            RegisterCallback<DetachFromPanelEvent>(_ => PoseColors.Changed -= Recolor);
            // Before the element's own tooltip, which is for the space between the areas.
            RegisterCallback<TooltipEvent>(ShowTip, TrickleDown.TrickleDown);
            RegisterCallback<KeyDownEvent>(_ => SetKeys(true), TrickleDown.TrickleDown);
            RegisterCallback<PointerDownEvent>(_ => SetKeys(false), TrickleDown.TrickleDown);
            RegisterCallback<PointerMoveEvent>(_ => SetKeys(false), TrickleDown.TrickleDown);
            RegisterCallback<BlurEvent>(_ => SetKeys(false));
            // The arrows walk inside the picture, not to the next control.
            RegisterCallback<NavigationMoveEvent>(e =>
            {
                if (e.target == this && (e.direction == NavigationMoveEvent.Direction.Left || e.direction == NavigationMoveEvent.Direction.Right
                    || e.direction == NavigationMoveEvent.Direction.Up || e.direction == NavigationMoveEvent.Direction.Down)) e.StopPropagation();
            });
        }

        protected abstract void Draw(Painter2D painter);

        /// <summary>The text for the area under the mouse and where that is; null = none.</summary>
        protected abstract string Tip(out Rect area);

        protected virtual void Recolor() => MarkDirtyRepaint();

        private void SetKeys(bool on)
        {
            if (Keys == on) return;
            Keys = on;
            MarkDirtyRepaint();
        }

        private void ShowTip(TooltipEvent e)
        {
            if (e.target != this) return;
            string text = Tip(out Rect area);
            if (text == null) return;
            e.tooltip = text;
            e.rect = this.LocalToWorld(area);
            e.StopImmediatePropagation();
        }

        /// <summary>"L" or "R" in a corner of a picture.</summary>
        protected Label SideLabel(int side, string uss)
        {
            var label = new Label(Text(side == 0 ? "L" : "R")) { pickingMode = PickingMode.Ignore };
            label.AddToClassList("pose-side");
            label.AddToClassList(uss);
            label.style.color = PoseColors.Of(side);
            return label;
        }

        protected static PickMode ModeOf(bool action, bool shift) => action ? PickMode.Toggle : shift ? PickMode.Add : PickMode.Replace;

        protected static bool IsEnter(KeyCode key) => key == KeyCode.Space || key == KeyCode.Return || key == KeyCode.KeypadEnter;
        protected static bool IsDelete(KeyCode key) => key == KeyCode.Delete || key == KeyCode.Backspace;

        /// <summary>An arrow key as a way on the screen (y down), or zero.</summary>
        protected static Vector2 WayOf(KeyCode key) =>
            key == KeyCode.LeftArrow ? Vector2.left : key == KeyCode.RightArrow ? Vector2.right
            : key == KeyCode.UpArrow ? new Vector2(0f, -1f) : key == KeyCode.DownArrow ? new Vector2(0f, 1f) : Vector2.zero;
    }

    /// <summary>
    /// The shapes, without eyes, mouth, hair or any line on the head. Body and hand: y 0 top, 1 bottom, x 0 in the middle
    /// (of the wrist), for the avatar's left side, which is on the right of the window. Small hands and icons: a box of 1.
    /// </summary>
    internal static class PoseShapes
    {
        // ── <shapes> written by tools/gen_shapes.mjs ──
        public static readonly PosePath Head = new PosePath("A0 .0713 .0713 0 360");
        /// <summary>The whole chest, and the same area cut in two for avatars with an UpperChest.</summary>
        public static readonly PosePath Chest = new PosePath("M.0274 .1857C.034 .1953 .0466 .1967 .058 .199C.0663 .2222 .073 .2554 .0788 .2886C.0759 .3051 .0744 .3218 .0713 .3383C.0357 .3269 -.0357 .3269 -.0713 .3383C-.0744 .3218 -.0759 .3051 -.0788 .2886C-.073 .2554 -.0663 .2222 -.058 .199C-.0466 .1967 -.034 .1953 -.0274 .1857C-.0137 .1755 .0137 .1755 .0274 .1857Z"),
            ChestUpper = new PosePath("M.0274 .1857C.034 .1953 .0466 .1967 .058 .199C.0663 .2222 .073 .2554 .0788 .2886C.0394 .2772 -.0394 .2772 -.0788 .2886C-.073 .2554 -.0663 .2222 -.058 .199C-.0466 .1967 -.034 .1953 -.0274 .1857C-.0137 .1755 .0137 .1755 .0274 .1857Z"),
            ChestLower = new PosePath("M.0788 .2886C.0759 .3051 .0744 .3218 .0713 .3383C.0357 .3269 -.0357 .3269 -.0713 .3383C-.0744 .3218 -.0759 .3051 -.0788 .2886C-.0394 .2772 .0394 .2772 .0788 .2886Z"),
            ChestSeam = new PosePath("M.0788 .2886C.0394 .2772 -.0394 .2772 -.0788 .2886");

        /// <summary>The other areas in the middle.</summary>
        public static readonly (HumanBodyBones bone, PosePath path)[] Middle =
        {
            (HumanBodyBones.Neck, new PosePath("M0 .1551C.0078 .1551 .0151 .1591 .0191 .1658C.0228 .172 .0232 .1798 .0274 .1857C.0137 .1755 -.0137 .1755 -.0274 .1857C-.0232 .1798 -.0228 .172 -.0191 .1658C-.0151 .1591 -.0078 .1551 0 .1551Z")),
            (HumanBodyBones.Spine, new PosePath("M.0713 .3383C.0676 .3582 .0614 .3778 .0622 .398C.0311 .3864 -.0311 .3864 -.0622 .398C-.0614 .3778 -.0676 .3582 -.0713 .3383C-.0357 .3269 .0357 .3269 .0713 .3383Z")),
            (HumanBodyBones.Hips, new PosePath("M.0622 .398C.0634 .4281 .0797 .455 .0862 .4842C.0597 .4909 .0199 .5041 0 .5274C-.0199 .5041 -.0597 .4909 -.0862 .4842C-.0797 .455 -.0634 .4281 -.0622 .398C-.0311 .3864 .0311 .3864 .0622 .398Z")),
        };

        /// <summary>The left limbs; the right bone is the next one.</summary>
        public static readonly (HumanBodyBones bone, PosePath path)[] Sided =
        {
            (HumanBodyBones.LeftShoulder, new PosePath("M.058 .199C.0817 .2038 .1035 .2157 .1185 .2345C.1014 .2427 .0815 .2697 .0788 .2886C.073 .2554 .0663 .2222 .058 .199Z")),
            (HumanBodyBones.LeftUpperArm, new PosePath("M.1185 .2345C.1328 .2524 .1394 .2748 .1479 .296C.1569 .3185 .1682 .3399 .1792 .3615C.1665 .3605 .1477 .3706 .1415 .3817C.1328 .3617 .1198 .3439 .1069 .3263C.0975 .3137 .0882 .3011 .0788 .2886C.0815 .2697 .1014 .2427 .1185 .2345Z")),
            (HumanBodyBones.LeftLowerArm, new PosePath("M.1792 .3615C.1864 .3756 .1935 .3899 .1988 .4049C.2099 .4364 .2131 .4708 .2303 .4996C.2219 .4988 .2082 .5047 .2028 .5112C.202 .4781 .1737 .4546 .1588 .4254C.1517 .4114 .1477 .3961 .1415 .3817C.1477 .3706 .1665 .3605 .1792 .3615Z")),
            (HumanBodyBones.LeftHand, new PosePath("M.2303 .4996C.2349 .5072 .2403 .5142 .244 .5223C.2483 .5319 .2498 .5425 .2534 .5524C.2592 .568 .2583 .5849 .2462 .5847C.2352 .5845 .2263 .5767 .2208 .5671C.2175 .5613 .2153 .5549 .2143 .5483C.2193 .5549 .2147 .5643 .2066 .5641C.1959 .5639 .1945 .5495 .1987 .5361C.2013 .5281 .2031 .5197 .2028 .5112C.2082 .5047 .2219 .4988 .2303 .4996Z")),
            (HumanBodyBones.LeftUpperLeg, new PosePath("M.0862 .4842C.0911 .506 .0904 .5284 .0896 .5506C.0884 .5816 .0869 .6126 .0837 .6434C.0811 .6699 .0772 .6964 .0779 .7231C.0651 .7148 .0394 .7148 .0265 .7231C.0246 .6922 .0157 .6623 .0108 .6318C.0052 .5973 .0049 .5621 0 .5274C.0199 .5041 .0597 .4909 .0862 .4842Z")),
            (HumanBodyBones.LeftLowerLeg, new PosePath("M.0779 .7231C.0785 .7441 .082 .765 .0821 .7861C.0823 .8295 .0681 .8721 .0721 .9154C.0641 .9085 .0479 .9085 .0398 .9154C.0323 .8726 .0253 .8296 .0257 .7861C.0259 .7651 .0279 .744 .0265 .7231C.0394 .7148 .0651 .7148 .0779 .7231Z")),
            (HumanBodyBones.LeftFoot, new PosePath("M.0721 .9154C.0731 .9257 .0751 .936 .0796 .9453C.0839 .9541 .0903 .962 .0912 .9718C.0778 .9625 .0517 .9633 .039 .9735C.038 .964 .0414 .9547 .0423 .9453C.0433 .9353 .0415 .9253 .0398 .9154C.0479 .9085 .0641 .9085 .0721 .9154Z")),
            (HumanBodyBones.LeftToes, new PosePath("M.0912 .9718C.0926 .9868 .0812 1 .0663 1C.0519 1 .0405 .9881 .039 .9735C.0517 .9633 .0778 .9625 .0912 .9718Z")),
        };

        public static readonly PosePath[] BodyOutline =
        {
            new PosePath("M0 .1551C.0078 .1551 .0151 .1591 .0191 .1658C.0228 .172 .0232 .1798 .0274 .1857C.034 .1953 .0466 .1967 .058 .199C.0817 .2038 .1035 .2157 .1185 .2345C.1328 .2524 .1394 .2748 .1479 .296C.1569 .3185 .1682 .3399 .1792 .3615C.1864 .3756 .1935 .3899 .1988 .4049C.2099 .4364 .2131 .4708 .2303 .4996C.2349 .5072 .2403 .5142 .244 .5223C.2483 .5319 .2498 .5425 .2534 .5524C.2592 .568 .2583 .5849 .2462 .5847C.2352 .5845 .2263 .5767 .2208 .5671C.2175 .5613 .2153 .5549 .2143 .5483C.2193 .5549 .2147 .5643 .2066 .5641C.1959 .5639 .1945 .5495 .1987 .5361C.2013 .5281 .2031 .5197 .2028 .5112C.202 .4781 .1737 .4546 .1588 .4254C.1517 .4114 .1477 .3961 .1415 .3817C.1328 .3617 .1198 .3439 .1069 .3263C.0975 .3137 .0882 .3011 .0788 .2886C.0759 .3051 .0744 .3218 .0713 .3383C.0676 .3582 .0614 .3778 .0622 .398C.0634 .4281 .0797 .455 .0862 .4842C.0911 .506 .0904 .5284 .0896 .5506C.0884 .5816 .0869 .6126 .0837 .6434C.0811 .6699 .0772 .6964 .0779 .7231C.0785 .7441 .082 .765 .0821 .7861C.0823 .8295 .0681 .8721 .0721 .9154C.0731 .9257 .0751 .936 .0796 .9453C.0839 .9541 .0903 .962 .0912 .9718C.0926 .9868 .0812 1 .0663 1C.0519 1 .0405 .9881 .039 .9735C.038 .964 .0414 .9547 .0423 .9453C.0433 .9353 .0415 .9253 .0398 .9154C.0323 .8726 .0253 .8296 .0257 .7861C.0259 .7651 .0279 .744 .0265 .7231C.0246 .6922 .0157 .6623 .0108 .6318C.0052 .5973 .0049 .5621 0 .5274"),
        };

        public static readonly PosePath[] BodySeams =
        {
            new PosePath("M.058 .199C.0663 .2222 .073 .2554 .0788 .2886"),
            new PosePath("M.1185 .2345C.1014 .2427 .0815 .2697 .0788 .2886"),
            new PosePath("M.1792 .3615C.1665 .3605 .1477 .3706 .1415 .3817"),
            new PosePath("M.2303 .4996C.2219 .4988 .2082 .5047 .2028 .5112"),
            new PosePath("M.0862 .4842C.0597 .4909 .0199 .5041 0 .5274"),
            new PosePath("M.0779 .7231C.0651 .7148 .0394 .7148 .0265 .7231"),
            new PosePath("M.0721 .9154C.0641 .9085 .0479 .9085 .0398 .9154"),
            new PosePath("M.0912 .9718C.0778 .9625 .0517 .9633 .039 .9735"),
        };

        public static readonly PosePath[] BodyMiddleSeams =
        {
            new PosePath("M.0274 .1857C.0137 .1755 -.0137 .1755 -.0274 .1857"),
            new PosePath("M.0713 .3383C.0357 .3269 -.0357 .3269 -.0713 .3383"),
            new PosePath("M.0622 .398C.0311 .3864 -.0311 .3864 -.0622 .398"),
        };

        public static readonly Vector2 HandPin = new Vector2(.2825f, .5248f), FootPin = new Vector2(.1294f, .9718f);

        /// <summary>How far the hand reaches from the middle of its wrist: to the thumb and to the little finger.</summary>
        public const float HandMin = -.4695f, HandMax = .2568f;
        public static readonly PosePath Palm = new PosePath("M-.1145 1C-.1158 .9632 -.1174 .9264 -.1236 .8901C-.0366 .707 -.0916 .5604 -.2129 .5353C-.2024 .5066 -.1975 .4763 -.1986 .4458C-.1707 .4535 -.1207 .4423 -.0987 .4234C-.0702 .436 -.0154 .4319 .0109 .4153C.0331 .4377 .0862 .4541 .1172 .4481C.1329 .4714 .1767 .4946 .2047 .4945C.1964 .5465 .2007 .5994 .1992 .652C.1977 .7021 .191 .7523 .1717 .7985C.1563 .8355 .133 .8694 .1236 .9084C.1164 .9383 .1178 .9693 .1168 1C.059 1 -.0567 1 -.1145 1Z");

        /// <summary>Thumb, index, middle, ring, little; each from its base to its tip.</summary>
        public static readonly PosePath[][] Fingers =
        {
            new[]
            {
                new PosePath("M-.1236 .8901C-.1323 .8391 -.151 .7884 -.1923 .7573C-.2228 .7344 -.2615 .7264 -.2951 .7085C-.2685 .6819 -.2492 .6185 -.2565 .5817C-.2341 .5783 -.2209 .557 -.2129 .5353C-.0916 .5604 -.0366 .707 -.1236 .8901Z"),
                new PosePath("M-.2951 .7085C-.3374 .6859 -.3693 .6491 -.4019 .614C-.3721 .6035 -.3344 .5622 -.3266 .5315C-.307 .5563 -.287 .5863 -.2565 .5817C-.2492 .6185 -.2685 .6819 -.2951 .7085Z"),
                new PosePath("M-.4019 .614C-.4255 .5886 -.45 .5635 -.4671 .5332C-.4814 .5078 -.4883 .4768 -.4695 .4562C-.4518 .4368 -.422 .449 -.3985 .4665C-.3725 .4859 -.3467 .5061 -.3266 .5315C-.3344 .5622 -.3721 .6035 -.4019 .614Z"),
            },
            new[]
            {
                new PosePath("M-.1986 .4458C-.2002 .4063 -.2119 .3682 -.2195 .3295C-.1942 .3395 -.1492 .3308 -.1296 .312C-.1243 .3418 -.1196 .3717 -.1138 .4013C-.1116 .413 -.1084 .426 -.0987 .4234C-.1207 .4423 -.1707 .4535 -.1986 .4458Z"),
                new PosePath("M-.2195 .3295C-.2269 .2911 -.2302 .252 -.2355 .2132C-.2113 .2228 -.1681 .2144 -.1492 .1964C-.144 .2352 -.1363 .2735 -.1296 .312C-.1492 .3308 -.1942 .3395 -.2195 .3295Z"),
                new PosePath("M-.2355 .2132C-.2388 .1896 -.2427 .166 -.2414 .1422C-.2401 .1177 -.2302 .0928 -.2075 .0884C-.1861 .0842 -.1698 .1043 -.1623 .1268C-.1548 .1492 -.1524 .173 -.1492 .1964C-.1681 .2144 -.2113 .2228 -.2355 .2132Z"),
            },
            new[]
            {
                new PosePath("M-.0987 .4234C-.083 .4192 -.0914 .3988 -.0923 .3821C-.0942 .3453 -.0965 .3086 -.0978 .2718C-.0737 .2855 -.027 .283 -.0045 .2669C-.0022 .3036 -.0009 .3404 .001 .3772C.0018 .3932 -.0047 .4139 .0109 .4153C-.0154 .4319 -.0702 .436 -.0987 .4234Z"),
                new PosePath("M-.0978 .2718C-.0993 .2269 -.0994 .1819 -.102 .137C-.079 .1501 -.0344 .1478 -.0129 .1323C-.0115 .1773 -.0073 .222 -.0045 .2669C-.027 .283 -.0737 .2855 -.0978 .2718Z"),
                new PosePath("M-.102 .137C-.1037 .1076 -.1065 .0781 -.102 .049C-.0982 .0249 -.086 .0012 -.0633 0C-.0407 -.0012 -.0264 .0212 -.0206 .0447C-.0135 .0733 -.0138 .1029 -.0129 .1323C-.0344 .1478 -.079 .1501 -.102 .137Z"),
            },
            new[]
            {
                new PosePath("M.0109 .4153C.0216 .4162 .0209 .4016 .022 .3895C.0248 .3572 .0271 .3248 .0298 .2925C.0511 .309 .0963 .3129 .1201 .3004C.1185 .3328 .116 .3652 .1132 .3975C.1115 .4166 .1003 .4389 .1172 .4481C.0862 .4541 .0331 .4377 .0109 .4153Z"),
                new PosePath("M.0298 .2925C.0333 .2517 .0377 .2108 .0396 .1698C.0599 .1855 .103 .1893 .1258 .1774C.1233 .2184 .1223 .2594 .1201 .3004C.0963 .3129 .0511 .309 .0298 .2925Z"),
                new PosePath("M.0396 .1698C.0408 .1439 .041 .1177 .0473 .0924C.053 .0699 .0671 .0487 .0885 .0506C.1108 .0525 .1223 .0758 .1258 .0993C.1296 .1251 .1274 .1513 .1258 .1774C.103 .1893 .0599 .1855 .0396 .1698Z"),
            },
            new[]
            {
                new PosePath("M.1172 .4481C.124 .4518 .1315 .4451 .134 .4361C.1401 .415 .1459 .3938 .1516 .3726C.1674 .3905 .2062 .4016 .2291 .3948C.2207 .428 .2101 .4607 .2047 .4945C.1767 .4946 .1329 .4714 .1172 .4481Z"),
                new PosePath("M.1516 .3726C.16 .3419 .1683 .3113 .1755 .2803C.1905 .2974 .2272 .3079 .249 .3014C.2427 .3326 .2369 .3639 .2291 .3948C.2062 .4016 .1674 .3905 .1516 .3726Z"),
                new PosePath("M.1755 .2803C.1797 .2622 .1835 .2439 .1908 .2267C.1986 .2083 .2137 .1922 .2314 .1973C.2504 .2028 .2571 .2247 .2568 .2457C.2565 .2645 .2527 .283 .249 .3014C.2272 .3079 .1905 .2974 .1755 .2803Z"),
            },
        };

        public static readonly PosePath[] HandOutline =
        {
            new PosePath("M-.1145 1C-.1158 .9632 -.1174 .9264 -.1236 .8901C-.1323 .8391 -.151 .7884 -.1923 .7573C-.2228 .7344 -.2615 .7264 -.2951 .7085C-.3374 .6859 -.3693 .6491 -.4019 .614C-.4255 .5886 -.45 .5635 -.4671 .5332C-.4814 .5078 -.4883 .4768 -.4695 .4562C-.4518 .4368 -.422 .449 -.3985 .4665C-.3725 .4859 -.3467 .5061 -.3266 .5315C-.307 .5563 -.287 .5863 -.2565 .5817C-.2341 .5783 -.2209 .557 -.2129 .5353C-.2024 .5066 -.1975 .4763 -.1986 .4458C-.2002 .4063 -.2119 .3682 -.2195 .3295C-.2269 .2911 -.2302 .252 -.2355 .2132C-.2388 .1896 -.2427 .166 -.2414 .1422C-.2401 .1177 -.2302 .0928 -.2075 .0884C-.1861 .0842 -.1698 .1043 -.1623 .1268C-.1548 .1492 -.1524 .173 -.1492 .1964C-.144 .2352 -.1363 .2735 -.1296 .312C-.1243 .3418 -.1196 .3717 -.1138 .4013C-.1116 .413 -.1084 .426 -.0987 .4234C-.083 .4192 -.0914 .3988 -.0923 .3821C-.0942 .3453 -.0965 .3086 -.0978 .2718C-.0993 .2269 -.0994 .1819 -.102 .137C-.1037 .1076 -.1065 .0781 -.102 .049C-.0982 .0249 -.086 .0012 -.0633 0C-.0407 -.0012 -.0264 .0212 -.0206 .0447C-.0135 .0733 -.0138 .1029 -.0129 .1323C-.0115 .1773 -.0073 .222 -.0045 .2669C-.0022 .3036 -.0009 .3404 .001 .3772C.0018 .3932 -.0047 .4139 .0109 .4153C.0216 .4162 .0209 .4016 .022 .3895C.0248 .3572 .0271 .3248 .0298 .2925C.0333 .2517 .0377 .2108 .0396 .1698C.0408 .1439 .041 .1177 .0473 .0924C.053 .0699 .0671 .0487 .0885 .0506C.1108 .0525 .1223 .0758 .1258 .0993C.1296 .1251 .1274 .1513 .1258 .1774C.1233 .2184 .1223 .2594 .1201 .3004C.1185 .3328 .116 .3652 .1132 .3975C.1115 .4166 .1003 .4389 .1172 .4481C.124 .4518 .1315 .4451 .134 .4361C.1401 .415 .1459 .3938 .1516 .3726C.16 .3419 .1683 .3113 .1755 .2803C.1797 .2622 .1835 .2439 .1908 .2267C.1986 .2083 .2137 .1922 .2314 .1973C.2504 .2028 .2571 .2247 .2568 .2457C.2565 .2645 .2527 .283 .249 .3014C.2427 .3326 .2369 .3639 .2291 .3948C.2207 .428 .2101 .4607 .2047 .4945C.1964 .5465 .2007 .5994 .1992 .652C.1977 .7021 .191 .7523 .1717 .7985C.1563 .8355 .133 .8694 .1236 .9084C.1164 .9383 .1178 .9693 .1168 1"),
        };

        public static readonly PosePath[] HandSeams =
        {
            new PosePath("M-.1986 .4458C-.1707 .4535 -.1207 .4423 -.0987 .4234"),
            new PosePath("M-.2195 .3295C-.1942 .3395 -.1492 .3308 -.1296 .312"),
            new PosePath("M-.2355 .2132C-.2113 .2228 -.1681 .2144 -.1492 .1964"),
            new PosePath("M-.0987 .4234C-.0702 .436 -.0154 .4319 .0109 .4153"),
            new PosePath("M-.0978 .2718C-.0737 .2855 -.027 .283 -.0045 .2669"),
            new PosePath("M-.102 .137C-.079 .1501 -.0344 .1478 -.0129 .1323"),
            new PosePath("M.0109 .4153C.0331 .4377 .0862 .4541 .1172 .4481"),
            new PosePath("M.0298 .2925C.0511 .309 .0963 .3129 .1201 .3004"),
            new PosePath("M.0396 .1698C.0599 .1855 .103 .1893 .1258 .1774"),
            new PosePath("M.1172 .4481C.1329 .4714 .1767 .4946 .2047 .4945"),
            new PosePath("M.1516 .3726C.1674 .3905 .2062 .4016 .2291 .3948"),
            new PosePath("M.1755 .2803C.1905 .2974 .2272 .3079 .249 .3014"),
            new PosePath("M-.2951 .7085C-.2685 .6819 -.2492 .6185 -.2565 .5817"),
            new PosePath("M-.4019 .614C-.3721 .6035 -.3344 .5622 -.3266 .5315"),
            new PosePath("M-.2129 .5353C-.0916 .5604 -.0366 .707 -.1236 .8901"),
        };

        /// <summary>Where each finger's slider runs, from the base to the tip.</summary>
        public static readonly (Vector2 from, Vector2 to)[] Curl =
        {
            (new Vector2(-.2594f, .6558f), new Vector2(-.4384f, .4969f)),
            (new Vector2(-.1493f, .4595f), new Vector2(-.202f, .133f)),
            (new Vector2(-.043f, .4299f), new Vector2(-.0614f, .0453f)),
            (new Vector2(.0633f, .4436f), new Vector2(.0866f, .0945f)),
            (new Vector2(.16f, .496f), new Vector2(.2239f, .2356f)),
        };

        public static readonly PoseArc Spread = new PoseArc(new Vector2(.0046f, 1.1648f), .641f, -101.5f, -78.5f), ThumbSpread = new PoseArc(new Vector2(-.1603f, .707f), .348f, -126f, -105f);

        /// <summary>By the names in HandShapes: layers drawn one over the other.</summary>
        public static readonly Dictionary<string, PoseStroke[][]> Gestures = new Dictionary<string, PoseStroke[][]>(StringComparer.Ordinal)
        {
            ["Relaxed"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54C.345 .44 .325 .35 .265 .275", .106f),
                    new PoseStroke("M.469 .54C.475 .42 .455 .3 .405 .205", .106f),
                    new PoseStroke("M.584 .54C.595 .42 .588 .31 .55 .215", .106f),
                    new PoseStroke("M.696 .56C.715 .48 .72 .41 .695 .33", .106f),
                    new PoseStroke("M.38 .8C.28 .75 .215 .67 .205 .55", .12f),
                },
            },
            ["Open"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.255 .17", .106f),
                    new PoseStroke("M.469 .54L.435 .09", .106f),
                    new PoseStroke("M.584 .54L.63 .12", .106f),
                    new PoseStroke("M.696 .54L.82 .27", .106f),
                    new PoseStroke("M.38 .78L.11 .55", .12f),
                },
            },
            ["Flat"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.354 .16", .106f),
                    new PoseStroke("M.469 .54L.469 .09", .106f),
                    new PoseStroke("M.584 .54L.584 .14", .106f),
                    new PoseStroke("M.696 .54L.696 .26", .106f),
                    new PoseStroke("M.38 .82C.26 .74 .22 .64 .225 .48", .12f),
                },
            },
            ["Fist"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.2529 .3533C.2456 .3087 .28 .2682 .3251 .2682L.7166 .2682C.7591 .2682 .7927 .3042 .7897 .3466L.7699 .6245C.7622 .7331 .6719 .8172 .563 .8172L.5053 .8172C.4037 .8172 .3171 .7437 .3006 .6435Z", 0f),
                },
                new[]
                {
                    new PoseStroke("M.3097 .2316L.3097 .4634", .1293f),
                    new PoseStroke("M.45 .2133L.45 .4756", .1293f),
                    new PoseStroke("M.5903 .2316L.5903 .4634", .1293f),
                    new PoseStroke("M.7269 .2682L.7269 .4512", .1293f),
                },
                new[]
                {
                    new PoseStroke("M.317 .7074C.3048 .5854 .3902 .5732 .5732 .5732", .1464f),
                },
            },
            ["Grip"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.2651 .3605C.2581 .3181 .2908 .2796 .3337 .2796L.706 .2796C.7464 .2796 .7783 .3139 .7754 .3541L.7566 .6184C.7493 .7216 .6634 .8016 .5599 .8016L.505 .8016C.4085 .8016 .3261 .7317 .3104 .6364Z", 0f),
                },
                new[]
                {
                    new PoseStroke("M.036 .3724L.9408 .3724", .1276f, true),
                },
                new[]
                {
                    new PoseStroke("M.319 .2448L.319 .4652", .123f),
                    new PoseStroke("M.4524 .2274L.4524 .4768", .123f),
                    new PoseStroke("M.5858 .2448L.5858 .4652", .123f),
                    new PoseStroke("M.7158 .2796L.7158 .4536", .123f),
                },
                new[]
                {
                    new PoseStroke("M.326 .6972C.3144 .5812 .3956 .5696 .4768 .5696", .1392f),
                },
            },
            ["Point"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.354 .1", .106f),
                },
                new[]
                {
                    new PoseStroke("M.469 .425L.469 .64", .106f),
                    new PoseStroke("M.584 .44L.584 .63", .106f),
                    new PoseStroke("M.696 .47L.696 .62", .106f),
                },
                new[]
                {
                    new PoseStroke("M.36 .83C.35 .73 .42 .72 .57 .72", .12f),
                },
            },
            ["Peace"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.265 .12", .106f),
                    new PoseStroke("M.469 .54L.55 .1", .106f),
                },
                new[]
                {
                    new PoseStroke("M.584 .44L.584 .63", .106f),
                    new PoseStroke("M.696 .47L.696 .62", .106f),
                },
                new[]
                {
                    new PoseStroke("M.36 .83C.35 .73 .42 .72 .61 .72", .12f),
                },
            },
            ["OK"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.469 .54L.485 .09", .106f),
                    new PoseStroke("M.584 .54L.66 .12", .106f),
                    new PoseStroke("M.696 .54L.825 .27", .106f),
                    new PoseStroke("A.24 .55 .14 0 360", .106f),
                },
            },
            ["Thumbs Up"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.2915 .5984C.2802 .5257 .3365 .46 .4101 .46L.66 .46C.7042 .46 .74 .4958 .74 .54L.74 .83C.74 .8742 .7042 .91 .66 .91L.4599 .91C.3909 .91 .3322 .8597 .3216 .7915Z", 0f),
                    new PoseStroke("M.4 .62C.42 .44 .47 .34 .45 .16", .135f),
                },
                new[]
                {
                    new PoseStroke("M.54 .52L.76 .52", .102f),
                    new PoseStroke("M.54 .63L.78 .63", .102f),
                    new PoseStroke("M.54 .74L.77 .74", .102f),
                    new PoseStroke("M.54 .85L.73 .85", .102f),
                },
            },
            ["Rock"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.3 .13", .106f),
                    new PoseStroke("M.696 .54L.765 .2", .106f),
                },
                new[]
                {
                    new PoseStroke("M.469 .425L.469 .64", .106f),
                    new PoseStroke("M.584 .44L.584 .63", .106f),
                },
                new[]
                {
                    new PoseStroke("M.36 .83C.35 .73 .42 .72 .57 .72", .12f),
                },
            },
            ["Gun"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.3075 .5397C.3015 .5032 .3296 .47 .3667 .47L.6876 .47C.7224 .47 .7499 .4995 .7474 .5343L.7312 .7621C.7249 .851 .6509 .92 .5617 .92L.5143 .92C.4311 .92 .3601 .8597 .3466 .7776Z", 0f),
                    new PoseStroke("M.354 .54L.354 .1", .106f),
                    new PoseStroke("M.38 .76L.09 .7", .12f),
                },
                new[]
                {
                    new PoseStroke("M.469 .425L.469 .64", .106f),
                    new PoseStroke("M.584 .44L.584 .63", .106f),
                    new PoseStroke("M.696 .47L.696 .62", .106f),
                },
            },
            ["Claw"] = new[]
            {
                new[]
                {
                    new PoseStroke("M.56 .33C.44 .12 .24 .16 .17 .37", .106f),
                },
                new[]
                {
                    new PoseStroke("M.61 .35C.5 .2 .34 .23 .285 .45", .106f),
                },
                new[]
                {
                    new PoseStroke("M.66 .4C.56 .3 .44 .32 .405 .52", .106f),
                },
                new[]
                {
                    new PoseStroke("M.5263 .4328C.5283 .3618 .5913 .308 .6618 .3172L.6849 .3202C.7318 .3263 .7724 .3556 .7929 .3982L.8825 .5838C.8939 .6073 .8972 .6339 .8921 .6595L.848 .8798C.8434 .9032 .8228 .92 .799 .92L.6369 .92C.615 .92 .5956 .9057 .5891 .8847L.5258 .6789C.522 .6664 .5202 .6533 .5205 .6403Z", 0f),
                    new PoseStroke("M.63 .72C.5 .84 .34 .84 .26 .7", .12f),
                },
            },
        };

        /// <summary>Areas and lines, in a box of 1.</summary>
        public static readonly Dictionary<string, (PosePath[] areas, PosePath[] lines)> Icons = new Dictionary<string, (PosePath[], PosePath[])>(StringComparer.Ordinal)
        {
            ["body"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .2125 .1188 0 360"), new PosePath("M.5 .4125L.5 .625"), new PosePath("M.225 .5L.5 .4313L.775 .5"), new PosePath("M.325 .9L.5 .625L.675 .9") }),
            ["hand"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.325 .6L.325 .25L.325 .5625M.4688 .5L.4688 .15M.6125 .5L.6125 .2M.7563 .5375L.7563 .3125"), new PosePath("M.325 .6L.2 .5125M.2 .5125L.3375 .775C.375 .85 .4375 .8875 .525 .8875C.675 .8875 .7563 .7875 .7563 .65L.7563 .5") }),
            ["face"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .3063 .1813 0 360"), new PosePath("M.15 .875C.15 .6875 .2875 .6125 .5 .6125C.7125 .6125 .85 .6875 .85 .875Z") }),
            ["pin"] = (new[] { new PosePath("M.3125 .1125L.6875 .1125L.6875 .2125L.6313 .2375L.6563 .45L.775 .5625L.775 .625L.225 .625L.225 .5625L.3438 .45L.3688 .2375L.3125 .2125Z") }, new[] { new PosePath("M.5 .65L.5 .9") }),
            ["symmetry"] = (new[] { new PosePath("M.375 .25L.375 .75L.1 .75Z"), new PosePath("M.625 .25L.625 .75L.9 .75Z") }, new[] { new PosePath("M.5 .1L.5 .9") }),
            ["link"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.425 .3063L.5125 .2188C.6813 .0563 .9438 .3188 .7813 .4875L.6938 .575"), new PosePath("M.575 .6938L.4875 .7813C.3188 .9438 .0563 .6813 .2188 .5125L.3063 .425"), new PosePath("M.3938 .6063L.6063 .3938") }),
            ["toRight"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.1563 .5L.8125 .5"), new PosePath("M.5625 .25L.8125 .5L.5625 .75") }),
            ["toLeft"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.8438 .5L.1875 .5"), new PosePath("M.4375 .25L.1875 .5L.4375 .75") }),
            ["twistL"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .525 .3125 -150 130"), new PosePath("M.2 .1625L.2125 .3875L.4375 .3625") }),
            ["twistR"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .525 .3125 50 330"), new PosePath("M.8 .1625L.7875 .3875L.5625 .3625") }),
            ["reset"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .525 .3125 -150 130"), new PosePath("M.2 .1625L.2125 .3875L.4375 .3625") }),
            ["ground"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.125 .85L.875 .85"), new PosePath("M.5 .1375L.5 .625"), new PosePath("M.2875 .425L.5 .6375L.7125 .425") }),
            ["search"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.425 .425 .2688 0 360"), new PosePath("M.625 .625L.8625 .8625") }),
            ["target"] = (new[] { new PosePath("A.5 .5 .0813 0 360") }, new[] { new PosePath("A.5 .5 .3125 0 360"), new PosePath("M.5 .0625L.5 .275"), new PosePath("M.5 .725L.5 .9375"), new PosePath("M.0625 .5L.275 .5"), new PosePath("M.725 .5L.9375 .5") }),
            ["send"] = (new[] { new PosePath("M.1125 .1375L.9125 .5L.1125 .8625L.25 .55L.5625 .5L.25 .45Z") }, Array.Empty<PosePath>()),
            ["down"] = (new[] { new PosePath("M.2625 .375L.7375 .375L.5 .6625Z") }, Array.Empty<PosePath>()),
            ["clip"] = (new[] { new PosePath("M.4 .35L.675 .5L.4 .65Z") }, new[] { new PosePath("M.125 .2125L.875 .2125L.875 .7875L.125 .7875Z") }),
            ["avatar"] = (new[] { new PosePath("A.5 .2 .125 0 360"), new PosePath("M.1875 .45L.8125 .45L.8125 .55L.6375 .55L.6375 .9375L.5438 .9375L.5438 .6875L.4563 .6875L.4563 .9375L.3625 .9375L.3625 .55L.1875 .55Z") }, Array.Empty<PosePath>()),
            ["compare"] = (new[] { new PosePath("M.5 .1875L.5 .8125L.1375 .8125L.1375 .1875Z") }, new[] { new PosePath("M.1375 .1875L.8625 .1875L.8625 .8125L.1375 .8125Z") }),
            ["only"] = (new[] { new PosePath("A.5 .5 .15 0 360") }, new[] { new PosePath("M.125 .3125L.125 .125L.3125 .125"), new PosePath("M.6875 .125L.875 .125L.875 .3125"), new PosePath("M.875 .6875L.875 .875L.6875 .875"), new PosePath("M.3125 .875L.125 .875L.125 .6875") }),
            // Three joints of a strand: only the first has a dot, or all.
            ["jointsFirst"] = (new[] { new PosePath("A.2 .8 .15 0 360") }, new[] { new PosePath("A.42 .42 .11 0 360"), new PosePath("A.82 .24 .11 0 360"), new PosePath("M.26 .69L.36 .53"), new PosePath("M.54 .37L.7 .295") }),
            ["jointsAll"] = (new[] { new PosePath("A.2 .8 .15 0 360"), new PosePath("A.42 .42 .15 0 360"), new PosePath("A.82 .24 .15 0 360") }, new[] { new PosePath("M.2 .8L.42 .42L.82 .24") }),
            ["right"] = (new[] { new PosePath("M.375 .2625L.375 .7375L.6625 .5Z") }, Array.Empty<PosePath>()),
            ["left"] = (new[] { new PosePath("M.625 .2625L.625 .7375L.3375 .5Z") }, Array.Empty<PosePath>()),
            ["camera"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.1125 .2625L.65 .2625L.65 .7375L.1125 .7375Z"), new PosePath("M.65 .45L.8875 .3L.8875 .7L.65 .55") }),
            ["plus"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.5 .1875L.5 .8125"), new PosePath("M.1875 .5L.8125 .5") }),
            ["check"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.1875 .525L.4125 .75L.8125 .275") }),
            ["move"] = (Array.Empty<PosePath>(), new[] { new PosePath("M.5 .125L.5 .875"), new PosePath("M.125 .5L.875 .5"), new PosePath("M.3875 .2375L.5 .125L.6125 .2375"), new PosePath("M.3875 .7625L.5 .875L.6125 .7625"), new PosePath("M.2375 .3875L.125 .5L.2375 .6125"), new PosePath("M.7625 .3875L.875 .5L.7625 .6125") }),
            ["pick"] = (new[] { new PosePath("A.5 .5 .1125 0 360") }, new[] { new PosePath("A.5 .5 .3125 0 360") }),
            ["power"] = (Array.Empty<PosePath>(), new[] { new PosePath("A.5 .5375 .3125 -52 232"), new PosePath("M.5 .1125L.5 .475") }),
        };
        // ── </shapes> ──
    }
}
