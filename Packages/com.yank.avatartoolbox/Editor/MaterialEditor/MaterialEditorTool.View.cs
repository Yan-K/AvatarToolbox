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
		/// <summary>Below this width a row has no room for the shader or the size, nor the foot for the buttons' texts.</summary>
		private const float kNarrow = 420f;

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

		/// <summary>One row: a slot, or below an open one a line for what uses it.</summary>
		private readonly struct Entry
		{
			public readonly Slot Slot;
			/// <summary>−1 = the slot itself.</summary>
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
		[NonSerialized] private Button _inactive, _rescan, _filter, _inspect, _clone, _reset, _replace;
		[NonSerialized] private YanKTabs _tabs;
		[NonSerialized] private VisualElement _bar, _noRoot, _noMaterials, _noTextures;
		[NonSerialized] private Toggle _all;
		[NonSerialized] private ToolbarSearchField _search;
		[NonSerialized] private Label _count;
		[NonSerialized] private ListView _list;
		[NonSerialized] private int _polls;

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
			root.RegisterCallback<GeometryChangedEvent>(e => root.EnableInClassList("yme-narrow", e.newRect.width < kNarrow));

			_root = new YanKField(typeof(Object), true, L("rootObject", "GameObject or Material"), PickRoot);
			_inactive = YanKUI.Button(null, L("includeInactive", "Inactive"), () => SetIncludeInactive(!includeInactive), L("includeInactiveTooltip", "Also what is on objects that are switched off"));
			_rescan = YanKUI.Flat("refresh", () =>
			{
				// All of the textures again, not only those of the inspected materials.
				if (currentTab == 1) inspectedMaterials.Clear();
				Rescan();
				RefreshUnsavedState();
			}, L("forceScan", "Rescan"));
			root.Add(YanKUI.Head(YanKUI.Line(_root, _inactive, _rescan)));

			_tabs = new YanKTabs(("material", L("materialMode", "Materials")), ("texture", L("textureMode", "Textures")));
			_tabs.Picked += tab =>
			{
				if (tab != currentTab) OpenTab(tab);
			};
			root.Add(_tabs);

			root.Add(Pages(BuildBar(), BuildList(), BuildNoRoot(),
				_noMaterials = YanKUI.Empty("material", L("noMaterials", "No materials found")),
				_noTextures = YanKUI.Empty("texture", L("noTextures", "No textures found"))));
			root.Add(BuildFoot());
		}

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

		private VisualElement BuildBar()
		{
			_all = YanKUI.Check(null, false, TickAll, L("selectAll", "Select All"));
			_search = YanKUI.Search(SearchFilter, Search);
			_count = YanKUI.Text(null, "yme-count");
			_count.AddToClassList("yk-dim");
			_filter = YanKUI.Button(null, string.Empty, ShowAllTextures);
			_filter.AddToClassList("yk-chip");
			_filter.AddToClassList("yme-filter");
			_filter.AddToClassList("yk-on");
			var close = new YanKIcon("close", 9f);
			close.AddToClassList("yk-button__arrow");
			_filter.Add(close);
			return _bar = YanKUI.Box("yme-bar", YanKUI.Line(_all, _search, _count, _filter));
		}

		private VisualElement BuildList() => _list = YanKUI.List(_entries, kRow, () => new Row(this), (row, i) => ((Row)row).Set(i));

		private VisualElement BuildNoRoot()
		{
			_noRoot = YanKUI.Empty("material", L("noRootObject", "Drop a GameObject or Material here"));
			YanKUI.OnDrop(_noRoot, () => Dragged() != null, () => ChangeRoot(Dragged()));
			return _noRoot;
		}

		private static Object Dragged() => Array.Find(DragAndDrop.objectReferences, o => o is GameObject || o is Material);

		private VisualElement BuildFoot()
		{
			_inspect = YanKUI.Button("search", L("inspect", "Inspect"), InspectSelectedMaterials, L("inspectSelectedTooltip", "Show only the textures of the selected materials"));
			_clone = YanKUI.Button("copy", L("clone", "Clone"), () =>
			{
				if (currentTab == 0) ConfirmBatchCloneMaterials();
				else ConfirmBatchCloneTextures();
			}, L("cloneSelectedTooltip", "Clone selected items as new assets"));
			_reset = YanKUI.Button("reset", L("reset", "Reset"), () =>
			{
				if (currentTab == 0) ConfirmBatchResetMaterials();
				else ConfirmBatchResetTextures();
			}, L("resetSelectedTooltip", "Reset selected items to their originals"));
			foreach (var button in new[] { _inspect, _clone, _reset }) button.AddToClassList("yme-short");

			string none = L("batchReplace", "Replace with…");
			_withMaterial = new YanKField(typeof(Material), false, none, picked =>
			{
				batchReplaceMaterial = picked as Material;
				RefreshFrame();
			});
			_withTexture = new YanKField(typeof(Texture), false, none, picked =>
			{
				batchReplaceTexture = picked as Texture;
				RefreshFrame();
			});
			_withMaterial.AddToClassList("yme-with");
			_withTexture.AddToClassList("yme-with");
			_replace = YanKUI.Primary(null, L("replace", "Replace"), () =>
			{
				if (currentTab == 0) ConfirmBatchReplaceMaterials();
				else ConfirmBatchReplaceTextures();
			}, L("replaceSelectedTooltip", "Replace selected items with the chosen one"));
			return YanKUI.Foot(_inspect, _clone, _reset, YanKUI.Space(), _withMaterial, _withTexture, _replace);
		}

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
			else if (inspectedMaterials.Count > 0)
			{
				inspectedMaterials.Clear();
				texturesScanned = false;
			}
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
			Refresh();
		}

		private void Tick(Slot slot, bool on)
		{
			slot.selected = on;
			RefreshFrame();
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
			_entries.Clear();
			if (rootObject != null)
			{
				foreach (var slot in FilteredSlots)
				{
					_entries.Add(new Entry(slot, -1));
					if (!slot.foldout) continue;
					for (int i = 0; i < slot.LineCount; i++) _entries.Add(new Entry(slot, i));
				}
			}
			// An empty list says so in English.
			YanKUI.Show(_list, _entries.Count > 0);
			_list.RefreshItems();
			RefreshFrame();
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
			YanKUI.SetOn(_inactive, includeInactive);
			_rescan.SetEnabled(has);
			_tabs.SetEnabled(has);
			_tabs.Set(currentTab);
			SetTab(0, L("materialMode", "Materials"), has ? materialSlots.Count : -1);
			SetTab(1, L("textureMode", "Textures"), has && texturesScanned ? textureSlots.Count : -1);

			bool searches = !string.IsNullOrEmpty(SearchFilter);
			YanKUI.Show(_bar, has && (all > 0 || IsInspecting));
			_all.SetEnabled(all > 0);
			_all.SetValueWithoutNotify(all > 0 && ticked == all);
			_all.showMixedValue = ticked > 0 && ticked < all;
			if (_search.value != SearchFilter) _search.SetValueWithoutNotify(SearchFilter);
			YanKUI.Show(_count, searches);
			if (searches)
			{
				int shown = _entries.Count(e => e.Line < 0);
				_count.text = shown + "/" + all;
				_count.tooltip = string.Format(L("filterStatus", "{0} of {1} shown"), shown, all);
			}
			YanKUI.Show(_filter, IsInspecting);
			if (IsInspecting)
			{
				var names = inspectedMaterials.Where(m => m != null).Select(m => m.name).ToArray();
				YanKUI.SetText(_filter, names.Length == 1 ? names[0] : string.Format(L("inspecting", "{0} Materials"), names.Length));
				_filter.tooltip = L("inspectingTooltip", "Only the textures of these materials. Click to show all.") + "\n" + string.Join("\n", names);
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
			_replace.SetEnabled(ticked > 0 && (materials ? batchReplaceMaterial != null : batchReplaceTexture != null));
			YanKUI.SetText(_replace, L("replace", "Replace") + (ticked > 0 ? " " + ticked : string.Empty));
		}

		/// <param name="count">−1 = not known.</param>
		private void SetTab(int index, string text, int count) => YanKUI.SetText(_tabs.At(index), count >= 0 ? text + " " + count : text);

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
			private readonly VisualElement _slotPart, _linePart;
			private readonly Toggle _check;
			private readonly YanKField _field;
			private readonly Label _info, _property;
			private readonly Button _users, _inspect, _clone, _reset;
			private readonly YanKObject _user;
			private int _index = -1;
			/// <summary>Whom the field was last used for. Unity's picker stays open while the list scrolls, and this row may show another by then.</summary>
			private Slot _held;

			public Row(MaterialEditorTool tool)
			{
				_tool = tool;
				AddToClassList("yk-item");

				_check = YanKUI.Check(null, false, on =>
				{
					if (Shown is Slot slot) _tool.Tick(slot, on);
				});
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
				_users = YanKUI.Button("right", string.Empty, () =>
				{
					if (Shown is Slot slot) _tool.Open(slot);
				}, null, 9f);
				_users.AddToClassList("yk-button--flat");
				_users.AddToClassList("yme-users");
				_inspect = Act("search", _tool.InspectSlot, L("inspectTooltip", "Inspect: only this material's textures"));
				_clone = Act("copy", _tool.CloneSlot, L("cloneTooltip", "Clone: a new asset that takes this one's place"));
				_reset = Act("reset", _tool.ResetSlot, null);
				Add(_slotPart = YanKUI.Box("yme-part", _check, _field, _info, _users, _inspect, _clone, _reset));

				_user = new YanKObject();
				_property = YanKUI.Text(null, "yme-property");
				_property.AddToClassList("yk-dim");
				Add(_linePart = YanKUI.Box("yme-part", _user, _property));
				_linePart.AddToClassList("yme-part--line");
			}

			private Slot Shown => _index >= 0 && _index < _tool._entries.Count && _tool._entries[_index].Line < 0 ? _tool._entries[_index].Slot : null;

			private Button Act(string icon, Action<Slot> act, string tip) => YanKUI.Flat(icon, () =>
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
				YanKUI.Show(_slotPart, isSlot);
				YanKUI.Show(_linePart, !isSlot);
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
				YanKUI.SetText(_users, slot.UserCount.ToString());
				_users.EnableInClassList("yme-users--open", slot.foldout);
				_users.tooltip = slot.UsedBy;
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
