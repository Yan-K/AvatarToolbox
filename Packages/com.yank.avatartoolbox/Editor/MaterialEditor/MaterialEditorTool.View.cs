using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace YanK
{
	/// <summary>The window: one list for both tabs, the slots' materials or their textures, and what is done to the ticked ones.</summary>
	public partial class MaterialEditorTool
	{
		/// <summary>MaterialEditor.uss.</summary>
		private const string kSheet = "065270a3e0e44d14addf6b47ca34076a";
		private const float kRow = 22f;
		/// <summary>The lines of an entry that belong to the slot itself, from top to bottom. Those below count from 0: what uses it.</summary>
		private const int kName = -3, kActs = -2, kUsers = -1;

		/// <summary>What the list shows of a material or a texture in use.</summary>
		private abstract class Slot
		{
			public bool foldout;
			public bool selected;

			public abstract Object Current { get; }
			public abstract Object Original { get; }
			public abstract Type Kind { get; }
			/// <summary>The shader, or the size.</summary>
			public abstract string Info { get; }
			public abstract int UserCount { get; }
			public abstract string UsedBy { get; }
			/// <summary>How many lines it has below it when it is open: a material can use a texture more than once.</summary>
			public abstract int LineCount { get; }
			public abstract Object UserAt(int line);
			/// <summary>null where the object alone says it.</summary>
			public abstract string PropertyAt(int line);

			public bool IsEdited => Current != Original;
			public bool CanReset => IsEdited && Original != null;
			/// <summary>Only an asset can be cloned.</summary>
			public virtual bool CanClone => Current != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(Current));
		}

		/// <summary>One row. A slot takes two of them, and below them one for each thing that uses it while it is open.</summary>
		private readonly struct Entry
		{
			public readonly Slot Slot;
			public readonly int Line;

			public Entry(Slot slot, int line)
			{
				Slot = slot;
				Line = line;
			}
		}

		private readonly List<Entry> _entries = new List<Entry>();
		private Vector2 scrollPosition;
		private Vector2 textureScrollPosition;

		// Built anew by Build, so never kept over a script reload.
		[NonSerialized] private YanKField _root, _withMaterial, _withTexture;
		[NonSerialized] private Button _clearRoot, _clearWith, _showAll, _rescan, _inspect, _clone, _reset, _replace;
		[NonSerialized] private YanKTabs _tabs;
		[NonSerialized] private VisualElement _bar, _noRoot, _noMaterials, _noTextures;
		[NonSerialized] private Toggle _inactive, _all;
		[NonSerialized] private ToolbarSearchField _search;
		[NonSerialized] private Label _count, _inspecting;
		[NonSerialized] private ListView _list;
		[NonSerialized] private int _polls;
		/// <summary>The one ticked last, where a range with Shift begins.</summary>
		[NonSerialized] private Slot _lastTicked;
		/// <summary>The row below the mouse.</summary>
		[NonSerialized] private Row _pointed;
		/// <summary>The window's width, and whether it is too narrow for the buttons beside "Used by …": they get a row of their own then.</summary>
		[NonSerialized] private float _width;
		[NonSerialized] private bool _stacked;

		private IReadOnlyList<Slot> Slots => currentTab == 0 ? (IReadOnlyList<Slot>)materialSlots : textureSlots;
		private IReadOnlyList<Slot> FilteredSlots => currentTab == 0 ? (IReadOnlyList<Slot>)GetFilteredMaterialSlots() : GetFilteredTextureSlots();
		private bool IsInspecting => currentTab == 1 && inspectedMaterials.Count > 0;
		private string SearchFilter => currentTab == 0 ? materialSearchFilter : textureSearchFilter;

		private static string NameOf(Object thing) => thing != null ? thing.name : string.Empty;

		// ── Building ──

		protected override void Build(VisualElement root)
		{
			KeepScroll();
			YanKUI.AddSheet(root, kSheet);
			root.RegisterCallback<GeometryChangedEvent>(e =>
			{
				_width = e.newRect.width;
				if (IsTooNarrow() != _stacked) RefreshList();
			});

			_root = new YanKField(typeof(Object), true, NoneOf(typeof(Object)), PickRoot);
			_clearRoot = YanKUI.Flat("close", () => PickRoot(null), null, 11f);
			var rootLabel = YanKUI.Text(L("rootObject", "Root Object"), "yme-label");
			rootLabel.AddToClassList("yme-label--root");
			root.Add(YanKUI.Head(YanKUI.Line(rootLabel, _root, _clearRoot)));

			_tabs = new YanKTabs(("material", L("materialMode", "Material Mode")), ("texture", L("textureMode", "Texture Mode")));
			_tabs.Picked += tab =>
			{
				if (tab != currentTab) OpenTab(tab);
			};
			root.Add(_tabs);

			root.Add(Pages(BuildScan(), BuildBatch(), BuildBar(), BuildList(), BuildNoRoot(),
				_noMaterials = YanKUI.Empty("material", L("noMaterials", "No materials found. Drop a GameObject in the Root Object field and scan again.")),
				_noTextures = YanKUI.Empty("texture", L("noTextures", "No textures found. Drop a GameObject or Material in the Root Object field and scan again."))));
		}

		/// <summary>What Unity writes in an empty field: "None (Material)".</summary>
		private static string NoneOf(Type type) => EditorGUIUtility.ObjectContent(null, type).text;

		protected override void Built()
		{
			if (needsRescan)
			{
				needsRescan = false;
				Rescan();
			}
			else RefreshList();
			RefreshUnsavedState();

			// The list can only be scrolled once it knows how high it is.
			EventCallback<GeometryChangedEvent> placed = null;
			var list = _list;
			placed = _ =>
			{
				if (!(list.layout.height > 1f)) return;
				list.UnregisterCallback(placed);
				list.schedule.Execute(() =>
				{
					if (list == _list) ReturnScroll();
				});
			};
			list.RegisterCallback(placed);
		}

		private VisualElement BuildScan()
		{
			_rescan = YanKUI.Button(null, string.Empty, () =>
			{
				// All of the textures again, not only those of the inspected materials. The materials are scanned in both modes:
				// else their list would still be the one from before.
				if (currentTab == 1) inspectedMaterials.Clear();
				Rescan();
				RefreshUnsavedState();
			});
			_rescan.AddToClassList("yme-rescan");
			_inactive = YanKUI.Check(L("includeInactive", "Include Inactive"), includeInactive, SetIncludeInactive,
				L("includeInactiveTooltip", "Also scan what is on objects that are switched off, the next time you rescan"));
			return YanKUI.Block(YanKUI.Line(_rescan, _inactive));
		}

		/// <summary>What is done to all that are ticked.</summary>
		private VisualElement BuildBatch()
		{
			_inspect = YanKUI.Button(null, L("inspect", "Inspect"), InspectSelectedMaterials, L("inspectSelectedTooltip", "Switch to Texture Mode for selected materials"));
			_clone = YanKUI.Button(null, L("clone", "Clone"), () =>
			{
				if (currentTab == 0) ConfirmBatchCloneMaterials();
				else ConfirmBatchCloneTextures();
			}, L("cloneSelectedTooltip", "Clone selected items as new assets"));
			_replace = YanKUI.Button(null, L("replace", "Replace"), () =>
			{
				if (currentTab == 0) ConfirmBatchReplaceMaterials();
				else ConfirmBatchReplaceTextures();
			}, L("replaceSelectedTooltip", "Replace selected items with the batch target"));
			_replace.AddToClassList("yme-replace");
			_reset = YanKUI.Button(null, L("reset", "Reset"), () =>
			{
				if (currentTab == 0) ConfirmBatchResetMaterials();
				else ConfirmBatchResetTextures();
			}, L("resetSelectedTooltip", "Reset selected items to their originals"));

			_withMaterial = new YanKField(typeof(Material), false, NoneOf(typeof(Material)), picked =>
			{
				batchReplaceMaterial = picked as Material;
				RefreshFrame();
			});
			_withTexture = new YanKField(typeof(Texture), false, NoneOf(typeof(Texture)), picked =>
			{
				batchReplaceTexture = picked as Texture;
				RefreshFrame();
			});
			_clearWith = YanKUI.Flat("close", () =>
			{
				if (currentTab == 0) batchReplaceMaterial = null;
				else batchReplaceTexture = null;
				RefreshFrame();
			}, null, 11f);

			var acts = YanKUI.Line(Named(L("batchActions", "Batch Actions")), YanKUI.Box("yme-batch", _inspect, _clone, _replace, _reset));
			acts.AddToClassList("yk-line--wrap");
			acts.AddToClassList("yme-wrap");
			return YanKUI.Block(acts, YanKUI.Line(Named(L("batchReplace", "Batch Replace")), _withMaterial, _withTexture, _clearWith));
		}

		/// <summary>Before a control, all of one width.</summary>
		private static Label Named(string text)
		{
			var label = YanKUI.Text(text, "yme-label");
			label.AddToClassList("yme-label--column");
			return label;
		}

		private VisualElement BuildBar()
		{
			_search = YanKUI.Search(SearchFilter, Search);
			_all = YanKUI.Check(L("selectAll", "Select All"), false, TickAll);
			_count = YanKUI.Text(null, "yme-status__text");
			_count.AddToClassList("yk-dim");
			_inspecting = YanKUI.Text(null, "yme-status__text");
			_showAll = YanKUI.Flat("close", ShowAllTextures, null, 11f);
			var status = YanKUI.Line(_all, YanKUI.Box("yme-status", _count, _inspecting, _showAll));
			status.AddToClassList("yk-line--wrap");
			status.AddToClassList("yme-wrap");
			return _bar = YanKUI.Box("yme-bar", YanKUI.Line(_search), status);
		}

		private VisualElement BuildList() => _list = YanKUI.List(_entries, kRow, () => new Row(this), (row, i) => ((Row)row).Set(i));

		private VisualElement BuildNoRoot()
		{
			_noRoot = YanKUI.Empty("material", L("noRootObject", "Drop a GameObject or Material in the Root Object field above to begin."));
			YanKUI.OnDrop(_noRoot, () => Dragged() != null, () => ChangeRoot(Dragged()));
			return _noRoot;
		}

		private static Object Dragged() => Array.Find(DragAndDrop.objectReferences, o => o is GameObject || o is Material);

		// ── What the user does ──

		private void PickRoot(Object picked)
		{
			if (picked != rootObject && (picked == null || picked is GameObject || picked is Material)) ChangeRoot(picked);
			// Refused, or the user changed their mind.
			_root.SetValueWithoutNotify(rootObject);
		}

		private void OpenTab(int tab)
		{
			KeepScroll();
			currentTab = tab;
			if (tab == 1) ScanTextures();
			else inspectedMaterials.Clear();
			RefreshList();
			ReturnScroll();
		}

		private void ShowAllTextures()
		{
			inspectedMaterials.Clear();
			ScanTextures();
			RefreshList();
		}

		private void Search(string text)
		{
			if (currentTab == 0) materialSearchFilter = text;
			else textureSearchFilter = text;
			RefreshList();
		}

		/// <summary>All of them, also those the search hides.</summary>
		private void TickAll(bool on)
		{
			foreach (var slot in Slots) slot.selected = on;
			if (!on) _lastTicked = null;
			Refresh();
		}

		/// <param name="range">Also all that show between this one and the one ticked last.</param>
		private void Tick(Slot slot, bool on, bool range)
		{
			int from = range && _lastTicked != null ? _entries.FindIndex(e => e.Slot == _lastTicked) : -1, to = _entries.FindIndex(e => e.Slot == slot);
			slot.selected = on;
			if (from >= 0)
				for (int i = Mathf.Min(from, to); i <= Mathf.Max(from, to); i++) _entries[i].Slot.selected = on;
			_lastTicked = slot;
			Refresh();
		}

		private void Open(Slot slot)
		{
			slot.foldout = !slot.foldout;
			RefreshList();
		}

		private void InspectSlot(Slot slot)
		{
			if (slot is MaterialSlot material) Inspect(new[] { material.current });
		}

		private void CloneSlot(Slot slot)
		{
			if (slot is MaterialSlot material) CloneMaterial(material);
			else if (slot is TextureSlot texture) CloneTexture(texture);
		}

		private void ResetSlot(Slot slot)
		{
			if (slot is MaterialSlot material) ResetMaterial(material);
			else if (slot is TextureSlot texture) ResetTexture(texture);
		}

		private void ReplaceSlot(Slot slot, Object picked)
		{
			if (picked == null || picked == slot.Current) return;
			// Scanned again while Unity's picker was open: that slot is no longer in the list.
			if (slot is MaterialSlot material && picked is Material newMaterial && materialSlots.Contains(material)) ReplaceMaterial(material, newMaterial);
			else if (slot is TextureSlot texture && picked is Texture newTexture && textureSlots.Contains(texture)) ReplaceTexture(texture, newTexture);
		}

		// ── Keeping it up to date ──

		/// <summary>What changes outside the window: an object renamed or deleted, a shader switched, an edit made elsewhere.</summary>
		private void OnInspectorUpdate()
		{
			if (_list == null || ++_polls % 5 != 0) return;
			bool had = _noRoot.ClassListContains("yk-hidden");
			if (had != (rootObject != null)) RefreshList();
			else Refresh();
			RefreshUnsavedState();
		}

		/// <summary>Other rows: after a scan, for another tab or search, or when a slot is opened.</summary>
		private void RefreshList()
		{
			if (_list == null) return;
			_stacked = IsTooNarrow();
			_entries.Clear();
			if (rootObject != null)
			{
				foreach (var slot in FilteredSlots)
				{
					_entries.Add(new Entry(slot, kName));
					if (_stacked) _entries.Add(new Entry(slot, kActs));
					_entries.Add(new Entry(slot, kUsers));
					if (!slot.foldout) continue;
					for (int i = 0; i < slot.LineCount; i++) _entries.Add(new Entry(slot, i));
				}
			}
			// An empty list says so in English.
			YanKUI.Show(_list, _entries.Count > 0);
			_list.RefreshItems();
			LightPointed();
			RefreshFrame();
		}

		/// <summary>Whether "Used by …" and the buttons behind it are wider than the window, in this language.</summary>
		private bool IsTooNarrow()
		{
			if (!(_width > 1f)) return _stacked;
			float Wide(string text) => _count.MeasureTextSize(text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
			// Around the texts: the row's edges, the arrow and a scroll bar; then of each button its frame and gap. As in the style sheet.
			float wide = 62f, widest = 0f;
			foreach (string act in currentTab == 0 ? new[] { L("inspect", "Inspect"), L("clone", "Clone"), L("reset", "Reset") } : new[] { L("clone", "Clone"), L("reset", "Reset") })
				wide += Wide(act) + 18f;
			foreach (string users in Slots.Select(s => s.UsedBy).Distinct()) widest = Mathf.Max(widest, Wide(users));
			return wide + widest > _width;
		}

		/// <summary>A slot's rows light up together.</summary>
		private void LightPointed()
		{
			var slot = _pointed?.Pointed;
			_list.Query<Row>().ForEach(row => row.EnableInClassList("yme-item--pointed", slot != null && row.Pointed == slot));
		}

		private void Point(Row row, bool on)
		{
			if (on) _pointed = row;
			else if (_pointed == row) _pointed = null;
			LightPointed();
		}

		/// <summary>After a replace: with a search, other rows can match now.</summary>
		private void RefreshReplaced()
		{
			if (string.IsNullOrEmpty(SearchFilter)) Refresh();
			else RefreshList();
		}

		/// <summary>The same rows with their values of now.</summary>
		private void Refresh()
		{
			if (_list == null) return;
			_list.Query<Row>().ForEach(row => row.Refresh());
			RefreshFrame();
		}

		/// <summary>Everything around the list.</summary>
		private void RefreshFrame()
		{
			if (_list == null) return;
			bool has = rootObject != null, materials = currentTab == 0;
			var slots = Slots;
			int all = has ? slots.Count : 0, ticked = has ? slots.Count(s => s.selected) : 0;

			_root.SetValueWithoutNotify(has ? rootObject : null);
			YanKUI.Show(_clearRoot, has);
			_tabs.Set(currentTab);
			YanKUI.SetText(_rescan, materials ? L("forceScan", "Rescan Materials") : L("rescanTextures", "Rescan Textures"));
			_rescan.tooltip = materials ? L("forceScanTooltip", "Scan the root object hierarchy for materials") : L("rescanTexturesTooltip", "Scan the root object hierarchy for textures");
			_rescan.SetEnabled(has);
			_inactive.SetValueWithoutNotify(includeInactive);

			bool searches = !string.IsNullOrEmpty(SearchFilter);
			YanKUI.Show(_bar, has && (all > 0 || IsInspecting));
			_all.SetEnabled(all > 0);
			_all.SetValueWithoutNotify(all > 0 && ticked == all);
			_all.showMixedValue = ticked > 0 && ticked < all;
			if (_search.value != SearchFilter) _search.SetValueWithoutNotify(SearchFilter);
			_count.text = searches ? string.Format(L("filterStatus", "{0} of {1} shown"), _entries.Count(e => e.Line == kName), all)
				: string.Format(materials ? L("materialsInUse", "{0} Materials in Use") : L("texturesInUse", "{0} Textures in Use"), all);
			// A search hides neither that only some materials are inspected nor the way back.
			YanKUI.Show(_count, searches || !IsInspecting);
			YanKUI.Show(_inspecting, IsInspecting);
			YanKUI.Show(_showAll, IsInspecting);
			if (IsInspecting)
			{
				var names = inspectedMaterials.Where(m => m != null).Select(m => m.name).ToArray();
				_inspecting.text = string.Format(L("inspecting", "Inspecting {0} material(s)"), names.Length);
				_inspecting.tooltip = string.Join("\n", names);
				_showAll.tooltip = L("inspectingTooltip", "Show all textures again");
			}

			YanKUI.Show(_noRoot, !has);
			YanKUI.Show(_noMaterials, has && all == 0 && materials);
			YanKUI.Show(_noTextures, has && all == 0 && !materials);

			YanKUI.Show(_inspect, materials);
			_inspect.SetEnabled(ticked > 0);
			_clone.SetEnabled(has && slots.Any(s => s.selected && s.CanClone));
			_reset.SetEnabled(has && slots.Any(s => s.selected && s.CanReset));
			YanKUI.Show(_withMaterial, materials);
			YanKUI.Show(_withTexture, !materials);
			_withMaterial.SetValueWithoutNotify(batchReplaceMaterial);
			_withTexture.SetValueWithoutNotify(batchReplaceTexture);
			bool with = materials ? batchReplaceMaterial != null : batchReplaceTexture != null;
			YanKUI.Show(_clearWith, with);
			_replace.SetEnabled(ticked > 0 && with);
			YanKUI.SetText(_replace, L("replace", "Replace") + (ticked > 0 ? " " + ticked : string.Empty));
		}

		private void KeepScroll()
		{
			if (_list == null) return;
			var offset = _list.Q<ScrollView>().scrollOffset;
			if (currentTab == 0) scrollPosition = offset;
			else textureScrollPosition = offset;
		}

		/// <summary>The list is one for both tabs, and each is found where it was left.</summary>
		private void ReturnScroll() => _list.Q<ScrollView>().scrollOffset = currentTab == 0 ? scrollPosition : textureScrollPosition;

		// ── A row ──

		/// <summary>Shows one entry after another, so what happens here is for the entry it shows then.</summary>
		private sealed class Row : VisualElement
		{
			private readonly MaterialEditorTool _tool;
			private readonly VisualElement _namePart, _usersPart, _acts, _linePart;
			private readonly Toggle _check;
			private readonly YanKField _field;
			private readonly Label _info, _property;
			private readonly Button _users, _inspect, _clone, _reset;
			private readonly YanKObject _user;
			private int _index = -1;
			/// <summary>Whom the field was last used for. Unity's picker stays open while the list scrolls, and this row may show another by then.</summary>
			private Slot _held;
			/// <summary>Shift was held when the box was pressed.</summary>
			private bool _shift;

			public Row(MaterialEditorTool tool)
			{
				_tool = tool;
				AddToClassList("yk-item");

				RegisterCallback<PointerEnterEvent>(_ => _tool.Point(this, true));
				RegisterCallback<PointerLeaveEvent>(_ => _tool.Point(this, false));

				_check = YanKUI.Check(null, false, on =>
				{
					if (Shown is Slot slot) _tool.Tick(slot, on, _shift);
				});
				_check.RegisterCallback<PointerDownEvent>(e => _shift = e.shiftKey, TrickleDown.TrickleDown);
				_check.RegisterCallback<KeyDownEvent>(_ => _shift = false, TrickleDown.TrickleDown);
				_field = new YanKField(typeof(Material), false, L("ymeMissing", "Missing"), picked =>
				{
					var slot = _held ?? Shown;
					if (slot != null) _tool.ReplaceSlot(slot, picked);
					// Also after None or a refusal.
					Refresh();
				});
				_field.RegisterCallback<PointerDownEvent>(_ => _held = Shown, TrickleDown.TrickleDown);
				_field.RegisterCallback<KeyDownEvent>(_ => _held = Shown, TrickleDown.TrickleDown);
				_field.RegisterCallback<DragPerformEvent>(_ => _held = Shown, TrickleDown.TrickleDown);
				_info = YanKUI.Text(null, "yme-info");
				_info.AddToClassList("yk-dim");
				Add(_namePart = YanKUI.Box("yme-part", _check, _field, _info));

				_users = YanKUI.Button("right", string.Empty, () =>
				{
					if (Shown is Slot slot) _tool.Open(slot);
				}, null, 9f);
				_users.AddToClassList("yk-button--flat");
				_users.AddToClassList("yme-users");
				_inspect = Act(L("inspect", "Inspect"), _tool.InspectSlot, L("inspectTooltip", "Show only this material's textures"));
				_clone = Act(L("clone", "Clone"), _tool.CloneSlot, L("cloneTooltip", "Make a new asset that takes this one's place"));
				_reset = Act(L("reset", "Reset"), _tool.ResetSlot, null);
				Add(_usersPart = YanKUI.Box("yme-part", _users, _acts = YanKUI.Box("yme-acts", _inspect, _clone, _reset)));

				_user = new YanKObject();
				_property = YanKUI.Text(null, "yme-property");
				_property.AddToClassList("yk-dim");
				Add(_linePart = YanKUI.Box("yme-part", _user, _property));
				_linePart.AddToClassList("yme-part--line");
			}

			private Slot Shown => _index >= 0 && _index < _tool._entries.Count && _tool._entries[_index].Line < 0 ? _tool._entries[_index].Slot : null;

			/// <summary>The slot that lights up with this row; not one the list keeps for later.</summary>
			public Slot Pointed => resolvedStyle.display != DisplayStyle.None ? Shown : null;

			private Button Act(string text, Action<Slot> act, string tip) => YanKUI.Button(null, text, () =>
			{
				if (Shown is Slot slot) act(slot);
			}, tip);

			public void Set(int index)
			{
				_index = index;
				Refresh();
			}

			public void Refresh()
			{
				// One the list keeps for later.
				if (_index < 0 || _index >= _tool._entries.Count) return;
				var entry = _tool._entries[_index];
				var slot = entry.Slot;
				bool isSlot = entry.Line < 0;
				YanKUI.Show(_namePart, entry.Line == kName);
				YanKUI.Show(_usersPart, entry.Line == kActs || entry.Line == kUsers);
				YanKUI.Show(_users, entry.Line == kUsers);
				YanKUI.Show(_acts, entry.Line == (_tool._stacked ? kActs : kUsers));
				YanKUI.Show(_linePart, !isSlot);
				EnableInClassList("yme-item--name", entry.Line == kName);
				EnableInClassList("yme-item--users", entry.Line == kUsers);
				EnableInClassList("yme-item--end", _index + 1 == _tool._entries.Count || _tool._entries[_index + 1].Line == kName);
				EnableInClassList("yk-item--edited", isSlot && slot.IsEdited);
				if (!isSlot)
				{
					string property = slot.PropertyAt(entry.Line);
					_user.Set(slot.UserAt(entry.Line));
					_property.text = _property.tooltip = property ?? string.Empty;
					YanKUI.Show(_property, property != null);
					return;
				}

				var current = slot.Current;
				bool isMaterial = slot is MaterialSlot;
				_check.SetValueWithoutNotify(slot.selected);
				_field.objectType = slot.Kind;
				_field.SetValueWithoutNotify(current);
				_field.tooltip = NameOf(current);
				_info.text = _info.tooltip = slot.Info;
				_info.EnableInClassList("yme-info--size", !isMaterial);
				YanKUI.SetText(_users, slot.UsedBy);
				_users.EnableInClassList("yme-users--open", slot.foldout);
				_users.SetEnabled(slot.LineCount > 0);
				YanKUI.Show(_inspect, isMaterial);
				_inspect.SetEnabled(current != null);
				_clone.SetEnabled(slot.CanClone);
				_reset.SetEnabled(slot.CanReset);
				_reset.tooltip = string.Format(L("resetTooltip", "Reset to {0}"), NameOf(slot.Original));
			}
		}
	}
}
