using UnityEngine;
using UnityEngine.UIElements;
using System.Collections.Generic;
using System.Linq;

namespace YanK
{
	/// <summary>The found materials. Below an opened one stand its renderers and what will not transfer, as rows of their own.</summary>
	public partial class NonToonConverterTool
	{
		private const float kRowHeight = 22f;

		private enum RowKind { Material, Renderer, Feature }

		private readonly struct ListRow
		{
			public readonly RowKind          Kind;
			public readonly ConversionSlot   Slot;
			public readonly Renderer         Renderer;
			public readonly UnsupportedEntry Feature;

			public ListRow(ConversionSlot slot)
			{
				Kind = RowKind.Material;
				Slot = slot;
				Renderer = null;
				Feature = default;
			}

			public ListRow(ConversionSlot slot, Renderer renderer) : this(slot)
			{
				Kind = RowKind.Renderer;
				Renderer = renderer;
			}

			public ListRow(ConversionSlot slot, UnsupportedEntry feature) : this(slot)
			{
				Kind = RowKind.Feature;
				Feature = feature;
			}
		}

		/// <summary>One row on screen, with the parts of all three kinds. It is used for one item after another.</summary>
		private sealed class RowView : VisualElement
		{
			public int Index = -1;
			public Toggle Check;
			public Button Renderers, Features;
			public readonly YanKObject Thing = new YanKObject();
			public readonly Label Shader = YanKUI.Text(null, "nc-shader"), Target = YanKUI.Text(null, "nc-target"), Feature = YanKUI.Text(null, "yk-name");
			public readonly YanKIcon Warning = new YanKIcon("warning", 12f);
		}

		private readonly List<ListRow> _rows = new List<ListRow>();
		private ListView _list;
		private Toggle _allCheck;
		private Label _hits;

		// =====================================================================
		// Building
		// =====================================================================

		private VisualElement BuildBar()
		{
			_allCheck = YanKUI.Check(null, false, SelectAll, L("ncSelectAll", "Select All"));
			var search = YanKUI.Search(searchFilter, text =>
			{
				searchFilter = text;
				RefreshRows();
			});
			_hits = YanKUI.Text(null);
			_hits.AddToClassList("yk-dim");
			return YanKUI.Box("nc-bar", YanKUI.Line(_allCheck, search, _hits));
		}

		private ListView BuildList() => YanKUI.List(_rows, kRowHeight, MakeRow, (element, index) => ShowRow((RowView)element, index));

		private VisualElement MakeRow()
		{
			var view = new RowView();
			view.AddToClassList("yk-item");
			view.AddToClassList("nc-item");
			view.Check = YanKUI.Check(null, false, on => Tick(view.Index, on));
			view.Renderers = Opener(null, () => Open(view.Index, false));
			view.Features = Opener("warning", () => Open(view.Index, true));
			view.Features.AddToClassList("nc-opener--warning");
			view.Warning.AddToClassList("nc-warning");
			foreach (var part in new VisualElement[] { view.Check, view.Warning, view.Thing, view.Feature, view.Shader, view.Target, view.Renderers, view.Features })
				view.Add(part);
			return view;
		}

		/// <summary>A number with an arrow that turns down while its rows are open.</summary>
		private static Button Opener(string icon, System.Action clicked)
		{
			var button = YanKUI.Button(icon, string.Empty, clicked, null, 12f);
			button.AddToClassList("nc-opener");
			var arrow = new YanKIcon("right", 8f);
			arrow.AddToClassList("nc-opener__arrow");
			button.Add(arrow);
			return button;
		}

		// =====================================================================
		// What the user does
		// =====================================================================

		private void Tick(int index, bool on)
		{
			if (index < 0 || index >= _rows.Count) return;
			_rows[index].Slot.selected = on;
			RefreshSelection();
		}

		private void SelectAll(bool on)
		{
			foreach (var slot in conversionSlots) slot.selected = on;
			_list.RefreshItems();
			RefreshSelection();
		}

		private void Open(int index, bool features)
		{
			if (index < 0 || index >= _rows.Count) return;
			var slot = _rows[index].Slot;
			if (features) slot.warningsOpen = !slot.warningsOpen;
			else slot.foldout = !slot.foldout;
			RefreshRows();
		}

		// =====================================================================
		// Showing what is true now
		// =====================================================================

		private void RefreshRows()
		{
			var filtered = GetFilteredSlots();
			_rows.Clear();
			int total = conversionSlots.Count(s => s.material != null), shown = 0;
			foreach (var slot in filtered)
			{
				if (slot.material == null) continue;
				shown++;
				_rows.Add(new ListRow(slot));
				if (slot.foldout)
					foreach (var renderer in slot.Renderers)
						if (renderer != null) _rows.Add(new ListRow(slot, renderer));
				if (slot.warningsOpen && slot.warnings != null)
					foreach (var feature in slot.warnings) _rows.Add(new ListRow(slot, feature));
			}

			bool any = total > 0;
			YanKUI.Show(_bar, any);
			YanKUI.Show(_list, any);
			YanKUI.Show(_empty, !any);
			_emptyText.text = roots.Count == 0
				? L("ncDropZone", "Drop GameObjects or Materials here")
				: L("ncNoLilToonFound", "No lilToon materials found.");
			YanKUI.Show(_hits, !string.IsNullOrEmpty(searchFilter));
			_hits.text = shown + " / " + total;
			_hits.tooltip = string.Format(L("filterStatus", "{0} of {1} shown"), shown, total);
			string materials = L("ncMaterials", "Materials");
			YanKUI.SetText(_tabs.At(kMaterialsPage), any ? materials + " " + total : materials);

			_list.RefreshItems();
			RefreshSelection();
		}

		/// <summary>The box for all of them, and how many there are to convert.</summary>
		private void RefreshSelection()
		{
			UpdateSelectAll();
			_allCheck.SetValueWithoutNotify(selectAll);
			_allCheck.showMixedValue = !selectAll && conversionSlots.Any(s => s.selected);
			int count = conversionSlots.Count(s => s.selected && s.material != null);
			YanKUI.SetText(_convert, L("ncConvertSelected", "Convert") + (count > 0 ? " " + count : string.Empty));
			_convert.SetEnabled(count > 0);
		}

		private void ShowRow(RowView view, int index)
		{
			view.Index = index;
			if (index < 0 || index >= _rows.Count) return;
			var row = _rows[index];
			var slot = row.Slot;
			bool material = row.Kind == RowKind.Material, feature = row.Kind == RowKind.Feature;

			view.EnableInClassList("nc-item--child", !material);
			YanKUI.Show(view.Check, material);
			YanKUI.Show(view.Shader, material);
			YanKUI.Show(view.Target, material);
			YanKUI.Show(view.Renderers, material);
			YanKUI.Show(view.Features, material);
			YanKUI.Show(view.Thing, !feature);
			YanKUI.Show(view.Warning, feature);
			YanKUI.Show(view.Feature, feature);

			if (feature)
			{
				view.Feature.text = view.Feature.tooltip = L(row.Feature.locKey, row.Feature.defaultText);
				return;
			}
			if (!material)
			{
				view.Thing.Set(row.Renderer);
				return;
			}

			view.Check.SetValueWithoutNotify(slot.selected);
			view.Thing.Set(slot.material);
			view.Shader.text = view.Shader.tooltip = slot.material != null ? slot.material.shader.name : string.Empty;
			bool fur = IsFurMaterial(slot.material);
			view.Target.text = view.Target.tooltip = fur && !options.ConvertFur
				? L("ncTargetSkipped", "Skipped (Fur)")
				: fur ? "→ NonToonFur" : "→ NonToon";

			int renderers = slot.RendererCount, features = slot.warnings?.Count ?? 0;
			ShowOpener(view.Renderers, renderers, slot.foldout, string.Format(L("usedBy", "Used by {0} renderer(s)"), renderers));
			ShowOpener(view.Features, features, slot.warningsOpen, features == 0
				? null
				: L("ncUnsupportedFeatures", "Features that will not transfer:") + "\n" + string.Join("\n", slot.warnings.Select(w => "• " + L(w.locKey, w.defaultText))));
		}

		/// <summary>Where there is nothing to open its place stays empty, so that the columns stand still.</summary>
		private static void ShowOpener(Button opener, int count, bool open, string tip)
		{
			opener.EnableInClassList("nc-opener--none", count == 0);
			opener.EnableInClassList("nc-opener--open", open);
			YanKUI.SetText(opener, count.ToString());
			opener.tooltip = tip;
		}
	}
}
