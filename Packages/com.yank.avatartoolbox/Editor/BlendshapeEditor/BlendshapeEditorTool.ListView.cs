using System;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor;
using System.Collections.Generic;
using System.Globalization;

namespace YanK
{
	public partial class BlendshapeEditorTool
	{
		private enum ListKind { Shapes, Curves, Remap }

		private const float RowHeight = 22f;

		// Which list the import shows, as far as there is something in it.
		private ListKind importView = ListKind.Shapes;

		// What the three lists hold now.
		private readonly List<BlendshapeSlot> displayed = new List<BlendshapeSlot>();
		private readonly List<string> displayedCurves = new List<string>();
		private readonly List<RemapEntry> displayedRemaps = new List<RemapEntry>();

		// Every row there is, to show other values without the lists.
		private readonly List<SlotRow> slotRows = new List<SlotRow>();
		private readonly List<CurveRow> curveRows = new List<CurveRow>();

		[NonSerialized] private YanKSlider batchSlider;
		[NonSerialized] private Button applyBatchButton, autoMatchButton;
		[NonSerialized] private YanKChoice views;
		[NonSerialized] private VisualElement groupsBox, groupChips;
		[NonSerialized] private VisualElement[] searchLines;
		[NonSerialized] private ListView[] lists;
		[NonSerialized] private Toggle allShapes, allCurves;
		[NonSerialized] private Label shapesCount, curvesCount, noneText;

		// The undo group of the drag that goes on; -1 = none.
		[NonSerialized] private int editGroup = -1;

		// Whether a batch value was set before the drag that goes on, and whether a number is typed that the slider hasn't taken yet.
		[NonSerialized] private bool batchWasSet, batchIsTyped;

		// --- Above the list: values for all ticked rows ---

		private VisualElement BuildBatch()
		{
			string tip = L("bseBatchTip", "Sets every ticked blendshape.");
			batchSlider = new YanKSlider(null, 0f, 100f, 0f, 1) { tooltip = tip };
			batchSlider.AddToClassList("yk-grow");
			batchSlider.Changed += value =>
			{
				if (editGroup < 0) batchWasSet = batchIsSet;
				batchIsSet = true;
				batchIsTyped = false;
				globalBatchValue = value;
				BeginEdit();
				WriteWeights(s => s.selected, s => value, "YBE: Batch Value");
				// Nothing is refreshed where the rows have that value already.
				RefreshBatchButton();
			};
			batchSlider.Ended += EndEdit;
			batchSlider.Cancelled += value =>
			{
				batchIsSet = batchWasSet;
				globalBatchValue = value;
				CancelEdit();
				RefreshBatchButton();
			};
			// The slider takes a typed number when the field is left. The press on the button does that, and it needs to be enabled then.
			batchIsTyped = false;
			var number = batchSlider.Q<TextField>();
			number.RegisterCallback<InputEvent>(e => SetBatchTyped(IsNumber(e.newData)));
			number.RegisterCallback<KeyDownEvent>(e =>
			{
				if (e.keyCode == KeyCode.Escape) SetBatchTyped(false);
			}, TrickleDown.TrickleDown);
			number.RegisterCallback<FocusOutEvent>(_ => number.schedule.Execute(() =>
			{
				// Not taken as it reads like the one that was there: "0.0".
				if (batchIsTyped) batchIsSet = true;
				SetBatchTyped(false);
			}));
			applyBatchButton = YanKUI.Flat("check", ApplyBatchAndClearSelection, L("bseApplyBatch", "Writes the value and unticks the rows."));
			var label = YanKUI.Text(L("bseBatchLabel", "Batch"));
			label.tooltip = tip;
			return YanKUI.Line(label, batchSlider, applyBatchButton, YanKUI.Opener(null, L("bseResetLabel", "Reset"), ResetMenu));
		}

		private GenericMenu ResetMenu()
		{
			var menu = new GenericMenu();
			void Add(string text, bool enabled, GenericMenu.MenuFunction chosen)
			{
				if (enabled) menu.AddItem(YanKUI.Item(text), false, chosen);
				else menu.AddDisabledItem(YanKUI.Item(text));
			}
			bool ticked = CountSelected() > 0;
			Add(L("bseResetAllZero", "All to Zero"), !IsEmpty, ConfirmResetAllZero);
			Add(L("bseResetAllDefault", "All to Default"), !IsEmpty, ConfirmResetDefault);
			menu.AddSeparator(string.Empty);
			Add(L("bseResetSelZero", "Ticked to Zero"), ticked, ResetSelectedToZero);
			Add(L("bseResetSelDefault", "Ticked to Default"), ticked, ResetSelectedToDefault);
			return menu;
		}

		private void SetBatchTyped(bool typed)
		{
			batchIsTyped = typed;
			RefreshBatchButton();
		}

		// What YanKSlider takes as one.
		private static bool IsNumber(string text) =>
			float.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
			&& Mathf.Abs(number) <= float.MaxValue;

		private void RefreshBatchButton() => applyBatchButton.SetEnabled((batchIsSet || batchIsTyped) && CountSelected() > 0);

		private void ApplyBatchAndClearSelection()
		{
			if (targetRenderer == null || !batchIsSet && !batchIsTyped) return;
			// Values are normally written while dragging; this also covers a value typed into the field.
			WriteWeights(s => s.selected, s => globalBatchValue, "YBE: Batch Value Apply");
			foreach (var s in slots)
			{
				if (!s.isSeparator) s.selected = false;
			}
			globalBatchValue = 0f;
			batchIsSet = batchIsTyped = false;
			shiftAnchorDisplayIndex = -1;
			RefreshValues();
		}

		// --- One undo step for a whole drag ---

		private void BeginEdit()
		{
			if (editGroup >= 0) return;
			Undo.IncrementCurrentGroup();
			editGroup = Undo.GetCurrentGroup();
		}

		private void EndEdit()
		{
			if (editGroup < 0) return;
			Undo.CollapseUndoOperations(editGroup);
			editGroup = -1;
		}

		private void CancelEdit()
		{
			if (editGroup < 0) return;
			Undo.RevertAllDownToGroup(editGroup);
			editGroup = -1;
			TakeChanges();
		}

		private void EditSlot(BlendshapeSlot slot, float value)
		{
			// A number can be left after the slots were made anew for another mesh.
			if (inPreview || slot == null || slot.index >= slots.Count || slots[slot.index] != slot) return;
			BeginEdit();
			WriteWeights(
				new List<KeyValuePair<BlendshapeSlot, float>> { new KeyValuePair<BlendshapeSlot, float>(slot, value) },
				"YBE: Edit Blendshape");
		}

		private void ResetSlot(BlendshapeSlot slot)
		{
			if (inPreview) return;
			WriteWeights(s => s == slot, s => s.defaultValue, "YBE: Reset to Default");
		}

		// --- The lists and what filters them ---

		private void BuildLists(VisualElement parent)
		{
			slotRows.Clear();
			curveRows.Clear();

			views = new YanKChoice(string.Empty, string.Empty, string.Empty);
			views.AddToClassList("bse-views");
			views.Picked += index =>
			{
				importView = (ListKind)index;
				RefreshLists();
			};

			groupChips = YanKUI.Box("yk-chips");
			groupsBox = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			groupsBox.AddToClassList("bse-groups");
			groupsBox.Add(groupChips);

			allShapes = YanKUI.Check(null, false, TickAllDisplayed, L("bseSelectAll", "Tick All Shown"));
			allShapes.AddToClassList("bse-all");
			shapesCount = YanKUI.Text(null, "bse-count");
			allCurves = YanKUI.Check(null, false, PickAllDisplayed, L("bseSelectAll", "Tick All Shown"));
			allCurves.AddToClassList("bse-all");
			curvesCount = YanKUI.Text(null, "bse-count");
			autoMatchButton = YanKUI.Button(null, L("bseRemapAutoMatch", "Auto-match Similar Names"), () =>
			{
				AutoMatchRemap();
				ApplyPreview();
				RefreshLists();
			});
			searchLines = new[]
			{
				YanKUI.Line(allShapes, YanKUI.Search(searchFilter, text =>
				{
					searchFilter = text;
					shiftAnchorDisplayIndex = -1;
					RefreshLists();
				}), shapesCount),
				YanKUI.Line(allCurves, YanKUI.Search(customImportFilter, text =>
				{
					customImportFilter = text;
					RefreshLists();
				}), curvesCount, YanKUI.Opener(null, L("bseSelect", "Tick"), PickMenu)),
				YanKUI.Line(autoMatchButton),
			};
			parent.Add(YanKUI.Block(YanKUI.Line(views), groupsBox, searchLines[0], searchLines[1], searchLines[2]));

			lists = new[]
			{
				YanKUI.List(displayed, RowHeight, () =>
				{
					var row = new SlotRow(this);
					slotRows.Add(row);
					return row;
				}, (row, index) => ((SlotRow)row).Show(index)),
				YanKUI.List(displayedCurves, RowHeight, () =>
				{
					var row = new CurveRow(this);
					curveRows.Add(row);
					return row;
				}, (row, index) => ((CurveRow)row).Show(index)),
				YanKUI.List(displayedRemaps, RowHeight, () => new RemapRow(this), (row, index) => ((RemapRow)row).Show(index)),
			};
			foreach (var list in lists)
			{
				list.AddToClassList("bse-list");
				parent.Add(list);
			}
			noneText = YanKUI.Text(L("bseNoneMatched", "No blendshapes match the current filter."), "bse-none");
			parent.Add(noneText);
		}

		// Chips for the groups; with only one there is nothing to choose.
		private void RefreshGroups()
		{
			groupChips.Clear();
			if (groupNames.Count <= 2)
			{
				currentGroupIndex = 0;
				return;
			}
			for (int i = 0; i < groupNames.Count; i++)
			{
				int index = i;
				string name = GetGroupDisplayName(groupNames[i]);
				var chip = YanKUI.Button(null, name, () =>
				{
					if (currentGroupIndex == index) return;
					YanKUI.SetOn(groupChips[currentGroupIndex], false);
					YanKUI.SetOn(groupChips[index], true);
					currentGroupIndex = index;
					shiftAnchorDisplayIndex = -1;
					RefreshLists();
				}, name);
				chip.AddToClassList("yk-chip");
				YanKUI.SetOn(chip, i == currentGroupIndex);
				groupChips.Add(chip);
			}
		}

		// What the lists hold, and which of them shows.
		private void RefreshLists()
		{
			if (!IsBuilt) return;
			displayed.Clear();
			displayed.AddRange(GetDisplayedSlots());
			FillCurves();
			FillRemaps();

			bool importing = page == Page.Import && importClip != null;
			bool curves = importing && importMode == ImportMode.Custom && importCurves.Count > 0;
			bool remaps = importing && displayedRemaps.Count > 0;
			var kind = importView == ListKind.Curves && curves || importView == ListKind.Remap && remaps ? importView : ListKind.Shapes;

			YanKUI.Show(views.parent, curves || remaps);
			SetView(ListKind.Shapes, true, false, L("bseBlendshapes", "Blendshapes"), CountNonSeparators(), null);
			SetView(ListKind.Curves, curves, !remaps, L("bseCurves", "Curves"), importCurves.Count, L("bseCustomPick", "Pick source blendshapes ({0} total)"));
			SetView(ListKind.Remap, remaps, true, L("bseRemap", "Remap"), displayedRemaps.Count, L("bseRemapTitle", "Remap Missing Blendshapes ({0})"));
			views.Set((int)kind);

			YanKUI.Show(groupsBox, kind == ListKind.Shapes && groupNames.Count > 2);
			int items = lists[(int)kind].itemsSource.Count;
			for (int i = 0; i < lists.Length; i++)
			{
				YanKUI.Show(searchLines[i], i == (int)kind);
				YanKUI.Show(lists[i], i == (int)kind && items > 0);
			}
			YanKUI.Show(noneText, items == 0);
			lists[(int)kind].RefreshItems();
			autoMatchButton.SetEnabled(remapEntries.Exists(e => e.targetSlotIndex < 0));
			RefreshValues();
		}

		private void SetView(ListKind kind, bool on, bool last, string name, int count, string tip)
		{
			var button = views.At((int)kind);
			YanKUI.Show(button, on);
			button.EnableInClassList("yk-segment__last", last);
			YanKUI.SetText(button, name + " " + count);
			button.tooltip = tip != null ? string.Format(tip, count) : null;
		}

		// --- Ticks ---

		private void TickAllDisplayed(bool on)
		{
			foreach (var s in displayed)
			{
				if (!s.isSeparator) s.selected = on;
			}
			if (!on) shiftAnchorDisplayIndex = -1;
			RefreshValues();
		}

		// With Shift, all rows from the one ticked last to this one.
		private void TickRow(int index, bool shift)
		{
			if (index < 0 || index >= displayed.Count || displayed[index].isSeparator) return;
			bool on = !displayed[index].selected;
			bool range = shift && shiftAnchorDisplayIndex >= 0 && shiftAnchorDisplayIndex < displayed.Count;
			int from = range ? shiftAnchorDisplayIndex : index;
			for (int i = Mathf.Min(from, index); i <= Mathf.Max(from, index); i++)
			{
				if (!displayed[i].isSeparator) displayed[i].selected = on;
			}
			shiftAnchorDisplayIndex = index;
			RefreshValues();
		}

		private void RefreshCounts()
		{
			int total = CountNonSeparators(), ticked = CountSelected(), shown = CountSlotsInList(displayed), shownTicked = 0;
			foreach (var s in displayed)
				if (!s.isSeparator && s.selected) shownTicked++;
			SetAll(allShapes, shownTicked, shown);
			shapesCount.text = ticked + " / " + total;
			shapesCount.tooltip = shown < total
				? string.Format(L("bseShownOfTotal", "{0} / {1} shown  |  {2} ticked"), shown, total, ticked)
				: string.Format(L("bseTotalSelected", "{0} blendshapes  |  {1} ticked"), total, ticked);

			int picked = 0;
			foreach (string name in displayedCurves)
				if (customImportNames.Contains(name)) picked++;
			SetAll(allCurves, picked, displayedCurves.Count);
			curvesCount.text = picked + " / " + displayedCurves.Count;
			curvesCount.tooltip = string.Format(L("bseCustomSelected", "{0} / {1} ticked"), picked, displayedCurves.Count);

			batchSlider.Set(globalBatchValue);
			batchSlider.SetEnabled(ticked > 0);
			RefreshBatchButton();
		}

		private static void SetAll(Toggle all, int ticked, int count)
		{
			all.SetEnabled(count > 0);
			all.SetValueWithoutNotify(count > 0 && ticked == count);
			all.showMixedValue = ticked > 0 && ticked < count;
		}

		// --- Rows ---

		/// <summary>
		/// A box to tick with a name behind it. A click on the box or just beside it counts, one on the name doesn't. Also with
		/// Shift, which a Toggle by itself doesn't take as a click.
		/// </summary>
		private sealed class TickBox : VisualElement
		{
			private readonly Toggle _check = new Toggle();
			private readonly VisualElement _hit = YanKUI.Box("bse-tick__box");
			private readonly Label _name = YanKUI.Text(null, "yk-name");

			/// <param name="clicked">Gets whether Shift was held.</param>
			public TickBox(Action<bool> clicked)
			{
				AddToClassList("bse-tick");
				_check.AddToClassList("yk-check");
				_hit.Add(_check);
				Add(_hit);
				Add(_name);
				this.Query().ForEach(e => { e.pickingMode = PickingMode.Ignore; });
				// This one only for the tooltip.
				pickingMode = _hit.pickingMode = PickingMode.Position;
				_hit.RegisterCallback<ClickEvent>(e =>
				{
					if (e.button == 0) clicked(e.shiftKey);
				});
				// Only by key: the mouse never reaches it.
				_check.RegisterValueChangedCallback(e =>
				{
					e.StopPropagation();
					clicked(false);
				});
			}

			public void Set(string text, bool tickable)
			{
				_name.text = tooltip = text;
				YanKUI.Show(_hit, tickable);
			}

			public bool On
			{
				set => _check.SetValueWithoutNotify(value);
			}
		}

		/// <summary>A blendshape, or the title of a group.</summary>
		private sealed class SlotRow : VisualElement
		{
			private readonly BlendshapeEditorTool _tool;
			private readonly YanKSlider _slider = new YanKSlider(null, 0f, 100f, 0f, 1);
			private readonly TextField _number;
			private readonly TickBox _tick;
			private BlendshapeSlot _slot;
			// The row can show another blendshape before a drag or a typed number is done: they stay with the one they began on.
			private BlendshapeSlot _dragged, _typed;
			private bool _typing;
			private int _index;

			public SlotRow(BlendshapeEditorTool tool)
			{
				_tool = tool;
				AddToClassList("yk-item");
				Add(_tick = new TickBox(shift => _tool.TickRow(_index, shift)));
				_slider.AddToClassList("bse-value");
				Add(_slider);
				_number = _slider.Q<TextField>();
				_number.RegisterCallback<FocusInEvent>(_ =>
				{
					_typing = true;
					_typed = _slot;
				});
				_number.RegisterCallback<FocusOutEvent>(_ =>
				{
					_typing = false;
					// The number itself only comes after this.
					schedule.Execute(() =>
					{
						if (!_typing) _typed = null;
					});
				});
				_slider.Changed += value =>
				{
					if (_slider.IsDragging && _dragged == null) _dragged = _slot;
					_tool.EditSlot(_dragged ?? _typed ?? _slot, value);
				};
				_slider.Ended += () =>
				{
					_dragged = null;
					_tool.EndEdit();
					Refresh();
				};
				_slider.Cancelled += _ =>
				{
					_dragged = null;
					_tool.CancelEdit();
					Refresh();
				};
				_slider.ResetRequested += () => _tool.ResetSlot(_slot);
			}

			public void Show(int index)
			{
				var slot = _tool.displayed[index];
				if (_typing && slot != _typed) _number.Blur();
				_index = index;
				_slot = slot;
				_tick.Set(slot.isSeparator ? slot.groupName : slot.name, !slot.isSeparator);
				EnableInClassList("bse-header", slot.isSeparator);
				YanKUI.Show(_slider, !slot.isSeparator);
				Refresh();
			}

			public void Refresh()
			{
				if (_slot == null) return;
				EnableInClassList("yk-item--edited", !_slot.isSeparator && !_tool.inPreview && IsModified(_slot, _slot.current));
				_tick.On = _slot.selected;
				_slider.Set(_slot.current);
				_slider.SetEnabled(!_tool.inPreview);
			}
		}

		/// <summary>A blendshape in the clip, with its value at the time that is set.</summary>
		private sealed class CurveRow : VisualElement
		{
			private readonly BlendshapeEditorTool _tool;
			private readonly TickBox _tick;
			private readonly Label _sample = YanKUI.Text(null, "bse-sample");
			private string _curve;

			public CurveRow(BlendshapeEditorTool tool)
			{
				_tool = tool;
				AddToClassList("yk-item");
				Add(_tick = new TickBox(_ => _tool.PickCurve(_curve)));
				_sample.AddToClassList("yk-dim");
				Add(_sample);
			}

			public void Show(int index)
			{
				_curve = _tool.displayedCurves[index];
				_tick.Set(_curve, true);
				Refresh();
			}

			public void Refresh()
			{
				if (_curve == null) return;
				_tick.On = _tool.customImportNames.Contains(_curve);
				_sample.text = _tool.importCurves.TryGetValue(_curve, out var curve) ? string.Format("{0:0.##}", curve.Evaluate(_tool.ImportTime)) : string.Empty;
			}
		}

		/// <summary>A blendshape in the clip that the mesh doesn't have, and the one that takes its place.</summary>
		private sealed class RemapRow : VisualElement
		{
			private readonly BlendshapeEditorTool _tool;
			private readonly Label _source = YanKUI.Text(null, "yk-name");
			private readonly Button _target;
			private RemapEntry _entry;

			public RemapRow(BlendshapeEditorTool tool)
			{
				_tool = tool;
				AddToClassList("yk-item");
				_source.AddToClassList("yk-grow");
				Add(_source);
				Add(new YanKIcon("toRight", 11f));
				_target = YanKUI.Button(null, string.Empty, () =>
				{
					var entry = _entry;
					_tool.ShowRemapDropdown(_target.worldBound, slot => _tool.SetRemap(entry, slot));
				});
				_target.AddToClassList("yk-grow");
				_target.AddToClassList("bse-target");
				var arrow = new YanKIcon("down", 9f);
				arrow.AddToClassList("yk-button__arrow");
				_target.Add(arrow);
				Add(_target);
			}

			public void Show(int index)
			{
				_entry = _tool.displayedRemaps[index];
				_source.text = _source.tooltip = _entry.sourceName;
				bool ignored = _entry.targetSlotIndex < 0;
				string target = ignored ? L("bseRemapIgnore", "(Ignore)") : _tool.slots[_entry.targetSlotIndex].name;
				YanKUI.SetText(_target, target);
				_target.tooltip = target;
				_target.EnableInClassList("yk-dim", ignored);
			}
		}

		// --- Filtering ---

		private List<BlendshapeSlot> GetDisplayedSlots()
		{
			var result = new List<BlendshapeSlot>(slots.Count);
			string selectedGroup = (currentGroupIndex > 0 && currentGroupIndex < groupNames.Count) ? groupNames[currentGroupIndex] : null;
			string filter = string.IsNullOrEmpty(searchFilter) ? null : searchFilter.ToLowerInvariant();

			// Separators act as visible headers only when we're in View All with no active search.
			bool showSeparators = (selectedGroup == null) && (filter == null);

			int lastHeaderIndex = -1;
			bool headerHasChildren = false;

			foreach (var s in slots)
			{
				if (s.isSeparator)
				{
					if (!showSeparators) continue;
					if (lastHeaderIndex >= 0 && !headerHasChildren)
						result.RemoveAt(lastHeaderIndex);
					lastHeaderIndex = result.Count;
					headerHasChildren = false;
					result.Add(s);
					continue;
				}

				if (selectedGroup != null && s.groupName != selectedGroup) continue;
				if (filter != null && s.name.ToLowerInvariant().IndexOf(filter, System.StringComparison.Ordinal) < 0) continue;
				result.Add(s);
				if (lastHeaderIndex >= 0) headerHasChildren = true;
			}

			if (lastHeaderIndex >= 0 && !headerHasChildren)
				result.RemoveAt(lastHeaderIndex);

			return result;
		}

		private static int CountSlotsInList(List<BlendshapeSlot> list)
		{
			int c = 0;
			for (int i = 0; i < list.Count; i++) if (!list[i].isSeparator) c++;
			return c;
		}

		private int CountNonSeparators()
		{
			int c = 0;
			foreach (var s in slots) if (!s.isSeparator) c++;
			return c;
		}

		private int CountSelected()
		{
			int c = 0;
			foreach (var s in slots) if (!s.isSeparator && s.selected) c++;
			return c;
		}
	}
}
