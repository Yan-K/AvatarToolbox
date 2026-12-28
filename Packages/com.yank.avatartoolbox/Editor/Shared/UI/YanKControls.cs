using System;
using System.Globalization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YanK.PoseEditor;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>Underlined tabs for the pages of a window.</summary>
	public sealed class YanKTabs : VisualElement
	{
		private readonly Button[] _tabs;

		public event Action<int> Picked;

		public YanKTabs(params (string icon, string text)[] tabs)
		{
			AddToClassList("yk-tabs");
			_tabs = new Button[tabs.Length];
			for (int i = 0; i < tabs.Length; i++)
			{
				int index = i;
				_tabs[i] = YanKUI.Button(tabs[i].icon, tabs[i].text, () => Picked?.Invoke(index), null, 15f);
				_tabs[i].AddToClassList("yk-tab");
				Add(_tabs[i]);
				var tab = _tabs[i];
				tab.RegisterCallback<GeometryChangedEvent>(_ => Fit(tab));
				tab.Q<Label>().RegisterCallback<GeometryChangedEvent>(_ => Fit(tab));
			}
		}

		/// <summary>
		/// Unity measures bold Japanese, Chinese and Korean too narrow and then cuts a text that has room. So a text is only cut
		/// where it really is too long.
		/// </summary>
		private static void Fit(Button tab)
		{
			var label = tab.Q<Label>();
			float wide = label.MeasureTextSize(label.text, 0f, MeasureMode.Undefined, 0f, MeasureMode.Undefined).x;
			tab.EnableInClassList("yk-tab--fits", wide * 1.2f + 19f < tab.contentRect.width);
		}

		/// <summary>One tab, to write another text on it.</summary>
		public Button At(int index) => _tabs[index];

		/// <summary>Which one is lit; does not call <see cref="Picked"/>.</summary>
		public void Set(int index)
		{
			for (int i = 0; i < _tabs.Length; i++) YanKUI.SetOn(_tabs[i], i == index);
		}
	}

	/// <summary>A few choices side by side, one of them lit.</summary>
	public sealed class YanKChoice : VisualElement
	{
		private readonly Button[] _buttons;

		public event Action<int> Picked;

		public YanKChoice(params string[] names)
		{
			AddToClassList("yk-segment");
			AddToClassList("yk-segment--wide");
			_buttons = new Button[names.Length];
			for (int i = 0; i < names.Length; i++)
			{
				int index = i;
				_buttons[i] = YanKUI.Button(null, names[i], () => Picked?.Invoke(index), names[i]);
				Add(_buttons[i]);
			}
			_buttons[0].AddToClassList("yk-segment__first");
			_buttons[names.Length - 1].AddToClassList("yk-segment__last");
		}

		public Button At(int index) => _buttons[index];

		public void Set(int index)
		{
			for (int i = 0; i < _buttons.Length; i++) YanKUI.SetOn(_buttons[i], i == index);
		}
	}

	/// <summary>A block that opens and closes by its title, and stays as the user left it.</summary>
	public sealed class YanKFold : VisualElement
	{
		private readonly VisualElement _body = new VisualElement(), _after = new VisualElement();
		private readonly string _key;

		public event Action<bool> Opened;

		/// <param name="key">The EditorPrefs key it is kept under; null = not kept.</param>
		public YanKFold(string title, string key, bool open = true)
		{
			_key = key;
			AddToClassList("yk-block");
			var opener = new Button(() => IsOpen = !IsOpen);
			opener.AddToClassList("yk-fold__opener");
			opener.Add(Arrow("right", "yk-fold__open"));
			opener.Add(Arrow("down", "yk-fold__close"));
			opener.Add(YanKUI.Text(title, "yk-title__text"));
			_after.AddToClassList("yk-fold__after");
			hierarchy.Add(YanKUI.Box("yk-title", opener, _after));
			_body.AddToClassList("yk-fold__body");
			hierarchy.Add(_body);
			Put(key != null ? EditorPrefs.GetBool(key, open) : open);
		}

		public override VisualElement contentContainer => _body;

		/// <summary>For buttons at the end of the title's line.</summary>
		public VisualElement After => _after;

		public bool IsOpen
		{
			get => !ClassListContains("yk-fold--closed");
			set
			{
				if (IsOpen == value) return;
				Put(value);
				if (_key != null) EditorPrefs.SetBool(_key, value);
				Opened?.Invoke(value);
			}
		}

		private static YanKIcon Arrow(string icon, string className)
		{
			var arrow = new YanKIcon(icon, 10f);
			arrow.AddToClassList(className);
			return arrow;
		}

		private void Put(bool open) => EnableInClassList("yk-fold--closed", !open);
	}

	/// <summary>
	/// A short bar below something whose height the user sets. It only tells what the mouse asks for: how much of it there is room
	/// for, and what is kept, is up to the tool.
	/// </summary>
	public sealed class YanKGrip : VisualElement
	{
		// So much the mouse may slip in a click.
		private const float kSlip = 3f;
		private readonly Func<float> _height;
		private float _from, _start;
		private bool _dragging;

		/// <summary>The height the mouse asks for at every step of a drag, however low or high; then that the drag is over.</summary>
		public event Action<float> Dragged;
		public event Action Ended;
		/// <summary>A double-click.</summary>
		public event Action ResetRequested;

		/// <param name="height">How high it is now; asked when a drag begins.</param>
		public YanKGrip(Func<float> height)
		{
			_height = height;
			AddToClassList("yk-grip");
			var bar = YanKUI.Box("yk-grip__bar");
			bar.pickingMode = PickingMode.Ignore;
			Add(bar);
			RegisterCallback<PointerDownEvent>(Press);
			RegisterCallback<PointerMoveEvent>(Move);
			RegisterCallback<PointerUpEvent>(e =>
			{
				if (!this.HasPointerCapture(e.pointerId)) return;
				e.StopPropagation();
				this.ReleasePointer(e.pointerId);
			});
			RegisterCallback<PointerCaptureOutEvent>(_ => End());
		}

		private void Press(PointerDownEvent e)
		{
			if (e.button != 0) return;
			e.StopPropagation();
			if (e.clickCount == 2)
			{
				ResetRequested?.Invoke();
				return;
			}
			_from = e.position.y;
			_start = _height();
			this.CapturePointer(e.pointerId);
		}

		private void Move(PointerMoveEvent e)
		{
			if (!this.HasPointerCapture(e.pointerId)) return;
			float way = e.position.y - _from;
			if (!_dragging && Mathf.Abs(way) < kSlip) return;
			_dragging = true;
			// The bar may stay behind the mouse, which then is no longer on it.
			AddToClassList("yk-grip--dragged");
			Dragged?.Invoke(_start + way);
		}

		private void End()
		{
			if (!_dragging) return;
			_dragging = false;
			RemoveFromClassList("yk-grip--dragged");
			Ended?.Invoke();
		}
	}

	/// <summary>Unity's object field that shows only the object's name, not its type behind it.</summary>
	public sealed class YanKField : ObjectField
	{
		private readonly Label _name;
		private readonly string _none;

		public YanKField(Type type, bool sceneObjects, string none, Action<Object> picked = null)
		{
			objectType = type;
			allowSceneObjects = sceneObjects;
			_none = none;
			AddToClassList("yk-field");
			_name = new Label { pickingMode = PickingMode.Ignore };
			_name.AddToClassList("yk-name");
			(this.Q(className: "unity-object-field-display") ?? this).Add(_name);
			Write();
			if (picked != null) this.RegisterValueChangedCallback(e => picked(e.newValue));
		}

		public override void SetValueWithoutNotify(Object newValue)
		{
			base.SetValueWithoutNotify(newValue);
			Write();
		}

		private void Write()
		{
			// The base class sets a value before there is a name.
			if (_name == null) return;
			_name.text = value != null ? value.name : _none;
			EnableInClassList("yk-field--none", value == null);
		}
	}

	/// <summary>An object that can only be looked at: its picture and name. A click shows where it is, a double-click selects it.</summary>
	public sealed class YanKObject : VisualElement
	{
		private readonly Image _picture = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
		private readonly Label _name = new Label { pickingMode = PickingMode.Ignore };
		private Object _object;

		public YanKObject(Object shown = null)
		{
			AddToClassList("yk-object");
			_picture.AddToClassList("yk-object__picture");
			_name.AddToClassList("yk-name");
			Add(_picture);
			Add(_name);
			RegisterCallback<ClickEvent>(e =>
			{
				if (_object == null) return;
				if (e.clickCount == 2) Selection.activeObject = _object;
				else EditorGUIUtility.PingObject(_object);
			});
			Set(shown);
		}

		public void Set(Object shown)
		{
			_object = shown;
			_picture.image = shown != null ? AssetPreview.GetMiniThumbnail(shown) : null;
			_name.text = shown != null ? shown.name : string.Empty;
			tooltip = shown != null ? shown.name : null;
		}
	}

	/// <summary>
	/// A slider's line and knob, filled from its resting place, as Pose Editor's. Beside the knob it jumps, on it it waits to be
	/// dragged; Shift drags finely, Esc takes the drag back, double-click or Delete asks for a reset.
	/// </summary>
	public sealed class YanKBar : VisualElement
	{
		private const float kEdge = 6f, kGrab = 8f;
		private readonly float _min, _max, _rest;
		private float _value, _free, _last, _from;
		private int _pointer;
		private bool _dragging, _byKey, _hot, _keys;

		/// <summary>The value at every step of a drag; then one of the other two.</summary>
		public event Action<float> Dragged;
		public event Action Ended, Cancelled;
		public event Action ResetRequested;

		public YanKBar(float min, float max, float rest)
		{
			_min = min;
			_max = max;
			_rest = _value = rest;
			focusable = true;
			AddToClassList("yk-bar");
			generateVisualContent += context =>
			{
				if (contentRect.width > 1f && contentRect.height > 1f) Draw(context.painter2D);
			};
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
				if (_byKey && Way(e.keyCode) != 0f) End();
			});
			RegisterCallback<BlurEvent>(_ =>
			{
				_keys = false;
				MarkDirtyRepaint();
				if (_byKey) End();
			});
			RegisterCallback<DetachFromPanelEvent>(_ => End());
			// The arrows move the knob, not the focus.
			RegisterCallback<NavigationMoveEvent>(e =>
			{
				if (e.direction == NavigationMoveEvent.Direction.Left || e.direction == NavigationMoveEvent.Direction.Right) e.StopPropagation();
			});
		}

		public bool IsDragging => _dragging;

		/// <summary>Not while the user has hold of it.</summary>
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
		private static float Way(KeyCode key) => key == KeyCode.LeftArrow ? -1f : key == KeyCode.RightArrow ? 1f : 0f;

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
			_keys = false;
			e.StopPropagation();
			if (e.clickCount == 2)
			{
				ResetRequested?.Invoke();
				return;
			}
			this.CapturePointer(_pointer = e.pointerId);
			_last = e.localPosition.x;
			if (Mathf.Abs(_last - XOf(_value)) <= kGrab) return;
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
			float way = Way(e.keyCode);
			_keys = true;
			if (_dragging && e.keyCode == KeyCode.Escape)
			{
				_dragging = _byKey = false;
				_value = _from;
				this.ReleasePointer(_pointer);
				MarkDirtyRepaint();
				Cancelled?.Invoke();
			}
			else if (_dragging && !_byKey) return;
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
			else if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) ResetRequested?.Invoke();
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
			MarkDirtyRepaint();
			Ended?.Invoke();
		}

		private void Draw(Painter2D painter)
		{
			float y = Mathf.Round(contentRect.height / 2f), from = XOf(_rest), to = XOf(_value);
			painter.Line(new Vector2(kEdge, y), new Vector2(kEdge + Span, y), PoseColors.Track, 3f);
			if (Mathf.Abs(to - from) > 0.5f) painter.Line(new Vector2(from, y), new Vector2(to, y), PoseColors.Fill, 3f);
			if (_rest > _min && _rest < _max) painter.Line(new Vector2(Mathf.Round(from), y - 3.5f), new Vector2(Mathf.Round(from), y + 3.5f), PoseColors.Tick, 1f);
			painter.Knob(new Vector2(to, y), 5.5f, _hot || _dragging || _keys, null);
		}
	}

	/// <summary>A row with a name, a slider and its number, which can be typed in.</summary>
	public sealed class YanKSlider : VisualElement
	{
		private readonly YanKBar _bar;
		private readonly TextField _number;
		private readonly int _digits;
		private readonly string _unit;
		private readonly float _scale;
		private bool _typing;

		/// <summary>The value the user wants; then that the drag is over, or taken back (to the value the bar has again).</summary>
		public event Action<float> Changed;
		public event Action Ended;
		public event Action<float> Cancelled;
		public event Action ResetRequested;

		/// <param name="text">null = no name, only the slider.</param>
		/// <param name="rest">Where it is filled from, and where a reset goes.</param>
		/// <param name="scale">What the value is multiplied with to be written: 100 for a percentage of 0 … 1.</param>
		/// <param name="free">A typed number may go past the ends.</param>
		public YanKSlider(string text, float min, float max, float rest, int digits = 2, string unit = "", float scale = 1f, bool free = false)
		{
			_digits = digits;
			_unit = unit ?? string.Empty;
			_scale = scale;
			AddToClassList("yk-row");
			AddToClassList("yk-slider");
			if (text != null)
			{
				var label = YanKUI.Text(text, "yk-row__label");
				label.tooltip = text;
				Add(label);
			}
			Add(_bar = new YanKBar(min, max, rest));
			_number = new TextField { isDelayed = true };
			_number.AddToClassList("yk-number");
			Add(_number);
			Write(rest);

			_bar.Dragged += value =>
			{
				Write(value);
				Changed?.Invoke(value);
			};
			_bar.Ended += () => Ended?.Invoke();
			_bar.Cancelled += () =>
			{
				Write(_bar.Value);
				Cancelled?.Invoke(_bar.Value);
			};
			_bar.ResetRequested += () =>
			{
				if (ResetRequested != null) ResetRequested();
				else Take(rest);
			};
			_number.RegisterCallback<FocusInEvent>(_ => _typing = true);
			_number.RegisterCallback<FocusOutEvent>(_ =>
			{
				_typing = false;
				// 2022.3 only takes what was typed after this event: written over now, it would be lost.
				_number.schedule.Execute(() => Write(_bar.Value));
			});
			_number.RegisterValueChangedCallback(e =>
			{
				e.StopPropagation();
				// Only as it changed from what was shown: a number is rounded, and leaving the field must not round the value.
				if (e.newValue == e.previousValue || !Read(e.newValue, out float value)) return;
				Take(free ? value : Mathf.Clamp(value, min, max));
			});
			// Esc puts the old text back, and the text inside the field tells about that too: it would be taken as a typed number.
			// Stopped here and not on the field, as 2022.3 hands the field that event as its own.
			RegisterCallback<ChangeEvent<string>>(e =>
			{
				if (e.target != _number) e.StopPropagation();
			}, TrickleDown.TrickleDown);
		}

		public float Value => _bar.Value;
		public bool IsDragging => _bar.IsDragging;

		/// <summary>The value to show; not while the user drags it.</summary>
		public void Set(float value)
		{
			if (_bar.IsDragging) return;
			_bar.Value = value;
			Write(value);
		}

		/// <summary>One change that is done at once.</summary>
		private void Take(float value)
		{
			_bar.Value = value;
			_number.SetValueWithoutNotify(Written(value));
			Changed?.Invoke(value);
			Ended?.Invoke();
		}

		private void Write(float value)
		{
			if (!_typing) _number.SetValueWithoutNotify(Written(value));
		}

		private string Written(float value)
		{
			double number = Math.Round(value * _scale, _digits);
			// No "-0".
			return (number == 0d ? 0d : number).ToString("F" + _digits, CultureInfo.InvariantCulture) + _unit;
		}

		private bool Read(string text, out float value)
		{
			value = 0f;
			text = (text ?? string.Empty).Trim();
			if (_unit.Length > 0 && text.EndsWith(_unit.Trim(), StringComparison.Ordinal)) text = text.Substring(0, text.Length - _unit.Trim().Length);
			if (!float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float number) || float.IsNaN(number) || float.IsInfinity(number)) return false;
			value = number / _scale;
			return true;
		}
	}
}
