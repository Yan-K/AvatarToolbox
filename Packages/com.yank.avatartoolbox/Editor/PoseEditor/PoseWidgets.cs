using System;
using System.Globalization;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>How a slider's number is written: the value times <see cref="Scale"/> (<see cref="Below"/> for one under 0) plus <see cref="Offset"/>, with the unit behind it.</summary>
    internal readonly struct NumberStyle
    {
        public static readonly NumberStyle Plain = new NumberStyle(1f, 0f, 2, ""), Percent = new NumberStyle(100f, 0f, 0, "%"), Degrees = new NumberStyle(1f, 0f, 0, "°"),
            /// <summary>−1 … 1 around what is there now: 0 % … 200 %.</summary>
            Amount = new NumberStyle(100f, 100f, 0, "%");

        public readonly float Scale, Below, Offset;
        public readonly int Digits;
        public readonly string Unit;
        /// <summary>What is written in place of 0; null: the number like any other.</summary>
        public readonly string Zero;

        public NumberStyle(float scale, float offset, int digits, string unit, string zero = null) : this(scale, scale, offset, digits, unit, zero) { }

        private NumberStyle(float below, float scale, float offset, int digits, string unit, string zero)
        {
            Below = below;
            Scale = scale;
            Offset = offset;
            Digits = digits;
            Unit = unit;
            Zero = zero;
        }

        /// <summary>−1 … 1 as degrees, with another angle at either end.</summary>
        public static NumberStyle Angle(float left, float right) => new NumberStyle(left, right, 0f, 0, "°", null);

        public string Write(float value)
        {
            double number = Math.Round(value * (value < 0f ? Below : Scale) + Offset, Digits);
            if (number == 0d && Zero != null) return Zero;
            // No "-0".
            return (number == 0d ? 0d : number).ToString("F" + Digits, CultureInfo.InvariantCulture) + Unit;
        }

        public bool Read(string text, out float value)
        {
            value = 0f;
            text = (text ?? string.Empty).Trim();
            if (Zero != null && text.Equals(Zero, StringComparison.OrdinalIgnoreCase)) text = "0";
            if (Unit.Length > 0 && text.EndsWith(Unit, StringComparison.Ordinal)) text = text.Substring(0, text.Length - Unit.Length);
            if (!float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float number) || float.IsNaN(number) || float.IsInfinity(number)) return false;
            number -= Offset;
            // A joint that doesn't turn that way stays.
            float scale = number < 0f ? Below : Scale;
            value = scale != 0f ? number / scale : 0f;
            return true;
        }
    }

    /// <summary>
    /// A slider's line and knob, filled from its resting place. Beside the knob it jumps, on it it waits to be dragged; Shift
    /// drags finely, Esc takes the drag back, double-click or Delete asks for a reset. A springing one goes back by itself.
    /// </summary>
    internal sealed class PoseBar : PoseGraphic
    {
        private const float kEdge = 6f, kGrab = 8f;
        private readonly float _min, _max, _rest;
        private readonly bool _springs, _mix;
        private float _value, _free, _last, _from;
        private int _pointer;
        private bool _dragging, _byKey, _hot;

        /// <summary>The whole value, at every step of a drag; then one of the other two.</summary>
        public event Action<float> Dragged;
        public event Action Ended, Cancelled;
        public event Action ResetRequested;

        public PoseBar(float min, float max, float rest, bool springs = false, bool mix = false) : base(null)
        {
            _min = min;
            _max = max;
            _rest = _value = rest;
            _springs = springs;
            _mix = mix;
            AddToClassList("pe-bar");
            RegisterCallback<PointerDownEvent>(Press);
            RegisterCallback<PointerMoveEvent>(Move);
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
                if (_byKey && WayOf(e.keyCode).x != 0f) End();
            });
            RegisterCallback<BlurEvent>(_ =>
            {
                if (_byKey) End();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => End());
        }

        public bool IsDragging => _dragging;

        /// <summary>Not while the user has hold of it. Past its ends the knob stays there.</summary>
        public float Value
        {
            get => _value;
            set
            {
                if (_dragging || _value == value) return;
                _value = value;
                MarkDirtyRepaint();
            }
        }

        private float Span => Mathf.Max(1f, contentRect.width - 2f * kEdge);
        private float XOf(float value) => kEdge + Mathf.InverseLerp(_min, _max, value) * Span;
        private float ValueAt(float x) => _min + (x - kEdge) / Span * (_max - _min);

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
                ResetRequested?.Invoke();
                return;
            }
            this.CapturePointer(_pointer = e.pointerId);
            _last = e.localPosition.x;
            if (_springs || Mathf.Abs(_last - XOf(_value)) <= kGrab) return;
            Begin();
            Put(_free = ValueAt(_last));
        }

        private void Move(PointerMoveEvent e)
        {
            float x = e.localPosition.x;
            if (!this.HasPointerCapture(e.pointerId))
            {
                Heat(Mathf.Abs(x - XOf(_value)) <= kGrab);
                return;
            }
            if (x == _last) return;
            if (!_dragging) Begin();
            _free += (ValueAt(x) - ValueAt(_last)) * (e.shiftKey ? 0.2f : 1f);
            _last = x;
            Put(_free);
        }

        private void Key(KeyDownEvent e)
        {
            float way = WayOf(e.keyCode).x;
            if (_dragging && e.keyCode == KeyCode.Escape)
            {
                _dragging = _byKey = false;
                _value = _from;
                this.ReleasePointer(_pointer);
                MarkDirtyRepaint();
                Cancelled?.Invoke();
            }
            else if (_dragging && !_byKey) return;
            else if (way != 0f && _springs)
            {
                // Every press is a drag of its own: the next one starts where this one has left the pose.
                Begin();
                Put(_rest + way * (_max - _min) * (e.shiftKey ? 0.005f : 0.025f));
                End();
            }
            else if (way != 0f)
            {
                if (!_dragging)
                {
                    Begin();
                    _byKey = true;
                }
                _free = Mathf.Clamp(_free + way * (_max - _min) * (e.shiftKey ? 0.005f : 0.025f), _min, _max);
                Put(_free);
            }
            else if (IsDelete(e.keyCode)) ResetRequested?.Invoke();
            else return;
            e.StopPropagation();
        }

        private void Begin()
        {
            _dragging = true;
            _from = _value;
            _free = Mathf.Clamp(_value, _min, _max);
        }

        private void Put(float value)
        {
            _value = Mathf.Clamp(value, _min, _max);
            MarkDirtyRepaint();
            Dragged?.Invoke(_value);
        }

        private void End()
        {
            _byKey = false;
            if (!_dragging) return;
            _dragging = false;
            if (_springs) _value = _rest;
            MarkDirtyRepaint();
            Ended?.Invoke();
        }

        protected override string Tip(out Rect area)
        {
            area = default;
            return null;
        }

        protected override void Draw(Painter2D painter)
        {
            float y = Mathf.Round(contentRect.height / 2f), from = XOf(_rest), to = XOf(_value);
            painter.Line(new Vector2(kEdge, y), new Vector2(kEdge + Span, y), PoseColors.Track, 3f);
            if (Mathf.Abs(to - from) > 0.5f) painter.Line(new Vector2(from, y), new Vector2(to, y), _mix ? PoseColors.FillMix : PoseColors.Fill, 3f);
            if (_rest > _min) painter.Line(new Vector2(Mathf.Round(from), y - 3.5f), new Vector2(Mathf.Round(from), y + 3.5f), PoseColors.Tick, 1f);
            painter.Knob(new Vector2(to, y), 5.5f, _hot || _dragging || Keys, null);
        }
    }

    /// <summary>A slider with a text or a picture at its ends and its number, which can be typed in.</summary>
    internal sealed class PoseRow : VisualElement
    {
        private readonly PoseBar _bar;
        private readonly TextField _number;
        private NumberStyle _style;
        private readonly VisualElement _left, _right;
        private readonly Action<string> _typed;
        private bool _typing;

        /// <summary>The value the user wants, as a whole; then that the drag is over, or taken back.</summary>
        public event Action<float> Changed;
        public event Action Ended, Cancelled;
        public event Action ResetRequested;

        /// <param name="reach">How far past the ends a typed number may go, in lengths of the slider.</param>
        public PoseRow(VisualElement left, VisualElement right, float min, float max, float rest, NumberStyle style, bool springs = false, bool mix = false, float reach = 0f)
        {
            _style = style;
            AddToClassList("pe-slide");
            Add(_left = left);
            left.AddToClassList("pe-slide__end");
            Add(_bar = new PoseBar(min, max, rest, springs, mix));
            if (right != null)
            {
                Add(_right = right);
                right.AddToClassList("pe-slide__end");
            }
            _number = new TextField { isDelayed = true };
            _number.AddToClassList("pe-number");
            Add(_number);
            Write(rest);

            _bar.Dragged += value =>
            {
                Write(value);
                Changed?.Invoke(value);
            };
            _bar.Ended += () =>
            {
                Write(_bar.Value);
                Ended?.Invoke();
            };
            _bar.Cancelled += () =>
            {
                Write(_bar.Value);
                Cancelled?.Invoke();
            };
            _bar.ResetRequested += () => ResetRequested?.Invoke();
            _number.RegisterCallback<FocusInEvent>(_ => _typing = true);
            _number.RegisterCallback<FocusOutEvent>(_ =>
            {
                _typing = false;
                // Not at once: Unity 2022.3 takes what was typed only after this, and would find the old number.
                _number.schedule.Execute(() => Write(_bar.Value));
            });
            OnlyFrom(this, _number);
            _number.RegisterValueChangedCallback(e =>
            {
                // Only as it changed from what was shown: a number is rounded, and leaving the field must not round the value.
                if (e.newValue != e.previousValue) _typed(e.newValue);
            });
            _typed = text =>
            {
                if (!_style.Read(text, out float value)) return;
                float more = (max - min) * reach;
                value = Mathf.Clamp(value, min - more, max + more);
                if (!springs) _bar.Value = value;
                Changed?.Invoke(value);
                Ended?.Invoke();
                // The muscles' limits may have allowed less.
                _number.SetValueWithoutNotify(_style.Write(_bar.Value));
            };
        }

        /// <summary>
        /// The text in a field tells of its own changes too, as when Esc takes back what was typed, and that looks like a number typed. It has
        /// to be stopped above the field: at the field itself Unity 2022.3 can't be kept from it.
        /// </summary>
        internal static void OnlyFrom(VisualElement around, TextField field) => around.RegisterCallback<ChangeEvent<string>>(e =>
        {
            if (e.target != field) e.StopPropagation();
        }, TrickleDown.TrickleDown);

        /// <summary>
        /// Takes at once what is typed, before a press on <paramref name="pressed"/> does anything. Its own event comes after that,
        /// when the row may be for another joint, finger or clip already, or gone.
        /// </summary>
        public void Take(VisualElement pressed)
        {
            if (_typing && !_number.Contains(pressed) && _number.text != _number.value) _typed(_number.text);
        }

        /// <summary>The value to show; not while the user drags it.</summary>
        public void Set(float value)
        {
            if (_bar.IsDragging) return;
            _bar.Value = value;
            Write(value);
        }

        public float Value => _bar.Value;

        /// <summary>Has the number written another way.</summary>
        public void Restyle(NumberStyle style)
        {
            if (_style.Equals(style)) return;
            _style = style;
            Write(_bar.Value);
        }

        /// <summary>The end that stands for the part picked in a picture.</summary>
        public void Emphasize(bool on)
        {
            _left.EnableInClassList("pe-strong", on);
            _right?.EnableInClassList("pe-strong", on);
        }

        private void Write(float value)
        {
            if (!_typing) _number.SetValueWithoutNotify(_style.Write(value));
        }
    }

    /// <summary>The colour of the side something is on; two dots where it works on both.</summary>
    internal sealed class SideDots : VisualElement
    {
        private readonly VisualElement _first = new VisualElement(), _second = new VisualElement();

        public SideDots()
        {
            AddToClassList("pe-dots");
            foreach (var dot in new[] { _first, _second })
            {
                dot.AddToClassList("pe-dot");
                Add(dot);
            }
            Hide();
        }

        /// <param name="side">0 left, 1 right, −1 the middle.</param>
        public void Set(int side, bool both)
        {
            Set(PoseColors.Of(both ? 1 : side));
            if (!both) return;
            _second.style.display = DisplayStyle.Flex;
            _second.style.backgroundColor = PoseColors.Of(0);
        }

        public void Set(Color color)
        {
            _first.style.display = DisplayStyle.Flex;
            _first.style.backgroundColor = color;
            _second.style.display = DisplayStyle.None;
        }

        public void Hide() => _first.style.display = _second.style.display = DisplayStyle.None;
    }

    /// <summary>The frame of an animation the pose is taken from: arrows, dragging over the number, or typing it.</summary>
    internal sealed class FrameBox : VisualElement
    {
        private readonly Label _label = new Label("0");
        private readonly TextField _edit = new TextField { isDelayed = true };
        /// <summary>The number may go up to <see cref="_most"/>; <see cref="_count"/> frames are what dragging goes by.</summary>
        private int _frame, _count, _most, _from;
        private float _pressedAt;
        private bool _scrubbing;

        public event Action<int> Picked;
        public event Action Ended;

        public FrameBox()
        {
            AddToClassList("pe-frame");
            Add(Arrow("left", -1));
            _label.AddToClassList("pe-frame__number");
            Add(_label);
            _edit.AddToClassList("pe-frame__edit");
            Add(_edit);
            Add(Arrow("right", 1));
            Type(false);
            _label.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || _most == 0) return;
                _label.CapturePointer(e.pointerId);
                _pressedAt = e.position.x;
                _from = _frame;
                _scrubbing = false;
                e.StopPropagation();
            });
            _label.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!_label.HasPointerCapture(e.pointerId)) return;
                float way = e.position.x - _pressedAt;
                if (!_scrubbing && Mathf.Abs(way) < 3f) return;
                _scrubbing = true;
                // All of the clip in a hand's width, but never finer than one frame in six pixels.
                Pick(_from + Mathf.RoundToInt(way * Mathf.Max(1f / 6f, _count / 260f) * (e.shiftKey ? 0.2f : 1f)));
            });
            _label.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!_label.HasPointerCapture(e.pointerId)) return;
                bool scrubbed = _scrubbing;
                _label.ReleasePointer(e.pointerId);
                EndScrub();
                if (!scrubbed) Type(true);
                e.StopPropagation();
            });
            _label.RegisterCallback<PointerCaptureOutEvent>(_ => EndScrub());
            PoseRow.OnlyFrom(this, _edit);
            _edit.RegisterValueChangedCallback(e =>
            {
                if (!int.TryParse(e.newValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int frame)) return;
                Pick(frame);
                Ended?.Invoke();
            });
            _edit.RegisterCallback<FocusOutEvent>(_ => Type(false));
        }

        /// <param name="count">The last frame; 0 = there is only one, nothing to choose.</param>
        public void Set(int frame, int count) => Set(frame, count, count);

        /// <summary>The time of a window of Unity's, which also goes on behind the last frame. <paramref name="canSet"/>: false = it is only shown.</summary>
        public void SetTime(int frame, int count, bool canSet) => Set(frame, count, canSet ? int.MaxValue : 0);

        private void Set(int frame, int count, int most)
        {
            _frame = frame;
            _count = count;
            _most = most;
            _label.text = frame.ToString(CultureInfo.InvariantCulture);
            tooltip = count > 0 ? "0 – " + count.ToString(CultureInfo.InvariantCulture) : null;
            SetEnabled(most > 0);
        }

        private VisualElement Arrow(string icon, int step)
        {
            var arrow = new RepeatButton(() => Pick(_frame + step), 350, 60) { focusable = false };
            arrow.AddToClassList("pe-frame__arrow");
            arrow.Add(new PoseIcon(icon, 10f));
            arrow.RegisterCallback<PointerCaptureOutEvent>(_ => Ended?.Invoke());
            return arrow;
        }

        private void EndScrub()
        {
            if (!_scrubbing) return;
            _scrubbing = false;
            Ended?.Invoke();
        }

        private void Pick(int frame)
        {
            frame = Mathf.Clamp(frame, 0, _most);
            if (frame == _frame) return;
            Set(frame, _count, _most);
            Picked?.Invoke(frame);
        }

        private void Type(bool on)
        {
            _label.style.display = on ? DisplayStyle.None : DisplayStyle.Flex;
            _edit.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            if (!on) return;
            _edit.SetValueWithoutNotify(_frame.ToString(CultureInfo.InvariantCulture));
            _edit.Focus();
            _edit.SelectAll();
        }
    }

    /// <summary>Unity's object field that shows only the object's name, not its type behind it.</summary>
    internal sealed class PoseField : ObjectField
    {
        private readonly Label _name;
        private readonly string _none;

        /// <summary>The part with the picture and the name, to put more into.</summary>
        public VisualElement Display { get; }

        public PoseField(Type type, bool sceneObjects, string none)
        {
            objectType = type;
            allowSceneObjects = sceneObjects;
            _none = none;
            AddToClassList("pe-field");
            Display = this.Q(className: "unity-object-field-display") ?? this;
            _name = new Label { pickingMode = PickingMode.Ignore };
            _name.AddToClassList("pe-name");
            Display.Add(_name);
            Show();
        }

        public override void SetValueWithoutNotify(Object newValue)
        {
            base.SetValueWithoutNotify(newValue);
            Show();
        }

        /// <summary>Another text than the object's name.</summary>
        public string Title
        {
            set => _name.text = value;
        }

        private void Show()
        {
            // The base class sets a value before there is a name.
            if (_name == null) return;
            _name.text = value != null ? value.name : _none;
            EnableInClassList("pe-field--none", value == null);
        }
    }

    /// <summary>
    /// One page: a picture and its numbers, below each other or, where there is room, side by side. The page tells how high its
    /// parts are (<see cref="Fit"/>); it scrolls only when not even the lowest fit, or to bring its end out from under what lies
    /// on it (<see cref="Covered"/>).
    /// </summary>
    internal sealed class PosePageView : ScrollView
    {
        public readonly VisualElement Left = new VisualElement(), Right = new VisualElement();

        /// <summary>
        /// Gives the parts that can grow their heights, for the width and height there are and whether the two stand side by
        /// side. Returns how high all of it is. It is asked again whenever something on the page changes its size.
        /// </summary>
        public Func<float, float, bool, float> Fit;
        private bool _wide, _fitting;
        private float _covered;

        public PosePageView() : base(ScrollViewMode.Vertical)
        {
            AddToClassList("pe-page");
            horizontalScrollerVisibility = verticalScrollerVisibility = ScrollerVisibility.Hidden;
            contentContainer.AddToClassList("pe-page__content");
            Left.AddToClassList("pe-page__left");
            Right.AddToClassList("pe-page__right");
            Add(Left);
            Add(Right);
            RegisterCallback<GeometryChangedEvent>(_ => Arrange());
        }

        /// <summary>After everything is on the page: what changes its size there has the rest arranged again.</summary>
        public PosePageView Watch()
        {
            foreach (var side in new[] { Left, Right })
                foreach (var part in side.Children()) part.RegisterCallback<GeometryChangedEvent>(_ => Arrange());
            return this;
        }

        public bool Wide
        {
            set
            {
                if (_wide == value) return;
                _wide = value;
                EnableInClassList("pe-page--wide", value);
                Arrange();
            }
        }

        /// <summary>
        /// How much of the page's lower end something lies on. It can be scrolled that much further then, past its last row;
        /// nothing on it moves for that or gets another size.
        /// </summary>
        public float Covered
        {
            set
            {
                if (_covered == value) return;
                _covered = value;
                Arrange();
            }
        }

        /// <summary>Works the heights out anew.</summary>
        public void Arrange()
        {
            float width = layout.width, height = layout.height;
            if (Fit == null || _fitting || !(width > 1f) || !(height > 1f)) return;
            _fitting = true;
            float needed = Fit(width, height, _wide);
            bool scrolls = needed > height + 0.5f;
            if (!scrolls) needed = height;
            // Below the parts, not in them: beside each other they are as high as the page.
            contentContainer.style.height = needed + _covered;
            contentContainer.style.paddingBottom = _covered;
            // Decided here and for the whole width: left to the ScrollView, a bar that makes the page narrower could come and go for ever.
            // What is covered alone gets none, or the page would get narrower with the line that covers it: the mouse wheel scrolls without one.
            verticalScrollerVisibility = scrolls ? ScrollerVisibility.AlwaysVisible : ScrollerVisibility.Hidden;
            float last = needed + _covered - height;
            if (scrollOffset.y > last) scrollOffset = new Vector2(0f, last);
            _fitting = false;
        }
    }
}
