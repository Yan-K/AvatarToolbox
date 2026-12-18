using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>The controls of the pages: each shows one value of the controller and changes it, with undo.</summary>
	public partial class SceneControllerEditor
	{
		/// <summary>What each page does to show the controller's values. The open page's run ten times a second.</summary>
		[NonSerialized] private List<Action>[] _shows;
		[NonSerialized] private int _building;

		/// <summary>On the page that is being built: shows a value now and whenever it is another one.</summary>
		private void Follow<T>(Func<T> get, Action<T> show)
		{
			bool shown = false;
			T last = default;
			_shows[_building].Add(() =>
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
			_shows[_building].Add(() =>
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

		private YanKField Hold<T>(string undo, string none, bool sceneObjects, Func<T> get, Action<T> set) where T : Object
		{
			var field = new YanKField(typeof(T), sceneObjects, none, picked => Change(undo, () => set(picked as T)));
			// A deleted object is still the same one, so whether it is there counts too.
			Follow(() => (held: get(), there: get() != null), now => field.SetValueWithoutNotify(now.there ? now.held : null));
			return field;
		}

		/// <summary>A row in which a choice has some air: its buttons are as high as the row.</summary>
		private static VisualElement ChoiceRow(string text, YanKChoice choice)
		{
			var row = YanKUI.Row(text, choice);
			row.AddToClassList("ysc-spaced");
			return row;
		}

		/// <summary>The switch in a block's title.</summary>
		private Toggle TitleCheck(string undo, string text, Func<bool> get, Action<bool> set)
		{
			var check = YanKUI.Check(text, false, on => Change(undo, () => set(on)));
			check.AddToClassList("ysc-check");
			Follow(get, check.SetValueWithoutNotify);
			return check;
		}

		/// <summary>A block with a switch in its title. What is in it only shows while it is on.</summary>
		private VisualElement Section(string undo, string title, Func<bool> get, Action<bool> set, params VisualElement[] parts)
		{
			var body = new VisualElement();
			foreach (var part in parts) body.Add(part);
			Follow(get, on => YanKUI.Show(body, on));
			return YanKUI.Block(YanKUI.Box("yk-title", TitleCheck(undo, title, get, set)), body);
		}
	}
}
