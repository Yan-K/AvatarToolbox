using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The systems, physics first.</summary>
    public enum SystemId
    {
        PhysBone = 0, DynamicBone = 1, SpringBone10 = 2, SpringBone0 = 3, MagicaCloth2 = 4, ImitatedPhysics = 5, JigglePhysics = 6, Yasp = 7,
        UnityConstraint = 100, VrcConstraint = 101, ImitatedConstraint = 102, YaspConstraint = 103,
    }

    public enum Category { Physics, Constraint }

    public enum SourceKind { Scene, PrefabStage, PrefabAsset }

    /// <summary>
    /// Something dropped into the tool. The <see cref="Root"/> of a prefab file is the root object inside the file: it is read and
    /// never written.
    /// </summary>
    public sealed class SourceRoot
    {
        public GameObject Root;
        public SourceKind Kind;
        /// <summary>The prefab's file; null for a scene object.</summary>
        public string AssetPath;
        /// <summary>The folder a copy of the prefab goes to; null when there is none yet, and then no copy can be made. Always null for a scene object.</summary>
        public string OutputFolder;

        /// <summary>Null when nothing is dropped. Any object inside a prefab file stands for the whole file.</summary>
        public static SourceRoot From(GameObject dropped)
        {
            if (!dropped) return null;
            if (EditorUtility.IsPersistent(dropped))
            {
                string file = AssetDatabase.GetAssetPath(dropped);
                return new SourceRoot { Root = dropped.transform.root.gameObject, Kind = SourceKind.PrefabAsset, AssetPath = file, OutputFolder = FolderFor(file) };
            }
            var stage = PrefabStageUtility.GetPrefabStage(dropped);
            if (stage != null)
                return new SourceRoot { Root = dropped, Kind = SourceKind.PrefabStage, AssetPath = stage.assetPath, OutputFolder = FolderFor(stage.assetPath) };
            return new SourceRoot { Root = dropped, Kind = SourceKind.Scene };
        }

        /// <summary>Whether it is the root or anything under it.</summary>
        public bool Covers(Transform t) => t && Root && t.IsChildOf(Root.transform);

        private static string FolderFor(string file)
        {
            if (string.IsNullOrEmpty(file) || !file.StartsWith("Assets/", StringComparison.Ordinal)) return null;
            var asset = AssetDatabase.LoadMainAssetAtPath(file);
            if (!asset || PrefabUtility.IsPartOfImmutablePrefab(asset)) return null;
            string folder = Path.GetDirectoryName(file).Replace('\\', '/');
            return CanWriteTo(folder) ? folder : null;
        }

        // The read-only flag of a folder says nothing on Windows, where Explorer sets it on folders with an icon of their own.
        private static bool CanWriteTo(string folder)
        {
            try
            {
                // Unity never imports names that start with a dot.
                using (new FileStream(Path.Combine(folder, "." + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                    return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>What was read from one source item. Nothing changes it after that: the same model is planned again for every target.</summary>
    public abstract class SourceModel
    {
        public SystemId System;
        /// <summary>The object the component is on, in the original hierarchy.</summary>
        public GameObject Host;
        /// <summary>The component's own switch, whether or not its object is active.</summary>
        public bool Enabled = true;
        public readonly FeatureLog Used = new FeatureLog();
    }

    /// <summary>What the source makes use of, so that nothing is lost without a word.</summary>
    public sealed class FeatureLog
    {
        /// <summary>The fields behind each feature in use, as serialized paths.</summary>
        public readonly Dictionary<Feature, List<string>> InUse = new Dictionary<Feature, List<string>>();
        /// <summary>Fields that differ from the default and that the adapter did not read.</summary>
        public readonly List<string> Unread = new List<string>();

        public void Add(Feature feature, string path)
        {
            if (feature == Feature.None) return;
            if (!InUse.TryGetValue(feature, out var paths)) InUse.Add(feature, paths = new List<string>());
            if (!paths.Contains(path)) paths.Add(path);
        }

        /// <summary>
        /// Issues for all that is in use and that nobody has said anything about, and one for the fields that were not read.
        /// <paramref name="handled"/>: what the target converts in full. <paramref name="reported"/>: the issues so far, from
        /// reading and from planning; one with a feature speaks for it, and for <see cref="Feature.Other"/> only for the fields it
        /// names, if it names any.
        /// </summary>
        public List<Issue> Leftover(SystemId target, ICollection<Feature> handled, IReadOnlyList<Issue> reported)
        {
            var issues = new List<Issue>();
            foreach (var use in InUse)
            {
                if (handled.Contains(use.Key)) continue;
                var told = new List<Issue>();
                foreach (var issue in reported)
                    if (issue.Feature == use.Key) told.Add(issue);

                if (use.Key != Feature.Other)
                {
                    if (told.Count == 0) issues.Add(Lost(use.Key, target, use.Key, use.Value));
                    continue;
                }
                if (told.Exists(i => i.Fields.Count == 0)) continue;
                foreach (string path in use.Value)
                    if (!told.Exists(i => i.Fields.Contains(path))) issues.Add(Lost(path, target, Feature.Other, new[] { path }));
            }
            if (Unread.Count > 0)
            {
                var unread = new Issue(IssueLevel.Warning, "ypcUnread", "These settings are not known to this tool and were not converted: {0}", string.Join(", ", Unread));
                unread.Fields.AddRange(Unread);
                issues.Add(unread);
            }
            return issues;
        }

        private static Issue Lost(object name, SystemId target, Feature feature, IEnumerable<string> paths)
        {
            var issue = new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", name, target) { Feature = feature };
            issue.Fields.AddRange(paths);
            return issue;
        }
    }
}
