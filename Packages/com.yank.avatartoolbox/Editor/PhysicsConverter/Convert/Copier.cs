using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>From an object to the one in the same place of the copy. Anything outside the copied roots stands for itself.</summary>
    public sealed class CopyMap
    {
        private readonly Dictionary<UnityEngine.Object, UnityEngine.Object> _copies = new Dictionary<UnityEngine.Object, UnityEngine.Object>();

        private CopyMap() { }

        public static CopyMap Identity { get; } = new CopyMap();

        /// <summary>Null when the two sides don't have the same objects and components, with the place where they differ. Before the copy is changed.</summary>
        public static CopyMap Build(IReadOnlyList<(GameObject original, GameObject copy)> roots, out string difference)
        {
            var map = new CopyMap();
            foreach (var (original, copy) in roots)
            {
                difference = map.Add(original, copy, original.name);
                if (difference != null) return null;
            }
            difference = null;
            return map;
        }

        /// <summary>Returns the path of the first object that is not the same on both sides; null when all are.</summary>
        private string Add(GameObject original, GameObject copy, string path)
        {
            var components = Saved(original.GetComponents<Component>());
            var copies = Saved(copy.GetComponents<Component>());
            if (components.Count != copies.Count) return path;
            _copies[original] = copy;
            for (int i = 0; i < components.Count; i++)
            {
                // One with a missing script is null.
                if (components[i] ? !copies[i] || components[i].GetType() != copies[i].GetType() : copies[i]) return path;
                if (components[i]) _copies[components[i]] = copies[i];
            }

            var children = Saved(original.transform.Cast<Transform>());
            var childCopies = Saved(copy.transform.Cast<Transform>());
            if (children.Count != childCopies.Count) return path;
            for (int i = 0; i < children.Count; i++)
            {
                string childPath = path + "/" + children[i].name;
                if (children[i].name != childCopies[i].name) return childPath;
                string difference = Add(children[i].gameObject, childCopies[i].gameObject, childPath);
                if (difference != null) return difference;
            }
            return null;
        }

        // What tools put into a scene only for display is never copied.
        private static List<T> Saved<T>(IEnumerable<T> all) where T : Component =>
            all.Where(c => !c || ((c is Transform ? c.gameObject.hideFlags : c.hideFlags) & HideFlags.DontSaveInEditor) == 0).ToList();

        /// <summary>For a GameObject, Transform or Component; an asset stays as it is.</summary>
        public UnityEngine.Object Map(UnityEngine.Object original) => !ReferenceEquals(original, null) && _copies.TryGetValue(original, out var copy) ? copy : original;

        /// <summary>Whether there is a copy of it.</summary>
        public bool Covers(UnityEngine.Object original) => !ReferenceEquals(original, null) && _copies.ContainsKey(original);
    }

    /// <summary>Something went wrong that there is an issue for.</summary>
    internal sealed class IssueException : Exception
    {
        public readonly Issue Issue;
        public IssueException(Issue issue) : base(issue.Key) { Issue = issue; }
    }

    internal static class Copier
    {
        private const string Suffix = " (Converted)";

        /// <summary>What a copy of the file corresponds to, object by object.</summary>
        public static GameObject OriginalOf(SourceRoot root)
        {
            var stage = root.Kind == SourceKind.PrefabStage ? PrefabStageUtility.GetPrefabStage(root.Root) : null;
            return stage != null ? stage.prefabContentsRoot : root.Root;
        }

        /// <summary>Copies an object of a scene next to itself, with Undo. An instance of a prefab stays one.</summary>
        public static GameObject Duplicate(GameObject original)
        {
            var selection = Selection.objects;
            GameObject copy;
            try
            {
                Selection.objects = new UnityEngine.Object[] { original };
                Unsupported.DuplicateGameObjectsUsingPasteboard();
                copy = Selection.activeGameObject;
            }
            finally { Selection.objects = selection; }
            if (!copy || copy == original) throw new InvalidOperationException("Unity did not duplicate " + original.name);

            var parent = original.transform.parent;
            var siblings = parent ? parent.Cast<Transform>().Select(t => t.gameObject) : original.scene.GetRootGameObjects();
            string name = ObjectNames.GetUniqueName(siblings.Where(s => s != copy).Select(s => s.name).ToArray(), original.name + Suffix);
            Undo.RecordObject(copy, "Rename");
            copy.name = name;
            Undo.FlushUndoRecordObjects();
            return copy;
        }

        public static CopyMap MapOf(IReadOnlyList<(GameObject original, GameObject copy)> roots) => CopyMap.Build(roots, out string difference)
            ?? throw new IssueException(new Issue(IssueLevel.Error, "ypcCopyDiffers", "The copy is not the same as the original at {0}", difference));
    }
}
