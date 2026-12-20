using System;
using System.Collections.Generic;
using System.IO;

namespace YanK
{
	public sealed class PathRemapper
	{
		private static readonly Dictionary<string, string> BucketByExtension = BuildBucketTable();

		private readonly FolderCollectionMode mode;
		private readonly string rootFolderName;
		private readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		// The last number each path was given, as all before it are taken.
		private readonly Dictionary<string, int> numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		public PathRemapper(FolderCollectionMode mode, string rootFolderName)
		{
			this.mode = mode;
			this.rootFolderName = string.IsNullOrEmpty(rootFolderName) ? "YSP_Export" : rootFolderName;
		}

		public string Remap(string originalAssetPath)
		{
			if (string.IsNullOrEmpty(originalAssetPath))
				return originalAssetPath;

			string normalized = originalAssetPath.Replace('\\', '/');

			switch (mode)
			{
				case FolderCollectionMode.KeepStructure:
					return normalized;
				case FolderCollectionMode.AutoOrganize:
					return Reserve("Assets/" + rootFolderName + "/" + BucketOf(normalized), Path.GetFileName(normalized));
				case FolderCollectionMode.SingleFolder:
					return Reserve("Assets/" + rootFolderName, Path.GetFileName(normalized));
				default:
					return normalized;
			}
		}

		/// <summary>The folder for this kind of file under Auto Organize.</summary>
		public static string BucketOf(string assetPath)
		{
			string ext = Path.GetExtension(Path.GetFileName(assetPath)).ToLowerInvariant();
			return BucketByExtension.TryGetValue(ext, out string bucket) ? bucket : "Other";
		}

		// The folder is never given to Path: its name may be half typed, and Path throws on characters that no name can have.
		private string Reserve(string folder, string fileName)
		{
			string candidate = folder + "/" + fileName;
			if (taken.Add(candidate))
				return candidate;

			string stem = Path.GetFileNameWithoutExtension(fileName);
			string ext = Path.GetExtension(fileName);
			numbers.TryGetValue(candidate, out int n);
			string next;
			do next = folder + "/" + stem + "_" + ++n + ext;
			while (!taken.Add(next));
			numbers[candidate] = n;
			return next;
		}

		private static Dictionary<string, string> BuildBucketTable()
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			Add(map, "Models", ".fbx", ".obj", ".blend", ".dae", ".3ds");
			Add(map, "Materials", ".mat");
			Add(map, "Textures", ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".hdr", ".tif", ".tiff", ".bmp");
			Add(map, "Animations", ".anim", ".controller", ".overrideController");
			Add(map, "Shaders", ".shader", ".shadergraph", ".compute", ".cginc", ".hlsl");
			Add(map, "Prefabs", ".prefab");
			Add(map, "Scenes", ".unity");
			Add(map, "Audio", ".wav", ".mp3", ".ogg", ".aif", ".aiff", ".flac");
			Add(map, "Scripts", ".cs", ".asmdef", ".asmref");
			return map;
		}

		private static void Add(Dictionary<string, string> map, string bucket, params string[] exts)
		{
			foreach (string e in exts)
				map[e] = bucket;
		}
	}
}
