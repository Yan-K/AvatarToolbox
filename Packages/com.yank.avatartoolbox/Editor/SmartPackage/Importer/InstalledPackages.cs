using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.PackageManager;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace YanK
{
	// The packages a project uses from git, a registry, a tarball, a folder elsewhere or Unity itself.
	// Unity prefers a copy in the project's own Packages folder, so importing one puts it there and
	// leaves the installed version and the manifest as they are.
	//
	// Until Unity resolves the packages again, System.IO on "Packages/<name>/…" of such a package, as
	// a full path too, reads and writes where it is installed: its source folder or the PackageCache.
	public static class InstalledPackages
	{
		// By package name. Must be called on the main thread.
		public static Dictionary<string, PackageInfo> Capture()
		{
			var installed = new Dictionary<string, PackageInfo>(StringComparer.OrdinalIgnoreCase);
			foreach (PackageInfo package in PackageInfo.GetAllRegisteredPackages())
				if (package.source != PackageSource.Embedded)
					installed[package.name] = package;
			return installed;
		}

		// The package a normalized path belongs to: "com.a" for "Packages/com.a" and what is in it.
		public static string NameAt(string path)
		{
			const string packages = "Packages/";
			if (string.IsNullOrEmpty(path) || !path.StartsWith(packages, StringComparison.OrdinalIgnoreCase))
				return null;
			int end = path.IndexOf('/', packages.Length);
			return end < 0 ? path.Substring(packages.Length) : path.Substring(packages.Length, end - packages.Length);
		}

		public static bool IsTargeted(IEnumerable<LoadedPackage> packages, Dictionary<string, PackageInfo> installed)
		{
			foreach (LoadedPackage package in packages)
				foreach (UnityPackageEntry entry in package.Entries)
				{
					string name = NameAt(entry?.AssetPath);
					if (name != null && installed.ContainsKey(name))
						return true;
				}
			return false;
		}

		// Whether the project's Packages folder itself holds a folder of that name. Asking for the
		// folder would answer for the installed version.
		public static bool HasFolder(string projectRoot, string name)
		{
			foreach (string folder in Directory.GetDirectories(Path.Combine(projectRoot, "Packages")))
				if (string.Equals(Path.GetFileName(folder), name, StringComparison.OrdinalIgnoreCase))
					return true;
			return false;
		}

		// What carrying out the plan does to installed packages; null when it touches none.
		public static string Warning(ImportPlan plan, Dictionary<string, PackageInfo> installed, string projectRoot)
		{
			var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
			var withManifest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (ImportPlanItem item in plan.OrderedItems)
			{
				if (item.ReplacesPackage == null)
					continue;
				names.Add(item.ReplacesPackage);
				if (string.Equals(item.TargetPath, "Packages/" + item.ReplacesPackage + "/package.json", StringComparison.OrdinalIgnoreCase))
					withManifest.Add(item.ReplacesPackage);
			}

			string replaced = string.Empty, ignored = string.Empty, merged = string.Empty;
			foreach (string name in names)
			{
				string line = "\n• " + Describe(installed[name]);
				if (withManifest.Contains(name))
					replaced += line;
				else
					ignored += line;
				if (HasFolder(projectRoot, name))
					merged += "\n• Packages/" + name;
			}
			var parts = new List<string>();
			if (replaced.Length > 0)
				parts.Add(string.Format(YanKLocalization.L("yspInstalledReplace", "Already installed in this project:{0}\n\nIf you continue, the files are written into this project's Packages folder and replace the installed version."), replaced));
			// Without package.json Unity does not see the folder as a package.
			if (ignored.Length > 0)
				parts.Add(string.Format(YanKLocalization.L("yspInstalledNoManifest", "Already installed in this project, but this import has no package.json for it:{0}\n\nIf you continue, the files are written into this project's Packages folder, but Unity won't recognize them as a package and keeps using the installed version."), ignored));
			// An earlier import without package.json leaves such a folder.
			if (merged.Length > 0)
				parts.Add(string.Format(YanKLocalization.L("yspInstalledFolderExists", "This folder already exists. Files with the same path in it are overwritten:{0}"), merged));
			return parts.Count == 0 ? null : string.Join("\n\n", parts);
		}

		private static string Describe(PackageInfo package)
		{
			string text = package.name + " " + package.version;
			// "name@where" for git and tarballs.
			string where = package.packageId.Substring(package.packageId.IndexOf('@') + 1);
			switch (package.source)
			{
				case PackageSource.Git:
					return text + " (Git: " + where + ")";
				case PackageSource.Local:
					return text + " (" + YanKLocalization.L("yspInstalledLocal", "Local folder") + ": " + package.resolvedPath + ")";
				case PackageSource.LocalTarball:
					return text + " (" + YanKLocalization.L("yspInstalledTarball", "Local tarball") + ": "
						+ (where.StartsWith("file:", StringComparison.Ordinal) ? where.Substring("file:".Length) : where) + ")";
				case PackageSource.BuiltIn:
					return text + " (" + YanKLocalization.L("yspInstalledBuiltIn", "Built into Unity") + ")";
				default:
					return text + " (Registry)";
			}
		}
	}
}
