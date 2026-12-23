using System;
using System.Collections.Generic;
using UnityEditor;

namespace YanK
{
	public class ExporterSettings
	{
		public enum SortMode { Name, Size, Type }

		public string ExcludeExtensionsRaw = ".cs,.shader";
		// The excluded extensions also apply to the files of packages, which would mostly come without their code then.
		public bool ExcludeExtensionsInPackages;
		public string ExcludeNamesRaw = "";
		public SortMode Sort = SortMode.Name;
		public bool Ascending = true;
		public string SearchText = "";
		public FolderCollectionMode CollectionMode = FolderCollectionMode.KeepStructure;
		// The tree shows where the files are in the project, not where they come to lie in the package.
		public bool ShowOriginal;

		// When true (default) the exporter automatically collects every asset referenced
		// by the selection. When false, only the assets the user added (folders expand to
		// the files they directly contain) are exported.
		public bool IncludeDependencies = true;

		private const string KeyExcludeExtensions = "YSP_ExcludeExtensions";
		private const string KeyExcludeExtensionsInPackages = "YSP_ExcludeExtensionsInPackages";
		private const string KeyExcludeNames = "YSP_ExcludeGlobs";
		private const string KeySortMode = "YSP_SortMode";
		private const string KeySortAscending = "YSP_SortAscending";
		private const string KeyFolderCollectionMode = "YSP_FolderCollectionMode";
		private const string KeyIncludeDependencies = "YSP_IncludeDependencies";
		private const string KeyShowOriginal = "YSP_ShowOriginal";

		public void Load()
		{
			ExcludeExtensionsRaw = EditorPrefs.GetString(KeyExcludeExtensions, ".cs,.shader");
			ExcludeExtensionsInPackages = EditorPrefs.GetBool(KeyExcludeExtensionsInPackages, false);
			ExcludeNamesRaw = EditorPrefs.GetString(KeyExcludeNames, "");
			Sort = (SortMode)EditorPrefs.GetInt(KeySortMode, (int)SortMode.Name);
			Ascending = EditorPrefs.GetBool(KeySortAscending, true);
			int collectionMode = EditorPrefs.GetInt(KeyFolderCollectionMode, (int)FolderCollectionMode.KeepStructure);
			CollectionMode = Enum.IsDefined(typeof(FolderCollectionMode), collectionMode)
				? (FolderCollectionMode)collectionMode
				: FolderCollectionMode.KeepStructure;
			IncludeDependencies = EditorPrefs.GetBool(KeyIncludeDependencies, true);
			ShowOriginal = EditorPrefs.GetBool(KeyShowOriginal, false);
		}

		public void Save()
		{
			EditorPrefs.SetString(KeyExcludeExtensions, ExcludeExtensionsRaw ?? "");
			EditorPrefs.SetBool(KeyExcludeExtensionsInPackages, ExcludeExtensionsInPackages);
			EditorPrefs.SetString(KeyExcludeNames, ExcludeNamesRaw ?? "");
			EditorPrefs.SetInt(KeySortMode, (int)Sort);
			EditorPrefs.SetBool(KeySortAscending, Ascending);
			EditorPrefs.SetInt(KeyFolderCollectionMode, (int)CollectionMode);
			EditorPrefs.SetBool(KeyIncludeDependencies, IncludeDependencies);
			EditorPrefs.SetBool(KeyShowOriginal, ShowOriginal);
		}

		public IEnumerable<string> ParseExtensions()
		{
			if (string.IsNullOrEmpty(ExcludeExtensionsRaw))
				yield break;

			string[] parts = ExcludeExtensionsRaw.Split(',');
			foreach (string raw in parts)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;

				string s = raw.Trim().ToLowerInvariant();
				if (!s.StartsWith("."))
					s = "." + s;
				yield return s;
			}
		}

		public IEnumerable<string> ParseRegexPatterns()
		{
			if (string.IsNullOrEmpty(ExcludeNamesRaw))
				yield break;

			string[] parts = ExcludeNamesRaw.Split(new[] { ',', '\n', '\r' });
			foreach (string raw in parts)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;
				yield return raw.Trim();
			}
		}
	}
}
