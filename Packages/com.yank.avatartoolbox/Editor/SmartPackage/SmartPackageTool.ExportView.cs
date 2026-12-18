using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	public partial class SmartPackageTool
	{
		private const float SourceRowHeight = 20f;
		private const int SourceRowsShown = 4;

		private VisualElement exportHead, exportEmpty, exportPage, exportFoot;
		private ListView sourceList, previewList;
		private Button addSources, addFirstSources, sortButton, resetExtensions, previewButton, exportButton;
		private Toggle checkAll;
		private ToolbarSearchField searchField;
		private AssetTree exportTree;
		private Label noFiles, extensionCount, nameCount, exportTotals, missingLabel;
		private ScrollView optionScroll;
		private HintField extensionField;
		private VisualElement typeBlock, typeChips, rootLine;
		private YanKChoice layoutChoice;
		// The types that have a chip now, in their order.
		private readonly List<string> shownTypes = new List<string>();
		// The target paths stand where the tree does.
		[NonSerialized] private bool previewing;

		// --- Head: what is exported ---

		private VisualElement BuildExportHead()
		{
			sourceList = YanKUI.List(pendingRootPaths, SourceRowHeight, MakeSource, BindSource);
			addSources = YanKUI.Flat("plus", AddSelection, L("yspAddSelection", "Add Selection"));
			VisualElement line = YanKUI.Line(
				sourceList,
				addSources,
				YanKUI.Flat("refresh", ReloadFromSources, L("yspReload", "Reload")),
				YanKUI.Flat("trash", ClearSources, L("yspClearSources", "Clear")));
			line.AddToClassList("sp-sources");
			return exportHead = YanKUI.Head(line);
		}

		private VisualElement MakeSource()
		{
			VisualElement row = YanKUI.Box("sp-source", new YanKObject());
			row.Add(YanKUI.Flat("close", () => RemoveSource((int)row.userData), L("yspRemove", "Remove"), 10f));
			return row;
		}

		private void BindSource(VisualElement row, int index)
		{
			string path = pendingRootPaths[index];
			UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
			row.userData = index;
			var shown = row.Q<YanKObject>();
			shown.Set(asset);
			shown.tooltip = path;
			// Moved or deleted since it was added.
			if (asset == null) shown.Q<Label>().text = path;
		}

		private IEnumerable<string> NewSources(IEnumerable<UnityEngine.Object> objects)
		{
			return objects.Where(asset => asset != null)
				.Select(asset => AssetDatabase.GetAssetPath(asset))
				.Where(path => !string.IsNullOrEmpty(path) && !pendingRootPaths.Contains(path))
				.Distinct();
		}

		private void AddSelection()
		{
			AddSources(NewSources(Selection.objects));
		}

		private void AddSources(IEnumerable<string> paths)
		{
			List<string> added = paths.ToList();
			if (added.Count == 0) return;
			pendingRootPaths.AddRange(added);
			ReloadFromSources();
		}

		private void RemoveSource(int index)
		{
			if (index < 0 || index >= pendingRootPaths.Count) return;
			pendingRootPaths.RemoveAt(index);
			ReloadFromSources();
		}

		private void ClearSources()
		{
			pendingRootPaths.Clear();
			ReloadFromSources();
		}

		private void OnSelectionChange()
		{
			if (IsBuilt) RefreshAddSources();
		}

		private void RefreshAddSources()
		{
			bool any = NewSources(Selection.objects).Any();
			addSources.SetEnabled(any);
			addFirstSources.SetEnabled(any);
		}

		// --- Page ---

		private VisualElement BuildExportEmpty()
		{
			addFirstSources = YanKUI.Button("plus", L("yspAddSelection", "Add Selection"), AddSelection);
			return exportEmpty = YanKUI.Empty("folder", L("yspDropZone", "Drag assets / folders here"), addFirstSources);
		}

		private VisualElement BuildExportPage()
		{
			exportTree = new AssetTree(FillExportRows, node => StateOf(node, exportStates), BindExportRow);
			exportTree.Ticked += () =>
			{
				MarkSelectionDirty();
				RefreshExportValues();
			};
			previewList = YanKUI.List(exportPreviewItems, 20f, MakePreviewRow, BindPreviewRow);
			noFiles = YanKUI.Text(L("yspNoFiles", "No files"), "sp-none");
			exportPage = YanKUI.Box("yk-page",
				BuildOptions(),
				YanKUI.Box("sp-main", BuildTreeBar(), exportTree.View, previewList, noFiles));
			exportPage.EnableInClassList("sp-page--wide", wide);
			exportPage.RegisterCallback<GeometryChangedEvent>(_ => FitOptions());
			return exportPage;
		}

		private VisualElement BuildTreeBar()
		{
			checkAll = YanKUI.Check(L("yspSelectAllShort", "All"), false, _ => CheckAll());
			searchField = YanKUI.Search(settings.SearchText, text =>
			{
				settings.SearchText = text;
				InvalidateVisibility();
				RefreshExportTree();
			});
			sortButton = YanKUI.Opener(null, SortName(settings.Sort), SortMenu, L("yspSort", "Sort"));
			return YanKUI.Box("sp-bar", YanKUI.Line(checkAll, searchField, sortButton));
		}

		private void CheckAll()
		{
			EnsureSelectionStats();
			SetAllLeaves(cachedSelCount < cachedTotalCount);
			RefreshExportValues();
		}

		private static string SortName(ExporterSettings.SortMode sort)
		{
			switch (sort)
			{
				case ExporterSettings.SortMode.Size: return L("yspSortSize", "Size");
				case ExporterSettings.SortMode.Type: return L("yspSortType", "Type");
				default: return L("yspSortName", "Name");
			}
		}

		private GenericMenu SortMenu()
		{
			var menu = new GenericMenu();
			foreach (ExporterSettings.SortMode sort in new[] { ExporterSettings.SortMode.Name, ExporterSettings.SortMode.Size, ExporterSettings.SortMode.Type })
				menu.AddItem(YanKUI.Item(SortName(sort)), settings.Sort == sort, () => SetSort(sort, settings.Ascending));
			menu.AddSeparator(string.Empty);
			menu.AddItem(YanKUI.Item(L("yspSortAscending", "Ascending")), settings.Ascending, () => SetSort(settings.Sort, !settings.Ascending));
			return menu;
		}

		private void SetSort(ExporterSettings.SortMode sort, bool ascending)
		{
			settings.Sort = sort;
			settings.Ascending = ascending;
			settings.Save();
			RebuildSortedCache();
			YanKUI.SetText(sortButton, SortName(sort));
			RefreshExportTree();
		}

		private void FillExportRows(List<TreeItem> rows)
		{
			if (rootNode == null) return;
			foreach (PackageAssetNode child in GetSortedChildren(rootNode))
				AddExportRows(child, 0, rows);
		}

		private void AddExportRows(PackageAssetNode node, int depth, List<TreeItem> rows)
		{
			if (!IsNodeVisible(node)) return;
			rows.Add(new TreeItem { Node = node, Depth = depth });
			if (!node.IsFolder || !node.IsExpanded) return;
			foreach (PackageAssetNode child in GetSortedChildren(node))
				AddExportRows(child, depth + 1, rows);
		}

		private static void BindExportRow(TreeRow row, TreeItem item)
		{
			row.Picture.image = GetCachedIconFor(item.Node);
			row.Name.text = item.Node.Name;
			row.Name.tooltip = item.Node.FullPath;
			row.Count.text = FormatSize(item.Node.FileSize);
			for (int i = 0; i < TreeRow.BadgeCount; i++)
				row.SetBadge(i, null);
			YanKUI.Show(row.Close, false);
		}

		private static VisualElement MakePreviewRow()
		{
			Label source = YanKUI.Text(null, "sp-path__part"), target = YanKUI.Text(null, "sp-path__part");
			source.selection.isSelectable = target.selection.isSelectable = true;
			return YanKUI.Box("sp-path", source, new YanKIcon("right", 9f), target);
		}

		private void BindPreviewRow(VisualElement row, int index)
		{
			ExportPreviewItem item = exportPreviewItems[index];
			((Label)row[0]).text = item.SourcePath;
			((Label)row[2]).text = item.TargetPath;
			row.tooltip = item.SourcePath + "  →  " + item.TargetPath;
		}

		// --- Options: beside the tree, or folded above it in a narrow window ---

		private VisualElement BuildOptions()
		{
			optionScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			optionScroll.AddToClassList("sp-options__scroll");

			// Toggling re-collects, so the tree is reloaded at once.
			optionScroll.Add(YanKUI.Block(YanKUI.Check(
				L("yspIncludeDependencies", "Include Dependencies"),
				settings.IncludeDependencies,
				on =>
				{
					settings.IncludeDependencies = on;
					settings.Save();
					ReloadFromSources();
				},
				L("yspIncludeDependenciesTip", "When on, automatically collect all assets referenced by your selection. When off, export only the assets you added."))));

			// With every key: taken over only when the field is left, by a press on the tree, the rows would change under the mouse.
			extensionField = new HintField(settings.ExcludeExtensionsRaw, L("yspExcludeExt", "Extensions: .cs, .shader"), ExcludeExtensions);
			extensionCount = YanKUI.Text(null, "sp-count");
			resetExtensions = YanKUI.Flat("reset", () => ExcludeExtensions(Prefs.DefaultExcludeExtensions), L("yspExcludeReset", "Reset"));
			nameCount = YanKUI.Text(null, "sp-count");
			optionScroll.Add(YanKUI.Block(
				YanKUI.Title(L("yspExclude", "Exclude")),
				YanKUI.Line(extensionField, extensionCount, resetExtensions),
				YanKUI.Line(new HintField(settings.ExcludeNamesRaw, L("yspExcludeNamesRegex", "Names (Regex)"), ExcludeNames), nameCount)));

			shownTypes.Clear();
			optionScroll.Add(typeBlock = YanKUI.Block(typeChips = YanKUI.Box("yk-chips")));

			layoutChoice = new YanKChoice(
				L("yspCollectionKeepStructure", "Keep"),
				L("yspCollectionAutoOrganize", "Organize"),
				L("yspCollectionSingleFolder", "Single Folder"));
			layoutChoice.At(0).tooltip = L("yspCollectionKeepStructureTip", "Every file keeps its path.");
			layoutChoice.At(1).tooltip = L("yspCollectionAutoOrganizeTip", "One root folder, with a folder in it for each kind of file.");
			layoutChoice.At(2).tooltip = L("yspCollectionSingleFolderTip", "Every file directly in one folder.");
			layoutChoice.Picked += index => SetLayout((FolderCollectionMode)index);
			previewButton = YanKUI.Button(null, L("yspPreview", "Preview"), TogglePreview, L("yspPreviewTip", "Shows the path every file gets in the package."));
			rootLine = YanKUI.Line(
				new HintField(folderCollectionRootName, L("yspCollectionRoot", "Root folder name"), SetRootName),
				previewButton);
			optionScroll.Add(YanKUI.Block(YanKUI.Line(layoutChoice), rootLine));

			var fold = new YanKFold(L("yspOptions", "Options"), Prefs.OptionsOpen, false);
			fold.AddToClassList("sp-options");
			fold.Add(optionScroll);
			return fold;
		}

		// Above the tree, open options take half of the page at most.
		private void FitOptions()
		{
			float height = exportPage.layout.height;
			if (float.IsNaN(height) || height < 1f) return;
			optionScroll.style.maxHeight = wide ? new StyleLength(StyleKeyword.None) : new StyleLength(Mathf.Max(80f, height * 0.5f));
		}

		private void ExcludeExtensions(string text)
		{
			settings.ExcludeExtensionsRaw = text;
			settings.Save();
			RebuildMatchers();
			RefreshExportTree();
		}

		private void ExcludeNames(string text)
		{
			settings.ExcludeNamesRaw = text;
			settings.Save();
			RebuildMatchers();
			RefreshExportTree();
		}

		private void ToggleType(string ext)
		{
			if (rootNode == null) return;
			EnsureSelectionStats();
			bool value = !cachedTypeCounts.TryGetValue(ext, out int[] counts) || counts[1] < counts[0];
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
			{
				string own = string.IsNullOrEmpty(leaf.Extension) ? "" : leaf.Extension.ToLowerInvariant();
				if (own == ext) leaf.IsChecked = value;
			}
			rootNode.RecomputeFromChildren();
			MarkSelectionDirty();
			RefreshExportValues();
		}

		private void SetLayout(FolderCollectionMode mode)
		{
			settings.CollectionMode = mode;
			settings.Save();
			exportPreviewDirty = true;
			RefreshExportArea();
		}

		private void SetRootName(string name)
		{
			folderCollectionRootName = name;
			exportPreviewDirty = true;
			RefreshExportArea();
		}

		private void TogglePreview()
		{
			previewing = !previewing;
			RefreshExportArea();
		}

		// --- Foot ---

		private VisualElement BuildExportFoot()
		{
			exportTotals = YanKUI.Text(null, "yk-name");
			exportTotals.AddToClassList("yk-dim");
			missingLabel = YanKUI.Text(null, "sp-problem");
			exportButton = YanKUI.Primary("export", L("yspExport", "Export…"), DoExport);
			return exportFoot = YanKUI.Foot(exportTotals, missingLabel, exportButton);
		}

		// --- Keeping it up to date ---

		// Other sources, and with them another tree.
		private void RefreshExport()
		{
			if (!IsBuilt) return;
			sourceList.style.height = Mathf.Clamp(pendingRootPaths.Count, 1, SourceRowsShown) * SourceRowHeight;
			sourceList.RefreshItems();
			RefreshAddSources();
			RefreshExportTree();
			ShowPages();
		}

		// Other rows of the same tree.
		private void RefreshExportTree()
		{
			if (!IsBuilt) return;
			exportTree.Rebuild();
			extensionField.SetValueWithoutNotify(settings.ExcludeExtensionsRaw);
			resetExtensions.SetEnabled(settings.ExcludeExtensionsRaw != Prefs.DefaultExcludeExtensions);
			ShowExcluded(extensionCount, excludedByExtCount);
			ShowExcluded(nameCount, excludedByRegexCount);
			RefreshExportTotals();
		}

		// The same rows, ticked otherwise.
		private void RefreshExportValues()
		{
			if (!IsBuilt) return;
			exportTree.Refresh();
			RefreshExportTotals();
		}

		private static void ShowExcluded(Label label, int count)
		{
			YanKUI.Show(label, count > 0);
			label.text = count.ToString();
			label.tooltip = string.Format(L("yspExcludedCount", "{0} excluded"), count);
		}

		private void RefreshExportTotals()
		{
			EnsureSelectionStats();
			checkAll.SetEnabled(cachedTotalCount > 0);
			SetState(checkAll, cachedSelCount == 0 ? PackageAssetNode.ToggleState.Unchecked
				: cachedSelCount == cachedTotalCount ? PackageAssetNode.ToggleState.Checked
				: PackageAssetNode.ToggleState.Mixed);
			RefreshTypes();

			exportTotals.text = cachedTotalCount == 0 ? string.Empty : string.Format(
				L("yspFooterStats", "Selected {0} / {1} — {2}"),
				cachedSelCount, cachedTotalCount, cachedSelBytes > 0 ? FormatSize(cachedSelBytes) : "0 B");
			string[] missing = missingDependencies ?? Array.Empty<string>();
			YanKUI.Show(missingLabel, missing.Length > 0);
			missingLabel.text = string.Format(L("yspMissingDepCount", "Missing: {0}"), missing.Length);
			missingLabel.tooltip = string.Join("\n", missing.Take(20));
			exportButton.SetEnabled(cachedSelCount > 0);
			RefreshExportArea();
		}

		private void RefreshTypes()
		{
			List<string> types = assetTypeFilter.Counts.Keys.OrderBy(type => type, StringComparer.OrdinalIgnoreCase).ToList();
			if (!types.SequenceEqual(shownTypes))
			{
				shownTypes.Clear();
				shownTypes.AddRange(types);
				typeChips.Clear();
				foreach (string type in types)
				{
					Button chip = YanKUI.Button(null, string.Empty, () => ToggleType(type));
					chip.AddToClassList("yk-chip");
					typeChips.Add(chip);
				}
			}
			for (int i = 0; i < types.Count; i++)
			{
				cachedTypeCounts.TryGetValue(types[i], out int[] counts);
				int total = counts == null ? 0 : counts[0], ticked = counts == null ? 0 : counts[1];
				var chip = (Button)typeChips[i];
				YanKUI.SetText(chip, (types[i].Length == 0 ? L("yspTypeNone", "(none)") : types[i]) + "  " + ticked + "/" + total);
				YanKUI.SetOn(chip, total > 0 && ticked == total);
				chip.EnableInClassList("sp-chip--some", ticked > 0 && ticked < total);
			}
			YanKUI.Show(typeBlock, types.Count > 0);
		}

		// The tree or the preview, and what belongs to each.
		private void RefreshExportArea()
		{
			if (!IsBuilt) return;
			bool keep = settings.CollectionMode == FolderCollectionMode.KeepStructure;
			if (keep) previewing = false;
			layoutChoice.Set((int)settings.CollectionMode);
			YanKUI.Show(rootLine, !keep);
			YanKUI.SetOn(previewButton, previewing);
			if (previewing)
			{
				EnsureExportPreview();
				previewList.RefreshItems();
			}
			int rows = previewing ? exportPreviewItems.Count : exportTree.Count;
			YanKUI.Show(exportTree.View, !previewing && rows > 0);
			YanKUI.Show(previewList, previewing && rows > 0);
			YanKUI.Show(noFiles, rows == 0);
			searchField.SetEnabled(!previewing);
			sortButton.SetEnabled(!previewing);
		}
	}
}
