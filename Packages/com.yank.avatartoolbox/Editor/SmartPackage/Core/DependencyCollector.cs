using System.Collections.Generic;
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
		}

		public static CollectResult Collect(IEnumerable<string> rootPaths, bool includeDependencies = true, bool includePackages = false)
		{
			HashSet<string> seeds = new HashSet<string>();

			foreach (string raw in rootPaths)
			{
				if (string.IsNullOrEmpty(raw))
					continue;

				string p = raw.Replace('\\', '/');

				if (AssetDatabase.IsValidFolder(p))
				{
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

				if (!includePackages && !dep.StartsWith("Assets/"))
					continue;

				string guid = AssetDatabase.AssetPathToGUID(dep);
				if (string.IsNullOrEmpty(guid))
				{
					missing.Add(dep);
					continue;
				}

				resolved[dep] = guid;
			}

			string[] sortedPaths = resolved.Keys.ToArray();
			System.Array.Sort(sortedPaths, System.StringComparer.Ordinal);

			return new CollectResult
			{
				AssetPaths = sortedPaths,
				AssetGuids = resolved,
				MissingDependencies = missing.ToArray()
			};
		}
	}
}
