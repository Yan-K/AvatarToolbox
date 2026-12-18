using System;
using UnityEngine;
using UnityEngine.UIElements;
using YanK.PoseEditor;

namespace YanK
{
	/// <summary>Where a name is typed in place: Enter or the tick takes it, Esc or the cross does not.</summary>
	internal sealed class SceneNameLine : VisualElement
	{
		private readonly TextField _field = new TextField();
		private readonly Button _save;

		public event Action<string> Saved;
		public event Action Cancelled;

		public string Text => _field.value;

		public SceneNameLine()
		{
			AddToClassList("yk-line");
			_field.AddToClassList("ysc-name");
			_save = YanKUI.Flat("check", Save, YanKLocalization.L("scSave", "Save"));
			Add(_field);
			Add(_save);
			Add(YanKUI.Flat("close", () => Cancelled?.Invoke(), YanKLocalization.L("scCancel", "Cancel"), 11f));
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
			// Once it shows: an element that doesn't can't take the focus.
			_field.schedule.Execute(() =>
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

	/// <summary>The presets of something: which one is used and the others below it, save a new one, remove the one that shows.</summary>
	internal sealed class ScenePresetLine : VisualElement
	{
		private readonly Button _open, _remove;

		/// <param name="open">Opens the list below the rectangle.</param>
		/// <param name="freeName">What a new one is called until the user types something else.</param>
		public ScenePresetLine(Action<Rect> open, Func<string> freeName, Action<string> save, Action remove, params VisualElement[] more)
		{
			_open = Picker(open);
			_remove = YanKUI.Flat("trash", remove, YanKLocalization.L("scRemove", "Remove"));
			var line = YanKUI.Line(_open);
			var name = new SceneNameLine();

			void Ask(bool on)
			{
				YanKUI.Show(line, !on);
				YanKUI.Show(name, on);
				if (on) name.Open(freeName());
			}

			foreach (var part in more) line.Add(part);
			line.Add(YanKUI.Flat("plus", () => Ask(true), YanKLocalization.L("scAddNewPreset", "Add New")));
			line.Add(_remove);
			name.Cancelled += () => Ask(false);
			name.Saved += text =>
			{
				Ask(false);
				save(text);
			};
			Add(line);
			Add(name);
			Ask(false);
		}

		public void Set(string current, bool canRemove)
		{
			YanKUI.SetText(_open, current);
			_open.tooltip = current;
			_remove.SetEnabled(canRemove);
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

	/// <summary>The kit's icons have no pencil.</summary>
	internal sealed class ScenePencil : VisualElement
	{
		private static readonly PosePath s_outline = new PosePath("M.175 .825L.225 .6L.65 .175L.825 .35L.4 .775Z"), s_band = new PosePath("M.5375 .2875L.7125 .4625");

		public ScenePencil()
		{
			pickingMode = PickingMode.Ignore;
			AddToClassList("yk-icon");
			style.width = 13f;
			style.height = 13f;
			generateVisualContent += context =>
			{
				float size = Mathf.Min(contentRect.width, contentRect.height);
				if (!(size > 1f)) return;
				var frame = new PoseFrame(contentRect.center - Vector2.one * (size / 2f), size);
				context.painter2D.StrokePath(s_outline, frame, resolvedStyle.color, size * 0.088f);
				context.painter2D.StrokePath(s_band, frame, resolvedStyle.color, size * 0.088f);
			};
		}
	}
}
