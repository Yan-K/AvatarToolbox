using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>The controls of the page: each shows one value of the controller and changes it, with undo.</summary>
	public partial class SceneControllerEditor
	{
		/// <summary>What shows the controller's values, ten times a second: that of the part being built, see <see cref="While"/>.</summary>
		[NonSerialized] private List<Action> _shows;

		/// <summary>Builds a part whose values are only looked at while it is open.</summary>
		private void While(Func<bool> open, Action build)
		{
			var outer = _shows;
			var inner = _shows = new List<Action>();
			build();
			_shows = outer;
			outer.Add(() =>
			{
				if (!open()) return;
				foreach (var show in inner) show();
			});
		}

		/// <summary>Shows a value now and whenever it is another one.</summary>
		private void Follow<T>(Func<T> get, Action<T> show)
		{
			bool shown = false;
			T last = default;
			_shows.Add(() =>
			{
				T now = get();
				if (shown && EqualityComparer<T>.Default.Equals(now, last)) return;
				shown = true;
				last = now;
				show(now);
			});
		}

		/// <summary>One change of the controller, done at once.</summary>
		private void Change(string undo, Action change)
		{
			if (sc == null) return;
			Undo.RecordObject(sc, undo);
			change();
			EditorUtility.SetDirty(sc);
			Refresh();
		}

		/// <summary>A slider. One drag is one undo step, and Esc leaves none.</summary>
		private YanKSlider Slide(string undo, string text, float min, float max, float rest, Func<float> get, Action<float> set, int digits = 2, string unit = "", bool free = false)
		{
			var slider = new YanKSlider(text, min, max, rest, digits, unit, 1f, free);
			SceneController target = null;
			bool held = false;
			int group = 0;
			slider.Changed += value =>
			{
				if (!held)
				{
					held = true;
					target = sc;
					Undo.IncrementCurrentGroup();
					group = Undo.GetCurrentGroup();
				}
				// Another controller may have been picked during the drag.
				if (sc == null || target != sc) return;
				Undo.RecordObject(sc, undo);
				set(value);
				EditorUtility.SetDirty(sc);
			};
			slider.Ended += () =>
			{
				held = false;
				Undo.CollapseUndoOperations(group);
				Refresh();
			};
			slider.Cancelled += value =>
			{
				held = false;
				if (sc != null && target == sc)
				{
					Undo.FlushUndoRecordObjects();
					Undo.RevertAllDownToGroup(group);
					set(value);
				}
				Refresh();
			};
			_shows.Add(() =>
			{
				float now = get();
				if (slider.Value != now) slider.Set(now);
			});
			return slider;
		}

		private YanKChoice Choose(string undo, Func<int> get, Action<int> set, params string[] names)
		{
			var choice = new YanKChoice(names);
			choice.Picked += index =>
			{
				if (sc != null && get() != index) Change(undo, () => set(index));
			};
			Follow(get, choice.Set);
			return choice;
		}

		private ColorField Paint(string undo, Func<Color> get, Action<Color> set)
		{
			var field = new ColorField();
			field.RegisterValueChangedCallback(e => Change(undo, () => set(e.newValue)));
			Follow(get, field.SetValueWithoutNotify);
			return field;
		}

		private YanKField Hold<T>(string undo, bool sceneObjects, Func<T> get, Action<T> set) where T : Object
		{
			var field = new YanKField(typeof(T), sceneObjects, None<T>(), picked => Change(undo, () => set(picked as T)));
			// A deleted object is still the same one, so whether it is there counts too.
			Follow(() => (held: get(), there: get() != null), now => field.SetValueWithoutNotify(now.there ? now.held : null));
			return field;
		}

		/// <summary>In an empty field: what goes into it, as Unity writes it.</summary>
		private static string None<T>() => L("scShadowNone", "None") + " (" + ObjectNames.NicifyVariableName(typeof(T).Name) + ")";

		/// <summary>A row with a choice, which goes below its name where its texts have no room beside it.</summary>
		private static VisualElement ChoiceRow(string text, YanKChoice choice)
		{
			var row = YanKUI.Row(text, choice);
			row.AddToClassList("ysc-choice");
			choice.RegisterCallback<GeometryChangedEvent>(_ =>
			{
				float widest = 0f;
				var texts = choice.Query<Label>().ToList();
				foreach (var label in texts) widest = Mathf.Max(widest, label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x);
				// And the buttons' padding and borders.
				float least = Mathf.Ceil(widest + 10f) * texts.Count;
				if (choice.style.minWidth.value.value != least) choice.style.minWidth = least;
			});
			return row;
		}

		private Toggle Tick(string undo, string text, Func<bool> get, Action<bool> set)
		{
			var check = YanKUI.Check(text, false, on => Change(undo, () => set(on)));
			Follow(get, check.SetValueWithoutNotify);
			return check;
		}

		/// <summary>The switch in a block's title.</summary>
		private Toggle TitleCheck(string undo, string text, Func<bool> get, Action<bool> set)
		{
			var check = Tick(undo, text, get, set);
			check.AddToClassList("ysc-check");
			return check;
		}

		/// <summary>A block with a switch in its title. What is in it only shows while it is on.</summary>
		private VisualElement Section(string undo, string title, Func<bool> get, Action<bool> set, Func<VisualElement[]> parts)
		{
			var body = new VisualElement();
			var block = YanKUI.Block(YanKUI.Box("yk-title", TitleCheck(undo, title, get, set)), body);
			Follow(get, on => YanKUI.Show(body, on));
			While(get, () => AddAll(body, parts()));
			return block;
		}

		/// <summary>One of the window's parts, which opens and closes by its title.</summary>
		private YanKFold Fold(string title, bool open, Action<bool> keep, Func<VisualElement[]> parts)
		{
			var fold = new YanKFold(title, null, open);
			fold.AddToClassList("ysc-fold");
			fold.Opened += on =>
			{
				keep(on);
				RefreshPage();
			};
			While(() => fold.IsOpen, () => AddAll(fold, parts()));
			return fold;
		}

		private static void AddAll(VisualElement into, VisualElement[] parts)
		{
			foreach (var part in parts) into.Add(part);
		}

		/// <summary>An explanation that belongs to what is below or above it.</summary>
		private static VisualElement Note(string text, string icon = null) =>
			YanKUI.Box("ysc-note", icon != null ? new YanKIcon(icon, 15f) : null, YanKUI.Text(text, "ysc-note__text"));
	}
}
