using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The kinds of handles a character has. Pointer: an elbow's or knee's direction; Body: the one for the whole body.</summary>
    internal enum PosePart { Joint, EyeTarget, Pin, Pointer, Body }

    /// <summary>The window's page, for <see cref="PoseHandles.Page"/>. All: no page in particular.</summary>
    internal enum PosePage { All, Body, Hands, Face }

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
    /// The skeletons in the Scene view. The Move tool drags joints (IK), the Rotate tool turns them (FK), the Transform tool
    /// does both. One for the whole stage: the active character has all its handles, the others the seven main ones.
    /// This part says what there is and what lies under the mouse; .Drag.cs is what the mouse then does, .Draw.cs how it looks.
    /// </summary>
    internal sealed partial class PoseHandles
    {
        /// <summary>
        /// The control ids: fixed, so a drag goes on while other joints come and go. Not from GetControlID, which goes by the
        /// order of the calls: other handles in the view shifted it between Layout and the click, and the handles were dead.
        /// Every character has its own range for its joints and its eyes' target; the arrows and rings are there only once.
        /// </summary>
        private const int kFirstId = 0x504D4C00, kRange = 0x4000, kDefaultId = kFirstId - 2, kTurnId = kFirstId - 10, kMoveId = kFirstId - 16;
        /// <summary>The handle for all characters.</summary>
        private const int kAll = kFirstId - 32, kAllTurn = kAll + 1, kAllUp = kAll + 2;
        /// <summary>In a character's range, above its joints.</summary>
        private const int kPin = 0x3000, kPointer = 0x3010, kBody = 0x3020, kBodyTurn = 0x3021, kBodyUp = 0x3022, kMarker = 0x3030;

        /// <summary>Pixels.</summary>
        private const float kJoint = 4.6f, kSmall = 2.8f, kEffector = 6.6f, kPinHalf = 11f, kDiamond = 7f;

        private enum Grip { None, Empty, Box, Joint, EyeTarget, Pin, Pointer, Body, BodyTurn, BodyUp, All, AllTurn, AllUp, Marker, Arrow, Plane, Ring, Ball }

        private readonly PoseStage _stage;
        private readonly List<PoseFigure> _figures = new List<PoseFigure>();
        private GizmoCamera _camera;
        private Vector2 _mouse;
        private int _hovered, _lastNearest, _version = 1;
        /// <summary>The arm or leg the mouse is near, or −1.</summary>
        private int _limb = -1;
        /// <summary>Pixels: so near.</summary>
        private const float kLimbNear = 14f;

        /// <summary>The page the window shows: with <see cref="PoseView.OnlyPage"/> only its part of the body has handles.</summary>
        public PosePage Page
        {
            get => _page;
            set
            {
                if (_page == value) return;
                _page = value;
                SceneView.RepaintAll();
            }
        }
        private PosePage _page;

        /// <summary>
        /// A right click on a handle that didn't turn the camera. While someone listens, Unity's own menu stays away there.
        /// Raised on mouse up within the Scene view's GUI; a listener may open a menu, but not leave by GUIUtility.ExitGUI.
        /// </summary>
        public event Action<PoseHit> RightClicked;

        public PoseHandles(PoseStage stage)
        {
            _stage = stage;
            _stage.Changed += () => _version++;
        }

        public static bool Moves => Tools.current == Tool.Move || Tools.current == Tool.Transform;
        public static bool Turns => Tools.current == Tool.Rotate || Tools.current == Tool.Transform;

        /// <summary>The joints can be clicked: with the hand, or a tool of someone else, the mouse belongs to that.</summary>
        private static bool Picks => Tools.current != Tool.View && Tools.current != Tool.None && Tools.current != Tool.Custom;

        /// <summary>The control id of a joint, of one of the other handles, or with <see cref="PoseStage.EyeTarget"/> of the eyes' target.</summary>
        private static int IdOf(PoseActor actor, int index) => kFirstId + actor.Id * kRange + (index == PoseStage.EyeTarget ? -1 : index);

        /// <summary>The handle a control id belongs to. <paramref name="index"/>: the link, the limb, or which arrow or ring.</summary>
        private Grip WhatIs(int id, out PoseActor actor, out int index)
        {
            actor = _stage.Active;
            index = -1;
            if (id == kDefaultId) return Grip.Empty;
            if (id >= kMoveId && id < kMoveId + 6)
            {
                index = (id - kMoveId) % 3;
                return id < kMoveId + 3 ? Grip.Arrow : Grip.Plane;
            }
            if (id >= kTurnId && id < kTurnId + 5)
            {
                index = id - kTurnId;
                return index < 4 ? Grip.Ring : Grip.Ball;
            }
            if (id >= kAll && id < kAll + 3) return id == kAll ? Grip.All : id == kAllTurn ? Grip.AllTurn : Grip.AllUp;
            // Every range begins one before its joints, with the eyes' target.
            int place = id - kFirstId + 1;
            if (place < 0 || place / kRange > 0xFFFF) return Grip.None;
            actor = _stage.Find(place / kRange);
            index = place % kRange - 1;
            if (actor == null) return Grip.None;
            if (index < 0) return Grip.EyeTarget;
            if (index < kPin) return index < actor.Rig.Links.Count ? Grip.Joint : Grip.None;
            int part = index;
            if (part < kPin + 4)
            {
                index -= kPin;
                return Grip.Pin;
            }
            if (part >= kPointer && part < kPointer + 4)
            {
                index -= kPointer;
                return Grip.Pointer;
            }
            index = -1;
            return part == kBody ? Grip.Body : part == kBodyTurn ? Grip.BodyTurn : part == kBodyUp ? Grip.BodyUp : part == kMarker ? Grip.Marker : Grip.None;
        }

        // ── Events ──

        public void OnSceneGUI(SceneView view)
        {
            var e = Event.current;
            Watch(e);
            var active = _stage.Active;
            if (active == null) return;
            int limb = _limb;
            var lit = _litNode;
            switch (e.type)
            {
                case EventType.Layout:
                case EventType.MouseMove:
                    if (e.type == EventType.Layout && GUIUtility.hotControl == 0) active.Rig.RefreshGroups();
                    Measure(view, e);
                    _limb = FindLimb(e, active);
                    if (Picks)
                    {
                        // Clicks beside a joint pick nothing else in the scene.
                        if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(kDefaultId);
                        if (!e.alt) Register();
                        SettleStrand(active, e);
                    }
                    break;
                case EventType.Repaint:
                    Measure(view, e);
                    _hovered = GUIUtility.hotControl != 0 ? GUIUtility.hotControl : Picks && !e.alt && !PicksClothes ? HandleUtility.nearestControl : 0;
                    if (IsBoxing) FindBoxed(HowOf(e));
                    if (PicksClothes) EditorGUIUtility.AddCursorRect(new Rect(Vector2.zero, view.position.size), MouseCursor.Link);
                    Draw();
                    break;
                case EventType.KeyDown:
                case EventType.ValidateCommand:
                case EventType.ExecuteCommand:
                    Keys(view, active, e);
                    break;
                case EventType.MouseLeaveWindow:
                    // What was lit under it isn't any more.
                    if (_limb >= 0 || _lit != null) view.Repaint();
                    break;
            }
            Mouse(view, e);
            if (e.type == EventType.MouseMove && (HandleUtility.nearestControl != _lastNearest || limb != _limb || lit != _litNode || PoseView.NearMouse > 0f))
            {
                _lastNearest = HandleUtility.nearestControl;
                view.Repaint();
            }
            RightClick(view, e);
        }

        private void Keys(SceneView view, PoseActor actor, Event e)
        {
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode != KeyCode.Escape) return;
                _held.Beside = -1;
                if (_held.Grip != Grip.None && _held.Grip != Grip.Empty) Cancel();
                else if (_stage.Primary != PoseStage.Nothing) _stage.ClearSelection();
                else return;
                e.Use();
                return;
            }
            if (e.commandName != "FrameSelected" || _stage.Primary == PoseStage.Nothing) return;
            if (e.type == EventType.ExecuteCommand)
            {
                var link = _stage.PrimaryLink;
                Vector3 at = actor.ToWorld(link != null ? link.Copy.position : actor.EyePoint ?? Vector3.zero);
                bool fine = link != null && (Humanoid.IsFinger(link.Bone) || Humanoid.IsEye(link.Bone) || !link.IsHuman);
                view.Frame(new Bounds(at, Vector3.one * (fine ? 0.12f : 0.5f) * actor.Rig.Scale), false);
            }
            e.Use();
        }

        // ── Right clicks ──

        private PoseHit? _rightPressed;
        private bool _rightRaised;
        private Vector3 _rightFrom;
        private Quaternion _rightTurn;

        /// <summary>
        /// Unity turns the camera with the same button, so pressing it is left alone. Letting go is ours only when nothing has
        /// taken the mouse: Unity 2022.3 starts turning at once, and would never stop if it missed the button coming up. Later
        /// versions open a menu of their own then, unless the event is used.
        /// </summary>
        private void RightClick(SceneView view, Event e)
        {
            if (RightClicked == null) return;
            // The system's own word for the same click, for whoever else opens menus on it.
            if (e.type == EventType.ContextClick && _rightRaised) e.Use();
            Transform camera = view.camera.transform;
            if (e.type == EventType.MouseDown) _rightRaised = false;
            if (e.type == EventType.MouseDown && e.button == 1)
            {
                _rightPressed = !e.alt && GUIUtility.hotControl == 0 && Picks ? HitAt(HandleUtility.nearestControl, e.mousePosition) : null;
                _rightFrom = camera.position;
                _rightTurn = camera.rotation;
            }
            if (!(_rightPressed is PoseHit pressed)) return;
            // Only these know where the mouse is: Unity 2022.3 sends a command of its own after the press, which is at 0, 0.
            bool mouse = e.rawType == EventType.MouseDrag || e.rawType == EventType.MouseUp;
            // Turning the camera, or flying.
            if (mouse && (e.mousePosition - pressed.Position).sqrMagnitude > 9f || camera.position != _rightFrom || camera.rotation != _rightTurn) _rightPressed = null;
            else if (e.rawType == EventType.MouseUp && e.button == 1)
            {
                _rightPressed = null;
                if (GUIUtility.hotControl == 0)
                {
                    e.Use();
                    s_forgetButton?.Invoke(EventType.MouseDown, KeyCode.Mouse1);
                }
                _rightRaised = true;
                if (_stage.Find(pressed.Actor.Id) == pressed.Actor) RightClicked(pressed);
            }
        }

        /// <summary>
        /// Unity's shortcuts wait for the button we pressed to come up or be dragged; as we used that event, they would take
        /// the next drag for it and fly the camera. This is what they do themselves when the same button is pressed again.
        /// </summary>
        private static readonly Action<EventType, KeyCode> s_forgetButton = FindForget();

        private static Action<EventType, KeyCode> FindForget()
        {
            var method = typeof(EditorWindow).Assembly.GetType("UnityEditor.ShortcutManagement.ShortcutIntegration")?.GetMethod("BeforeEventProcessedHandler",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            switch (method?.GetParameters().Length)
            {
                // Unity 2022.3, and from Unity 6 on.
                case 2: return Delegate.CreateDelegate(typeof(Action<EventType, KeyCode>), method, false) as Action<EventType, KeyCode>;
                case 3 when Delegate.CreateDelegate(typeof(Action<EventType, KeyCode, EventModifiers>), method, false) is Action<EventType, KeyCode, EventModifiers> with:
                    return (type, key) => with(type, key, EventModifiers.None);
                default: return null;
            }
        }

        private PoseHit? HitAt(int id, Vector2 position)
        {
            PosePart part;
            switch (WhatIs(id, out var actor, out int index))
            {
                case Grip.Joint: part = PosePart.Joint; break;
                // Beside the line of a strand that is lit.
                case Grip.Empty when _litNode != null:
                    part = PosePart.Joint;
                    index = _litNode.Link.Index;
                    break;
                case Grip.EyeTarget: part = PosePart.EyeTarget; break;
                case Grip.Pin: part = PosePart.Pin; break;
                case Grip.Pointer: part = PosePart.Pointer; break;
                case Grip.Body:
                case Grip.BodyTurn:
                case Grip.BodyUp:
                case Grip.Marker: part = PosePart.Body; break;
                // The arrows and rings stand for the joint they belong to.
                case Grip.Arrow:
                case Grip.Plane:
                case Grip.Ring:
                    if (_stage.Primary == PoseStage.Nothing) return null;
                    index = _stage.Primary;
                    part = index == PoseStage.EyeTarget ? PosePart.EyeTarget : PosePart.Joint;
                    break;
                default: return null;
            }
            return new PoseHit { Actor = actor, Part = part, Index = part == PosePart.EyeTarget || part == PosePart.Body ? -1 : index, Position = position };
        }

        // ── What there is ──

        private PoseFigure FigureOf(PoseActor actor)
        {
            foreach (var figure in _figures)
                if (figure.Rig == actor.Rig) return figure;
            return null;
        }

        /// <summary>Finds where everything is for this event, and how much of it shows.</summary>
        private void Measure(SceneView view, Event e)
        {
            var camera = Camera.current != null ? Camera.current : view.camera;
            Transform eye = camera.transform;
            float height = camera.pixelHeight / EditorGUIUtility.pixelsPerPoint;
            bool flat = camera.orthographic;
            _camera = new GizmoCamera(eye.position, eye.right, eye.up, eye.forward, flat,
                2f * (flat ? camera.orthographicSize : Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad)) / Mathf.Max(height, 1f), HandleUtility.WorldToGUIPoint(eye.position + eye.forward * 10f));
            _mouse = e.mousePosition;
            _inside = new Rect(0f, 0f, camera.pixelWidth / EditorGUIUtility.pixelsPerPoint, height).Contains(_mouse);

            for (int i = _figures.Count - 1; i >= 0; i--)
            {
                bool here = false;
                foreach (var actor in _stage.Actors) here |= actor.Rig == _figures[i].Rig;
                if (!here) _figures.RemoveAt(i);
            }
            if (_stage.Active.Data.hidden)
            {
                _lit = null;
                _litNode = null;
            }
            foreach (var actor in _stage.Actors)
            {
                if (actor.Data.hidden) continue;
                var figure = FigureOf(actor);
                if (figure == null)
                {
                    _figures.Add(figure = new PoseFigure(actor));
                    actor.Rig.Groups.Hidden += Deselect;
                }
                figure.Measure(actor, Moves, _camera);
                if (actor == _stage.Active) Show(actor, figure, e);
                else if (PoseView.Others)
                    foreach (var node in figure.Human)
                        if (node.Key) node.Alpha = Near(node);
            }
        }

        /// <summary>
        /// Joints that are hidden while they are selected are so no longer. One selected later, in the list or the Hierarchy, shows for
        /// as long as it is selected, though its chain doesn't.
        /// </summary>
        private void Deselect(IReadOnlyList<ExtraChain> hidden)
        {
            var active = _stage.Active;
            if (active == null || _stage.Primary < 0 || _held.Grip != Grip.None && _held.Grip != Grip.Empty) return;
            var left = new List<int>(_stage.Selection);
            foreach (var chain in hidden) left.RemoveAll(index => active.Rig.Links[index].Chain == chain);
            if (left.Count < _stage.Selection.Count) _stage.Select(active, left);
        }

        /// <summary>How much a joint shows where it is: 1, or less at the edge of the circle around the mouse.</summary>
        private float Near(PoseNode node) => Near(node.Handle, node.Gui);

        private float Near(Vector3 at) => Near(at, _camera.ToGui(at));

        private float Near(Vector3 at, Vector2 gui)
        {
            if (!_camera.Sees(at)) return 0f;
            // All that the box goes over shows, also where the mouse isn't any more.
            return IsBoxing && PoseBox.Has(Box, gui) ? 1f : HandleMath.Nearness((gui - _mouse).magnitude, PoseView.NearMouse);
        }

        private void Show(PoseActor actor, PoseFigure figure, Event e)
        {
            _fingers[0] = ShowsFingers(figure, 0);
            _fingers[1] = ShowsFingers(figure, 1);
            bool aimed = actor.EyePoint != null;
            foreach (var node in figure.Human)
            {
                if (node.Kind == PoseKind.Eye && aimed) continue;
                if (_stage.IsSelected(actor, node.Link.Index)) node.Alpha = _camera.Sees(node.Handle) ? 1f : 0f;
                else if ((Tools.current != Tool.Move || node.Movable) && Belongs(node)) node.Alpha = Near(node);
            }
            ShowStrands(actor, figure, e);
        }

        private bool OnPage(PosePage page) => _page == PosePage.All || _page == page || !PoseView.OnlyPage;

        private readonly bool[] _fingers = new bool[2];

        /// <summary>Whether a joint is one of those to show: by the options, the page and the style. The Move tool leaves out what it can't move.</summary>
        private bool Belongs(PoseNode node)
        {
            switch (node.Kind)
            {
                case PoseKind.Finger: return _fingers[node.Side];
                case PoseKind.Eye: return PoseView.Joints && OnPage(PosePage.Face);
            }
            if (!PoseView.Joints) return false;
            if (PoseView.Style == GizmoStyle.Minimal && !node.Key && !Turns) return false;
            if (!PoseView.OnlyPage || _page == PosePage.All || _page == PosePage.Body) return true;
            if (_page == PosePage.Hands) return node.Limb == 0 || node.Limb == 1;
            return node.Bone == HumanBodyBones.Head || node.Bone == HumanBodyBones.Neck || node.Bone == HumanBodyBones.Jaw;
        }

        /// <summary>Fingers only show where there is room for them, unless the user wants them always, and on the Body page only if they are to.</summary>
        private bool ShowsFingers(PoseFigure figure, int side)
        {
            if (!OnPage(PosePage.Hands) && !(_page == PosePage.Body && PoseView.BodyFingers)) return false;
            if (!PoseView.HideSmall) return true;
            PoseNode hand = figure.Limbs[side], lower = figure.NodeOf(Humanoid.Limbs[side].Lower);
            return hand != null && lower != null && (hand.Gui - lower.Gui).magnitude > 70f;
        }

        /// <summary>How much the direction of an elbow or knee shows: that of a limb with something selected, less where the mouse is only near the limb. Or all.</summary>
        private float ShowsPointer(PoseFigure figure, int limb)
        {
            if (!Moves || PoseView.Pointers == PointerShow.Off || !OnPage(limb < 2 ? PosePage.Hands : PosePage.Body) && !OnPage(PosePage.Body)) return 0f;
            if (PoseView.Pointers == PointerShow.Always || _held.Grip == Grip.Pointer && _held.Index == limb) return 1f;
            for (int i = 0; i < _stage.Selection.Count; i++)
                if (figure.NodeOf(_stage.Selection[i]) is PoseNode node && node.Whole == limb) return 1f;
            return _limb == limb ? 0.6f : 0f;
        }

        private bool _inside;

        /// <summary>The mouse is over the view and holds nothing: what is near it may be lit.</summary>
        private bool FreeMouse(Event e) => _inside && Picks && !e.alt && !PicksClothes && GUIUtility.hotControl == 0 && _held.Grip == Grip.None;

        /// <summary>The limb the mouse is near, of two the nearer one; −1 for none. On its way to the diamond, and while that is held, it stays the same.</summary>
        private int FindLimb(Event e, PoseActor actor)
        {
            if (_held.Grip != Grip.None && _limb >= 0 && _held.Id == IdOf(actor, kPointer + _limb)) return _limb;
            if (!FreeMouse(e) || !Moves || PoseView.Pointers != PointerShow.Active || !(FigureFor(actor) is PoseFigure figure)) return -1;
            if (_limb >= 0 && ShowsPointer(figure, _limb) > 0f && figure.PointerOf(actor, _limb, _version, out var pointer)
                && Off(figure.ToWorld(pointer.Joint), DiamondOf(actor, figure, _limb, pointer)) <= kLimbNear) return _limb;
            int near = -1;
            float least = kLimbNear;
            for (int limb = 0; limb < 4; limb++)
            {
                var l = Humanoid.Limbs[limb];
                PoseNode upper = figure.NodeOf(l.Upper), lower = figure.NodeOf(l.Lower), end = figure.NodeOf(l.End);
                if (upper == null || lower == null || end == null) continue;
                float off = Mathf.Min(Off(upper.At, lower.At), Off(lower.At, end.At));
                if (off > least) continue;
                least = off;
                near = limb;
            }
            return near;
        }

        /// <summary>How far the mouse is from a line in the scene, pixels.</summary>
        private float Off(Vector3 a, Vector3 b) => _camera.Sees(a) && _camera.Sees(b) ? HandleMath.ToSegment(_mouse, _camera.ToGui(a), _camera.ToGui(b)) : float.MaxValue;

        private bool ShowsPins(int limb) => PoseView.Pins && (OnPage(PosePage.Body) || limb < 2 && OnPage(PosePage.Hands));
        private bool ShowsBody => PoseView.Body && (Moves || Turns) && OnPage(PosePage.Body);
        private bool ShowsAll => PoseView.Everyone && _stage.Actors.Count > 1 && (Moves || Turns) && OnPage(PosePage.Body);
        private bool ShowsMarkers => PoseView.Marker && _stage.Actors.Count > 1;

        /// <summary>The joint whose arrows and rings show, or null.</summary>
        private PoseNode Primary(PoseActor actor, PoseFigure figure)
        {
            var node = figure.NodeOf(_stage.Primary);
            return node == null || node.Alpha <= 0f || node.Kind == PoseKind.Eye && actor.EyePoint != null ? null : node;
        }

        /// <summary>Whether the rings show, and as what the Move tool has no use for: a joint that only turns.</summary>
        private static bool ShowsRings(PoseNode node, out bool faint)
        {
            faint = Tools.current == Tool.Move && !node.Movable;
            return PoseView.Rings && (Turns || faint);
        }

        // ── What lies under the mouse ──

        /// <summary>
        /// Tells Unity how far the mouse is from every handle. Where two are as near, the last one wins: the one for all and the
        /// other characters come first, then the arrows and rings, and the joints of the active one last, so a joint under an arrow can be had.
        /// </summary>
        private void Register()
        {
            if (ShowsAll) RegisterAll();
            foreach (var actor in _stage.Actors)
                if (actor != _stage.Active && PoseView.Others && FigureFor(actor) is PoseFigure figure)
                {
                    RegisterMarker(actor, figure);
                    RegisterPins(actor, figure);
                    foreach (var node in figure.Human)
                        if (node.Alpha > 0f) HandleUtility.AddControl(IdOf(actor, node.Link.Index), FromDot(node, RadiusOf(node)));
                }

            var active = _stage.Active;
            if (!(FigureFor(active) is PoseFigure own)) return;
            RegisterMarker(active, own);
            if (ShowsBody) RegisterBody(active, own);
            RegisterPins(active, own);
            var primary = Primary(active, own);
            float size = primary != null ? HandleSize(primary.Handle) : 0f;
            bool rings = primary != null && ShowsRings(primary, out _);
            // The ball is large: whatever lies on it comes before it.
            if (rings && FreeAxes(primary) == 7) HandleUtility.AddControl(kTurnId + 4, Mathf.Max(4f, (_mouse - _camera.ToGui(primary.At)).magnitude - 80f * PoseView.HandleSize));
            RegisterStrand(active);
            foreach (var node in own.Human) RegisterJoint(active, node, node == primary);
            foreach (var node in own.Extras) RegisterJoint(active, node, node == primary);
            RegisterEyeTarget(active);
            if (primary != null && Moves && primary.Movable && PoseView.Arrows) RegisterMove(primary.Handle, size, MoveAxes(active, primary), rings && Turns);
            if (rings) RegisterRings(active, primary, size);
            for (int limb = 0; limb < 4; limb++)
                if (ShowsPointer(own, limb) > 0f && own.PointerOf(active, limb, _version, out var pointer) && DiamondOf(active, own, limb, pointer) is Vector3 diamond && Near(diamond) > 0f)
                    HandleUtility.AddControl(IdOf(active, kPointer + limb), Mathf.Max(0f, (_mouse - _camera.ToGui(diamond)).magnitude - kDiamond * PoseView.PointSize));
            foreach (var node in own.Human) RegisterJoint(active, node, node != primary);
            foreach (var node in own.Extras) RegisterJoint(active, node, node != primary);
        }

        /// <summary>The figure of a character that can be clicked.</summary>
        private PoseFigure FigureFor(PoseActor actor) => actor.Data.hidden || actor.Data.locked ? null : FigureOf(actor);

        private void RegisterJoint(PoseActor actor, PoseNode node, bool now)
        {
            if (now && node.Alpha > 0f) HandleUtility.AddControl(IdOf(actor, node.Link.Index), FromJoint(node));
        }

        private static float RadiusOf(PoseNode node)
        {
            float radius = node.Kind == PoseKind.Finger || node.Kind == PoseKind.Eye ? kSmall : node.Kind == PoseKind.Extra ? node.Dot
                : PoseView.Style == GizmoStyle.Minimal && !node.Key ? kSmall
                : Moves && (node.End || node.Bone == HumanBodyBones.Hips) ? kEffector : node.Bone == HumanBodyBones.LeftToes || node.Bone == HumanBodyBones.RightToes ? kSmall * 1.3f : kJoint;
            return radius * PoseView.PointSize;
        }

        private float FromDot(PoseNode node, float radius) => Mathf.Max(0f, (_mouse - node.Gui).magnitude - radius * 1.2f);

        /// <summary>The mouse's distance from a joint as the style draws it.</summary>
        private float FromJoint(PoseNode node)
        {
            float dot = FromDot(node, RadiusOf(node));
            if (dot <= 0f || node.Kind == PoseKind.Extra || node.Kind == PoseKind.Eye) return dot;
            var style = PoseView.Style;
            if (style == GizmoStyle.Lines || style == GizmoStyle.Minimal || !_camera.Sees(node.Tail)) return dot;
            if (style == GizmoStyle.Rings)
            {
                int count = RingOf(node);
                for (int i = 0; i < count; i++) s_flat[i] = _camera.ToGui(s_line[i]);
                return Mathf.Min(dot, HandleMath.ToLine(_mouse, s_flat, count));
            }
            // A shape reaches from joint to joint: where two meet, and where something smaller lies on it, that wins.
            float near = node.Wide / _camera.PixelAt(node.At), far = style == GizmoStyle.Capsules ? node.TailWide / _camera.PixelAt(node.Tail) : 1f;
            return Mathf.Min(dot, HandleMath.ToCapsule(_mouse, _camera.ToGui(node.At), style == GizmoStyle.Capsules ? near : near * 0.6f, _camera.ToGui(node.Tail), far) + 2.5f);
        }

        private void RegisterMarker(PoseActor actor, PoseFigure figure)
        {
            if (ShowsMarkers && figure.Head != null && Near(MarkerOf(figure)) > 0f) HandleUtility.AddControl(IdOf(actor, kMarker), Mathf.Max(0f, (_mouse - _camera.ToGui(MarkerOf(figure))).magnitude - 6f));
        }

        private static Vector3 MarkerOf(PoseFigure figure) => figure.Head.Tail + figure.ToWorld(Vector3.up * figure.Rig.Scale * 0.12f) - figure.ToWorld(Vector3.zero);

        /// <summary>A pin is had by its frame; where the limb doesn't reach it, all of it.</summary>
        private void RegisterPins(PoseActor actor, PoseFigure figure)
        {
            for (int limb = 0; limb < 4; limb++)
            {
                if (!ShowsPins(limb) || figure.Limbs[limb] == null) continue;
                var pin = actor.PinOf(limb);
                if (!pin.on) continue;
                Vector3 at = figure.ToWorld(pin.position);
                if (Near(at) <= 0f) continue;
                Vector2 off = _mouse - _camera.ToGui(at);
                float edge = Mathf.Max(Mathf.Abs(off.x), Mathf.Abs(off.y)) - kPinHalf * PoseView.PointSize;
                if ((at - figure.Limbs[limb].At).sqrMagnitude < 4e-6f) edge = Mathf.Abs(edge);
                HandleUtility.AddControl(IdOf(actor, kPin + limb), Mathf.Max(0f, edge) + 1f);
            }
        }

        private void RegisterEyeTarget(PoseActor actor)
        {
            if (!ShowsEyeTarget(actor, out var at) || !actor.CanMoveEyePoint) return;
            HandleUtility.AddControl(IdOf(actor, PoseStage.EyeTarget), Mathf.Max(0f, (_mouse - _camera.ToGui(at)).magnitude - kEffector * 1.3f * PoseView.PointSize));
            if (_stage.Primary == PoseStage.EyeTarget && PoseView.Arrows && (Moves || Turns)) RegisterMove(at, HandleSize(at), MoveAxes(actor, null), false);
        }

        private bool ShowsEyeTarget(PoseActor actor, out Vector3 at)
        {
            at = default;
            if (!(actor.EyePoint is Vector3 point)) return false;
            at = actor.ToWorld(point);
            return _camera.Sees(at) && (_stage.Primary == PoseStage.EyeTarget || PoseView.EyeTarget && Near(at) > 0f && (OnPage(PosePage.Face) || OnPage(PosePage.Body)));
        }

        private Vector3 DiamondOf(PoseActor actor, PoseFigure figure, int limb, in LimbPointer pointer) => figure.ToWorld(pointer.Joint + pointer.Out * DiamondFar(actor, figure, limb, pointer));

        /// <summary>
        /// How far the diamond stands from the elbow or knee, metres in the avatar's space: by the limb's length. Where the arrows of
        /// that joint show it stands beyond their tips, which would lie over it.
        /// </summary>
        private float DiamondFar(PoseActor actor, PoseFigure figure, int limb, in LimbPointer pointer)
        {
            if (_held.Grip == Grip.Pointer && _held.Index == limb && _held.Far > 0f) return _held.Far;
            float far = pointer.Length * 0.35f;
            if (!PoseView.Arrows || !(Primary(actor, figure) is PoseNode node) || node.Bone != Humanoid.Limbs[limb].Lower) return far;
            return Mathf.Max(far, HandleSize(node.Handle) * (Turns && PoseView.Rings ? 1.95f : 1.45f) / figure.Unit);
        }
    }
}
