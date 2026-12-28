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
		private const float SourceRowHeight = 22f;
		// Until the user drags the list higher, and again after a double-click. It never gets lower than this.
		private const int SourceRowsShown = 4;
		// How many rows of the tree a list of sources that is dragged higher leaves.
		private const int TreeRowsLeft = 3;
		// What options that are open above the tree always get.
		private const float LeastOptions = 80f;
		// As in SmartPackage.uss.
		private const float LayoutLabelWidth = 100f;
		// As wide as the name a folder gets at first can be.
		private const string LongestRootName = "YSP_Export_20260808_200808";

		private VisualElement exportHead, exportEmpty, exportPage, exportFoot;
		private ListView sourceList;
		private YanKGrip sourceGrip;
		// How many of the sources the user wants to see at once, and how many do in this window.
		[NonSerialized] private int sourceRows = SourceRowsShown, shownSourceRows = 1;
		private YanKFold optionFold;
		private VisualElement treeBar;
		private Button addSources, addFirstSources, tickAll, tickNone, sortButton, resetExtensions, exportButton;
		private ToolbarSearchField searchField;
		private AssetTree exportTree;
		private Label layoutTitle, rootTitle, rootBefore, noFiles, extensionCount, nameCount, rootProblem, packageProblem, exportTotals, missingLabel;
		private ScrollView optionScroll;
		private TextField extensionField, rootField;
		private Toggle excludeInPackages;
		private VisualElement layoutBox, choiceLine, rootLine, showGroup, typeBlock, typeRows;
		private YanKChoice layoutChoice, showChoice;
		// The types that have a row now, in their order.
		private readonly List<string> shownTypes = new List<string>();

		// --- Head: what is exported, and how it is laid out ---

		private VisualElement BuildExportHead()
		{
			addSources = YanKUI.Button(null, L("yspAddSelection", "Add Selection"), AddSelection);
			exportButton = YanKUI.Primary("export", L("yspExport", "Export…"), DoExport);
			exportButton.AddToClassList("sp-end");
			sourceList = YanKUI.List(pendingRootPaths, SourceRowHeight, MakeSource, BindSource);
			sourceList.AddToClassList("sp-sources");
			sourceRows = Mathf.Max(SourceRowsShown, EditorPrefs.GetInt(Prefs.SourceRows, SourceRowsShown));
			sourceGrip = new YanKGrip(() => sourceList.layout.height);
			sourceGrip.Dragged += DragSources;
			sourceGrip.Ended += SaveSourceRows;
			sourceGrip.ResetRequested += ResetSourceRows;
			exportHead = YanKUI.Box("sp-head",
				YanKUI.Head(
					Wrap(
						addSources,
						YanKUI.Button(null, L("yspClearSources", "Clear"), ClearSources),
						YanKUI.Button(null, L("yspReload", "Reload"), ReloadFromSources),
						exportButton),
					sourceList,
					sourceGrip),
				BuildLayout());
			exportHead.RegisterCallback<GeometryChangedEvent>(_ => FitSources());
			return exportHead;
		}

		private VisualElement MakeSource()
		{
			VisualElement row = YanKUI.Box("sp-source", new YanKObject());
			row.Add(YanKUI.Flat("close", () => RemoveSource((int)row.userData), L("yspRemove", "Remove"), 14f));
			return row;
		}

		private void BindSource(VisualElement row, int index)
		{
			string path = pendingRootPaths[index];
			row.userData = index;
			var shown = row.Q<YanKObject>();
			shown.Set(AssetDatabase.LoadMainAssetAtPath(path));
			shown.Q<Label>().text = path;
			shown.tooltip = path;
		}

		private IEnumerable<string> NewSources(IEnumerable<UnityEngine.Object> objects)
		{
			return objects.Where(asset => asset != null)
				.Select(asset => AssetDatabase.GetAssetPath(asset))
				.Where(path => !string.IsNullOrEmpty(path) && !pendingRootPaths.Contains(path))
				.Distinct();
		}

		// A folder on the left of a Project window with two columns is selected without being among the objects. That is where the
		// packages are.
		private IEnumerable<string> NewSelection()
		{
			if (Selection.objects.Length > 0) return NewSources(Selection.objects);
			return Selection.assetGUIDs.Select(guid => AssetDatabase.GUIDToAssetPath(guid))
				.Where(path => ProjectPackagePath.IsInPackages(path) && !pendingRootPaths.Contains(path));
		}

		private void AddSelection()
		{
			AddSources(NewSelection());
		}

		private void AddSources(IEnumerable<string> paths)
		{
			List<string> added = paths.ToList();
			if (added.Count == 0) return;
			ChangeSources(() =>
			{
				pendingRootPaths.AddRange(added);
				sourceGuids.AddRange(added.Select(path => AssetDatabase.AssetPathToGUID(path)));
			});
		}

		private void RemoveSource(int index)
		{
			if (index < 0 || index >= pendingRootPaths.Count) return;
			ChangeSources(() =>
			{
				pendingRootPaths.RemoveAt(index);
				sourceGuids.RemoveAt(index);
			});
		}

		// What was unticked or closed stays so, where it is still in the tree.
		private void ChangeSources(Action change)
		{
			KeepTicks();
			HashSet<string> closed = new HashSet<string>(EnumerateFolders(rootNode).Where(folder => !folder.IsExpanded).Select(folder => folder.FullPath));
			change();
			CollectWithTicks();
			foreach (PackageAssetNode folder in EnumerateFolders(rootNode))
				folder.IsExpanded = !closed.Contains(folder.FullPath);
			RefreshExport();
		}

		private void ClearSources()
		{
			pendingRootPaths.Clear();
			sourceGuids.Clear();
			untickedGuids.Clear();
			ReloadFromSources();
		}

		private void OnSelectionChange()
		{
			if (IsBuilt) RefreshAddSources();
		}

		private void RefreshAddSources()
		{
			bool any = NewSelection().Any();
			addSources.SetEnabled(any);
			addFirstSources.SetEnabled(any);
		}

		// --- How many of the sources show at once ---

		// As many as the user wants, unless there are fewer or the window has no room for them.
		private void FitSources()
		{
			int count = pendingRootPaths.Count;
			// So few all show, as there is nothing to drag then.
			bool few = count <= SourceRowsShown;
			shownSourceRows = few ? Mathf.Max(1, count) : Mathf.Min(sourceRows, MostSourceRows());
			sourceList.style.height = shownSourceRows * SourceRowHeight;
			YanKUI.Show(sourceGrip, !few);
		}

		// The first few rows take their place in any window: only what is dragged higher makes room for the tree.
		private int MostSourceRows()
		{
			VisualElement pages = exportPage.parent;
			// What the list and the page share, also where the head already takes more than the window has.
			float shared = pages.parent.layout.height - exportFoot.layout.height - pages.layout.y - exportPage.layout.y + sourceList.layout.height;
			float room = shared - LeastPage();
			int fit = float.IsNaN(room) ? 0 : Mathf.FloorToInt(room / SourceRowHeight);
			// The layout is rounded to whole pixels, so with another row there can seem to be a little more or less room. Without
			// some to spare the list would go back and forth between two heights.
			if (fit > shownSourceRows)
				fit = Mathf.Max(shownSourceRows, Mathf.FloorToInt((room - 4f) / SourceRowHeight));
			return Mathf.Clamp(fit, SourceRowsShown, Mathf.Max(SourceRowsShown, pendingRootPaths.Count));
		}

		// How high the page has to be for a few rows of the tree, below its bar and the options as FitOptions lets them be.
		private float LeastPage()
		{
			float least = treeBar.layout.height + TreeRowsLeft * AssetTree.RowHeight;
			if (wide) return least;
			least += optionFold.layout.height;
			if (!optionFold.IsOpen) return least;
			least -= optionScroll.layout.height;
			return Mathf.Min(least + optionScroll.contentContainer.layout.height, Mathf.Max(least + LeastOptions, least * 2f));
		}

		private void DragSources(float height)
		{
			int rows = Mathf.Clamp(Mathf.RoundToInt(height / SourceRowHeight), SourceRowsShown, MostSourceRows());
			// Held back by the window, the list has not become what the user wants: that comes back in a higher one.
			if (rows == shownSourceRows) return;
			sourceRows = rows;
			FitSources();
		}

		private void ResetSourceRows()
		{
			sourceRows = SourceRowsShown;
			SaveSourceRows();
			FitSources();
		}

		private void SaveSourceRows()
		{
			EditorPrefs.SetInt(Prefs.SourceRows, sourceRows);
		}

		private VisualElement BuildLayout()
		{
			layoutChoice = new YanKChoice(
				L("yspCollectionKeepStructure", "Keep Structure"),
				L("yspCollectionAutoOrganize", "Auto Organize"),
				L("yspCollectionSingleFolder", "Single Folder"));
			layoutChoice.At(0).tooltip = L("yspCollectionKeepStructureTip", "Every file keeps its path.");
			layoutChoice.At(1).tooltip = L("yspCollectionAutoOrganizeTip", "One root folder, with a folder in it for each kind of file.");
			layoutChoice.At(2).tooltip = L("yspCollectionSingleFolderTip", "Every file directly in one folder.");
			layoutChoice.Picked += index => SetLayout((FolderCollectionMode)index);
			layoutTitle = YanKUI.Text(L("yspExportLayout", "Export Layout"), "sp-layout__label");
			layoutTitle.AddToClassList("yk-strong");
			choiceLine = YanKUI.Line(layoutTitle, layoutChoice);

			rootField = Field(folderCollectionRootName, SetRootName);
			rootTitle = YanKUI.Text(L("yspCollectionRoot", "Folder name"), "sp-layout__label");
			rootBefore = YanKUI.Text("Assets /", "sp-root__before");
			rootLine = YanKUI.Line(rootTitle, YanKUI.Box("sp-root", rootBefore, rootField));
			rootProblem = YanKUI.Text(null, "sp-problem");
			rootProblem.AddToClassList("sp-layout__problem");
			rootProblem.enableRichText = false;
			packageProblem = YanKUI.Text(null, "sp-problem");
			packageProblem.AddToClassList("sp-layout__problem");
			packageProblem.enableRichText = false;
			layoutBox = YanKUI.Box("sp-layout", choiceLine, rootLine, rootProblem, packageProblem);
			layoutBox.RegisterCallback<GeometryChangedEvent>(_ => FitLayout());
			return layoutBox;
		}

		// The layouts and the folder's name stand below their titles where they do not fit behind them.
		private void FitLayout()
		{
			float Wide(Label label, string text = null) => label.MeasureTextSize(text ?? label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x;
			float room = layoutBox.contentRect.width;
			// With the frames and gaps around each text.
			float names = Mathf.Max(LayoutLabelWidth, Wide(layoutTitle)), name = Mathf.Max(LayoutLabelWidth, Wide(rootTitle)) + Wide(rootBefore) + Wide(rootTitle, LongestRootName) + 20f;
			for (int i = 0; i < 3; i++) names += Wide(layoutChoice.At(i).Q<Label>()) + 10f;
			choiceLine.EnableInClassList("sp-layout__line--stacked", names > room);
			rootLine.EnableInClassList("sp-layout__line--stacked", name > room);
			rootProblem.EnableInClassList("sp-layout__problem--stacked", name > room);
			packageProblem.EnableInClassList("sp-layout__problem--stacked", names > room);
		}

		private void SetLayout(FolderCollectionMode mode)
		{
			settings.CollectionMode = mode;
			settings.Save();
			exportedFoldersDirty = true;
			RefreshExportLayout();
		}

		private void SetRootName(string name)
		{
			folderCollectionRootName = name;
			exportedNamesDirty = true;
			RefreshExportLayout();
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
			noFiles = YanKUI.Text(L("yspNoFiles", "No files"), "sp-none");
			VisualElement main = YanKUI.Box("sp-main", BuildTreeBar(), exportTree.View, noFiles);
			// Also when the options above it open.
			main.RegisterCallback<GeometryChangedEvent>(_ => FitSources());
			exportPage = YanKUI.Box("yk-page", BuildOptions(), main);
			exportPage.EnableInClassList("sp-page--wide", wide);
			exportPage.RegisterCallback<GeometryChangedEvent>(_ => FitOptions());
			return exportPage;
		}

		private VisualElement BuildTreeBar()
		{
			tickAll = YanKUI.Button(null, L("yspSelectAllShort", "All"), () => TickAll(true));
			tickNone = YanKUI.Button(null, L("yspDeselectAllShort", "None"), () => TickAll(false));
			searchField = YanKUI.Search(settings.SearchText, text =>
			{
				settings.SearchText = text;
				InvalidateVisibility();
				RefreshExportTree();
			});
			sortButton = YanKUI.Opener(null, SortName(settings.Sort), SortMenu, L("yspSort", "Sort"));
			VisualElement files = Group(tickAll, tickNone, searchField, sortButton);
			files.AddToClassList("sp-group--grows");

			showChoice = new YanKChoice(L("yspShowOriginal", "Original"), L("yspShowExported", "Exported"));
			showChoice.At(0).tooltip = L("yspShowOriginalTip", "The files where they are in the project.");
			showChoice.At(1).tooltip = L("yspShowExportedTip", "The files where they will be in the package.");
			showChoice.Picked += index => ShowOriginal(index == 0);
			showGroup = Group(YanKUI.Text(L("yspShow", "Show")), showChoice);
			return treeBar = YanKUI.Box("sp-bar", Wrap(files, showGroup));
		}

		// What stays together where the line is broken.
		private static VisualElement Group(params VisualElement[] children) => YanKUI.Box("sp-group", children);

		private void TickAll(bool on)
		{
			SetAllLeaves(on);
			RefreshExportValues();
		}

		private void ShowOriginal(bool original)
		{
			settings.ShowOriginal = original;
			settings.Save();
			RefreshExportArea();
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
			RefreshExportArea();
		}

		private void FillExportRows(List<TreeItem> rows)
		{
			if (rootNode == null) return;
			if (ShowsExported)
			{
				EnsureExported();
				AddExportedRows(exportedRoot, 0, rows);
				return;
			}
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

		private void AddExportedRows(PackageAssetNode node, int depth, List<TreeItem> rows)
		{
			if (!IsFoundExported(node)) return;
			rows.Add(new TreeItem { Node = node, Depth = depth });
			if (!node.IsFolder || !node.IsExpanded) return;
			foreach (PackageAssetNode child in GetSortedChildren(node))
				AddExportedRows(child, depth + 1, rows);
		}

		// By the name it gets or the one it has.
		private bool IsFoundExported(PackageAssetNode node)
		{
			if (node.IsFolder) return node.Children.Any(IsFoundExported);
			string search = settings.SearchText;
			return string.IsNullOrEmpty(search)
				|| node.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
				|| exportTargets[node].Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		private void BindExportRow(TreeRow row, TreeItem item)
		{
			PackageAssetNode node = item.Node;
			ExportTarget target = null;
			bool exported = ShowsExported;
			if (exported && !node.IsFolder) exportTargets.TryGetValue(node, out target);

			// The folders of the package are not in the project.
			row.Picture.image = exported && node.IsFolder ? FolderIcon : GetCachedIconFor(node);
			row.Name.text = target != null ? target.Name : node.Name;
			row.Name.tooltip = target != null ? target.Path : node.FullPath;
			if (target == null)
				row.SetOrigin(null);
			else if (target.IsRenamed)
				row.SetOrigin(string.Format(L("yspRenamedFrom", "renamed from {0}"), WithoutAssets(node.FullPath)), node.FullPath, true);
			else
				row.SetOrigin(WithoutAssets(node.FullPath.Substring(0, node.FullPath.LastIndexOf('/'))), node.FullPath);
			row.Count.text = FormatSize(node.FileSize);
			for (int i = 0; i < TreeRow.BadgeCount; i++)
				row.SetBadge(i, null);
			YanKUI.Show(row.Close, false);
		}

		private static string WithoutAssets(string path)
		{
			return path.StartsWith("Assets/", StringComparison.Ordinal) ? path.Substring("Assets/".Length) : path;
		}

		// --- Options: beside the tree, or folded above it in a narrow window ---

		private VisualElement BuildOptions()
		{
			optionScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			optionScroll.AddToClassList("sp-options__scroll");

			// Toggling re-collects, so the tree is reloaded at once.
			optionScroll.Add(YanKUI.Check(
				L("yspIncludeDependencies", "Include Dependencies"),
				settings.IncludeDependencies,
				on =>
				{
					settings.IncludeDependencies = on;
					settings.Save();
					ReloadFromSources();
				},
				L("yspIncludeDependenciesTip", "When on, automatically collect all assets referenced by your selection. When off, export only the assets you added.")));

			// With every key: taken over only when the field is left, by a press on the tree, the rows would change under the mouse.
			extensionField = Field(settings.ExcludeExtensionsRaw, ExcludeExtensions);
			extensionCount = YanKUI.Text(null, "sp-count");
			resetExtensions = YanKUI.Button(null, L("yspExcludeReset", "Reset"), () => ExcludeExtensions(Prefs.DefaultExcludeExtensions));
			nameCount = YanKUI.Text(null, "sp-count");
			VisualElement extensionLine = YanKUI.Line(extensionField, extensionCount, resetExtensions), nameLine = YanKUI.Line(Field(settings.ExcludeNamesRaw, ExcludeNames), nameCount);
			extensionLine.AddToClassList("sp-options__field");
			nameLine.AddToClassList("sp-options__field");
			optionScroll.Add(YanKUI.Title(L("yspExcludeExt", "Exclude Extensions")));
			optionScroll.Add(extensionLine);
			optionScroll.Add(excludeInPackages = YanKUI.Check(
				L("yspExcludeExtPackages", "Also apply to Packages"),
				settings.ExcludeExtensionsInPackages,
				on =>
				{
					settings.ExcludeExtensionsInPackages = on;
					settings.Save();
					RebuildMatchers();
					RefreshExportTree();
				}));
			optionScroll.Add(YanKUI.Title(L("yspExcludeNamesRegex", "Exclude Names (Regex)")));
			optionScroll.Add(nameLine);

			shownTypes.Clear();
			optionScroll.Add(typeBlock = new VisualElement());
			typeBlock.Add(YanKUI.Title(L("yspTypeFilter", "Type Filter")));
			typeBlock.Add(typeRows = YanKUI.Box("sp-types"));

			optionFold = new YanKFold(L("yspOptions", "Options"), Prefs.OptionsOpen, false);
			optionFold.AddToClassList("sp-options");
			optionFold.Add(optionScroll);
			return optionFold;
		}

		// Above the tree, open options take half of the page at most.
		private void FitOptions()
		{
			float height = exportPage.layout.height;
			if (float.IsNaN(height) || height < 1f) return;
			optionScroll.style.maxHeight = wide ? new StyleLength(StyleKeyword.None) : new StyleLength(Mathf.Max(LeastOptions, height * 0.5f));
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

		// --- Foot ---

		private VisualElement BuildExportFoot()
		{
			exportTotals = YanKUI.Text(null, "yk-name");
			exportTotals.AddToClassList("yk-dim");
			missingLabel = YanKUI.Text(null, "sp-problem");
			exportFoot = YanKUI.Foot(exportTotals, missingLabel);
			exportFoot.AddToClassList("sp-foot");
			return exportFoot;
		}

		// --- Keeping it up to date ---

		// Other sources, and with them another tree.
		private void RefreshExport()
		{
			if (!IsBuilt) return;
			FitSources();
			sourceList.RefreshItems();
			RefreshAddSources();
			ShowLayout();
			RefreshExportTree();
			ShowPages();
		}

		// Another layout, or another name for its folder.
		private void RefreshExportLayout()
		{
			if (!IsBuilt) return;
			ShowLayout();
			RefreshExportArea();
		}

		private void ShowLayout()
		{
			bool keep = settings.CollectionMode == FolderCollectionMode.KeepStructure;
			string problem = keep ? null : RootNameProblem();
			layoutChoice.Set((int)settings.CollectionMode);
			YanKUI.Show(rootLine, !keep);
			YanKUI.Show(rootProblem, problem != null);
			rootProblem.text = problem;
			YanKUI.Show(showGroup, !keep);
			ShowPackageProblem();
		}

		private void ShowPackageProblem()
		{
			string problem = PackageProblem();
			YanKUI.Show(packageProblem, problem != null);
			packageProblem.text = problem;
		}

		// Other files: excluded or found otherwise.
		private void RefreshExportTree()
		{
			if (!IsBuilt) return;
			extensionField.SetValueWithoutNotify(settings.ExcludeExtensionsRaw);
			resetExtensions.SetEnabled(settings.ExcludeExtensionsRaw != Prefs.DefaultExcludeExtensions);
			ShowExcluded(extensionCount, excludedByExtCount);
			YanKUI.Show(excludeInPackages, EnumerateLeaves(rootNode).Any(leaf => ProjectPackagePath.IsInPackages(leaf.FullPath)));
			ShowExcluded(nameCount, excludedByRegexCount);
			RefreshExportValues();
		}

		private static void ShowExcluded(Label label, int count)
		{
			YanKUI.Show(label, count > 0);
			label.text = count.ToString();
			label.tooltip = string.Format(L("yspExcludedCount", "{0} excluded"), count);
		}

		// The same files, ticked otherwise: in the package that can change names, and with them what is found.
		private void RefreshExportValues()
		{
			if (!IsBuilt) return;
			RefreshExportTotals();
			RefreshExportArea();
		}

		private void RefreshExportTotals()
		{
			EnsureSelectionStats();
			ShowPackageProblem();
			tickAll.SetEnabled(cachedSelCount < cachedTotalCount);
			tickNone.SetEnabled(cachedSelCount > 0);
			RefreshTypes();

			exportTotals.text = cachedTotalCount == 0 ? string.Empty : string.Format(
				L("yspFooterStats", "Selected {0} / {1} — {2}"),
				cachedSelCount, cachedTotalCount, cachedSelBytes > 0 ? FormatSize(cachedSelBytes) : "0 B");
			string[] missing = missingDependencies ?? Array.Empty<string>();
			YanKUI.Show(missingLabel, missing.Length > 0);
			missingLabel.text = string.Format(L("yspMissingDepCount", "Missing: {0}"), missing.Length);
			missingLabel.tooltip = string.Join("\n", missing.Take(20));
			exportButton.SetEnabled(cachedSelCount > 0);
		}

		private void RefreshTypes()
		{
			List<string> types = assetTypeFilter.Counts.Keys.OrderBy(type => type, StringComparer.OrdinalIgnoreCase).ToList();
			if (!types.SequenceEqual(shownTypes))
			{
				shownTypes.Clear();
				shownTypes.AddRange(types);
				typeRows.Clear();
				foreach (string type in types)
					typeRows.Add(YanKUI.Box("sp-type",
						YanKUI.Check(type.Length == 0 ? L("yspTypeNone", "(none)") : type, false, _ => ToggleType(type)),
						YanKUI.Text(null, "sp-count")));
			}
			for (int i = 0; i < types.Count; i++)
			{
				cachedTypeCounts.TryGetValue(types[i], out int[] counts);
				int total = counts == null ? 0 : counts[0], ticked = counts == null ? 0 : counts[1];
				SetState(typeRows[i].Q<Toggle>(), ticked == 0 ? PackageAssetNode.ToggleState.Unchecked
					: ticked == total ? PackageAssetNode.ToggleState.Checked
					: PackageAssetNode.ToggleState.Mixed);
				typeRows[i].Q<Label>(className: "sp-count").text = ticked + "/" + total;
			}
			YanKUI.Show(typeBlock, types.Count > 0);
		}

		// The tree, or why there is none.
		private void RefreshExportArea()
		{
			if (!IsBuilt) return;
			showChoice.Set(settings.ShowOriginal ? 0 : 1);
			exportTree.Rebuild();
			YanKUI.Show(exportTree.View, exportTree.Count > 0);
			YanKUI.Show(noFiles, exportTree.Count == 0 && !AwaitsTree);
		}
	}
}
