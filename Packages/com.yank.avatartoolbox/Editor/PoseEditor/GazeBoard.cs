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

        /// <summary>x to the avatar's right, y up, −1 … 1. Side −1: between the two.</summary>
        public Vector2 Gaze(int side) => side == 0 ? _leftGaze : side == 1 ? _rightGaze : (_leftGaze + _rightGaze) / 2f;

        public void SetGaze(Vector2 left, Vector2 right)
        {
            if (_leftGaze == left && _rightGaze == right) return;
            _leftGaze = left;
            _rightGaze = right;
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
            gaze = new Vector2(Mathf.Clamp(gaze.x, -1f, 1f), Mathf.Clamp(gaze.y, -1f, 1f));
            SetGaze(side == 1 ? _leftGaze : gaze, side == 0 ? _rightGaze : gaze);
            Dragged?.Invoke(side);
        }

        private sealed class Board : PoseGraphic
        {
            private const float kEdge = 12f;
            private readonly GazeBoard _owner;
            private readonly int _side;
            private Vector2 _last, _free, _leftFrom, _rightFrom;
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
            private Vector2 Knob => contentRect.center - Vector2.Scale(Shown, Half);

            private Vector2 Shown
            {
                get
                {
                    Vector2 gaze = _owner.Gaze(_side);
                    return new Vector2(Mathf.Clamp(gaze.x, -1f, 1f), Mathf.Clamp(gaze.y, -1f, 1f));
                }
            }

            private Vector2 GazeAt(Vector2 at)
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
                _free = GazeAt(at);
                _owner.Move(_side, _free);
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
                _free += (GazeAt(at) - GazeAt(_last)) * (e.shiftKey ? 0.2f : 1f);
                _last = at;
                _owner.Move(_side, _free);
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
                    Vector2 to = _free - way * (e.shiftKey ? 0.01f : 0.05f);
                    _free = new Vector2(Mathf.Clamp(to.x, -1f, 1f), Mathf.Clamp(to.y, -1f, 1f));
                    _owner.Move(_side, _free);
                }
                else if (IsDelete(e.keyCode)) _owner.Recenter(_side);
                else return;
                e.StopPropagation();
            }

            private void Begin()
            {
                _dragging = true;
                _free = Shown;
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
                for (float t = 0.25f; t < 1f; t += 0.5f)
                {
                    Across(Mathf.Lerp(r.xMin, r.xMax, t), PoseColors.Grid);
                    Along(Mathf.Lerp(r.yMin, r.yMax, t), PoseColors.Grid);
                }
                Across(middle.x, PoseColors.Cross);
                Along(middle.y, PoseColors.Cross);

                Color color = PoseColors.Of(_side), stick = color;
                stick.a = 0.6f;
                Vector2 knob = Knob;
                painter.Line(middle, knob, stick, 3f);
                painter.Dot(knob, _hot || _dragging || Keys ? 7.5f : 6f, color);
            }
        }
    }
}
