using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace YanK
{
	public partial class SmartPackageTool
	{
		// --- Exporter state ---

		// What was added, by path and by GUID. These lists come back after a script reload, with which Play Mode starts too, as they are
		// private and not readonly; a window that was closed starts empty.
		private List<string> pendingRootPaths = new List<string>();
		private List<string> sourceGuids = new List<string>();
		// The files that were not ticked when the scripts were reloaded or the sources changed last, by GUID.
		private List<string> untickedGuids = new List<string>();
		// For the paths in the tree, as of when it was made: a file that was moved since then is not found by its path.
		private Dictionary<string, string> assetGuids = new Dictionary<string, string>();
		// Those of them that Unity does not import, as what is in Samples~.
		private HashSet<string> unimportedFiles = new HashSet<string>();
		private PackageAssetNode rootNode;
		private ExporterSettings settings;
		private AssetTypeFilter assetTypeFilter = new AssetTypeFilter();
		private RegexExcluder excludeRegex;
		private HashSet<string> excludeExtSet = new HashSet<string>();
		// Not kept over a script reload, which loses the tree it belongs to.
		[NonSerialized] private string[] missingDependencies = Array.Empty<string>();

		private readonly Dictionary<PackageAssetNode, List<PackageAssetNode>> sortedChildrenCache
			= new Dictionary<PackageAssetNode, List<PackageAssetNode>>();

		private const string RootNameIfEmpty = "YSP_Export";

		// As typed; a script reload keeps it.
		private string folderCollectionRootName;

		/// <summary>Where a file comes to lie in the package.</summary>
		private sealed class ExportTarget
		{
			public string Path;
			public string Name;
			// Another file has its name already.
			public bool IsRenamed;
		}

		private readonly Dictionary<PackageAssetNode, ExportTarget> exportTargets = new Dictionary<PackageAssetNode, ExportTarget>();
		// The folders of the package. The files in them are the nodes of the project's tree, so a tick is the same one in both. A
		// folder is used again, by its name, so that it stays open or closed.
		private readonly PackageAssetNode exportedRoot = new PackageAssetNode { IsFolder = true };
		private readonly Dictionary<string, PackageAssetNode> exportedFolders = new Dictionary<string, PackageAssetNode>();
		private readonly List<PackageAssetNode> exportedLeaves = new List<PackageAssetNode>();
		// Other files or another layout; other names only.
		[NonSerialized] private bool exportedFoldersDirty = true, exportedNamesDirty = true;

		private sealed class ExportPlanItem
		{
			public string SourcePath;
			public string AbsoluteAssetPath;
			public string AbsoluteMetaPath;
			public string TargetPath;
			public string ExpectedGuid;
			// Of a file that Unity does not import; null = the one beside the file.
			public byte[] MetaBytes;
		}

		// --- Perf caches ---
		private readonly HashSet<PackageAssetNode> visibleCache = new HashSet<PackageAssetNode>();
		// Not kept over a script reload: there is no tree then that they could count.
		[NonSerialized] private bool visibleCacheValid;
		[NonSerialized] private bool selectionStatsDirty = true;
		[NonSerialized] private long cachedSelBytes;
		[NonSerialized] private int cachedSelCount;
		[NonSerialized] private int cachedTotalCount;
		// The packages of which files are ticked, and those of them that go without their package.json.
		private readonly HashSet<string> tickedPackages = new HashSet<string>(), incompletePackages = new HashSet<string>();
		private readonly Dictionary<string, int[]> cachedTypeCounts = new Dictionary<string, int[]>();
		private static readonly Dictionary<string, Texture> s_IconCache = new Dictionary<string, Texture>();

		private bool exporterInitialized;


		// --- Init ---

		private void EnsureExporterInit()
		{
			// After a domain reload (e.g. importing assets that contain scripts) Unity can
			// restore the bool init flag as true while leaving non-serialized references
			// like `settings` null. Re-run init in that case so the options never
			// dereference a null settings.
			if (exporterInitialized && settings != null) return;
			exporterInitialized = true;

			settings = new ExporterSettings();
			settings.Load();
			RebuildMatchers();
			// Also after a script reload, which keeps the name: it may be typed.
			if (folderCollectionRootName == null)
				folderCollectionRootName = "YSP_Export_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
		}

		private string EffectiveRootName => string.IsNullOrWhiteSpace(folderCollectionRootName) ? RootNameIfEmpty : folderCollectionRootName.Trim();

		private bool ShowsExported => settings.CollectionMode != FolderCollectionMode.KeepStructure && !settings.ShowOriginal;

		private void RebuildMatchers()
		{
			excludeRegex = new RegexExcluder(settings.ParseRegexPatterns());
			excludeExtSet = new HashSet<string>(settings.ParseExtensions());
			RecomputeExcludeCounts();
			if (rootNode != null)
				assetTypeFilter.Rebuild(EnumerateIncludedLeaves(rootNode));
			InvalidateVisibility();
			MarkSelectionDirty();
			exportedFoldersDirty = true;
		}

		private bool IsExtensionExcluded(PackageAssetNode leaf)
		{
			string ext = string.IsNullOrEmpty(leaf.Extension) ? string.Empty : leaf.Extension.ToLowerInvariant();
			return excludeExtSet != null && !string.IsNullOrEmpty(ext) && excludeExtSet.Contains(ext)
				&& (settings.ExcludeExtensionsInPackages || !ProjectPackagePath.IsInPackages(leaf.FullPath));
		}

		private bool IsLeafExcluded(PackageAssetNode leaf)
		{
			if (leaf == null) return false;
			if (IsExtensionExcluded(leaf))
				return true;
			if (excludeRegex != null && excludeRegex.IsExcluded(leaf.FullPath))
				return true;
			return false;
		}

		private IEnumerable<PackageAssetNode> EnumerateIncludedLeaves(PackageAssetNode node)
		{
			foreach (PackageAssetNode leaf in EnumerateLeaves(node))
				if (!IsLeafExcluded(leaf))
					yield return leaf;
		}

		private void InvalidateVisibility()
		{
			visibleCacheValid = false;
		}

		private void MarkSelectionDirty()
		{
			selectionStatsDirty = true;
			exportedNamesDirty = true;
			exportStates.Clear();
		}

		private void EnsureSelectionStats()
		{
			if (!selectionStatsDirty) return;
			selectionStatsDirty = false;
			cachedSelBytes = 0;
			cachedSelCount = 0;
			cachedTotalCount = 0;
			cachedTypeCounts.Clear();
			tickedPackages.Clear();
			incompletePackages.Clear();
			if (rootNode == null) return;
			HashSet<string> manifests = new HashSet<string>();
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
			{
				if (IsLeafExcluded(leaf)) continue;
				cachedTotalCount++;
				if (leaf.IsChecked)
				{
					cachedSelCount++;
					cachedSelBytes += leaf.FileSize;
					if (ProjectPackagePath.IsInPackages(leaf.FullPath))
					{
						string package = leaf.FullPath.Split('/')[1];
						tickedPackages.Add(package);
						if (leaf.FullPath == "Packages/" + package + "/package.json") manifests.Add(package);
					}
				}
				string ext = string.IsNullOrEmpty(leaf.Extension) ? "" : leaf.Extension.ToLowerInvariant();
				if (!cachedTypeCounts.TryGetValue(ext, out int[] arr))
				{
					arr = new int[2];
					cachedTypeCounts[ext] = arr;
				}
				arr[0]++;
				if (leaf.IsChecked) arr[1]++;
			}
			incompletePackages.UnionWith(tickedPackages);
			incompletePackages.ExceptWith(manifests);
		}

		[NonSerialized] private int excludedByExtCount;
		[NonSerialized] private int excludedByRegexCount;

		private void RecomputeExcludeCounts()
		{
			excludedByExtCount = 0;
			excludedByRegexCount = 0;
			if (rootNode == null) return;
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
			{
				if (IsExtensionExcluded(leaf))
					excludedByExtCount++;
				if (excludeRegex != null && excludeRegex.IsExcluded(leaf.FullPath))
					excludedByRegexCount++;
			}
		}

		private void RebuildSortedCache()
		{
			sortedChildrenCache.Clear();
			if (rootNode == null) return;
			BuildSortedCacheRecursive(rootNode);
		}

		private void BuildSortedCacheRecursive(PackageAssetNode node)
		{
			if (node == null || !node.IsFolder) return;

			List<PackageAssetNode> sorted = new List<PackageAssetNode>(node.Children);
			SortChildrenList(sorted);
			sortedChildrenCache[node] = sorted;

			foreach (PackageAssetNode c in sorted)
				BuildSortedCacheRecursive(c);
		}

		private void SortChildrenList(List<PackageAssetNode> list)
		{
			int dir = settings.Ascending ? 1 : -1;

			// Files of the same name lie side by side only in a folder of the package. They are sorted by their own names and places,
			// not by their new numbers: a tick can hand those on, and the rows would change places under the mouse.
			int ByName(PackageAssetNode a, PackageAssetNode b)
			{
				int same = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
				return dir * (same != 0 ? same : string.CompareOrdinal(a.FullPath, b.FullPath));
			}

			Comparison<PackageAssetNode> cmp;
			switch (settings.Sort)
			{
				case ExporterSettings.SortMode.Size:
					cmp = (a, b) =>
					{
						int folderCmp = (b.IsFolder ? 1 : 0) - (a.IsFolder ? 1 : 0);
						if (folderCmp != 0) return folderCmp;
						int sizeCmp = a.FileSize.CompareTo(b.FileSize);
						return sizeCmp != 0 ? dir * sizeCmp : ByName(a, b);
					};
					break;
				case ExporterSettings.SortMode.Type:
					cmp = (a, b) =>
					{
						int folderCmp = (b.IsFolder ? 1 : 0) - (a.IsFolder ? 1 : 0);
						if (folderCmp != 0) return folderCmp;
						int ec = string.Compare(a.Extension ?? string.Empty, b.Extension ?? string.Empty, StringComparison.OrdinalIgnoreCase);
						return ec != 0 ? dir * ec : ByName(a, b);
					};
					break;
				default:
					cmp = (a, b) =>
					{
						int folderCmp = (b.IsFolder ? 1 : 0) - (a.IsFolder ? 1 : 0);
						return folderCmp != 0 ? folderCmp : ByName(a, b);
					};
					break;
			}

			list.Sort(cmp);
		}

		private List<PackageAssetNode> GetSortedChildren(PackageAssetNode node)
		{
			if (node == null || !node.IsFolder) return null;
			if (sortedChildrenCache.TryGetValue(node, out List<PackageAssetNode> cached))
				return cached;
			List<PackageAssetNode> sorted = new List<PackageAssetNode>(node.Children);
			SortChildrenList(sorted);
			sortedChildrenCache[node] = sorted;
			return sorted;
		}

		// --- Reload / collect ---

		private void ReloadFromSources()
		{
			CollectFromSources();
			RefreshExport();
		}

		// A script reload took the tree away, but not what it was made from.
		private bool AwaitsTree => rootNode == null && pendingRootPaths.Count > 0;

		// Before a script reload, and before other sources make another tree.
		private void KeepTicks()
		{
			// Not seen since the last one: what was kept then still holds.
			if (AwaitsTree) return;
			untickedGuids.Clear();
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
				if (!leaf.IsChecked && assetGuids.TryGetValue(leaf.FullPath, out string guid))
					untickedGuids.Add(guid);
		}

		// After it, once the page is in view: the sources where they are now, without those that are gone, and the same files unticked.
		private void RestoreSources()
		{
			if (!AwaitsTree || currentTab != SmartPackageTab.Exporter) return;
			if (EditorApplication.isUpdating)
			{
				exportPage.schedule.Execute(RestoreSources);
				return;
			}

			List<string> paths = new List<string>(), guids = new List<string>();
			for (int i = 0; i < pendingRootPaths.Count; i++)
			{
				string path = AssetDatabase.GUIDToAssetPath(sourceGuids[i]);
				if (!IsAsset(path)) path = pendingRootPaths[i];
				if (!IsAsset(path) || paths.Contains(path)) continue;
				paths.Add(path);
				guids.Add(sourceGuids[i]);
			}
			// The list on the page shows this very list.
			pendingRootPaths.Clear();
			pendingRootPaths.AddRange(paths);
			sourceGuids = guids;

			CollectWithTicks();
			RefreshExport();
		}

		// The same files unticked as when KeepTicks looked; what was not there then is ticked.
		private void CollectWithTicks()
		{
			CollectFromSources();
			HashSet<string> unticked = new HashSet<string>(untickedGuids);
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
				if (unticked.Contains(assetGuids[leaf.FullPath]))
					leaf.IsChecked = false;
		}

		private static bool IsAsset(string path)
		{
			return !string.IsNullOrEmpty(path)
				&& !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets));
		}

		private void CollectFromSources()
		{
			DependencyCollector.CollectResult result =
				DependencyCollector.Collect(pendingRootPaths, settings.IncludeDependencies);

			missingDependencies = result.MissingDependencies ?? Array.Empty<string>();
			assetGuids = result.AssetGuids;
			unimportedFiles = result.UnimportedFiles;
			rootNode = PackageAssetNode.BuildTree(result.AssetPaths ?? Array.Empty<string>());
			rootNode.ComputeSize();
			assetTypeFilter.Rebuild(EnumerateIncludedLeaves(rootNode));
			RecomputeExcludeCounts();
			RebuildSortedCache();
			InvalidateVisibility();
			MarkSelectionDirty();
			exportedFoldersDirty = true;
		}

		private static IEnumerable<PackageAssetNode> EnumerateLeaves(PackageAssetNode node)
		{
			if (node == null) yield break;
			if (!node.IsFolder)
			{
				yield return node;
				yield break;
			}
			foreach (PackageAssetNode c in node.Children)
				foreach (PackageAssetNode l in EnumerateLeaves(c))
					yield return l;
		}

		private static IEnumerable<PackageAssetNode> EnumerateFolders(PackageAssetNode node)
		{
			if (node == null || !node.IsFolder) yield break;
			yield return node;
			foreach (PackageAssetNode c in node.Children)
				foreach (PackageAssetNode f in EnumerateFolders(c))
					yield return f;
		}

		// --- Selection ---

		private void SetAllLeaves(bool value)
		{
			if (rootNode == null) return;
			foreach (PackageAssetNode leaf in EnumerateLeaves(rootNode))
				leaf.SetChecked(value, false);
			RecomputeAllFromLeaves(rootNode);
			MarkSelectionDirty();
		}

		private void RecomputeAllFromLeaves(PackageAssetNode node)
		{
			if (node == null || !node.IsFolder) return;
			foreach (PackageAssetNode c in node.Children)
				RecomputeAllFromLeaves(c);
			node.RecomputeFromChildren();
		}

		// --- The files as they come to lie in the package ---

		private void EnsureExported()
		{
			if (exportedFoldersDirty)
				RebuildExportedFolders();
			if (!exportedNamesDirty)
				return;
			exportedNamesDirty = false;

			exportTargets.Clear();
			exportedRoot.Name = EffectiveRootName;
			exportedRoot.FullPath = "Assets/" + exportedRoot.Name;
			foreach (PackageAssetNode folder in exportedFolders.Values)
				folder.FullPath = exportedRoot.FullPath + "/" + folder.Name;

			// The ticked files are numbered as the export does it. The others come after them, so they never change a name in the package.
			PathRemapper remapper = new PathRemapper(settings.CollectionMode, exportedRoot.Name);
			foreach (bool ticked in new[] { true, false })
			{
				foreach (PackageAssetNode leaf in exportedLeaves)
				{
					if (leaf.IsChecked != ticked)
						continue;
					string path = remapper.Remap(leaf.FullPath);
					string name = path.Substring(path.LastIndexOf('/') + 1);
					exportTargets[leaf] = new ExportTarget { Path = path, Name = name, IsRenamed = name != leaf.Name };
				}
			}
		}

		private void RebuildExportedFolders()
		{
			exportedFoldersDirty = false;
			exportedNamesDirty = true;
			exportStates.Clear();
			exportedLeaves.Clear();
			// In the order in which the export takes them.
			exportedLeaves.AddRange(EnumerateIncludedLeaves(rootNode));

			foreach (PackageAssetNode folder in exportedFolders.Values.Append(exportedRoot))
			{
				folder.Children.Clear();
				folder.FileSize = 0;
				sortedChildrenCache.Remove(folder);
			}
			foreach (PackageAssetNode leaf in exportedLeaves)
			{
				PackageAssetNode folder = exportedRoot;
				if (settings.CollectionMode == FolderCollectionMode.AutoOrganize)
				{
					string bucket = PathRemapper.BucketOf(leaf.FullPath);
					if (!exportedFolders.TryGetValue(bucket, out folder))
						exportedFolders[bucket] = folder = new PackageAssetNode { Name = bucket, IsFolder = true, Parent = exportedRoot };
					if (folder.Children.Count == 0)
						exportedRoot.Children.Add(folder);
					folder.FileSize += leaf.FileSize;
				}
				folder.Children.Add(leaf);
				exportedRoot.FileSize += leaf.FileSize;
			}
		}

		// What keeps the typed name from being a folder's, or null.
		private string RootNameProblem()
		{
			string name = EffectiveRootName;
			foreach (char c in name)
				if (c == '/' || c == '\\' || char.IsControl(c) || "<>:\"|?*".IndexOf(c) >= 0)
					return string.Format(L("yspFolderNameCharacter", "A folder name can't contain {0}"), char.IsControl(c) ? "U+" + ((int)c).ToString("X4") : c.ToString());
			if (name.EndsWith(".", StringComparison.Ordinal))
				return L("yspFolderNamePeriod", "A folder name can't end with a period");
			// What is left are the names Windows keeps for itself.
			return ProjectPackagePath.TryNormalize("Assets/" + name + "/file", out _, out _)
				? null
				: string.Format(L("yspFolderNameReserved", "Windows doesn't allow a folder named {0}"), name);
		}

		// What becomes of the packages in the other project, if they do not arrive as such, or null.
		private string PackageProblem()
		{
			EnsureSelectionStats();
			if (tickedPackages.Count == 0) return null;
			if (settings.CollectionMode != FolderCollectionMode.KeepStructure)
				return L("yspPackageTakenApart", "Files from Packages will end up in Assets, not in Packages. Use Keep Structure to keep a package whole.");
			if (incompletePackages.Count == 0) return null;
			return string.Format(L("yspPackageNoManifest", "Without package.json, Unity won't recognize these packages unless they are already installed: {0}"),
				string.Join(", ", incompletePackages.OrderBy(name => name, StringComparer.Ordinal)));
		}

		// --- Export ---

		private void DoExport()
		{
			if (rootNode == null)
			{
				EditorUtility.DisplayDialog(L("yspExportEmptyTitle", "Nothing to export"),
					L("yspExportEmptyMsg", "Add sources and click Reload first."), "OK");
				return;
			}

			List<PackageAssetNode> checkedLeaves = new List<PackageAssetNode>();
			foreach (PackageAssetNode leaf in rootNode.EnumerateCheckedLeaves())
				if (!IsLeafExcluded(leaf))
					checkedLeaves.Add(leaf);
			if (checkedLeaves.Count == 0)
			{
				EditorUtility.DisplayDialog(L("yspExportEmptyTitle", "Nothing to export"),
					L("yspExportNoSelectionMsg", "No assets selected."), "OK");
				return;
			}

			if (!TryBuildExportPlan(checkedLeaves, out List<ExportPlanItem> exportPlan, out string preflightError))
			{
				EditorUtility.DisplayDialog(
					L("yspExportPreflightTitle", "Export preflight failed"),
					preflightError,
					"OK");
				return;
			}

			if (missingDependencies != null && missingDependencies.Length > 0)
			{
				if (!EditorUtility.DisplayDialog(
					L("yspMissingDepTitle", "Missing dependencies"),
					string.Format(L("yspMissingDepMsg", "{0} dependencies are missing. Continue anyway?"), missingDependencies.Length),
					L("yspContinue", "Continue"), L("yspCancel", "Cancel")))
					return;
			}

			string startFolder = EditorPrefs.GetString(Prefs.LastExportFolder, Application.dataPath);
			string defaultName = settings.CollectionMode == FolderCollectionMode.KeepStructure
				? "YSP_Export_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss")
				: string.IsNullOrWhiteSpace(folderCollectionRootName)
					? "YSP_Export_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss")
					: folderCollectionRootName.Trim();
			string outPath = EditorUtility.SaveFilePanel(
				L("yspExportPanelTitle", "Export Smart Package"),
				startFolder, defaultName, "unitypackage");
			if (string.IsNullOrEmpty(outPath))
				return;

			if (!DoNonDestructiveExport(exportPlan, outPath))
				return;

			EditorPrefs.SetString(Prefs.LastExportFolder, Path.GetDirectoryName(outPath));
			EditorUtility.RevealInFinder(outPath);
		}

		private bool TryBuildExportPlan(
			List<PackageAssetNode> checkedLeaves,
			out List<ExportPlanItem> exportPlan,
			out string error)
		{
			exportPlan = new List<ExportPlanItem>(checkedLeaves.Count);
			error = null;

			string effectiveRootName = EffectiveRootName;
			if (settings.CollectionMode != FolderCollectionMode.KeepStructure
				&& (effectiveRootName.IndexOf('/') >= 0 || effectiveRootName.IndexOf('\\') >= 0))
			{
				error = L("yspExportRootNested", "The export root must be one folder name, not a nested path.");
				return false;
			}
			if (settings.CollectionMode != FolderCollectionMode.KeepStructure)
			{
				string rootProblem = RootNameProblem();
				if (rootProblem != null)
				{
					error = L("yspExportRootInvalid", "Invalid export root folder.") + "\n\n" + rootProblem;
					return false;
				}
			}

			string projectRoot = Path.GetDirectoryName(Application.dataPath);
			PathRemapper remapper = new PathRemapper(settings.CollectionMode, effectiveRootName);
			HashSet<string> targetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, string> sourceByGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			List<string> errors = new List<string>();

			foreach (PackageAssetNode leaf in checkedLeaves)
			{
				string sourcePath = leaf.FullPath;
				string remapped = remapper.Remap(sourcePath);
				if (!ProjectPackagePath.TryNormalize(remapped, out string normalizedTarget, out string targetError))
				{
					errors.Add(sourcePath + ": invalid export path. " + targetError);
					continue;
				}
				// A package may be a link here, and it is written into another project.
				if (!ProjectPackagePath.IsInPackages(normalizedTarget) && !ProjectPackagePath.TryGetAbsolutePath(
					projectRoot,
					normalizedTarget,
					out _,
					out string targetAbsoluteError))
				{
					errors.Add(sourcePath + ": invalid export target. " + targetAbsoluteError);
					continue;
				}
				if (!targetPaths.Add(normalizedTarget))
				{
					errors.Add(sourcePath + ": duplicate export path " + normalizedTarget);
					continue;
				}

				if (!TryGetSourcePath(
					projectRoot,
					sourcePath,
					out string absAsset,
					out string sourceError))
				{
					errors.Add(sourcePath + ": " + sourceError);
					continue;
				}

				string absMeta = absAsset + ".meta";
				if (!File.Exists(absAsset))
				{
					errors.Add(sourcePath + ": asset file is missing.");
					continue;
				}
				bool isUnimported = unimportedFiles.Contains(sourcePath)
					&& (ProjectPackagePath.IsHidden(sourcePath) || !File.Exists(absMeta));
				if (!isUnimported && !File.Exists(absMeta))
				{
					errors.Add(sourcePath + ": meta file is missing.");
					continue;
				}

				string guid;
				byte[] unimportedMeta = null;
				try
				{
					if (isUnimported)
						unimportedMeta = MakeUnimportedMeta(sourcePath, absMeta, normalizedTarget, sourceByGuid, out guid);
					else
						guid = GuidUtility.ExtractGuidFromMeta(File.ReadAllBytes(absMeta));
				}
				catch (Exception ex)
				{
					errors.Add(sourcePath + ": could not read its meta file. " + ex.Message);
					continue;
				}
				if (!GuidUtility.IsValidGuid(guid))
				{
					errors.Add(sourcePath + ": meta file has no valid GUID.");
					continue;
				}
				if (sourceByGuid.TryGetValue(guid, out string firstGuidSource))
				{
					errors.Add(sourcePath + ": GUID " + guid + " is also used by " + firstGuidSource + ".");
					continue;
				}
				sourceByGuid[guid] = sourcePath;

				exportPlan.Add(new ExportPlanItem
				{
					SourcePath = sourcePath,
					AbsoluteAssetPath = absAsset,
					AbsoluteMetaPath = absMeta,
					TargetPath = normalizedTarget,
					ExpectedGuid = guid,
					MetaBytes = unimportedMeta
				});
			}

			if (errors.Count == 0)
				return true;

			const int maxDisplayedErrors = 12;
			IEnumerable<string> displayedErrors = errors
				.Take(maxDisplayedErrors)
				.Select(item => "- " + item);
			error = "Fix the following problems before exporting:\n\n"
				+ string.Join("\n", displayedErrors.ToArray());
			if (errors.Count > maxDisplayedErrors)
				error += "\n- …and " + (errors.Count - maxDisplayedErrors) + " more.";
			return false;
		}

		/// <summary>The .meta for a file that Unity does not import, and the GUID it is filed under in the package.</summary>
		private static byte[] MakeUnimportedMeta(string sourcePath, string absMeta, string target, Dictionary<string, string> sourceByGuid, out string guid)
		{
			byte[] own = File.Exists(absMeta) ? File.ReadAllBytes(absMeta) : null;
			string ownGuid = GuidUtility.ExtractGuidFromMeta(own);
			guid = GuidUtility.ArchiveGuidFor(sourcePath);

			// Unity's importer writes a file over the one that has the GUID it is filed under, wherever that is: for a file of
			// Samples~ that would be the sample the user has taken into Assets. So it is filed under a GUID that no .meta has. It
			// needs a .meta in any case, as the importer would make one with that very GUID.
			if (ProjectPackagePath.IsInPackages(target))
				return ownGuid != null ? own : GuidUtility.MakeMeta(GuidUtility.StandInGuidFor(target));

			// In Assets it is an asset like any other, with its own GUID unless that is taken.
			guid = GuidUtility.StandInGuidFor(sourcePath);
			if (ownGuid == null)
				return GuidUtility.MakeMeta(guid);
			if (sourceByGuid.ContainsKey(ownGuid) || !string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(ownGuid)))
				return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(own).Replace(ownGuid, guid));
			guid = ownGuid;
			return own;
		}

		// The files of a package are read from where Unity has them.
		private static bool TryGetSourcePath(string projectRoot, string sourcePath, out string absolutePath, out string error)
		{
			if (!ProjectPackagePath.IsInPackages(sourcePath))
				return ProjectPackagePath.TryGetAbsolutePath(projectRoot, sourcePath, out absolutePath, out error);
			absolutePath = ProjectPackagePath.PhysicalPath(sourcePath);
			error = null;
			return true;
		}

		private bool DoNonDestructiveExport(List<ExportPlanItem> exportPlan, string outPath)
		{
			if (!TryLoadExportEntries(exportPlan, out List<UnityPackageEntry> entries, out string preflightError))
			{
				EditorUtility.DisplayDialog(
					L("yspExportPreflightTitle", "Export preflight failed"),
					preflightError,
					"OK");
				return false;
			}

			try
			{
				UnityPackageWriter.Write(outPath, entries, (current, max) =>
				{
					EditorUtility.DisplayProgressBar(
						L("yspExportProgressTitle", "Exporting…"),
						string.Format(L("yspExportProgressMsg", "Writing {0} / {1}"), current, max),
						max == 0 ? 0f : (float)current / max);
				});
				return true;
			}
			catch (Exception ex)
			{
				EditorUtility.DisplayDialog(
					L("yspExportFailedTitle", "Export failed"),
					ex.Message,
					"OK");
				return false;
			}
			finally
			{
				EditorUtility.ClearProgressBar();
			}
		}

		private bool TryLoadExportEntries(
			List<ExportPlanItem> exportPlan,
			out List<UnityPackageEntry> entries,
			out string error)
		{
			entries = new List<UnityPackageEntry>(exportPlan.Count);
			error = null;
			string projectRoot = Path.GetDirectoryName(Application.dataPath);

			for (int i = 0; i < exportPlan.Count; i++)
			{
				ExportPlanItem item = exportPlan[i];
				if (!ProjectPackagePath.TryNormalize(item.TargetPath, out string normalizedTarget, out string targetError))
				{
					error = item.SourcePath + ": invalid export path. " + targetError;
					return false;
				}

				if (!TryGetSourcePath(
					projectRoot,
					item.SourcePath,
					out string currentAssetPath,
					out string sourceError))
				{
					error = item.SourcePath + ": " + sourceError;
					return false;
				}
				string currentMetaPath = currentAssetPath + ".meta";
				if (!string.Equals(currentAssetPath, item.AbsoluteAssetPath, StringComparison.OrdinalIgnoreCase)
					|| !string.Equals(currentMetaPath, item.AbsoluteMetaPath, StringComparison.OrdinalIgnoreCase))
				{
					error = item.SourcePath + ": source path changed after preflight.";
					return false;
				}
				if (!File.Exists(currentAssetPath))
				{
					error = item.SourcePath + ": asset file is missing.";
					return false;
				}
				if (item.MetaBytes == null && !File.Exists(currentMetaPath))
				{
					error = item.SourcePath + ": meta file is missing.";
					return false;
				}

				byte[] assetBytes;
				byte[] metaBytes;
				try
				{
					assetBytes = File.ReadAllBytes(currentAssetPath);
					metaBytes = item.MetaBytes ?? File.ReadAllBytes(currentMetaPath);
				}
				catch (Exception ex)
				{
					error = item.SourcePath + ": could not read the asset or meta file. " + ex.Message;
					return false;
				}

				string metaGuid = GuidUtility.ExtractGuidFromMeta(metaBytes);
				string guid = item.MetaBytes == null ? metaGuid : item.ExpectedGuid;
				if (!GuidUtility.IsValidGuid(guid))
				{
					error = item.SourcePath + ": meta file has no valid GUID.";
					return false;
				}
				if (!string.Equals(guid, item.ExpectedGuid, StringComparison.OrdinalIgnoreCase))
				{
					error = item.SourcePath + ": meta GUID changed after preflight.";
					return false;
				}

				entries.Add(new UnityPackageEntry
				{
					Guid = guid,
					MetaGuid = metaGuid,
					AssetPath = normalizedTarget,
					AssetBytes = assetBytes,
					MetaBytes = metaBytes,
					EntryOrder = i,
					HasAssetMember = true,
					HasMetaMember = true,
					HasPathnameMember = true,
					Size = assetBytes.LongLength
				});
			}

			return true;
		}
	}
}
