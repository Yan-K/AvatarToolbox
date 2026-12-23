using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace YanK
{
	public static class DependencyCollector
	{
		public struct CollectResult
		{
			public string[] AssetPaths;
			/// <summary>The GUID of each of the asset paths.</summary>
			public Dictionary<string, string> AssetGuids;
			public string[] MissingDependencies;
			/// <summary>Those of the asset paths that Unity does not import. Their GUIDs are made up.</summary>
			public HashSet<string> UnimportedFiles;
		}

		public static CollectResult Collect(IEnumerable<string> rootPaths, bool includeDependencies = true, bool includePackages = false)
		{
			HashSet<string> seeds = new HashSet<string>();
			List<string> packageFolders = new List<string>();

			foreach (string raw in rootPaths)
			{
				if (string.IsNullOrEmpty(raw))
					continue;

				string p = raw.Replace('\\', '/');

				if (AssetDatabase.IsValidFolder(p))
				{
					if (ProjectPackagePath.IsInPackages(p))
						packageFolders.Add(p);
					string[] guids = AssetDatabase.FindAssets("", new[] { p });
					foreach (string g in guids)
					{
						string ap = AssetDatabase.GUIDToAssetPath(g);
						if (!string.IsNullOrEmpty(ap) && !AssetDatabase.IsValidFolder(ap))
							seeds.Add(ap);
					}
				}
				else
				{
					seeds.Add(p);
				}
			}

			string[] seedArray = seeds.ToArray();
			// When dependency collection is disabled the export contains only the explicitly
			// selected assets (folders already expanded to the files they directly contain),
			// so referenced-but-unselected assets are not pulled in.
			string[] candidates = includeDependencies
				? AssetDatabase.GetDependencies(seedArray, true)
				: seedArray;

			Dictionary<string, string> resolved = new Dictionary<string, string>();
			List<string> missing = new List<string>();

			foreach (string d in candidates)
			{
				if (string.IsNullOrEmpty(d))
					continue;

				string dep = d.Replace('\\', '/');

				// Of packages only what was added: what is referred to would bring in files of other packages.
				if (!includePackages && !dep.StartsWith("Assets/")
					&& !(ProjectPackagePath.IsInPackages(dep) && seeds.Contains(dep)))
					continue;

				string guid = AssetDatabase.AssetPathToGUID(dep);
				if (string.IsNullOrEmpty(guid))
				{
					missing.Add(dep);
					continue;
				}

				resolved[dep] = guid;
			}

			HashSet<string> unimported = new HashSet<string>();
			foreach (string folder in packageFolders)
				FindUnimported(folder, unimported, missing);
			unimported.ExceptWith(resolved.Keys);
			foreach (string path in unimported)
				resolved[path] = GuidUtility.ArchiveGuidFor(path);

			string[] sortedPaths = resolved.Keys.ToArray();
			System.Array.Sort(sortedPaths, System.StringComparer.Ordinal);

			return new CollectResult
			{
				AssetPaths = sortedPaths,
				AssetGuids = resolved,
				MissingDependencies = missing.ToArray(),
				UnimportedFiles = unimported
			};
		}

		// What Unity does not show in a folder of a package: folders like Samples~, and files it has made no .meta for. Nothing that
		// starts with a period: a package is often a repository, with its .git.
		private static void FindUnimported(string folder, HashSet<string> found, List<string> missing)
		{
			FileSystemInfo[] items;
			try
			{
				items = new DirectoryInfo(ProjectPackagePath.PhysicalPath(folder)).GetFileSystemInfos();
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				missing.Add(folder);
				return;
			}

			foreach (FileSystemInfo item in items)
			{
				if (item.Name.StartsWith(".", StringComparison.Ordinal))
					continue;
				string path = folder + "/" + item.Name;
				if (item is DirectoryInfo)
				{
					// A link can lead back to a folder around it.
					if ((item.Attributes & FileAttributes.ReparsePoint) == 0)
						FindUnimported(path, found, missing);
				}
				else if (!path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
					&& (ProjectPackagePath.IsHidden(path) || !File.Exists(item.FullName + ".meta")))
				{
					found.Add(path);
				}
			}
		}
	}
}
