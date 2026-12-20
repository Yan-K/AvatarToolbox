using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>A name, its control and the buttons behind it, which go below the control where there is no room beside it.</summary>
	internal class SceneWrapLine : VisualElement
	{
		protected readonly VisualElement Buttons = YanKUI.Box("ysc-wrap__buttons");

		protected SceneWrapLine(string text, VisualElement control)
		{
			AddToClassList("ysc-wrap");
			Add(YanKUI.Row(text, control));
			Add(Buttons);
		}

		/// <summary>
		/// Does it as soon as an element that is about to show is laid out, if that is within a second or so. Not by its
		/// GeometryChangedEvent: there is none when it was hidden and shown again before the next layout.
		/// </summary>
		public static void WhenShown(VisualElement element, Action act)
		{
			int tries = 0;
			element.schedule.Execute(() =>
			{
				tries++;
				if (element.resolvedStyle.display == DisplayStyle.None || !(element.layout.height > 0f)) return;
				tries = 1000;
				act();
			}).Every(10).Until(() => tries > 100);
		}
	}

	/// <summary>Where a name is typed: Enter or Save takes it, Esc or Cancel does not.</summary>
	internal sealed class SceneNameLine : SceneWrapLine
	{
		private readonly TextField _field;
		private readonly Button _save;

		public event Action<string> Saved;
		public event Action Cancelled;

		public SceneNameLine() : this(new TextField()) { }

		private SceneNameLine(TextField field) : base(YanKLocalization.L("scPresetName", "Name"), field)
		{
			AddToClassList("ysc-wrap--name");
			_field = field;
			_field.AddToClassList("ysc-name");
			_save = YanKUI.Button(null, YanKLocalization.L("scSave", "Save"), Save);
			Buttons.Add(_save);
			Buttons.Add(YanKUI.Button(null, YanKLocalization.L("scCancel", "Cancel"), () => Cancelled?.Invoke()));
			_field.RegisterValueChangedCallback(_ => Check());
			_field.RegisterCallback<KeyDownEvent>(e =>
			{
				bool enter = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter;
				if (!enter && e.keyCode != KeyCode.Escape) return;
				e.StopPropagation();
				if (enter) Save();
				else Cancelled?.Invoke();
			}, TrickleDown.TrickleDown);
		}

		/// <summary>Starts with a name, all of it selected.</summary>
		public void Open(string name)
		{
			_field.SetValueWithoutNotify(name ?? string.Empty);
			Check();
			// Not before it shows: until then it can't take the focus.
			WhenShown(this, () =>
			{
				_field.Focus();
				_field.SelectAll();
			});
		}

		private void Check() => _save.SetEnabled(!string.IsNullOrWhiteSpace(_field.value));

		private void Save()
		{
			if (!string.IsNullOrWhiteSpace(_field.value)) Saved?.Invoke(_field.value.Trim());
		}
	}

	/// <summary>One that can be removed: what it is, and what the user reads.</summary>
	internal readonly struct SceneRemovable
	{
		public readonly object Key;
		public readonly string Name;

		public SceneRemovable(object key, string name)
		{
			Key = key;
			Name = name;
		}
	}

	/// <summary>
	/// A line for cameras, presets or profiles: the one in use and a list of all of them, Add New, Remove. Below it opens either
	/// the name of a new one, or the list of those that can be removed, to tick as many as the user wants.
	/// </summary>
	internal sealed class ScenePresetLine : VisualElement
	{
		private sealed class Line : SceneWrapLine
		{
			public Line(string text, VisualElement control, IEnumerable<VisualElement> buttons) : base(text, control)
			{
				AddToClassList("ysc-lists");
				foreach (var button in buttons) Buttons.Add(button);
			}
		}

		private readonly Button _add, _remove, _confirm;
		private readonly SceneNameLine _name = new SceneNameLine();
		private readonly VisualElement _panel, _list = new VisualElement();
		private readonly Func<List<SceneRemovable>> _removable;
		private readonly string _nothing;
		private readonly HashSet<object> _ticked = new HashSet<object>();
		/// <summary>What the panel lists; null = it is closed.</summary>
		private List<SceneRemovable> _listed;

		/// <summary>The name of a new one; it is closed before either.</summary>
		public event Action<string> Saved;
		public event Action Cancelled;

		/// <summary>The button that shows the one in use.</summary>
		public readonly Button Open;

		/// <param name="open">Opens the list below the rectangle.</param>
		/// <param name="add">Asks for the name of a new one, see <see cref="OpenName"/>.</param>
		/// <param name="removable">Those that can be removed; only asked for while the user looks at them.</param>
		/// <param name="nothing">What to write when there are none.</param>
		/// <param name="remove">Removes the ticked ones; false when they are still there and the panel should stay.</param>
		/// <param name="more">Buttons before Add New.</param>
		public ScenePresetLine(string text, Action<Rect> open, Action add, Func<List<SceneRemovable>> removable, string nothing, Func<List<object>, bool> remove, params VisualElement[] more)
		{
			_removable = removable;
			_nothing = nothing;
			Open = Picker(open);
			_add = YanKUI.Button(null, YanKLocalization.L("scAddNewPreset", "Add New"), add);
			_remove = YanKUI.Button(null, YanKLocalization.L("scRemove", "Remove"), () => ShowPanel(_listed == null));
			_confirm = YanKUI.Button(null, string.Empty, () =>
			{
				if (remove(_listed.Select(r => r.Key).Where(_ticked.Contains).ToList())) ShowPanel(false);
			});
			_panel = YanKUI.Box("ysc-remove",
				YanKUI.Text(YanKLocalization.L("scRemovePickTitle", "Select items to remove"), "yk-strong"), _list,
				YanKUI.Line(_confirm, YanKUI.Button(null, YanKLocalization.L("scCancel", "Cancel"), () => ShowPanel(false))));
			_name.Cancelled += () =>
			{
				CloseName();
				Cancelled?.Invoke();
			};
			_name.Saved += typed =>
			{
				CloseName();
				Saved?.Invoke(typed);
			};
			AddToClassList("ysc-above");
			Add(new Line(text, Open, more.Append(_add).Append(_remove)));
			Add(_name);
			Add(_panel);
			CloseName();
			ShowPanel(false);
		}

		public void Set(string current)
		{
			YanKUI.SetText(Open, current);
			Open.tooltip = current;
		}

		// ── The name ──

		public void OpenName(string name)
		{
			ShowPanel(false);
			ShowName(true);
			_name.Open(name);
			Reveal(_name);
		}

		public void CloseName() => ShowName(false);

		private void ShowName(bool on)
		{
			YanKUI.Show(_name, on);
			_add.SetEnabled(!on);
			_remove.SetEnabled(!on);
		}

		// ── What can be removed ──

		private void ShowPanel(bool on)
		{
			_listed = null;
			_ticked.Clear();
			YanKUI.Show(_panel, on);
			if (!on) return;
			List(_removable());
			Reveal(_panel);
		}

		/// <summary>Scrolls to what just opened: below the end of the window nobody would see it.</summary>
		private static void Reveal(VisualElement opened) =>
			SceneWrapLine.WhenShown(opened, () => opened.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(opened));

		/// <summary>Lists them again when there are others. To be called now and then; does nothing while the panel is closed.</summary>
		public void RefreshRemovable()
		{
			if (_listed == null) return;
			var now = _removable();
			bool same = now.Count == _listed.Count;
			for (int i = 0; same && i < now.Count; i++) same = Equals(now[i].Key, _listed[i].Key) && now[i].Name == _listed[i].Name;
			if (!same) List(now);
		}

		private void List(List<SceneRemovable> removable)
		{
			_listed = removable;
			_ticked.IntersectWith(removable.Select(r => r.Key));
			_list.Clear();
			foreach (var item in removable)
			{
				object key = item.Key;
				_list.Add(YanKUI.Check(item.Name, _ticked.Contains(key), on =>
				{
					if (on) _ticked.Add(key);
					else _ticked.Remove(key);
					Count();
				}));
			}
			if (removable.Count == 0 && _nothing != null) _list.Add(YanKUI.Text(_nothing, "ysc-note__text"));
			Count();
		}

		private void Count()
		{
			YanKUI.SetText(_confirm, string.Format(YanKLocalization.L("scRemoveSelected", "Remove {0} selected"), _ticked.Count));
			_confirm.SetEnabled(_ticked.Count > 0);
		}

		/// <summary>A wide button that shows what is picked and opens a list.</summary>
		public static Button Picker(Action<Rect> open)
		{
			Button button = null;
			button = YanKUI.Button(null, string.Empty, () => open(button.worldBound));
			button.AddToClassList("ysc-wide");
			var arrow = new YanKIcon("down", 9f);
			arrow.AddToClassList("yk-button__arrow");
			button.Add(arrow);
			return button;
		}
	}
}
