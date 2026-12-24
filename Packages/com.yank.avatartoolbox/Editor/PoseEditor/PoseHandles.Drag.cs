using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace YanK.PoseEditor
{
    // What the mouse does with a handle. One thing is held at a time; every edit is told the whole way since the press.
    internal sealed partial class PoseHandles
    {
        /// <summary>What is held, from the press until the button comes up.</summary>
        private struct Held
        {
            public Grip Grip;
            public int Id, Index;
            /// <summary>Whose handle; the actor itself may be gone by the next event.</summary>
            public int Actor;
            /// <summary>The joint it belongs to, or −1.</summary>
            public int Link;
            /// <summary>Pressed on nothing, but with a strand lit: the joint of it a click selects, or −1.</summary>
            public int Beside;
            /// <summary>The mouse has gone far enough to mean it.</summary>
            public bool Moving;
            /// <summary>The click has had its effect at the press.</summary>
            public bool Done;
            /// <summary>What the tool did at the press: a drag goes on with it, also when the tool is changed meanwhile.</summary>
            public bool Moves, Turns;
            /// <summary>Unity was in front when it was pressed.</summary>
            public bool Front;
            public Vector2 Pressed, Last;
            /// <summary>In the scene: where the handle stood, and the axes of its arrows.</summary>
            public Vector3 From;
            public Quaternion Axes;
            /// <summary>The line or plane it goes along, the last place of the mouse on it, and how far it has gone.</summary>
            public Vector3 Way, Last3, Gone;
            public TurnDrag Turn;
            public SwivelDrag Swivel;
            public float Angle, LastAngle, StartAngle;
            /// <summary>How far the diamond of an elbow's or knee's direction stood from it (<see cref="DiamondFar"/>); it stays there.</summary>
            public float Far;
            public Quaternion Roll;
            /// <summary>The point asked for, to show when the joint didn't get there.</summary>
            public Vector3? Asked;
        }
        private Held _held;

        /// <summary>The mouse holds a handle and has moved it.</summary>
        public bool IsDragging => _held.Grip != Grip.None && _held.Moving;

        /// <summary>The mouse holds a handle, or draws a box.</summary>
        public bool IsHeld => _held.Grip != Grip.None;

        /// <summary>Lets go of what can't be held any more: another control has the mouse, or the button came up where Unity didn't see it.</summary>
        private void Watch(Event e)
        {
            if (_held.Grip == Grip.None)
            {
                // Left over from before the handles were made anew.
                if (GUIUtility.hotControl != 0 && e.rawType == EventType.MouseUp && WhatIs(GUIUtility.hotControl, out _, out _) != Grip.None) GUIUtility.hotControl = 0;
                return;
            }
            // Without a button the mouse moves, it doesn't drag.
            if (GUIUtility.hotControl != _held.Id || e.type == EventType.MouseMove || e.rawType == EventType.MouseDown || _held.Front && !InternalEditorUtility.isApplicationActive) LetGo();
        }

        private void LetGo()
        {
            if (GUIUtility.hotControl == _held.Id) GUIUtility.hotControl = 0;
            _held = default;
            _stage.End();
            SceneView.RepaintAll();
        }

        private void Mouse(SceneView view, Event e)
        {
            if (_held.Grip == Grip.None)
            {
                if (e.type != EventType.MouseDown || e.button != 0 || e.alt || GUIUtility.hotControl != 0) return;
                if (PicksClothes) PressClothes(e);
                else if (Picks) Press(view, e);
                return;
            }
            switch (e.GetTypeForControl(_held.Id))
            {
                case EventType.MouseDrag:
                    Drag(view, e);
                    e.Use();
                    break;
                case EventType.MouseUp:
                    if (e.button != 0) break;
                    if (!_held.Moving) Click(e);
                    else if (IsBoxing) TakeBox(view, e);
                    LetGo();
                    e.Use();
                    break;
            }
        }

        // ── Press ──

        private void Press(SceneView view, Event e)
        {
            int id = HandleUtility.nearestControl;
            var grip = WhatIs(id, out var actor, out int index);
            if (grip == Grip.None || grip != Grip.Empty && actor == null) return;
            Measure(view, e);
            int again = e.clickCount == 2 && HowOf(e) == Picking.Only && grip != Grip.Joint ? _strandPressed : -1;
            if (again >= 0) grip = WhatIs(id = kDefaultId, out actor, out index);
            int beside = grip != Grip.Empty ? -1 : again >= 0 ? again : _litNode?.Link.Index ?? -1;
            _strandPressed = grip == Grip.Joint && actor == _stage.Active && !actor.Rig.Links[index].IsHuman ? index : beside;
            _held = new Held
            {
                Grip = grip, Id = id, Index = index, Actor = actor != null ? actor.Id : -1, Link = -1, Beside = beside, Pressed = e.mousePosition, Last = e.mousePosition,
                Front = InternalEditorUtility.isApplicationActive, Turns = Turns || Tools.current == Tool.Move, Roll = Quaternion.identity, Axes = Quaternion.identity,
            };
            GUIUtility.hotControl = id;
            e.Use();
            if (grip == Grip.Empty)
            {
                if (again < 0) return;
                _stage.SelectChain(actor, again);
                _held.Done = true;
                return;
            }

            var figure = FigureOf(actor);
            var ray = _camera.RayAt(e.mousePosition);
            switch (grip)
            {
                case Grip.Joint:
                    Pick(actor, index, e);
                    Take(figure.NodeOf(index), ray);
                    break;
                case Grip.Pin:
                    // The pin of a hand stands for the hand; a drag moves both.
                    var end = figure.Limbs[index];
                    Pick(actor, end.Link.Index, e);
                    Take(end, ray);
                    _held.From = figure.ToWorld(actor.PinOf(index).position);
                    Grab(ray, _camera.Forward);
                    break;
                case Grip.EyeTarget:
                    _stage.Select(actor, PoseStage.EyeTarget);
                    _held.Done = true;
                    _held.From = actor.ToWorld(actor.EyePoint ?? Vector3.zero);
                    Grab(ray, _camera.Forward);
                    break;
                case Grip.Marker:
                    _stage.Activate(actor);
                    _held.Done = true;
                    break;
                case Grip.Pointer:
                    if (!figure.PointerOf(actor, index, _version, out var pointer))
                    {
                        _held.Grip = Grip.Empty;
                        break;
                    }
                    if (e.clickCount == 2)
                    {
                        actor.PointTo(index, PointWay.Start);
                        _held.Grip = Grip.Empty;
                        break;
                    }
                    _held.StartAngle = pointer.Angle;
                    _held.Far = DiamondFar(actor, figure, index, pointer);
                    Vector3 upper = actor.Rig[Humanoid.Limbs[index].Upper].position, middle = upper + pointer.Axis * Vector3.Dot(pointer.Joint - upper, pointer.Axis);
                    _held.Swivel.Begin(ToAvatar(actor, ray), e.mousePosition, middle, pointer.Axis, LookIn(actor, middle), pointer.Joint - middle + pointer.Out * _held.Far,
                        _camera.PixelAt(figure.ToWorld(middle)) / figure.Unit);
                    break;
                case Grip.Body:
                    _held.From = figure.ToWorld(actor.BodyPoint);
                    _held.Axes = actor.ToWorld(Quaternion.identity);
                    Grab(ray, _held.Axes * Vector3.up);
                    break;
                case Grip.BodyUp:
                    _held.From = figure.ToWorld(actor.BodyPoint);
                    _held.Axes = actor.ToWorld(Quaternion.identity);
                    Grab(ray, _held.Axes * Vector3.up);
                    break;
                case Grip.BodyTurn:
                    _held.From = figure.ToWorld(actor.BodyPoint);
                    Wind(ray, actor.ToWorld(Quaternion.identity) * Vector3.up, BodyRadius(figure, _held.From));
                    break;
                case Grip.All:
                case Grip.AllTurn:
                case Grip.AllUp:
                    PressAll(ray);
                    break;
                default:
                    PressTool(actor, figure, grip, index, ray);
                    break;
            }
        }

        /// <summary>An arrow, a plane, a ring or the ball of what is selected.</summary>
        private void PressTool(PoseActor actor, PoseFigure figure, Grip grip, int index, Ray ray)
        {
            var node = Primary(actor, figure);
            if (node == null && _stage.Primary != PoseStage.EyeTarget)
            {
                _held.Grip = Grip.Empty;
                return;
            }
            bool turns = grip == Grip.Ring || grip == Grip.Ball;
            _held.Done = true;
            if (node != null) _held.Link = node.Link.Index;
            _held.Moves = node != null && !turns;
            _held.From = node == null ? actor.ToWorld(actor.EyePoint ?? Vector3.zero) : turns ? node.At : node.Handle;
            if (grip == Grip.Ball) return;
            if (grip == Grip.Ring)
            {
                Wind(ray, RingAxis(actor, node, index), RingSize(node, index, HandleSize(node.At)));
                return;
            }
            _held.Axes = MoveAxes(actor, node);
            Grab(ray, _held.Axes * AxisOf(index));
        }

        private static Vector3 AxisOf(int index) => index == 0 ? Vector3.right : index == 1 ? Vector3.up : Vector3.forward;

        /// <summary>A joint to be dragged itself: level with the screen, or around itself when it only turns.</summary>
        private void Take(PoseNode node, Ray ray)
        {
            _held.Link = node.Link.Index;
            _held.Moves = Moves && node.Movable;
            _held.From = node.Handle;
            Grab(ray, _camera.Forward);
        }

        private void Grab(Ray ray, Vector3 way)
        {
            _held.Way = way;
            if (!Find(ray, out _held.Last3)) _held.Last3 = _held.From;
        }

        private void Wind(Ray ray, Vector3 axis, float radius)
        {
            _held.Way = axis;
            Vector3 look = _camera.Orthographic ? _camera.Forward : _held.From - _camera.Position;
            _held.Turn.Begin(ray, _held.From, axis, look, _camera.Orthographic, -look, radius);
            _held.LastAngle = _held.Turn.AngleOf(ray);
        }

        /// <summary>The place of the mouse on what the held handle goes along.</summary>
        private bool Find(Ray ray, out Vector3 point)
        {
            bool line = _held.Grip == Grip.Arrow || _held.Grip == Grip.BodyUp || _held.Grip == Grip.AllUp;
            return line ? HandleMath.OnAxis(ray, _held.From, _held.Way, out point) : HandleMath.Along(ray, _held.From, _held.Way, _camera.LookAt(_held.From), out point);
        }

        private static Ray ToAvatar(PoseActor actor, Ray ray)
        {
            Vector3 from = actor.ToAvatar(ray.origin);
            return new Ray(from, actor.ToAvatar(ray.origin + ray.direction) - from);
        }

        /// <summary>From the camera to a point, both in the avatar's space.</summary>
        private Vector3 LookIn(PoseActor actor, Vector3 point) => point - actor.ToAvatar(_camera.Orthographic ? actor.ToWorld(point) - _camera.Forward : _camera.Position);

        // ── Selecting ──

        /// <summary>
        /// A press on a joint: the plain one selects at once, so it can be dragged right away. With Ctrl or Shift, or on one of
        /// several selected, what is meant shows only when the button comes up: a click picks, a drag snaps or goes slowly.
        /// </summary>
        private void Pick(PoseActor actor, int link, Event e)
        {
            bool keys = e.shift || EditorGUI.actionKey;
            if (e.clickCount == 2 && !keys)
            {
                _stage.SelectChain(actor, link);
                _held.Done = true;
            }
            else if (actor != _stage.Active || !keys && !_stage.IsSelected(actor, link))
            {
                _stage.Select(actor, link);
                _held.Done = true;
            }
        }

        /// <summary>
        /// The button came up where it went down: with a strand lit there it is that one's joint. Beside everything it selects nothing;
        /// with Shift or Ctrl, which only change what is selected, all stays.
        /// </summary>
        private void Click(Event e)
        {
            if (_held.Done) return;
            if (_stage.Find(_held.Actor) is PoseActor actor && LinkHeld(actor) >= 0) _stage.Select(actor, LinkHeld(actor), HowOf(e));
            else if (_held.Grip == Grip.Empty && _held.Id == kDefaultId && HowOf(e) == Picking.Only) _stage.ClearSelection();
        }

        /// <summary>The link of the joint held, also by its pin, or beside its strand; or −1.</summary>
        private int LinkHeld(PoseActor actor) => _held.Grip == Grip.Empty ? _held.Beside
            : _held.Grip == Grip.Joint ? _held.Index : _held.Grip == Grip.Pin ? actor.Rig.LinkOf(Humanoid.Limbs[_held.Index].End)?.Index ?? -1 : -1;

        // ── Drag ──

        private void Drag(SceneView view, Event e)
        {
            if (DragBox(view, e) || _held.Grip == Grip.Empty || _held.Grip == Grip.Marker) return;
            if (!(_stage.Find(_held.Actor) is PoseActor actor))
            {
                _held.Grip = Grip.Empty;
                return;
            }
            if (!_held.Moving)
            {
                if ((e.mousePosition - _held.Pressed).sqrMagnitude <= 9f) return;
                _held.Moving = true;
                int link = LinkHeld(actor);
                // Dragged, it becomes the one whose handles show; the others selected with it stay so.
                if (!_held.Done && link >= 0) _stage.Select(actor, link, _stage.IsSelected(actor, link) ? Picking.Add : Picking.Only);
            }
            Measure(view, e);
            float speed = e.shift ? PoseView.Slow : 1f;
            bool snap = EditorGUI.actionKey;
            var ray = _camera.RayAt(e.mousePosition);
            switch (_held.Grip)
            {
                case Grip.Pointer:
                    _held.Angle += _held.Swivel.By(ToAvatar(actor, ray), e.mousePosition) * speed;
                    break;
                case Grip.Ring:
                case Grip.BodyTurn:
                case Grip.AllTurn:
                    Wind(ray, speed);
                    break;
                default:
                    if (Find(ray, out var point))
                    {
                        _held.Gone += (point - _held.Last3) * speed;
                        _held.Last3 = point;
                    }
                    // Seen from the ball's middle, with the radius it is drawn with.
                    _held.Roll = HandleMath.Roll((e.mousePosition - _held.Last) * speed, _camera.Right, _camera.Up, 80f * PoseView.HandleSize) * _held.Roll;
                    break;
            }
            _held.Last = e.mousePosition;
            Apply(actor, snap);
        }

        private void Wind(Ray ray, float speed)
        {
            float angle = _held.Turn.AngleOf(ray);
            _held.Angle += Mathf.DeltaAngle(_held.LastAngle, angle) * speed;
            _held.LastAngle = angle;
        }

        /// <summary>Tells the character where the held handle is now.</summary>
        private void Apply(PoseActor actor, bool snap)
        {
            float angle = HandleMath.Snap(_held.Angle, snap ? EditorSnapSettings.rotate : 0f);
            Vector3 gone = _held.Gone;
            if (snap) gone = HandleMath.Snap(gone, PoseView.MoveStep, _held.Axes * Vector3.right, _held.Axes * Vector3.up, _held.Axes * Vector3.forward);
            Vector3 to = _held.From + gone;
            switch (_held.Grip)
            {
                case Grip.Joint:
                case Grip.Pin:
                case Grip.Arrow:
                case Grip.Plane:
                    if (_held.Link < 0) goto case Grip.EyeTarget;
                    if (_held.Moves)
                    {
                        _held.Asked = to;
                        actor.Move(actor.Rig.Links[_held.Link], actor.ToAvatar(to));
                    }
                    else if (_held.Turns) goto case Grip.Ball;
                    break;
                case Grip.Ball:
                    _stage.TurnSelected(InAvatar(actor, _held.Roll));
                    break;
                case Grip.Ring:
                    _stage.TurnSelected(InAvatar(actor, HandleMath.Turn(_held.Way, angle)));
                    break;
                case Grip.Pointer:
                    actor.SetPointing(_held.Index, _held.StartAngle + angle);
                    break;
                case Grip.EyeTarget:
                    if (actor.CanMoveEyePoint) actor.MoveEyeTarget(actor.ToAvatar(to));
                    break;
                case Grip.Body:
                case Grip.BodyUp:
                    actor.MoveBody(actor.ToAvatar(to), Quaternion.identity);
                    break;
                case Grip.BodyTurn:
                    actor.MoveBody(actor.ToAvatar(_held.From), InAvatar(actor, HandleMath.Turn(_held.Way, angle)));
                    break;
                case Grip.All:
                case Grip.AllUp:
                    _stage.MoveTogether(to, Quaternion.identity);
                    break;
                case Grip.AllTurn:
                    _stage.MoveTogether(_held.From, HandleMath.Turn(_held.Way, angle));
                    break;
            }
        }

        /// <summary>A turn in the scene as the same turn in the avatar's space.</summary>
        private static Quaternion InAvatar(PoseActor actor, Quaternion turn) => actor.ToAvatar(turn * actor.ToWorld(Quaternion.identity));

        /// <summary>Esc: all as before the drag. The mouse stays ours until the button comes up, so the rest of the drag does nothing.</summary>
        private void Cancel()
        {
            var camera = Camera.current;
            _stage.Cancel();
            // Taking a step back makes Unity 6000.7 forget its camera, which the Scene view asks for after this.
            if (Camera.current == null && camera != null) Camera.SetupCurrent(camera);
            _held.Grip = Grip.Empty;
            _held.Done = true;
            _held.Asked = null;
        }
    }
}
