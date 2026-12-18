using System;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The kinds of handles a character has. Pointer: an elbow's or knee's direction; Body: the one for the whole body.</summary>
    internal enum PosePart { Joint, EyeTarget, Pin, Pointer, Body }

    /// <summary>What a right click in the Scene view fell on.</summary>
    internal struct PoseHit
    {
        public PoseActor Actor;
        public PosePart Part;
        /// <summary>Joint: the link's index. Pin and Pointer: the limb, 0 … 3. The others have none.</summary>
        public int Index;
        /// <summary>In the Scene view, for a menu to open at.</summary>
        public Vector2 Position;
    }

    /// <summary>
    /// The skeleton in the Scene view. The Move tool drags joints (IK), the Rotate tool turns them (FK), the Transform tool
    /// does both. One for the whole stage. So far only the active character has handles.
    /// </summary>
    internal sealed class PoseHandles
    {
        /// <summary>
        /// The control ids: fixed, so a drag goes on while other joints come and go. Not from GetControlID, which goes by the
        /// order of the calls: other handles in the view shifted it between Layout and the click, and the handles were dead.
        /// Every character has its own range for its joints and its eyes' target; the arrows and rings are there only once.
        /// </summary>
        private const int kFirstId = 0x504D4C00, kRange = 0x4000, kDefaultId = kFirstId - 2, kTurnId = kFirstId - 10, kMoveId = kFirstId - 16;
        private const float kJoint = 0.055f, kSmall = 0.032f, kEffector = 0.085f;

        private readonly PoseStage _stage;

        // A joint pressed, and dragged once the mouse has gone far enough.
        private bool _dragging;
        private Vector2 _pressed;
        private Vector3 _grabbed, _from;
        private int _hovered;

        // The rotation handle's own turn while it is held.
        private bool _turning;
        private Quaternion _handle, _handleFrom, _boneFrom;

        /// <summary>A right click on a handle that didn't turn the camera. While someone listens, Unity's own menu stays away there.</summary>
        public event Action<PoseHit> RightClicked;
        private PoseHit? _rightPressed;

        public PoseHandles(PoseStage stage) => _stage = stage;

        /// <summary>The control id of a joint, or with <see cref="PoseStage.EyeTarget"/> of the eyes' target.</summary>
        private static int IdOf(PoseActor actor, int index) => kFirstId + actor.Id * kRange + (index == PoseStage.EyeTarget ? -1 : index);

        /// <summary>The handle a control id belongs to. False for the arrows and rings and for controls that aren't ours.</summary>
        private bool WhatIs(int id, out PoseHit hit)
        {
            hit = default;
            foreach (var actor in _stage.Actors)
            {
                int index = id - IdOf(actor, 0);
                if (index < -1 || index >= actor.Rig.Links.Count) continue;
                hit = new PoseHit { Actor = actor, Part = index < 0 ? PosePart.EyeTarget : PosePart.Joint, Index = index, Position = Event.current.mousePosition };
                return true;
            }
            return false;
        }

        public static bool Moves => Tools.current == Tool.Move || Tools.current == Tool.Transform;
        public static bool Turns => Tools.current == Tool.Rotate || Tools.current == Tool.Transform;

        public void OnSceneGUI(SceneView view)
        {
            var e = Event.current;
            var actor = _stage.Active;
            if (actor == null) return;
            // Clicks beside a joint pick nothing else in the scene.
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(kDefaultId);
            if (e.rawType == EventType.MouseUp) _turning = false;
            Keys(view, actor, e);

            var depth = Handles.zTest;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            _hovered = GUIUtility.hotControl == 0 && !e.alt ? HandleUtility.nearestControl : GUIUtility.hotControl;
            if (e.type == EventType.Repaint && PoseView.Skeleton) Lines(actor);
            if (e.type == EventType.Repaint) Pins(actor);
            // What is registered last is picked where two lie on each other: the other joints win from the selected one's handles.
            bool picks = Picks;
            Joints(view, actor, picks ? link => link.Index == _stage.Primary : (Predicate<Link>)null);
            EyeTarget(view, actor);
            Selected(view, actor);
            if (picks) Joints(view, actor, link => link.Index != _stage.Primary);
            Handles.zTest = depth;

            if (e.type == EventType.MouseMove && HandleUtility.nearestControl != _lastNearest)
            {
                _lastNearest = HandleUtility.nearestControl;
                view.Repaint();
            }
            RightClick(e);
            if (e.rawType == EventType.MouseUp) _stage.End();
        }

        private void RightClick(Event e)
        {
            if (RightClicked == null) return;
            if (e.type == EventType.MouseDown && e.button == 1)
                _rightPressed = !e.alt && WhatIs(HandleUtility.nearestControl, out var hit) ? hit : (PoseHit?)null;
            if (!(_rightPressed is PoseHit pressed)) return;
            // Turning the camera.
            if ((e.mousePosition - pressed.Position).sqrMagnitude > 9f) _rightPressed = null;
            else if (e.rawType == EventType.MouseUp && e.button == 1)
            {
                _rightPressed = null;
                e.Use();
                RightClicked(pressed);
            }
        }

        private int _lastNearest;

        private void Keys(SceneView view, PoseActor actor, Event e)
        {
            if (_stage.Primary == PoseStage.Nothing) return;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                _stage.ClearSelection();
                e.Use();
            }
            else if ((e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand) && e.commandName == "FrameSelected")
            {
                if (e.type == EventType.ExecuteCommand)
                {
                    var link = _stage.PrimaryLink;
                    Vector3 at = actor.ToWorld(link != null ? link.Copy.position : actor.Data.eyeTarget);
                    bool fine = link != null && (Humanoid.IsFinger(link.Bone) || Humanoid.IsEye(link.Bone) || !link.IsHuman);
                    view.Frame(new Bounds(at, Vector3.one * (fine ? 0.12f : 0.5f) * actor.Rig.Scale), false);
                }
                e.Use();
            }
        }

        // ── Drawing ──

        private static Color Faded(Color c, float alpha) => new Color(c.r, c.g, c.b, alpha);
        private static Color ColorOf(Link link) => link.IsHuman ? PoseView.ColorOf(Humanoid.SideOf(link.Bone)) : PoseView.Extra;

        /// <summary>Fingers only show where there is room for them.</summary>
        private static bool ShowsFingers(PoseActor actor, int side)
        {
            if (!PoseView.Fingers) return false;
            var limb = Humanoid.Limbs[side];
            Transform hand = actor.Rig[limb.End], lower = actor.Rig[limb.Lower];
            if (hand == null || lower == null) return false;
            return (HandleUtility.WorldToGUIPoint(actor.ToWorld(hand.position)) - HandleUtility.WorldToGUIPoint(actor.ToWorld(lower.position))).magnitude > 70f
                || (hand.position - lower.position).magnitude / HandleUtility.GetHandleSize(actor.ToWorld(hand.position)) > 0.9f;
        }

        private static void Lines(PoseActor actor)
        {
            bool left = ShowsFingers(actor, 0), right = ShowsFingers(actor, 1);
            foreach (var link in actor.Rig.Posed)
            {
                if (!link.IsHuman || link.Parent == null || !link.Parent.IsHuman || Humanoid.IsEye(link.Bone)) continue;
                bool finger = Humanoid.IsFinger(link.Bone);
                if (finger && !(Humanoid.SideOf(link.Bone) == 0 ? left : right)) continue;
                Handles.color = Faded(ColorOf(link), 0.6f);
                Handles.DrawAAPolyLine(finger ? 2f : 4f, actor.ToWorld(link.Parent.Copy.position), actor.ToWorld(link.Copy.position));
            }
            if (!PoseView.Extras) return;
            foreach (var link in actor.Rig.Extras)
            {
                if (link.Parent == null) continue;
                Handles.color = Faded(PoseView.Extra, 0.35f);
                Handles.DrawAAPolyLine(1.5f, actor.ToWorld(link.Parent.Copy.position), actor.ToWorld(link.Copy.position));
            }
        }

        /// <summary>A ring around what is pinned, and a dotted line to the pin when the limb can't reach it.</summary>
        private static void Pins(PoseActor actor)
        {
            foreach (var limb in Humanoid.Limbs)
            {
                var pin = actor.PinOf(limb.Index);
                if (!pin.on || actor.Rig[limb.End] == null) continue;
                Vector3 at = actor.ToWorld(pin.position), end = actor.ToWorld(actor.Rig[limb.End].position);
                Handles.color = PoseView.ColorOf(limb.Index & 1);
                Handles.DrawWireDisc(at, Camera.current.transform.forward, HandleUtility.GetHandleSize(at) * kEffector * 1.75f, 2f);
                if ((at - end).sqrMagnitude > 2.5e-5f) Handles.DrawDottedLine(at, end, 3f);
            }
        }

        private void Joints(SceneView view, PoseActor actor, Predicate<Link> only)
        {
            var rig = actor.Rig;
            bool moves = Moves, turns = Turns;
            for (int b = 0; b < Humanoid.BoneCount; b++)
            {
                var bone = (HumanBodyBones)b;
                var link = rig.LinkOf(bone);
                if (link == null || only != null && !only(link)) continue;
                bool finger = Humanoid.IsFinger(bone), movable = moves && actor.CanMove(bone);
                if (!movable && !turns) continue;
                if (finger && !ShowsFingers(actor, Humanoid.SideOf(bone)) && _stage.Primary != link.Index) continue;
                if (Humanoid.IsEye(bone) && actor.Data.aimEyes) continue;
                Vector3 at = actor.ToWorld(movable ? actor.HandleOf(bone) : link.Copy.position);
                bool effector = movable && !finger && (bone == HumanBodyBones.Hips || IsEnd(bone));
                Joint(view, actor, link, at, effector ? kEffector : finger || Humanoid.IsEye(bone) ? kSmall : kJoint, effector, movable);
            }
            if (!PoseView.Extras)
            {
                var selected = _stage.PrimaryLink;
                if (selected != null && !selected.IsHuman && (only == null || only(selected))) Joint(view, actor, selected, actor.ToWorld(selected.Copy.position), kSmall, false, false);
                return;
            }
            foreach (var link in rig.Extras)
                if (only == null || only(link)) Joint(view, actor, link, actor.ToWorld(link.Copy.position), kSmall * 0.8f, false, false);
        }

        private static bool IsEnd(HumanBodyBones bone)
        {
            int limb = Humanoid.LimbOf(bone);
            return limb >= 0 && bone == Humanoid.Limbs[limb].End;
        }

        /// <summary>One joint: a click selects it; with the Move tool it can be dragged right away, level with the screen.</summary>
        private void Joint(SceneView view, PoseActor actor, Link link, Vector3 at, float size, bool square, bool movable)
        {
            int id = IdOf(actor, link.Index);
            if (Picks) Pick(id, at, size);
            else if (Press(id, at, view.camera.transform.forward, true, () => _stage.Select(actor, link.Index), movable ? p => actor.Move(link.Bone, actor.ToAvatar(p)) : (Action<Vector3>)null)) return;
            if (Event.current.type != EventType.Repaint) return;

            bool selected = _stage.IsSelected(actor, link.Index), hovered = _hovered == id;
            Color color = selected ? Color.white : ColorOf(link);
            float radius = HandleUtility.GetHandleSize(at) * size * (hovered ? 1.3f : 1f);
            Dot(view, at, radius, color, square);
            if (hovered && GUIUtility.hotControl == 0) Handles.Label(at + view.camera.transform.right * radius * 1.8f + view.camera.transform.up * radius, link.Label, Styles.Name);
        }

        private static void Dot(SceneView view, Vector3 at, float radius, Color color, bool square)
        {
            Transform camera = view.camera.transform;
            if (square)
            {
                Vector3 x = camera.right * radius * 0.85f, y = camera.up * radius * 0.85f;
                Handles.color = Color.white;
                Handles.DrawSolidRectangleWithOutline(new[] { at - x - y, at + x - y, at + x + y, at - x + y }, Faded(color, 0.85f), new Color(0f, 0f, 0f, 0.7f));
                return;
            }
            Handles.color = new Color(0f, 0f, 0f, 0.55f);
            Handles.DrawSolidDisc(at, camera.forward, radius * 1.22f);
            Handles.color = Faded(color, 0.95f);
            Handles.DrawSolidDisc(at, camera.forward, radius);
        }

        // ── The mouse on a handle ──

        /// <summary>The events on which Unity looks for the handle nearest the mouse.</summary>
        private static bool Picks => Event.current.type == EventType.Layout || Event.current.type == EventType.MouseMove;

        private static void Pick(int id, Vector3 at, float size) =>
            HandleUtility.AddControl(id, HandleUtility.DistanceToCircle(at, HandleUtility.GetHandleSize(at) * size * 1.2f));

        /// <summary>
        /// Press, drag and release on a handle. What it moves goes with the mouse along an axis, or on the plane with that
        /// normal. Returns whether the event was used.
        /// </summary>
        private bool Press(int id, Vector3 at, Vector3 axis, bool plane, Action click, Action<Vector3> drag)
        {
            var e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (HandleUtility.nearestControl != id || e.button != 0 || e.alt || GUIUtility.hotControl != 0) return false;
                    GUIUtility.hotControl = id;
                    _dragging = false;
                    _pressed = e.mousePosition;
                    _from = at;
                    if (!(plane ? OnPlane(at, axis, out _grabbed) : OnAxis(at, axis, out _grabbed))) _grabbed = at;
                    click?.Invoke();
                    e.Use();
                    return true;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) return false;
                    _dragging |= (e.mousePosition - _pressed).sqrMagnitude > 9f;
                    if (_dragging && drag != null && (plane ? OnPlane(_from, axis, out var now) : OnAxis(_from, axis, out now))) drag(_from + now - _grabbed);
                    e.Use();
                    return true;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) return false;
                    GUIUtility.hotControl = 0;
                    e.Use();
                    return true;
            }
            return false;
        }

        /// <summary>The mouse on a plane through a point.</summary>
        private static bool OnPlane(Vector3 through, Vector3 normal, out Vector3 point)
        {
            var ray = HandleUtility.GUIPointToWorldRay(Event.current.mousePosition);
            bool hit = new Plane(normal, through).Raycast(ray, out float far);
            point = ray.GetPoint(far);
            return hit;
        }

        /// <summary>The point of an axis nearest the mouse.</summary>
        private static bool OnAxis(Vector3 through, Vector3 axis, out Vector3 point)
        {
            var ray = HandleUtility.GUIPointToWorldRay(Event.current.mousePosition);
            Vector3 to = through - ray.origin;
            float slant = Vector3.Dot(axis, ray.direction), square = 1f - slant * slant;
            point = through;
            if (square < 1e-4f) return false;
            float along = (slant * Vector3.Dot(to, ray.direction) - Vector3.Dot(to, axis)) / square;
            point = through + axis * along;
            // Past the axis' vanishing point the nearest one lies behind the camera.
            return Vector3.Dot(to, ray.direction) + slant * along > 0f;
        }

        // ── The Move handle ──

        /// <summary>
        /// Three arrows and three planes to drag a point by. <paramref name="ringed"/>: with the rotation rings around the same
        /// point, the arrows stand outside them; Unity takes a ring for nearer than it is, so over one another the ring wins.
        /// </summary>
        private void MoveHandle(SceneView view, Vector3 at, Quaternion turn, bool ringed, Action<Vector3> drag)
        {
            Transform camera = view.camera.transform;
            Vector3 look = view.camera.orthographic ? camera.forward : (at - camera.position).normalized;
            Vector3 x = turn * Vector3.right, y = turn * Vector3.up, z = turn * Vector3.forward;
            Flat(kMoveId + 3, at, x, y, z, look, Handles.xAxisColor, drag);
            Flat(kMoveId + 4, at, y, z, x, look, Handles.yAxisColor, drag);
            Flat(kMoveId + 5, at, z, x, y, look, Handles.zAxisColor, drag);
            Arrow(kMoveId, at, x, look, ringed, Handles.xAxisColor, drag);
            Arrow(kMoveId + 1, at, y, look, ringed, Handles.yAxisColor, drag);
            Arrow(kMoveId + 2, at, z, look, ringed, Handles.zAxisColor, drag);
        }

        private void Arrow(int id, Vector3 at, Vector3 axis, Vector3 look, bool ringed, Color color, Action<Vector3> drag)
        {
            // Seen end on, there is no telling how far along it the mouse is.
            if (Mathf.Abs(Vector3.Dot(axis, look)) > 0.97f && GUIUtility.hotControl != id) return;
            float size = HandleUtility.GetHandleSize(at);
            Vector3 from = at + axis * size * (ringed ? 1.2f : 0.17f), neck = at + axis * size * (ringed ? 1.45f : 0.95f);
            if (Picks)
            {
                float far = Mathf.Min(HandleUtility.DistanceToLine(from, neck), HandleUtility.DistanceToCircle(neck + axis * size * 0.08f, size * 0.09f));
                HandleUtility.AddControl(id, Mathf.Max(0f, far - 3f));
                return;
            }
            if (Press(id, at, axis, false, null, drag) || Event.current.type != EventType.Repaint) return;
            bool hovered = _hovered == id;
            Handles.color = Tint(id, color);
            Handles.DrawAAPolyLine(hovered ? 6f : 4f, from, neck);
            Handles.ConeHandleCap(0, neck + axis * size * 0.08f, Quaternion.LookRotation(axis), size * (hovered ? 0.25f : 0.2f), EventType.Repaint);
        }

        private void Flat(int id, Vector3 at, Vector3 normal, Vector3 u, Vector3 v, Vector3 look, Color color, Action<Vector3> drag)
        {
            if (Mathf.Abs(Vector3.Dot(normal, look)) < 0.15f && GUIUtility.hotControl != id) return;
            float size = HandleUtility.GetHandleSize(at), half = size * 0.1f;
            // In the corner that faces the camera.
            if (Vector3.Dot(u, look) > 0f) u = -u;
            if (Vector3.Dot(v, look) > 0f) v = -v;
            Vector3 middle = at + (u + v) * size * 0.3f;
            if (Picks)
            {
                HandleUtility.AddControl(id, HandleUtility.DistanceToRectangle(middle, Quaternion.LookRotation(normal, v), half));
                return;
            }
            if (Press(id, at, normal, true, null, drag) || Event.current.type != EventType.Repaint) return;
            color = Tint(id, color);
            u *= half;
            v *= half;
            Handles.color = Color.white;
            Handles.DrawSolidRectangleWithOutline(new[] { middle - u - v, middle + u - v, middle + u + v, middle - u + v }, Faded(color, color.a * (_hovered == id ? 0.5f : 0.2f)), color);
        }

        /// <summary>Lit under the mouse and while dragged, when the others step back.</summary>
        private Color Tint(int id, Color color)
        {
            int hot = GUIUtility.hotControl;
            if (hot == id) return Handles.selectedColor;
            if (hot >= kMoveId && hot < kMoveId + 6) return Faded(color, 0.3f);
            return _hovered == id ? Handles.preselectionColor : color;
        }

        private void EyeTarget(SceneView view, PoseActor actor)
        {
            if (!(actor.EyePoint is Vector3 point)) return;
            Vector3 at = actor.ToWorld(point);
            int id = IdOf(actor, PoseStage.EyeTarget);
            bool selected = _stage.IsSelected(actor, PoseStage.EyeTarget);
            if (Event.current.type == EventType.Repaint)
            {
                for (int side = 0; side < 2; side++)
                {
                    var eye = actor.Rig[side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye];
                    if (eye == null) continue;
                    Handles.color = Faded(PoseView.ColorOf(side), 0.6f);
                    Handles.DrawDottedLine(actor.ToWorld(eye.position), at, 4f);
                }
            }
            if (Picks) Pick(id, at, kEffector);
            else if (Press(id, at, view.camera.transform.forward, true, () => _stage.Select(actor, PoseStage.EyeTarget), p => actor.MoveEyeTarget(actor.ToAvatar(p)))) return;
            if (Event.current.type == EventType.Repaint)
            {
                float radius = HandleUtility.GetHandleSize(at) * kEffector * (_hovered == id ? 1.2f : 1f);
                Dot(view, at, radius * 0.5f, selected ? Color.white : PoseView.ColorOf(-1), false);
                Handles.color = selected ? Color.white : PoseView.ColorOf(-1);
                Handles.DrawWireDisc(at, view.camera.transform.forward, radius * 1.2f, 2f);
            }
            if (selected) MoveHandle(view, at, AxesOf(actor), false, p => actor.MoveEyeTarget(actor.ToAvatar(p)));
        }

        /// <summary>The Move handle's axes: the world's, or with Local the avatar's.</summary>
        private static Quaternion AxesOf(PoseActor actor) => Tools.pivotRotation == PivotRotation.Global ? Quaternion.identity : actor.ToWorld(Quaternion.identity);

        // ── The selected joint's handles ──

        private void Selected(SceneView view, PoseActor actor)
        {
            var link = _stage.PrimaryLink;
            if (link == null || link.IsHuman && Humanoid.IsEye(link.Bone) && actor.Data.aimEyes) return;
            bool movable = Moves && link.IsHuman && actor.CanMove(link.Bone);
            if (movable) MoveHandle(view, actor.ToWorld(actor.HandleOf(link.Bone)), AxesOf(actor), Turns, p => actor.Move(link.Bone, actor.ToAvatar(p)));
            // Bones the Move tool has no use for still turn.
            if (Turns || !movable) Turn(view, actor, link);
        }

        private void Turn(SceneView view, PoseActor actor, Link link)
        {
            Vector3 at = actor.ToWorld(link.Copy.position);
            var frame = link.IsHuman ? actor.Rig.Frame(link.Bone) : null;
            bool global = Tools.pivotRotation == PivotRotation.Global;
            int free = link.IsHuman ? FreeAxes(link.Bone) : 7;
            if (!_turning) _handle = global && free == 7 ? Quaternion.identity : actor.ToWorld(frame ?? link.Copy.rotation);

            EditorGUI.BeginChangeCheck();
            var turned = _handle;
            float size = HandleUtility.GetHandleSize(at);
            bool whole = free == 7 || frame == null;
            if (whole)
            {
                // As Handles.RotationHandle: a ball inside the rings, and a ring around them that faces the camera.
                free = 7;
                Handles.color = new Color(0f, 0f, 0f, 0.3f);
                turned = Handles.FreeRotateHandle(kTurnId + 4, turned, at, size);
            }
            // Only the rings the joint can turn on.
            float snap = whole ? EditorSnapSettings.rotate : 0f;
            if ((free & 1) != 0) turned = Ring(kTurnId, turned, at, Vector3.right, size * (whole ? 1f : 0.85f), Handles.xAxisColor, snap);
            if ((free & 2) != 0) turned = Ring(kTurnId + 1, turned, at, Vector3.up, size, Handles.yAxisColor, snap);
            if ((free & 4) != 0) turned = Ring(kTurnId + 2, turned, at, Vector3.forward, size, Handles.zAxisColor, snap);
            if (whole)
            {
                Handles.color = Handles.centerColor;
                turned = Handles.Disc(kTurnId + 3, turned, at, view.camera.transform.forward, size * 1.1f, false, 0f);
            }
            if (!EditorGUI.EndChangeCheck()) return;
            if (!_turning)
            {
                _turning = true;
                _handleFrom = _handle;
                _boneFrom = actor.ToWorld(link.Copy.rotation);
            }
            _handle = turned;
            actor.Rotate(link, actor.ToAvatar(turned * Quaternion.Inverse(_handleFrom) * _boneFrom));
        }

        private static Quaternion Ring(int id, Quaternion rotation, Vector3 at, Vector3 axis, float size, Color color, float snap)
        {
            Handles.color = color;
            return Handles.Disc(id, rotation, at, rotation * axis, size, true, snap);
        }

        /// <summary>The axes of Mecanim's bone frame a joint turns on: 1 X (twist), 2 Y, 4 Z.</summary>
        private static int FreeAxes(HumanBodyBones bone)
        {
            // The hips turn freely, and a hand's or foot's roll goes into the bone above it.
            if (bone == HumanBodyBones.Hips || IsEnd(bone)) return 7;
            int axes = 0;
            for (int dof = 0; dof < 3; dof++)
                if (HumanTrait.MuscleFromBone((int)bone, dof) >= 0) axes |= 1 << dof;
            return axes;
        }

        private static class Styles
        {
            public static readonly GUIStyle Name = new GUIStyle(EditorStyles.whiteMiniLabel) { fontSize = 11, fontStyle = FontStyle.Bold };
        }
    }
}
