using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YanK.PhysicsConverter
{
    /// <summary>Where a plan is carried out: in the scene with Undo, or in the copy of a file without. Can be used again after End.</summary>
    public interface IApplyTarget
    {
        /// <summary>Makes the copy first if there is to be one. Throws when it can't.</summary>
        CopyMap Begin();
        GameObject AddObject(Transform parent, string name);
        /// <summary>Null when Unity refuses.</summary>
        Component AddComponent(GameObject gameObject, Type type);
        /// <summary>Writes the changed fields into the object.</summary>
        void Commit(SerializedObject changed);
        void Remove(Component component);
        UnityEngine.Object CreateAsset(Type scriptableObject, string fileName);

        /// <summary>Saves a file and loads it again. Given the objects in use, returns the same ones as loaded, null for those that are gone. In a scene they stay as they are.</summary>
        IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used);
        /// <summary>Puts everything back, and deletes the copy and the new assets. Throws at the end when some of it could not be done.</summary>
        void Revert();
        /// <summary>Always called at the end, and never throws.</summary>
        void End();
    }

    /// <summary>Everything is as it was before, except that Unity could not delete these new files.</summary>
    internal sealed class FilesLeftException : Exception
    {
        public readonly IReadOnlyList<string> Paths;
        public FilesLeftException(IReadOnlyList<string> paths) : base("Could not delete " + string.Join(", ", paths)) { Paths = paths; }
    }

    public sealed class SceneTarget : IApplyTarget
    {
        internal const string UndoName = "YPC Convert";
        private const string AssetFolder = "Assets/Yan-K/Physics Converter";

        private readonly PlanSession _session;
        private readonly NewAssets _assets = new NewAssets();
        private int _group;

        public SceneTarget(PlanSession session) { _session = session ?? throw new ArgumentNullException(nameof(session)); }

        public CopyMap Begin()
        {
            _assets.Forget();
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            _group = Undo.GetCurrentGroup();
            return _session.Copies ? Copier.MapOf(_session.Roots.ConvertAll(r => (r.Root, Copier.Duplicate(r.Root, _session.CopyNames[r])))) : CopyMap.Identity;
        }

        public GameObject AddObject(Transform parent, string name)
        {
            var added = NewObject(parent, name);
            Undo.RegisterCreatedObjectUndo(added, UndoName);
            return added;
        }

        internal static GameObject NewObject(Transform parent, string name)
        {
            var added = new GameObject(name);
            added.transform.SetParent(parent, false);
            added.layer = parent.gameObject.layer;
            return added;
        }

        /// <summary>
        /// Where something for the whole scene goes: the scene of the first root that is in one, else the active scene, as an object
        /// in Prefab Mode will be used there. Not valid when all are prefab files.
        /// </summary>
        internal static Scene SceneFor(IEnumerable<SourceRoot> roots)
        {
            var open = roots.Where(r => r != null && r.Root && r.Kind != SourceKind.PrefabAsset).ToList();
            if (open.Count == 0) return default;
            var inScene = open.Find(r => r.Kind == SourceKind.Scene);
            return inScene != null && inScene.Root.scene.IsValid() ? inScene.Root.scene : SceneManager.GetActiveScene();
        }

        /// <summary>A new object at the top of the scene with this component, with Undo; from the prefab when there is one that has it.</summary>
        internal static Component AddToScene(Scene scene, string name, Type type, GameObject prefab = null)
        {
            GameObject added;
            if (prefab && prefab.GetComponentInChildren(type, true)) added = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            else
            {
                added = new GameObject(name);
                if (added.scene != scene) SceneManager.MoveGameObjectToScene(added, scene);
                added.AddComponent(type);
            }
            Undo.RegisterCreatedObjectUndo(added, UndoName);
            return added.GetComponentInChildren(type, true);
        }

        public Component AddComponent(GameObject gameObject, Type type) => Undo.AddComponent(gameObject, type);

        public void Commit(SerializedObject changed)
        {
            // Undo does not delete a new asset, so it should not empty it either.
            if (EditorUtility.IsPersistent(changed.targetObject)) changed.ApplyModifiedPropertiesWithoutUndo();
            else changed.ApplyModifiedProperties();
        }

        public void Remove(Component component) => Undo.DestroyObjectImmediate(component);
        public UnityEngine.Object CreateAsset(Type scriptableObject, string fileName) => _assets.Create(scriptableObject, AssetFolder, fileName);

        public IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used)
        {
            _assets.Save();
            return used;
        }

        public void Revert()
        {
            Undo.RevertAllDownToGroup(_group);
            _assets.Delete(null);
        }

        public void End()
        {
            Undo.CollapseUndoOperations(_group);
            Undo.SetCurrentGroupName(UndoName);
            // Whatever comes next is a step of its own.
            Undo.IncrementCurrentGroup();
        }
    }

    public sealed class AssetTarget : IApplyTarget
    {
        private readonly PlanSession _session;
        private readonly NewAssets _assets = new NewAssets();
        private string _path;
        private GameObject _contents;

        public AssetTarget(PlanSession session) { _session = session ?? throw new ArgumentNullException(nameof(session)); }

        public CopyMap Begin()
        {
            _assets.Forget();
            _path = null;
            var root = _session.Roots[0];
            // The place may have been taken since it was planned.
            string path = AssetDatabase.GenerateUniqueAssetPath(_session.OutputPath);
            if (string.IsNullOrEmpty(path) || !AssetDatabase.CopyAsset(root.AssetPath, path)) throw new InvalidOperationException("Unity could not copy " + root.AssetPath + " to " + _session.OutputPath);
            _path = path;
            _contents = PrefabUtility.LoadPrefabContents(path);
            return Copier.MapOf(new[] { (Copier.OriginalOf(root), _contents) });
        }

        public GameObject AddObject(Transform parent, string name) => SceneTarget.NewObject(parent, name);
        public Component AddComponent(GameObject gameObject, Type type) => gameObject.AddComponent(type);
        public void Commit(SerializedObject changed) => changed.ApplyModifiedPropertiesWithoutUndo();
        public void Remove(Component component) => UnityEngine.Object.DestroyImmediate(component);
        public UnityEngine.Object CreateAsset(Type scriptableObject, string fileName) => _assets.Create(scriptableObject, Path.GetDirectoryName(_path).Replace('\\', '/'), fileName);

        public IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used)
        {
            _assets.Save();
            var places = used.Select(PlaceOf).ToArray();
            PrefabUtility.SaveAsPrefabAsset(_contents, _path, out bool saved);
            Unload();
            if (!saved) throw new InvalidOperationException("Unity could not save " + _path);

            AssetDatabase.ImportAsset(_path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(_path);
            if (!root) throw new InvalidOperationException("Unity could not load " + _path);
            return used.Select((o, i) => places[i] != null ? places[i].In(root) : o).ToArray();
        }

        /// <summary>Null for what is not part of the file, which stays as it is.</summary>
        private Place PlaceOf(UnityEngine.Object o)
        {
            var on = o is GameObject gameObject && gameObject ? gameObject : o is Component component && component ? component.gameObject : null;
            return on && on.transform.IsChildOf(_contents.transform) ? new Place(_contents.transform, on, o as Component) : null;
        }

        /// <summary>Where an object is in a hierarchy, by numbers: names can occur twice.</summary>
        private sealed class Place
        {
            private readonly List<int> _children = new List<int>();
            private readonly int _component = -1;

            public Place(Transform root, GameObject on, Component component)
            {
                for (var t = on.transform; t != root; t = t.parent) _children.Insert(0, t.GetSiblingIndex());
                if (component) _component = Array.IndexOf(on.GetComponents<Component>(), component);
            }

            public UnityEngine.Object In(GameObject root)
            {
                var t = root.transform;
                foreach (int child in _children)
                {
                    if (child >= t.childCount) return null;
                    t = t.GetChild(child);
                }
                if (_component < 0) return t.gameObject;
                var components = t.GetComponents<Component>();
                return _component < components.Length ? components[_component] : null;
            }
        }

        private void Unload()
        {
            if (_contents) PrefabUtility.UnloadPrefabContents(_contents);
            _contents = null;
        }

        public void Revert()
        {
            Unload();
            string copy = _path;
            _path = null;
            _assets.Delete(copy);
        }

        public void End() => Unload();
    }

    /// <summary>The assets made by one conversion. Deletes nothing else.</summary>
    internal sealed class NewAssets
    {
        private readonly List<ScriptableObject> _assets = new List<ScriptableObject>();
        private readonly List<string> _files = new List<string>(), _folders = new List<string>();

        public UnityEngine.Object Create(Type type, string folder, string fileName)
        {
            MakeFolder(folder);
            var asset = ScriptableObject.CreateInstance(type);
            if (!asset) throw new InvalidOperationException("Unity did not make a " + type.Name);
            string name = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + name + ".asset");
            AssetDatabase.CreateAsset(asset, path);
            if (!AssetDatabase.Contains(asset)) throw new InvalidOperationException("Unity could not save " + path);
            _assets.Add(asset);
            _files.Add(path);
            return asset;
        }

        private void MakeFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            MakeFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
            _folders.Add(folder);
        }

        public void Save()
        {
            foreach (var asset in _assets) AssetDatabase.SaveAssetIfDirty(asset);
        }

        /// <param name="copy">One more file to delete; null = none.</param>
        public void Delete(string copy)
        {
            if (copy != null) _files.Insert(0, copy);
            // Another program may have it open.
            var left = _files.Where(file => !AssetDatabase.DeleteAsset(file) && File.Exists(file)).ToArray();
            for (int i = _folders.Count - 1; i >= 0; i--)
                if (Directory.Exists(_folders[i]) && Directory.GetFileSystemEntries(_folders[i]).Length == 0) AssetDatabase.DeleteAsset(_folders[i]);
            Forget();
            if (left.Length > 0) throw new FilesLeftException(left);
        }

        public void Forget()
        {
            _assets.Clear();
            _files.Clear();
            _folders.Clear();
        }
    }
}
