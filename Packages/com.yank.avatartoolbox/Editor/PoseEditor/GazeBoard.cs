using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>
    /// A stick on a square board for where the eyes look, as you face the avatar: one board for both, or one for each.
    /// Shift drags finely, Esc takes the drag back, double-click or Delete: straight ahead.
    /// </summary>
    internal sealed class GazeBoard : VisualElement
    {
        private readonly Board _both, _left, _right;
        private Vector2 _leftGaze, _rightGaze;
        private (Vector2 low, Vector2 high) _leftRange = (-Vector2.one, Vector2.one), _rightRange = (-Vector2.one, Vector2.one);

        /// <summary>
        /// One drag, or one arrow key held down: started, moved (read <see cref="Gaze"/>), ended. One step to undo.
        /// 0 left eye, 1 right eye, −1 both.
        /// </summary>
        public event Action<int> DragStarted, Dragged, DragEnded;

        /// <summary>Esc during a drag, in place of DragEnded: the eyes are as before it.</summary>
        public event Action DragCancelled;

        /// <param name="text">Turns an English text into the user's language; null = English.</param>
        public GazeBoard(Func<string, string> text = null)
        {
            AddToClassList("pose-gaze");
            // As you face the avatar: its right eye on the left.
            Add(_both = new Board(this, -1, text));
            Add(_right = new Board(this, 1, text));
            Add(_left = new Board(this, 0, text));
            SetLinked(true);
        }

        /// <summary>x to the avatar's right, y up; −1 and 1 are the avatar's own limits. Side −1: between the two.</summary>
        public Vector2 Gaze(int side) => side == 0 ? _leftGaze : side == 1 ? _rightGaze : (_leftGaze + _rightGaze) / 2f;

        public void SetGaze(Vector2 left, Vector2 right)
        {
            if (_leftGaze == left && _rightGaze == right) return;
            _leftGaze = left;
            _rightGaze = right;
            foreach (var child in Children()) child.MarkDirtyRepaint();
        }

        /// <summary>How far each eye goes, in the same unit: what the edges of the boards are. The avatar's own limits show as a frame inside them.</summary>
        public void SetRange((Vector2 low, Vector2 high) left, (Vector2 low, Vector2 high) right)
        {
            if (_leftRange == left && _rightRange == right) return;
            _leftRange = left;
            _rightRange = right;
            foreach (var child in Children()) child.MarkDirtyRepaint();
        }

        /// <summary>One board for both eyes, or one for each.</summary>
        public void SetLinked(bool linked)
        {
            _both.style.display = linked ? DisplayStyle.Flex : DisplayStyle.None;
            _left.style.display = _right.style.display = linked ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>Straight ahead, as if the user had dragged it there: for a reset button.</summary>
        public void Recenter() => Recenter(-1);

        private void Recenter(int side)
        {
            DragStarted?.Invoke(side);
            Move(side, Vector2.zero);
            DragEnded?.Invoke(side);
        }

        private void Move(int side, Vector2 gaze)
        {
            SetGaze(side == 1 ? _leftGaze : gaze, side == 0 ? _rightGaze : gaze);
            Dragged?.Invoke(side);
        }

        private sealed class Board : PoseGraphic
        {
            private const float kEdge = 12f;
            private readonly GazeBoard _owner;
            private readonly int _side;
            private Vector2 _last, _leftFrom, _rightFrom;
            /// <summary>Where the stick is dragged to, as <see cref="Place"/> has it, also past the edges.</summary>
            private Vector2 _free;
            private int _pointer;
            private bool _hot, _dragging, _byKey;

            public Board(GazeBoard owner, int side, Func<string, string> text) : base(text)
            {
                _owner = owner;
                _side = side;
                AddToClassList("pose-board");
                if (side == 0) AddToClassList("pose-board--left");
                if (side != 0) Add(SideLabel(1, "pose-side--first"));
                if (side != 1) Add(SideLabel(0, side < 0 ? "pose-side--second" : "pose-side--first"));
                RegisterCallback<PointerDownEvent>(Press);
                RegisterCallback<PointerMoveEvent>(Drag);
                RegisterCallback<PointerUpEvent>(e =>
                {
                    if (!this.HasPointerCapture(e.pointerId)) return;
                    this.ReleasePointer(e.pointerId);
                    End();
                    e.StopPropagation();
                });
                RegisterCallback<PointerCaptureOutEvent>(_ => End());
                RegisterCallback<PointerLeaveEvent>(_ => Heat(false));
                RegisterCallback<KeyDownEvent>(Key);
                RegisterCallback<KeyUpEvent>(e =>
                {
                    if (_byKey && WayOf(e.keyCode) != Vector2.zero) End();
                });
                RegisterCallback<BlurEvent>(_ =>
                {
                    if (_byKey) End();
                });
                RegisterCallback<DetachFromPanelEvent>(_ => End());
            }

            private Vector2 Half => new Vector2(Mathf.Max(1f, contentRect.width / 2f - kEdge), Mathf.Max(1f, contentRect.height / 2f - kEdge));
            private Vector2 Knob => PointOf(Place);

            /// <summary>Where the stick is on the board: −1 … 1 from edge to edge, x to the avatar's right, y up.</summary>
            private Vector2 Place => Inside(PlaceOf(_owner.Gaze(_side)));

            /// <summary>Both eyes together go no further than either of them can.</summary>
            private (Vector2 low, Vector2 high) Range
            {
                get
                {
                    var (left, right) = (_owner._leftRange, _owner._rightRange);
                    return _side == 0 ? left : _side == 1 ? right : (Vector2.Max(left.low, right.low), Vector2.Min(left.high, right.high));
                }
            }

            // Each way has a scale of its own, so that straight ahead is the middle.
            private Vector2 PlaceOf(Vector2 gaze)
            {
                var (low, high) = Range;
                return new Vector2(gaze.x / (gaze.x < 0f ? -low.x : high.x), gaze.y / (gaze.y < 0f ? -low.y : high.y));
            }

            private Vector2 GazeOf(Vector2 place)
            {
                var (low, high) = Range;
                return new Vector2(place.x * (place.x < 0f ? -low.x : high.x), place.y * (place.y < 0f ? -low.y : high.y));
            }

            private static Vector2 Inside(Vector2 place) => new Vector2(Mathf.Clamp(place.x, -1f, 1f), Mathf.Clamp(place.y, -1f, 1f));
            private Vector2 PointOf(Vector2 place) => contentRect.center - Vector2.Scale(place, Half);

            private Vector2 PlaceAt(Vector2 at)
            {
                Vector2 off = contentRect.center - at, half = Half;
                return new Vector2(off.x / half.x, off.y / half.y);
            }

            private void Heat(bool hot)
            {
                if (_hot == hot) return;
                _hot = hot;
                MarkDirtyRepaint();
            }

            private void Press(PointerDownEvent e)
            {
                if (e.button != 0) return;
                End();
                e.StopPropagation();
                if (e.clickCount == 2)
                {
                    _owner.Recenter(_side);
                    return;
                }
                this.CapturePointer(_pointer = e.pointerId);
                Vector2 at = e.localPosition;
                _last = at;
                // Off the stick, it jumps under the mouse; on it, it waits to be dragged.
                if ((at - Knob).magnitude <= 10f) return;
                Begin();
                Put(PlaceAt(at));
            }

            private void Put(Vector2 place)
            {
                _free = place;
                _owner.Move(_side, GazeOf(Inside(place)));
            }

            private void Drag(PointerMoveEvent e)
            {
                Vector2 at = e.localPosition;
                if (!this.HasPointerCapture(e.pointerId))
                {
                    Heat((at - Knob).magnitude <= 10f);
                    return;
                }
                if (at == _last) return;
                if (!_dragging) Begin();
                Vector2 by = (PlaceAt(at) - PlaceAt(_last)) * (e.shiftKey ? 0.2f : 1f);
                _last = at;
                Put(_free + by);
            }

            private void Key(KeyDownEvent e)
            {
                Vector2 way = WayOf(e.keyCode);
                if (_dragging && e.keyCode == KeyCode.Escape)
                {
                    _dragging = _byKey = false;
                    _owner.SetGaze(_leftFrom, _rightFrom);
                    this.ReleasePointer(_pointer);
                    MarkDirtyRepaint();
                    _owner.DragCancelled?.Invoke();
                }
                else if (_dragging && !_byKey) return;
                else if (way != Vector2.zero)
                {
                    if (!_dragging)
                    {
                        Begin();
                        _byKey = true;
                    }
                    Put(Inside(_free - way * (e.shiftKey ? 0.01f : 0.05f)));
                }
                else if (IsDelete(e.keyCode)) _owner.Recenter(_side);
                else return;
                e.StopPropagation();
            }

            private void Begin()
            {
                _dragging = true;
                _free = Place;
                _leftFrom = _owner._leftGaze;
                _rightFrom = _owner._rightGaze;
                MarkDirtyRepaint();
                _owner.DragStarted?.Invoke(_side);
            }

            private void End()
            {
                _byKey = false;
                if (!_dragging) return;
                _dragging = false;
                MarkDirtyRepaint();
                _owner.DragEnded?.Invoke(_side);
            }

            protected override string Tip(out Rect area)
            {
                area = new Rect(Knob - Vector2.one * 10f, Vector2.one * 20f);
                return _hot && !_dragging ? Text(_side == 0 ? "Left Eye" : _side == 1 ? "Right Eye" : "Both Eyes") : null;
            }

            protected override void Recolor()
            {
                foreach (var child in Children())
                    child.style.color = PoseColors.Of(_side >= 0 ? _side : child.ClassListContains("pose-side--first") ? 1 : 0);
                base.Recolor();
            }

            protected override void Draw(Painter2D painter)
            {
                Rect r = contentRect;
                // On whole pixels, so that the lines stay thin.
                Vector2 middle = new Vector2(Mathf.Round(r.center.x) + 0.5f, Mathf.Round(r.center.y) + 0.5f);
                void Across(float x, Color color) => painter.Line(new Vector2(x, r.yMin + 5f), new Vector2(x, r.yMax - 5f), color, 1f);
                void Along(float y, Color color) => painter.Line(new Vector2(r.xMin + 5f, y), new Vector2(r.xMax - 5f, y), color, 1f);
                var (low, high) = Range;
                bool past = low.x < -1f || low.y < -1f || high.x > 1f || high.y > 1f;
                for (float t = 0.25f; t < 1f && !past; t += 0.5f)
                {
                    Across(Mathf.Lerp(r.xMin, r.xMax, t), PoseColors.Grid);
                    Along(Mathf.Lerp(r.yMin, r.yMax, t), PoseColors.Grid);
                }
                Across(middle.x, PoseColors.Cross);
                Along(middle.y, PoseColors.Cross);
                if (past)
                {
                    // The avatar's own limits. As you face it, its right is on the left.
                    Vector2 from = Whole(PointOf(Inside(PlaceOf(Vector2.one)))), to = Whole(PointOf(Inside(PlaceOf(-Vector2.one))));
                    Vector2 Whole(Vector2 point) => new Vector2(Mathf.Round(point.x) + 0.5f, Mathf.Round(point.y) + 0.5f);
                    void Side(float ax, float ay, float bx, float by) => painter.Line(new Vector2(ax, ay), new Vector2(bx, by), PoseColors.Cross, 1f);
                    Side(from.x, from.y, to.x, from.y);
                    Side(from.x, to.y, to.x, to.y);
                    Side(from.x, from.y, from.x, to.y);
                    Side(to.x, from.y, to.x, to.y);
                }

                Color color = PoseColors.Of(_side), stick = color;
                stick.a = 0.6f;
                Vector2 knob = Knob;
                painter.Line(middle, knob, stick, 3f);
                painter.Dot(knob, _hot || _dragging || Keys ? 7.5f : 6f, color);
            }
        }
    }
}
