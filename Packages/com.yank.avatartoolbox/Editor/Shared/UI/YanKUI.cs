using System;
using System.Collections;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>
	/// The pieces every Yan-K tool is built from, as in Pose Editor: a head of 21 px lines, underlined tabs, pages of blocks
	/// with thin lines between them, and a foot with the main action. The looks are in YanKUI.uss.
	/// </summary>
	public static class YanKUI
	{
		/// <summary>YanKUI.uss, wherever the toolbox was installed.</summary>
		private const string kSheet = "5f0c7f0f3b7e4d0c9a41d2b86e7a1c35";

		/// <summary>Gives an element, and all that is in it, the toolbox's look.</summary>
		public static void Style(VisualElement root)
		{
			root.AddToClassList("yk-root");
			root.EnableInClassList("yk-light", !EditorGUIUtility.isProSkin);
			AddSheet(root, kSheet);
		}

		/// <summary>A tool's own style sheet, for what only that tool has. By its GUID: the toolbox may be installed anywhere.</summary>
		public static void AddSheet(VisualElement root, string guid)
		{
			var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guid));
			if (sheet != null && !root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);
		}

		// ── Boxes and texts ──

		public static VisualElement Box(string className, params VisualElement[] children)
		{
			var box = new VisualElement();
			box.AddToClassList(className);
			foreach (var child in children)
				if (child != null) box.Add(child);
			return box;
		}

		/// <summary>What the tool works on and how, above the tabs or the page.</summary>
		public static VisualElement Head(params VisualElement[] lines) => Box("yk-head", lines);
		/// <summary>One line of controls, 21 px high, with even gaps.</summary>
		public static VisualElement Line(params VisualElement[] children) => Box("yk-line", children);
		/// <summary>The bar at the lower end: one line, the main action on the right.</summary>
		public static VisualElement Foot(params VisualElement[] children) => Box("yk-foot", Line(children));
		/// <summary>Part of a page, with a thin line above it.</summary>
		public static VisualElement Block(params VisualElement[] children) => Box("yk-block", children);
		/// <summary>Takes the room that is left in a line.</summary>
		public static VisualElement Space() => Box("yk-space");

		public static Label Text(string text, string className = "yk-text")
		{
			var label = new Label(text);
			label.AddToClassList(className);
			return label;
		}

		/// <summary>A bold title of a block, and what stands at the end of its line.</summary>
		public static VisualElement Title(string text, params VisualElement[] after)
		{
			var title = Box("yk-title", Text(text, "yk-title__text"));
			foreach (var child in after) title.Add(child);
			return title;
		}

		/// <summary>A name and its control, the control as wide as in every other row.</summary>
		public static VisualElement Row(string text, VisualElement control, params VisualElement[] after)
		{
			var label = Text(text, "yk-row__label");
			label.tooltip = text;
			control.AddToClassList(control is Toggle ? "yk-row__toggle" : "yk-row__control");
			var row = Box("yk-row", label, control);
			foreach (var child in after) row.Add(child);
			return row;
		}

		/// <summary>Where there is nothing yet: a large icon, one line, and what can be done about it.</summary>
		public static VisualElement Empty(string icon, string text, params VisualElement[] children)
		{
			var empty = Box("yk-empty", new YanKIcon(icon, 56f), Text(text, "yk-empty__text"));
			foreach (var child in children) empty.Add(child);
			return empty;
		}

		// ── Buttons ──

		/// <summary>A button with an icon, a text, or both.</summary>
		public static Button Button(string icon, string text, Action clicked, string tip = null, float size = 13f)
		{
			var button = new Button(clicked) { tooltip = tip };
			button.AddToClassList("yk-button");
			if (icon != null)
			{
				var picture = new YanKIcon(icon, size);
				button.Add(picture);
				button.RegisterCallback<PointerEnterEvent>(_ => picture.MarkDirtyRepaint());
				button.RegisterCallback<PointerLeaveEvent>(_ => picture.MarkDirtyRepaint());
			}
			if (text == null) return button;
			var label = Text(text, "yk-button__text");
			label.EnableInClassList("yk-button__after", icon != null);
			button.Add(label);
			return button;
		}

		/// <summary>Only an icon, with no frame until the mouse is on it.</summary>
		public static Button Flat(string icon, Action clicked, string tip, float size = 13f)
		{
			var button = Button(icon, null, clicked, tip, size);
			button.AddToClassList("yk-button--flat");
			return button;
		}

		/// <summary>The one thing the tool is for.</summary>
		public static Button Primary(string icon, string text, Action clicked, string tip = null)
		{
			var button = Button(icon, text, clicked, tip);
			button.AddToClassList("yk-primary");
			return button;
		}

		/// <summary>A button that opens a menu below it.</summary>
		public static Button Opener(string icon, string text, Func<GenericMenu> menu, string tip = null)
		{
			Button button = null;
			button = Button(icon, text, () => Drop(menu(), button), tip);
			var arrow = new YanKIcon("down", 9f);
			arrow.AddToClassList("yk-button__arrow");
			button.Add(arrow);
			return button;
		}

		/// <summary>Another text on a button made here.</summary>
		public static void SetText(Button button, string text)
		{
			var label = button.Q<Label>(className: "yk-button__text");
			if (label != null) label.text = text;
		}

		/// <summary>Buttons that stand together as one.</summary>
		public static VisualElement Segment(params Button[] buttons)
		{
			var segment = Box("yk-segment", buttons);
			if (buttons.Length == 0) return segment;
			buttons[0].AddToClassList("yk-segment__first");
			buttons[buttons.Length - 1].AddToClassList("yk-segment__last");
			return segment;
		}

		/// <summary>Lit or not. Icons are painted in the colour of the text, so they are painted again.</summary>
		public static void SetOn(VisualElement button, bool on)
		{
			button.EnableInClassList("yk-on", on);
			button.Query<YanKIcon>().ForEach(icon => icon.MarkDirtyRepaint());
		}

		public static void Show(VisualElement element, bool on) => element.EnableInClassList("yk-hidden", !on);

		// ── Small controls ──

		/// <summary>A box to tick with its text behind it.</summary>
		public static Toggle Check(string text, bool value, Action<bool> changed, string tip = null)
		{
			var check = new Toggle { text = text, tooltip = tip };
			check.AddToClassList("yk-check");
			check.SetValueWithoutNotify(value);
			check.RegisterValueChangedCallback(e =>
			{
				if (e.target == check) changed?.Invoke(e.newValue);
			});
			// A Toggle by itself takes no click that began with a modifier key held.
			bool held = false;
			check.RegisterCallback<PointerDownEvent>(e => held = e.ctrlKey || e.shiftKey || e.altKey || e.commandKey, TrickleDown.TrickleDown);
			check.RegisterCallback<ClickEvent>(e =>
			{
				if (e.button == 0 && held && check.enabledInHierarchy) check.value = !check.value;
			});
			return check;
		}

		/// <summary>A search field; every key that changes the text is a new search.</summary>
		public static ToolbarSearchField Search(string value, Action<string> changed)
		{
			var search = new ToolbarSearchField();
			search.AddToClassList("yk-search");
			search.SetValueWithoutNotify(value ?? string.Empty);
			search.RegisterValueChangedCallback(e => changed?.Invoke(e.newValue ?? string.Empty));
			return search;
		}

		/// <summary>
		/// A list that only builds the rows that show, all of one height. A row is used for one item after another: look the item
		/// up when something happens, never keep it from <paramref name="bind"/>. Not inside a ScrollView.
		/// </summary>
		public static ListView List(IList items, float height, Func<VisualElement> make, Action<VisualElement, int> bind)
		{
			var list = new ListView(items, height, make, bind)
			{
				selectionType = SelectionType.None,
				showAlternatingRowBackgrounds = AlternatingRowBackground.None,
				virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
			};
			list.AddToClassList("yk-list");
			return list;
		}

		// ── Dropping ──

		/// <summary>
		/// Takes what is dragged onto an element, except onto an object field or another drop area in it, which takes it itself.
		/// </summary>
		public static void OnDrop(VisualElement area, Func<bool> takes, Action drop)
		{
			bool Elsewhere(EventBase e)
			{
				for (var at = e.target as VisualElement; at != null && at != area; at = at.parent)
					if (at is ObjectField || at.ClassListContains("yk-takes-drops")) return true;
				return false;
			}
			area.AddToClassList("yk-takes-drops");
			// On the way down: a ListView in the area stops these events, also when nothing in it can be reordered.
			area.RegisterCallback<DragUpdatedEvent>(e =>
			{
				bool elsewhere = Elsewhere(e), ours = !elsewhere && takes();
				area.EnableInClassList("yk-drop", ours);
				if (elsewhere) return;
				DragAndDrop.visualMode = ours ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
				e.StopPropagation();
			}, TrickleDown.TrickleDown);
			area.RegisterCallback<DragPerformEvent>(e =>
			{
				area.RemoveFromClassList("yk-drop");
				if (Elsewhere(e) || !takes()) return;
				DragAndDrop.AcceptDrag();
				e.StopPropagation();
				drop();
			}, TrickleDown.TrickleDown);
			area.RegisterCallback<DragLeaveEvent>(_ => area.RemoveFromClassList("yk-drop"));
			area.RegisterCallback<DragExitedEvent>(_ => area.RemoveFromClassList("yk-drop"));
		}

		// ── Menus ──

		/// <summary>Gets the menus in place of the user, for tests: an open menu stops the whole editor.</summary>
		internal static Action<GenericMenu> MenuTaker = null;

		public static void Drop(GenericMenu menu, VisualElement under) => Drop(menu, under.worldBound);

		public static void Drop(GenericMenu menu, Rect place)
		{
			if (menu == null) return;
			if (MenuTaker != null) MenuTaker(menu);
			else menu.DropDown(place);
		}

		/// <summary>A name in a menu: a slash would open another menu.</summary>
		public static GUIContent Item(string name) => new GUIContent(name.Replace('/', '∕'));
	}
}
