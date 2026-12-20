using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	public partial class SmartPackageTool
	{
		private const int FailuresTold = 3;

		private VisualElement importHead, importEmpty, importPage, importFoot;
		private Label importEmptyText, importTotals;
		private Button addFirstPackage, expandAll, foldAll, importButton;
		private YanKChoice policyChoice;
		private AssetTree importTree;
		// What could not be read since the last time nothing was loading.
		private readonly List<string> readFailures = new List<string>();
		// What the notice was last told, so that it stays away once the user has closed it.
		[NonSerialized] private string loadsSaid;

		// --- Head ---

		private VisualElement BuildImportHead()
		{
			policyChoice = new YanKChoice(L("yspOverwrite", "Overwrite"), L("yspSkip", "Skip"), L("yspAsk", "Ask"));
			policyChoice.At((int)ConflictPolicy.Overwrite).tooltip = L("yspOverwriteTip", "On a conflict, replace the file in the project.");
			policyChoice.At((int)ConflictPolicy.Skip).tooltip = L("yspSkipTip", "On a conflict, keep the file in the project.");
			policyChoice.At((int)ConflictPolicy.Ask).tooltip = L("yspAskTip", "Ask about each conflict. Plain updates are imported without asking.");
			policyChoice.Picked += index => SetPolicy((ConflictPolicy)index);
			expandAll = YanKUI.Button(null, L("yspExpandAll", "Expand All"), () => SetAllPackagesExpanded(true));
			foldAll = YanKUI.Button(null, L("yspFoldAll", "Fold All"), () => SetAllPackagesExpanded(false));
			VisualElement first = Group(YanKUI.Button(null, L("yspAddPackage", "Add Package…"), AddPackage), policyChoice);
			VisualElement others = Group(expandAll, foldAll, YanKUI.Button(null, L("yspClearPackages", "Clear"), ClearPackages));
			first.AddToClassList("sp-group--grows");
			others.AddToClassList("sp-end");
			policyChoice.AddToClassList("sp-policy");
			return importHead = YanKUI.Head(Wrap(first, others));
		}

		private void AddPackage()
		{
			string startFolder = EditorPrefs.GetString(Prefs.LastImportFolder, Application.dataPath);
			string picked = EditorUtility.OpenFilePanel(L("yspImporterPanelTitle", "Import .unitypackage"), startFolder, "unitypackage");
			if (string.IsNullOrEmpty(picked)) return;
			EditorPrefs.SetString(Prefs.LastImportFolder, Path.GetDirectoryName(picked));
			QueuePackages(new[] { picked });
		}

		private void ClearPackages()
		{
			CancelPendingLoads();
			DeleteLoadedPayloads();
			loadedPackages.Clear();
			importerProjectSnapshot = null;
			importerContentUnknownPaths.Clear();
			previewRequested = false;
			previewGeneration++;
			ForgetTreeStates();
			readFailures.Clear();
			RefreshImport();
			SayLoads();
		}

		private void SetPolicy(ConflictPolicy policy)
		{
			if (policy == importerPolicy) return;
			importerPolicy = policy;
			EditorPrefs.SetInt(Prefs.ConflictPolicy, (int)importerPolicy);
			policyChoice.Set((int)importerPolicy);
			RefreshImporterConflictPreview(false);
		}

		private void SetAllPackagesExpanded(bool expanded)
		{
			for (int i = 0; i < loadedPackages.Count; i++)
				loadedPackages[i].IsExpanded = expanded;
			importTree.Rebuild();
			RefreshFolds();
		}

		// --- Page ---

		private VisualElement BuildImportEmpty()
		{
			addFirstPackage = YanKUI.Button("plus", L("yspAddPackage", "Add Package…"), AddPackage);
			importEmpty = YanKUI.Empty("package", string.Empty, addFirstPackage);
			importEmptyText = importEmpty.Q<Label>(className: "yk-empty__text");
			return importEmpty;
		}

		private VisualElement BuildImportPage()
		{
			importTree = new AssetTree(FillImportRows, GetTreeState, BindImportRow);
			importTree.Ticked += () => RefreshImporterConflictPreview(false);
			importTree.Folded += RefreshFolds;
			importTree.Closed += RemovePackage;
			return importPage = YanKUI.Box("yk-page", importTree.View);
		}

		private void FillImportRows(List<TreeItem> rows)
		{
			foreach (LoadedPackage package in loadedPackages)
			{
				rows.Add(new TreeItem { Node = package.Tree, Package = package, IsPackage = true });
				if (TalliesBelow(package))
					rows.Add(new TreeItem { Node = package.Tree, Package = package, IsPackage = true, IsTally = true });
				if (!package.IsExpanded) continue;
				foreach (PackageAssetNode child in package.Tree.Children)
					AddImportRows(package, child, 1, rows);
			}
		}

		private static void AddImportRows(LoadedPackage package, PackageAssetNode node, int depth, List<TreeItem> rows)
		{
			rows.Add(new TreeItem { Node = node, Package = package, Depth = depth });
			if (!node.IsFolder || !node.IsExpanded) return;
			foreach (PackageAssetNode child in node.Children)
				AddImportRows(package, child, depth + 1, rows);
		}

		// How many files of a package are of which kind stands behind its name, or in a row of its own where there is no room.
		private bool TalliesBelow(LoadedPackage package)
		{
			EnsurePackageTally(package);
			int kinds = new[] { package.BlockedCount, package.PathConflictCount, package.GuidConflictCount, package.UpdateCount, package.DuplicateCount }.Count(count => count > 0);
			return kinds > (wide ? 3 : 0);
		}

		private void BindImportRow(TreeRow row, TreeItem item)
		{
			LoadedPackage package = item.Package;
			bool name = item.IsPackage && !item.IsTally, below = item.IsPackage && TalliesBelow(package);
			row.EnableInClassList("sp-row--package", item.IsPackage);
			row.EnableInClassList("sp-row--above", name && below);
			YanKUI.Show(row.Picture, !item.IsPackage);
			YanKUI.Show(row.Count, name);
			YanKUI.Show(row.Close, name);
			if (item.IsPackage)
			{
				row.Name.text = Path.GetFileName(package.FilePath);
				row.Name.tooltip = package.FilePath;
				row.Count.text = package.SelectedCount + " / " + package.LeafCount;
				bool tallies = item.IsTally == below;
				SetTally(row, 0, tallies ? package.BlockedCount : 0, L("yspBlockedCount", "{0} Blocked"), ImportConflictKind.Blocked);
				SetTally(row, 1, tallies ? package.PathConflictCount : 0, L("yspPathConflictCount", "{0} Path Taken"), ImportConflictKind.PathConflict);
				SetTally(row, 2, tallies ? package.GuidConflictCount : 0, L("yspGuidConflictCount", "{0} GUID Conflict"), ImportConflictKind.GuidConflict);
				SetTally(row, 3, tallies ? package.UpdateCount : 0, L("yspUpdateCount", "{0} Update"), ImportConflictKind.Update);
				SetTally(row, 4, tallies ? package.DuplicateCount : 0, L("yspIdenticalCount", "{0} Identical"), ImportConflictKind.Duplicate);
				return;
			}
			row.Picture.image = GetCachedIconFor(item.Node);
			row.Name.text = item.Node.Name;
			// The full path tells apart files with the same name in different folders.
			row.Name.tooltip = item.Node.FullPath;
			bool badge = TryGetBadge(item.Node, package.ConflictByPath, out ImportConflictKind kind, out string tip);
			row.SetBadge(0, badge ? ImportConflictLabels.Kind(kind) : null, kind, tip);
			for (int i = 1; i < TreeRow.BadgeCount; i++)
				row.SetBadge(i, null);
		}

		private static void SetTally(TreeRow row, int index, int count, string format, ImportConflictKind kind)
		{
			string text = count == 0 ? null : string.Format(format, count);
			row.SetBadge(index, text, kind, text);
		}

		// A badge per checked leaf, and on a folder the kind that most needs a look among its
		// checked contents.
		private static bool TryGetBadge(PackageAssetNode node, Dictionary<string, ImportConflict> conflictByPath, out ImportConflictKind kind, out string tip)
		{
			kind = default;
			tip = null;
			if (node.IsFolder)
			{
				if (node.HasCheckedBlocked) kind = ImportConflictKind.Blocked;
				else if (node.HasCheckedPathConflict) kind = ImportConflictKind.PathConflict;
				else if (node.HasCheckedGuidConflict) kind = ImportConflictKind.GuidConflict;
				else if (node.HasCheckedUpdate) kind = ImportConflictKind.Update;
				else if (node.HasCheckedDuplicate) kind = ImportConflictKind.Duplicate;
				else return false;
				return true;
			}
			if (!node.IsChecked || conflictByPath == null || !conflictByPath.TryGetValue(node.FullPath, out ImportConflict conflict)
				|| (conflict.Kind == ImportConflictKind.Duplicate && conflict.ExistingFromProject))
				return false;
			kind = conflict.Kind;
			// A blocked file says why on its badge.
			tip = kind == ImportConflictKind.Blocked ? conflict.Message : null;
			return true;
		}

		// --- Foot ---

		private VisualElement BuildImportFoot()
		{
			importTotals = YanKUI.Text(null, "yk-name");
			importTotals.AddToClassList("yk-dim");
			importButton = YanKUI.Primary("import", L("yspImport", "Import…"), QueueImport);
			return importFoot = YanKUI.Foot(importTotals, importButton);
		}

		// --- Keeping it up to date ---

		// Other packages, or more or fewer still being read.
		private void RefreshImport()
		{
			if (!IsBuilt) return;
			bool loading = inFlightLoads.Count > 0;
			policyChoice.Set((int)importerPolicy);
			importEmptyText.text = loading ? LoadingText() : L("yspImporterDropZone", "Drag .unitypackage file(s) here");
			YanKUI.Show(addFirstPackage, !loading);
			importTree.Rebuild();
			RefreshFolds();
			RefreshImportTotals();
			ShowPages();
		}

		// The same files, ticked otherwise or compared with the project: a package may need a row for its tallies now.
		private void RefreshImportValues()
		{
			if (!IsBuilt) return;
			importTree.Rebuild();
			RefreshImportTotals();
		}

		private void RefreshFolds()
		{
			expandAll.SetEnabled(loadedPackages.Any(package => !package.IsExpanded));
			foldAll.SetEnabled(loadedPackages.Any(package => package.IsExpanded));
		}

		private void RefreshImportTotals()
		{
			if (!IsBuilt) return;
			int selected = 0, total = 0;
			foreach (LoadedPackage package in loadedPackages)
			{
				EnsurePackageTally(package);
				selected += package.SelectedCount;
				total += package.LeafCount;
			}
			importTotals.text = total == 0 ? string.Empty : string.Format(L("yspImportStats", "Selected {0} / {1}"), selected, total);
			importButton.SetEnabled(selected > 0 && inFlightLoads.Count == 0 && !importQueued);
		}

		private string LoadingText()
		{
			return string.Format(L("yspLoadingPackages", "Loading {0} package(s)…"), inFlightLoads.Count);
		}

		// What could not be read, or else that packages are still being read.
		private void SayLoads()
		{
			string text = null;
			bool failed = readFailures.Count > 0;
			if (failed)
				text = string.Join("\n", readFailures.Take(FailuresTold)) + (readFailures.Count > FailuresTold ? "\n…" : string.Empty);
			// Without any package the empty page says it.
			else if (inFlightLoads.Count > 0 && loadedPackages.Count > 0)
				text = LoadingText();
			if (text == loadsSaid) return;
			loadsSaid = text;
			Say(text, failed);
		}
	}
}
