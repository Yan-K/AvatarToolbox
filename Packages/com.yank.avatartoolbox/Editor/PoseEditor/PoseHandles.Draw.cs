using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // How the handles look, and the shapes their looks and their places under the mouse have in common.
    internal sealed partial class PoseHandles
    {
        private readonly GizmoBatch _under = new GizmoBatch(0), _over = new GizmoBatch(1);
        private readonly List<PoseNode> _sorted = new List<PoseNode>();
        private readonly List<(Vector2 at, string text, Color color)> _texts = new List<(Vector2, string, Color)>();
        private static readonly Vector3[] s_line = new Vector3[65];
        private static readonly Vector2[] s_flat = new Vector2[65];
        private static readonly Color kEdge = new Color(0.06f, 0.07f, 0.08f, 0.8f);

        private static Color Faded(Color c, float alpha) => new Color(c.r, c.g, c.b, c.a * alpha);
        private static Color Lit(Color c) => Color.Lerp(c, Color.white, 0.35f);

        /// <summary>Metres, on a body of human size. The joints lie inside it: only what is nearer to the camera than this covers one.</summary>
        private const float kBodyDepth = 0.1f;

        private float BodyDepth(PoseActor actor) => kBodyDepth * actor.Rig.Scale * (FigureOf(actor)?.Unit ?? 1f);

        /// <summary>The joints go under, where they may be covered by the body; what is in use is always seen.</summary>
        private void Draw()
        {
            var covered = PoseView.Covered;
            _under.Begin(_camera, covered == CoveredShow.Show ? 0f : BodyDepth(_stage.Active));
            _over.Begin(_camera);
            _texts.Clear();
            _under.Opacity = PoseView.Opacity;
            bool moves = Moves, turns = Turns, colored = PoseView.ModeColors && (moves || turns);
            _ik = colored && moves ? PoseView.ColorIk : (Color?)null;
            _fk = colored ? PoseView.ColorFk : (Color?)null;
            _turns = turns;
            DrawStarts();
            if (ShowsAll) DrawAll();
            foreach (var actor in _stage.Actors)
                if (actor != _stage.Active && PoseView.Others && !actor.Data.hidden && FigureOf(actor) is PoseFigure figure) DrawOther(actor, figure);
            var active = _stage.Active;
            if (!active.Data.hidden && FigureOf(active) is PoseFigure own)
            {
                DrawSkeleton(active, own);
                DrawPins(active, own, 1f);
                if (ShowsMarkers && own.Head != null) DrawMarker(active, own, 1f);
                if (!active.Data.locked) DrawHandles(active, own);
            }
            _under.Draw(covered, PoseView.CoveredOpacity);
            _over.Draw();
            DrawTexts();
            DrawBox();
        }

        // ── The other characters ──

        private void DrawOther(PoseActor actor, PoseFigure figure)
        {
            const float faint = 0.45f;
            foreach (var node in figure.Human)
            {
                if (node.Alpha <= 0f) continue;
                bool hovered = IsLit(actor, node);
                DrawDot(hovered ? _over : _under, node.Handle, RadiusOf(node) * 0.85f * (hovered ? 1.3f : 1f), actor.Color, hovered ? 1f : faint * node.Alpha);
                if (hovered && !IsBoxing && PoseView.Names != NameShow.Off) Name(node);
            }
            DrawPins(actor, figure, faint);
            if (ShowsMarkers && figure.Head != null) DrawMarker(actor, figure, faint);
        }

        private void DrawMarker(PoseActor actor, PoseFigure figure, float alpha)
        {
            alpha *= Near(MarkerOf(figure));
            if (alpha <= 0f) return;
            bool hovered = _hovered == IdOf(actor, kMarker);
            DrawDot(_over, MarkerOf(figure), hovered ? 7f : 5.5f, actor.Color, hovered ? 1f : alpha);
        }

        // ── The skeleton ──

        private static Color ColorOf(PoseNode node) => node.Kind == PoseKind.Extra ? PoseView.ExtraColor(node.Link.Chain.Group.Color) : PoseView.ColorOf(node.Side);

        /// <summary>The colours of IK and FK while the tool does it, for one drawing; null: the edges stay dark.</summary>
        private Color? _ik, _fk;
        private bool _turns;

        /// <summary>What dragging a joint does, as a colour for its edge: it goes along with the mouse, or it turns.</summary>
        private Color? ModeOf(PoseNode node) => node.Movable && _ik.HasValue ? _ik : _fk;

        /// <summary>The same for a line or shape that only leads to it: with the Move tool all of them are IK.</summary>
        private Color? ModeOfLine(PoseNode node) => _turns ? ModeOf(node) : _ik;

        private void DrawSkeleton(PoseActor actor, PoseFigure figure)
        {
            var style = PoseView.Style;
            if (style == GizmoStyle.Lines && PoseView.Skeleton) DrawLines(figure);
            if (PoseView.Extras && PoseView.Skeleton && OnPage(PosePage.Body))
                foreach (var node in figure.Extras)
                    if (node.Alpha > 0f && node.Link.Parent != null)
                    {
                        var color = Faded(ColorOf(node), 0.45f * node.Alpha);
                        _under.Line(figure.ToWorld(node.Link.Parent.Copy.position), node.At, 1.5f * PoseView.LineWidth, color);
                        // On to the tip the strand is pulled by.
                        if (node.Tail != node.At) _under.Line(node.At, node.Tail, 1.5f * PoseView.LineWidth, color);
                    }
            bool shapes = style == GizmoStyle.Bones || style == GizmoStyle.Capsules || style == GizmoStyle.Rings;
            if (shapes) DrawShapes(actor, figure, style);
            foreach (var node in figure.Human) DrawJoint(actor, node, shapes && node.Kind != PoseKind.Eye);
            foreach (var node in figure.Extras) DrawJoint(actor, node, false);
        }

        private void DrawLines(PoseFigure figure)
        {
            foreach (var node in figure.Human)
            {
                if (node.Kind == PoseKind.Eye || !Belongs(node)) continue;
                bool finger = node.Kind == PoseKind.Finger;
                float width = (finger ? 2f : 3.2f) * PoseView.LineWidth, alpha = Near(node);
                var color = ColorOf(node);
                var mode = ModeOfLine(node);
                if (node.Above != null) DrawLine(node.Above.At, node.At, width, color, alpha, mode);
                // The hand goes on to its knuckles, and the last joint of a finger to its tip.
                if (node.End && node.Limb < 2 && !_fingers[node.Side] || finger && node.Next == null) DrawLine(node.At, node.Tail, width * 0.85f, color, alpha, mode);
            }
        }

        /// <param name="mode">The colour of its edge, which is wider then; null: dark.</param>
        private void DrawLine(Vector3 from, Vector3 to, float width, Color color, float alpha, Color? mode = null)
        {
            if (alpha <= 0f) return;
            _under.Line(from, to, width + (mode.HasValue ? 2.8f : 1.6f), Faded(mode ?? kEdge, 0.55f * alpha));
            _under.Line(from, to, width, Faded(color, alpha));
        }

        /// <summary>Bones, capsules or rings, the farthest first.</summary>
        private void DrawShapes(PoseActor actor, PoseFigure figure, GizmoStyle style)
        {
            _sorted.Clear();
            foreach (var node in figure.Human)
                if (node.Kind != PoseKind.Eye && node.Bone != HumanBodyBones.Jaw && (Belongs(node) || node.Alpha > 0f)) _sorted.Add(node);
            for (int i = 1; i < _sorted.Count; i++)
            {
                var node = _sorted[i];
                int at = i;
                for (; at > 0 && _sorted[at - 1].Depth < node.Depth; at--) _sorted[at] = _sorted[at - 1];
                _sorted[at] = node;
            }
            Vector3 front = figure.ToWorld(Vector3.forward) - figure.ToWorld(Vector3.zero);
            foreach (var node in _sorted)
            {
                bool usable = node.Alpha > 0f, selected = _stage.IsSelected(actor, node.Link.Index), hovered = IsLit(actor, node);
                // What the tool can't use is there, but steps back.
                float alpha = usable ? node.Alpha : 0.4f * Near(node);
                if (alpha <= 0f) continue;
                var color = selected ? PoseView.Selected : ColorOf(node);
                if (hovered) color = Lit(color);
                var mode = usable ? ModeOf(node) : ModeOfLine(node);
                var edge = Faded(mode ?? kEdge, alpha);
                float width = PoseView.LineWidth;
                if (style == GizmoStyle.Bones)
                {
                    float thick = Mathf.Max(node.Wide * 0.6f, 2f * _camera.PixelAt(node.At)) * PoseView.PointSize;
                    _under.Bone(node.At, node.Tail, Mathf.Min(thick, (node.Tail - node.At).magnitude * 0.35f), front, Faded(color, 0.95f * alpha), edge, 1.1f * width);
                }
                else if (style == GizmoStyle.Capsules)
                {
                    bool head = node.Bone == HumanBodyBones.Head;
                    Vector3 from = node.At, to = node.Tail;
                    if (head) from = to = (from + to) * 0.5f;
                    float wide = node.Wide * PoseView.PointSize, end = (head ? node.Wide : node.TailWide) * PoseView.PointSize;
                    _under.Capsule(from, wide, to, end, Faded(color, (selected ? 0.7f : hovered ? 0.6f : 0.42f) * alpha), Faded(mode ?? color, alpha), 1.6f * width);
                }
                else
                {
                    int count = RingOf(node);
                    _under.Polyline(s_line, count, 4.6f * width, Faded(mode ?? kEdge, 0.7f * alpha));
                    _under.Polyline(s_line, count, (hovered ? 3.6f : 2.6f) * width, Faded(color, alpha));
                }
            }
        }

        /// <summary>The ring around a joint, across its bone, in <see cref="s_line"/>; a foot has a frame around its sole instead. Returns how many points.</summary>
        private int RingOf(PoseNode node)
        {
            Vector3 way = node.Tail - node.At, axis = way.sqrMagnitude > 1e-10f ? way.normalized : _camera.Forward;
            float radius = Mathf.Max(node.Wide * 1.25f, 4f * _camera.PixelAt(node.Handle)) * PoseView.PointSize;
            if (node.End && node.Limb >= 2)
            {
                Vector3 side = Vector3.Cross(axis, Vector3.up).normalized * radius, middle = (node.At + node.Tail) * 0.5f, half = way * 0.5f + axis * radius;
                s_line[0] = s_line[4] = middle - half - side;
                s_line[1] = middle - half + side;
                s_line[2] = middle + half + side;
                s_line[3] = middle + half - side;
                return 5;
            }
            HandleMath.Across(axis, _camera.Right, out var u, out _);
            Vector3 centre = node.Bone == HumanBodyBones.Head ? node.Tail : node.Handle;
            const int count = 24;
            for (int i = 0; i <= count; i++) s_line[i] = centre + HandleMath.Turned(u, axis, 360f * i / count) * radius;
            return count + 1;
        }

        private void DrawJoint(PoseActor actor, PoseNode node, bool shaped)
        {
            if (node.Alpha <= 0f) return;
            bool selected = _stage.IsSelected(actor, node.Link.Index), hovered = IsLit(actor, node);
            if (PoseView.Names == NameShow.Always || hovered && PoseView.Names == NameShow.Hover && _held.Grip == Grip.None) Name(node);
            if (shaped && !selected && !hovered) return;
            var batch = selected || hovered ? _over : _under;
            var color = selected ? PoseView.Selected : hovered ? Lit(ColorOf(node)) : ColorOf(node);
            float radius = RadiusOf(node) * (hovered ? 1.3f : 1f);
            DrawDot(batch, node.Handle, radius, color, node.Alpha, ModeOf(node));
            // The one whose arrows and rings show, among several selected.
            if (selected && _stage.Primary == node.Link.Index) batch.Ring(node.Handle, radius + 5f, 2f, color);
        }

        /// <param name="mode">The colour of a ring around it; null: none. Around a small dot it is thinner.</param>
        private static void DrawDot(GizmoBatch batch, Vector3 at, float radius, Color color, float alpha, Color? mode = null)
        {
            float ring = mode.HasValue ? Mathf.Min(2.4f, radius * 0.55f) : 0f;
            batch.Disc(at, radius + ring + (mode.HasValue ? 1f : 1.2f), Faded(kEdge, alpha));
            if (mode is Color around) batch.Disc(at, radius + ring, Faded(around, alpha));
            batch.Disc(at, radius, Faded(color, 0.97f * alpha));
        }

        // ── Pins ──

        private void DrawPins(PoseActor actor, PoseFigure figure, float alpha)
        {
            for (int limb = 0; limb < 4; limb++)
            {
                var end = figure.Limbs[limb];
                if (end == null || !ShowsPins(limb)) continue;
                var pin = actor.PinOf(limb);
                if (!pin.on) continue;
                Vector3 at = figure.ToWorld(pin.position);
                bool hovered = _hovered == IdOf(actor, kPin + limb);
                float near = hovered ? 1f : alpha * Near(at);
                if (near <= 0f) continue;
                var color = actor == _stage.Active ? PoseView.ColorOf(limb & 1) : actor.Color;
                if (hovered) color = Lit(color);
                float seen = near, half = kPinHalf * PoseView.PointSize;
                if (PoseView.PinLines && actor.HeldOn(limb, out var on, out var bone) && on != null && bone != null)
                {
                    Vector3 to = on.ToWorld(bone.Copy.position);
                    _over.Line(at, to, 3.6f, Faded(kEdge, 0.6f * seen));
                    _over.Line(at, to, 2f, Faded(on.Color, seen));
                    _over.Disc(to, 3.5f, Faded(on.Color, seen));
                }
                if (PoseView.Reach && (at - end.At).sqrMagnitude > 4e-6f) _over.Dashed(at, end.At, 1.6f, 4f, Faded(color, seen));
                _over.Square(at, half, false, Color.clear, Faded(kEdge, 0.7f * seen), 3.8f);
                _over.Square(at, half, false, Color.clear, Faded(color, seen), hovered ? 2.8f : 2f);
            }
        }

        // ── What the active character has besides its joints ──

        private void DrawHandles(PoseActor actor, PoseFigure figure)
        {
            if (ShowsBody) DrawBody(actor, figure);
            DrawEyeTarget(actor, figure);
            DrawPrimary(actor, figure);
            for (int limb = 0; limb < 4; limb++)
                if (ShowsPointer(figure, limb) is float alpha && alpha > 0f && figure.PointerOf(actor, limb, _version, out var pointer)) DrawPointer(actor, figure, limb, pointer, alpha);
        }

        /// <summary>The arrows and rings of the joint picked last.</summary>
        private void DrawPrimary(PoseActor actor, PoseFigure figure)
        {
            if (!(Primary(actor, figure) is PoseNode node)) return;
            float size = HandleSize(node.Handle);
            bool rings = ShowsRings(node, out bool faint);
            if (rings) DrawRings(actor, node, size, faint ? 0.45f : 1f);
            if (Moves && node.Movable && PoseView.Arrows) DrawMove(node.Handle, size, MoveAxes(actor, node), rings && Turns);
            if (PoseView.Reach && IsDragging && _held.Asked is Vector3 asked && node.Link.Index == _held.Link && (asked - node.Handle).sqrMagnitude > 4e-6f)
            {
                _over.Dashed(node.Handle, asked, 1.8f, 4f, PoseView.Selected);
                _over.Ring(asked, 5f, 2f, PoseView.Selected);
            }
        }

        private void DrawPointer(PoseActor actor, PoseFigure figure, int limb, in LimbPointer pointer, float alpha)
        {
            Vector3 joint = figure.ToWorld(pointer.Joint), at = DiamondOf(actor, figure, limb, pointer);
            if (!_camera.Sees(at)) return;
            bool held = _held.Grip == Grip.Pointer && _held.Index == limb, hovered = held || _hovered == IdOf(actor, kPointer + limb);
            alpha = hovered ? 1f : alpha * Near(at);
            if (alpha <= 0f) return;
            var color = held ? PoseView.Selected : hovered ? Lit(PoseView.ColorOf(limb & 1)) : PoseView.ColorOf(limb & 1);
            _over.Line(joint, at, 3.4f * PoseView.LineWidth, Faded(kEdge, 0.6f * alpha));
            _over.Line(joint, at, 1.8f * PoseView.LineWidth, Faded(color, alpha));
            _over.Square(at, kDiamond * PoseView.PointSize * (hovered ? 1.25f : 1f), true, Faded(color, alpha), Faded(kEdge, alpha), 1.4f);
            if (held && _held.Moving) Angle(at);
        }

        private float AngleShown => HandleMath.Snap(_held.Angle, EditorGUI.actionKey ? EditorSnapSettings.rotate : 0f);

        private void Angle(Vector3 at) => _texts.Add((_camera.ToGui(at) + new Vector2(14f, -22f), AngleShown.ToString("+0.0;-0.0;0.0") + "°", Color.white));

        private void DrawEyeTarget(PoseActor actor, PoseFigure figure)
        {
            if (!ShowsEyeTarget(actor, out var at)) return;
            bool selected = _stage.Primary == PoseStage.EyeTarget, hovered = _hovered == IdOf(actor, PoseStage.EyeTarget);
            var color = selected ? PoseView.Selected : hovered ? Lit(PoseView.ColorOf(-1)) : PoseView.ColorOf(-1);
            for (int side = 0; side < 2; side++)
                if (figure.NodeOf(side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye) is PoseNode eye) _over.Dashed(eye.At, at, 1.5f, 4f, Faded(PoseView.ColorOf(side), 0.7f));
            float radius = kEffector * PoseView.PointSize * (hovered ? 1.2f : 1f), reach = _camera.PixelAt(at) * radius * 1.9f;
            // A sight, with nothing in it that would make an eye of it.
            _over.Ring(at, radius * 1.2f, 2f, color);
            _over.Line(at - _camera.Right * reach, at + _camera.Right * reach, 1.6f, color);
            _over.Line(at - _camera.Up * reach, at + _camera.Up * reach, 1.6f, color);
            if (selected && actor.CanMoveEyePoint && (Moves || Turns) && PoseView.Arrows) DrawMove(at, HandleSize(at), MoveAxes(actor, null), false);
        }

        // ── The whole body's handle, on its ground ──

        private float BodyRadius(PoseFigure figure, Vector3 at) => Mathf.Max(0.26f * figure.Rig.Scale * figure.Unit, 34f * _camera.PixelAt(at));

        /// <summary>The circle on the ground in <see cref="s_line"/>; its first point is where the body faces. Returns how many points.</summary>
        private int BodyCircle(PoseActor actor, PoseFigure figure, out Vector3 at, out Vector3 front, out Vector3 up, out float radius)
        {
            at = figure.ToWorld(actor.BodyPoint);
            up = actor.ToWorld(Quaternion.identity) * Vector3.up;
            radius = BodyRadius(figure, at);
            PoseNode left = figure.NodeOf(HumanBodyBones.LeftUpperLeg), right = figure.NodeOf(HumanBodyBones.RightUpperLeg);
            front = left != null && right != null ? Vector3.Cross(right.At - left.At, up) : figure.ToWorld(Vector3.forward) - figure.ToWorld(Vector3.zero);
            front = (front - up * Vector3.Dot(front, up)).normalized;
            const int count = 48;
            for (int i = 0; i <= count; i++) s_line[i] = at + HandleMath.Turned(front, up, 360f * i / count) * radius;
            return count + 1;
        }

        private void RegisterBody(PoseActor actor, PoseFigure figure)
        {
            int count = BodyCircle(actor, figure, out var at, out _, out var up, out _);
            if (!_camera.Sees(at)) return;
            for (int i = 0; i < count; i++) s_flat[i] = _camera.ToGui(s_line[i]);
            HandleUtility.AddControl(IdOf(actor, kBodyTurn), Mathf.Max(0f, HandleMath.ToLine(_mouse, s_flat, count) - 2f));
            if (!Moves) return;
            if (BodyArrow(at, up, out var neck, out var tip)) HandleUtility.AddControl(IdOf(actor, kBodyUp), Mathf.Max(0f, HandleMath.ToSegment(_mouse, _camera.ToGui(neck), _camera.ToGui(tip)) - 4f));
            HandleUtility.AddControl(IdOf(actor, kBody), Mathf.Max(0f, (_mouse - _camera.ToGui(at)).magnitude - 9f));
        }

        private bool BodyArrow(Vector3 at, Vector3 up, out Vector3 neck, out Vector3 tip)
        {
            float pixel = _camera.PixelAt(at) * PoseView.HandleSize;
            neck = at + up * pixel * 14f;
            tip = at + up * pixel * 46f;
            return Mathf.Abs(Vector3.Dot(up, _camera.LookAt(at))) < 0.97f;
        }

        private void DrawBody(PoseActor actor, PoseFigure figure)
        {
            int count = BodyCircle(actor, figure, out var at, out var front, out var up, out float radius);
            if (!_camera.Sees(at)) return;
            bool turn = _hovered == IdOf(actor, kBodyTurn), lift = _hovered == IdOf(actor, kBodyUp), move = _hovered == IdOf(actor, kBody);
            Color color = actor.Color, lit = Lit(color);
            Vector3 across = Vector3.Cross(up, front), nose = at + front * radius;
            _over.Polyline(s_line, count, turn ? 5.2f : 3.8f, Faded(kEdge, 0.5f));
            _over.Polyline(s_line, count, turn ? 3.4f : 2f, turn ? lit : color);
            _over.Triangle(nose - across * radius * 0.13f, nose + across * radius * 0.13f, nose + front * radius * 0.2f, turn ? lit : color);
            if (_held.Grip == Grip.BodyTurn && _held.Moving) Angle(nose);
            if (!Moves) return;
            if (BodyArrow(at, up, out var neck, out var tip))
            {
                Vector3 head = Vector3.Lerp(neck, tip, 0.7f);
                _over.Line(neck, head, lift ? 3.4f : 2f, lift ? lit : color);
                _over.Cone(head, tip, _camera.PixelAt(at) * 4.5f * PoseView.HandleSize, lift ? lit : color);
            }
            // Flat on the ground, so it tells which way it goes.
            float half = Mathf.Max(radius * 0.16f, _camera.PixelAt(at) * 7f) * (move ? 1.25f : 1f);
            Vector3 x = across * half, z = front * half;
            _over.Quad(at - x, at + z, at + x, at - z, Faded(move ? lit : color, 0.9f), kEdge, 1.2f);
        }

        // ── Axes ──

        /// <summary>The length of an arrow in the scene: 80 pixels, as Unity's, times the option.</summary>
        private float HandleSize(Vector3 at) => _camera.PixelAt(at) * 80f * PoseView.HandleSize;

        private static Quaternion BoneAxes(PoseActor actor, PoseNode node)
        {
            var frame = node.Kind == PoseKind.Extra ? null : actor.Rig.Frame(node.Bone);
            return actor.ToWorld(frame ?? node.Link.Copy.rotation);
        }

        /// <summary>How the arrows stand. With Unity's switch Local is the avatar's.</summary>
        private static Quaternion MoveAxes(PoseActor actor, PoseNode node)
        {
            var axes = PoseView.Axes;
            if (axes == AxesChoice.Unity) axes = Tools.pivotRotation == PivotRotation.Global ? AxesChoice.World : AxesChoice.Avatar;
            return axes == AxesChoice.World ? Quaternion.identity : axes == AxesChoice.Bone && node != null ? BoneAxes(actor, node) : actor.ToWorld(Quaternion.identity);
        }

        /// <summary>How the rings stand. With Unity's switch Local is the bone's, and so it is for a joint that doesn't turn every way.</summary>
        private static Quaternion TurnAxes(PoseActor actor, PoseNode node)
        {
            var axes = PoseView.Axes;
            if (axes == AxesChoice.Unity) axes = Tools.pivotRotation == PivotRotation.Global ? AxesChoice.World : AxesChoice.Bone;
            if (FreeAxes(node) != 7) axes = AxesChoice.Bone;
            return axes == AxesChoice.World ? Quaternion.identity : axes == AxesChoice.Avatar ? actor.ToWorld(Quaternion.identity) : BoneAxes(actor, node);
        }

        /// <summary>The axes of Mecanim's bone frame a joint turns on: 1 X (twist), 2 Y, 4 Z.</summary>
        private static int FreeAxes(PoseNode node)
        {
            // The hips turn freely, and a hand's or foot's roll goes into the bone above it.
            if (node.Kind == PoseKind.Extra || node.End || node.Bone == HumanBodyBones.Hips) return 7;
            int axes = 0;
            for (int dof = 0; dof < 3; dof++)
                if (HumanTrait.MuscleFromBone((int)node.Bone, dof) >= 0) axes |= 1 << dof;
            return axes;
        }

        // ── Arrows ──

        private static Color AxisColor(int index) => index == 0 ? Handles.xAxisColor : index == 1 ? Handles.yAxisColor : Handles.zAxisColor;

        /// <summary>Lit under the mouse and while dragged, when the others step back.</summary>
        private Color Tint(int id, Color color)
        {
            int hot = GUIUtility.hotControl;
            if (hot == id) return Handles.selectedColor;
            if (hot >= kMoveId && hot < kMoveId + 6) return Faded(color, 0.3f);
            return _hovered == id ? Handles.preselectionColor : color;
        }

        /// <summary>
        /// An arrow from the joint. <paramref name="ringed"/>: with the rings around the same joint it stands outside them, so
        /// neither covers the other. False when it is seen end on, where there is no telling how far along it the mouse is.
        /// </summary>
        private bool ArrowAt(int index, Vector3 at, float size, Quaternion axes, bool ringed, out Vector3 from, out Vector3 neck, out Vector3 tip)
        {
            Vector3 axis = axes * AxisOf(index);
            from = at + axis * size * (ringed ? 1.2f : 0.17f);
            neck = at + axis * size * (ringed ? 1.45f : 0.95f);
            tip = neck + axis * size * 0.22f;
            return (Mathf.Abs(Vector3.Dot(axis, _camera.LookAt(at))) <= 0.97f || GUIUtility.hotControl == kMoveId + index) && _camera.Sees(from) && _camera.Sees(tip);
        }

        /// <summary>A square between two arrows, in the corner that faces the camera.</summary>
        private bool PlaneAt(int index, Vector3 at, float size, Quaternion axes, out Vector3 a, out Vector3 b, out Vector3 c, out Vector3 d)
        {
            Vector3 look = _camera.LookAt(at), normal = axes * AxisOf(index), u = axes * AxisOf((index + 1) % 3), v = axes * AxisOf((index + 2) % 3);
            if (Vector3.Dot(u, look) > 0f) u = -u;
            if (Vector3.Dot(v, look) > 0f) v = -v;
            u *= size;
            v *= size;
            a = at + u * 0.2f + v * 0.2f;
            b = at + u * 0.4f + v * 0.2f;
            c = at + u * 0.4f + v * 0.4f;
            d = at + u * 0.2f + v * 0.4f;
            return (Mathf.Abs(Vector3.Dot(normal, look)) >= 0.15f || GUIUtility.hotControl == kMoveId + 3 + index) && _camera.Sees(c);
        }

        private void RegisterMove(Vector3 at, float size, Quaternion axes, bool ringed)
        {
            for (int i = 0; i < 3; i++)
                if (PlaneAt(i, at, size, axes, out var a, out var b, out var c, out var d))
                    HandleUtility.AddControl(kMoveId + 3 + i, HandleMath.ToQuad(_mouse, _camera.ToGui(a), _camera.ToGui(b), _camera.ToGui(c), _camera.ToGui(d)));
            for (int i = 0; i < 3; i++)
                if (ArrowAt(i, at, size, axes, ringed, out var from, out var neck, out var tip))
                    HandleUtility.AddControl(kMoveId + i, Mathf.Max(0f, Mathf.Min(HandleMath.ToSegment(_mouse, _camera.ToGui(from), _camera.ToGui(neck)),
                        HandleMath.ToCapsule(_mouse, _camera.ToGui(neck), 6f * PoseView.HandleSize, _camera.ToGui(tip), 1f)) - 3f));
        }

        private void DrawMove(Vector3 at, float size, Quaternion axes, bool ringed)
        {
            for (int i = 0; i < 3; i++)
            {
                int id = kMoveId + 3 + i;
                if (!PlaneAt(i, at, size, axes, out var a, out var b, out var c, out var d)) continue;
                var color = Tint(id, AxisColor(i));
                _over.Quad(a, b, c, d, Faded(color, _hovered == id ? 0.5f : 0.2f), color, 1.4f);
            }
            for (int i = 0; i < 3; i++)
            {
                int id = kMoveId + i;
                if (!ArrowAt(i, at, size, axes, ringed, out var from, out var neck, out var tip)) continue;
                var color = Tint(id, AxisColor(i));
                bool hovered = _hovered == id;
                _over.Line(from, neck, hovered ? 4.5f : 3f, color);
                _over.Cone(neck, tip, size * (hovered ? 0.085f : 0.07f), color);
            }
        }

        // ── Rings ──

        private Vector3 RingAxis(PoseActor actor, PoseNode node, int index) => index == 3 ? _camera.LookAt(node.At) : TurnAxes(actor, node) * AxisOf(index);

        private static float RingSize(PoseNode node, int index, float size) => size * (index == 3 ? 1.1f : index == 0 && FreeAxes(node) != 7 ? 0.85f : 1f);

        private static bool HasRing(PoseNode node, int index) => index == 3 ? FreeAxes(node) == 7 : (FreeAxes(node) & 1 << index) != 0;

        /// <summary>The half of a ring that faces the camera, or all of one that lies level with the screen.</summary>
        private int RingLine(Vector3 at, Vector3 axis, float radius, bool whole)
        {
            Vector3 look = _camera.LookAt(at);
            HandleMath.Across(axis, -look, out var u, out _);
            whole |= Mathf.Abs(Vector3.Dot(axis, look)) > 0.95f;
            int count = whole ? 64 : 32;
            for (int i = 0; i <= count; i++) s_line[i] = at + HandleMath.Turned(u, axis, whole ? 360f * i / count : 180f * i / count - 90f) * radius;
            return count + 1;
        }

        private void RegisterRings(PoseActor actor, PoseNode node, float size)
        {
            for (int i = 3; i >= 0; i--)
            {
                if (!HasRing(node, i)) continue;
                int count = RingLine(node.At, RingAxis(actor, node, i), RingSize(node, i, size), false);
                for (int k = 0; k < count; k++) s_flat[k] = _camera.ToGui(s_line[k]);
                HandleUtility.AddControl(kTurnId + i, Mathf.Max(0f, HandleMath.ToLine(_mouse, s_flat, count) - 2f));
            }
        }

        private void DrawRings(PoseActor actor, PoseNode node, float size, float alpha)
        {
            bool held = _held.Grip == Grip.Ring || _held.Grip == Grip.Ball;
            if (FreeAxes(node) == 7) _over.Disc(node.At, 80f * PoseView.HandleSize, new Color(0f, 0f, 0f, (_hovered == kTurnId + 4 ? 0.2f : 0.1f) * alpha));
            for (int i = 3; i >= 0; i--)
            {
                int id = kTurnId + i;
                if (!HasRing(node, i) || held && _held.Id != id) continue;
                bool mine = _held.Grip == Grip.Ring && _held.Id == id, hovered = _hovered == id;
                Vector3 axis = mine ? _held.Way : RingAxis(actor, node, i);
                float radius = RingSize(node, i, size);
                var color = mine ? Handles.selectedColor : hovered ? Handles.preselectionColor : i == 3 ? Handles.centerColor : AxisColor(i);
                if (mine && _held.Moving)
                {
                    DrawSector(node.At, axis, radius, color);
                    Angle(node.At + _camera.Right * radius);
                }
                int count = RingLine(node.At, axis, radius, mine);
                _over.Polyline(s_line, count, hovered || mine ? 4f : 2.6f, Faded(color, alpha));
            }
        }

        /// <summary>How far a ring has been turned.</summary>
        private void DrawSector(Vector3 at, Vector3 axis, float radius, Color color)
        {
            HandleMath.Across(axis, _held.Turn.From, out var from, out _);
            float angle = Mathf.Clamp(AngleShown, -360f, 360f);
            int count = Mathf.Clamp((int)(Mathf.Abs(angle) / 6f) + 1, 1, 60);
            var fill = Faded(color, 0.2f);
            Vector3 last = at + from * radius;
            for (int i = 1; i <= count; i++)
            {
                Vector3 now = at + HandleMath.Turned(from, axis, angle * i / count) * radius;
                _over.Triangle(at, last, now, fill);
                last = now;
            }
            _over.Line(at, at + from * radius, 1.5f, Faded(color, 0.7f));
            _over.Line(at, last, 2f, color);
        }

        // ── Words ──

        private string _labelsOf;

        private void Name(PoseNode node)
        {
            // Kept until the language changes.
            if (node.Label == null) node.Label = node.Link.Label;
            _texts.Add((node.Gui + new Vector2(RadiusOf(node) + 6f, -16f), node.Label, new Color(1f, 1f, 1f, node.Alpha)));
        }

        private void DrawTexts()
        {
            if (_texts.Count == 0) return;
            Handles.BeginGUI();
            var was = GUI.color;
            foreach (var (at, text, color) in _texts)
            {
                var area = new Rect(at.x, at.y, 240f, 18f);
                GUI.color = new Color(0f, 0f, 0f, 0.8f * color.a);
                GUI.Label(new Rect(area.x + 1f, area.y + 1f, area.width, area.height), text, Styles.Name);
                GUI.color = color;
                GUI.Label(area, text, Styles.Name);
            }
            GUI.color = was;
            Handles.EndGUI();
            // The names are old ones once the language has changed.
            string hips = PoseText.Bone(HumanBodyBones.Hips);
            if (_labelsOf == hips) return;
            _labelsOf = hips;
            foreach (var figure in _figures)
            {
                foreach (var node in figure.Human) node.Label = null;
                foreach (var node in figure.Extras) node.Label = null;
            }
        }

        private static class Styles
        {
            public static readonly GUIStyle Name = new GUIStyle(EditorStyles.whiteMiniLabel) { fontSize = 11, fontStyle = FontStyle.Bold, wordWrap = false };
        }
    }
}
