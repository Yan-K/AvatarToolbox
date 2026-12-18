using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    internal enum SourceKind { Asset, OpenScenes, Project }

    /// <summary>One thing the user wants the materials of: a material, an object, a prefab or model, a folder, a scene file, all open scenes, or the project.</summary>
    [Serializable]
    internal sealed class MaterialSource
    {
        public SourceKind kind;
        public Object asset;                                       // only for Asset; can also be an object in a scene

        public static MaterialSource OpenScenes => new MaterialSource { kind = SourceKind.OpenScenes };
        public static MaterialSource Project => new MaterialSource { kind = SourceKind.Project };

        /// <summary>Null for something that can't have materials.</summary>
        public static MaterialSource Of(Object o)
        {
            if (o is Component component) o = component.gameObject;
            return o is Material || o is GameObject || o is SceneAsset || IsFolder(o) ? new MaterialSource { asset = o } : null;
        }

        public bool IsGone => kind == SourceKind.Asset && asset == null;
        public bool Same(MaterialSource other) => kind == other.kind && asset == other.asset;
        public static bool IsFolder(Object o) => o is DefaultAsset && AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(o));
    }

    /// <summary>A place that holds a material: the component, and the property in it.</summary>
    internal readonly struct MaterialUser : IEquatable<MaterialUser>
    {
        public readonly Component owner;
        public readonly string path;                               // null for a renderer: its slots are looked up when they are changed

        public MaterialUser(Component owner, string path) { this.owner = owner; this.path = path; }
        public bool Equals(MaterialUser other) => ReferenceEquals(owner, other.owner) && path == other.path;
        public override bool Equals(object o) => o is MaterialUser other && Equals(other);
        public override int GetHashCode() => (ReferenceEquals(owner, null) ? 0 : owner.GetHashCode()) ^ (path?.GetHashCode() ?? 0);
    }

    /// <summary>A material that was found. One that is only known from its file is not loaded, and is not kept once it was.</summary>
    internal sealed class FoundMaterial
    {
        readonly Material _kept;

        public readonly string Guid;                               // null = only in memory
        public readonly long FileId;
        public string Name;
        public string ShaderName;                                  // null when the shader is gone
        public BrokenKind Broken;
        public DetectResult Detected;                              // never null
        public readonly List<MaterialUser> Users = new List<MaterialUser>();

        public FoundMaterial(Material kept, string guid, long fileId) { _kept = kept; Guid = guid; FileId = fileId; }

        /// <summary>Found in an object, so it is in memory anyway.</summary>
        public bool IsLoaded => !ReferenceEquals(_kept, null);

        /// <summary>The same for the same material in another scan.</summary>
        public object Key => Guid != null ? (object)(Guid, FileId) : _kept;

        /// <summary>Null when it is gone, or only in memory.</summary>
        public string Path => Guid == null ? null : AssetDatabase.GUIDToAssetPath(Guid);

        public bool IsGone => IsLoaded ? _kept == null
            : string.IsNullOrEmpty(Path) || string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(Path, AssetPathToGUIDOptions.OnlyExistingAssets));

        /// <summary>Null when it is gone.</summary>
        public Material Load() => IsLoaded ? _kept : AssetDatabase.LoadAssetAtPath<Material>(Path);
    }

    /// <summary>Finds the materials of the sources, in steps small enough for a window to draw between them. Of a material file only the text is read, unless nobody knows its shader.</summary>
    internal sealed class MaterialFinder
    {
        const long kMainMaterial = 2100000;

        readonly struct FileInfo
        {
            public readonly bool read;                             // false: binary, or no material in it
            public readonly string shader, parent;
            public readonly long shaderId;
            public FileInfo(string shader, long shaderId, string parent) { read = true; this.shader = shader; this.shaderId = shaderId; this.parent = parent; }
        }

        readonly IEnumerator _work;
        readonly Dictionary<(string, long), FoundMaterial> _byFile = new Dictionary<(string, long), FoundMaterial>();
        readonly Dictionary<Material, FoundMaterial> _inMemory = new Dictionary<Material, FoundMaterial>();
        readonly HashSet<(FoundMaterial, MaterialUser)> _uses = new HashSet<(FoundMaterial, MaterialUser)>();
        readonly Dictionary<Shader, BrokenKind> _health = new Dictionary<Shader, BrokenKind>();
        readonly Dictionary<(string, long), (string name, BrokenKind broken)> _shaders = new Dictionary<(string, long), (string, BrokenKind)>();
        readonly Dictionary<string, FileInfo> _files = new Dictionary<string, FileInfo>();

        public MaterialFinder(IEnumerable<MaterialSource> sources) { _work = Work(sources.Where(s => !s.IsGone).ToList()); }

        public List<FoundMaterial> Found { get; } = new List<FoundMaterial>();
        public int Done { get; private set; }
        public int Total { get; private set; }
        /// <summary>How many had to be loaded only for this.</summary>
        public int Loaded { get; private set; }

        /// <summary>Looks into the next component or file. Returns false when there are no more.</summary>
        public bool Step() => _work.MoveNext();

        public void RunToEnd() { while (Step()) { } }

        IEnumerator Work(List<MaterialSource> sources)
        {
            var places = new List<object>();                       // materials, components, paths
            foreach (var source in sources) places.AddRange(Places(source));
            Total = places.Count;
            foreach (object place in places)
            {
                // One file that can't be read must not hide the others.
                try { LookInto(place); }
                catch (Exception e) { Debug.LogException(e); }
                Done++;
                yield return null;
            }
        }

        void LookInto(object place)
        {
            if (place is string path) AddFile(path);
            else if (place is Material material) { if (material != null) Add(material); }
            else if (place is Component component && component != null) foreach (var (property, used) in References(component)) AddUser(Add(used), component, property);
        }

        // ── Where to look ──

        static IEnumerable<object> Places(MaterialSource source)
        {
            if (source.kind == SourceKind.Project) return FilesIn("Assets");
            if (source.kind == SourceKind.OpenScenes)
            {
                var all = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded).SelectMany(InScene);
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null) all = all.Concat(InObject(stage.prefabContentsRoot));
                var sky = RenderSettings.skybox;
                // Every new scene has Unity's own sky.
                return sky != null && !IsBuiltIn(sky) ? all.Append(sky) : all;
            }
            if (source.asset is GameObject root) return InObject(root);
            if (source.asset is Material material) return new object[] { material };
            string path = AssetDatabase.GetAssetPath(source.asset);
            if (!(source.asset is SceneAsset)) return FilesIn(path);
            var scene = SceneManager.GetSceneByPath(path);
            // What a closed scene uses inside models stays unknown: only the model can be seen from here, not whether its own materials are in use.
            return scene.isLoaded ? InScene(scene) : AssetDatabase.GetDependencies(path, true).Where(IsMaterialFile);
        }

        static bool IsMaterialFile(string path) => path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);
        static bool IsBuiltIn(Object asset) { string path = AssetDatabase.GetAssetPath(asset); return path.StartsWith("Resources/", StringComparison.Ordinal) || path.StartsWith("Library/", StringComparison.Ordinal); }
        static IEnumerable<object> InScene(Scene scene) => scene.GetRootGameObjects().SelectMany(InObject);
        static IEnumerable<object> InObject(GameObject root) => root.GetComponentsInChildren<Component>(true).Where(CanHoldMaterials);

        /// <summary>The material of a font is part of the font; with another shader its letters are gone.</summary>
        static IEnumerable<object> FilesIn(string folder) => AssetDatabase.FindAssets("t:Material", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath).Distinct()
            .Where(p => IsMaterialFile(p) || AssetDatabase.GetMainAssetTypeAtPath(p)?.Name.EndsWith("FontAsset", StringComparison.Ordinal) != true);

        static bool CanHoldMaterials(Component c)
        {
            if (c == null) return false;
            if (c is Renderer || c is Skybox) return true;
            string type = c.GetType().FullName;
            return c is MonoBehaviour ? !type.StartsWith("TMPro.", StringComparison.Ordinal) : type == "UnityEngine.Terrain" || type == "UnityEngine.Projector";
        }

        static IEnumerable<(string path, Material material)> References(Component owner)
        {
            if (owner is Renderer renderer)
            {
                foreach (var material in renderer.sharedMaterials) if (material != null) yield return (null, material);
                yield break;
            }
            var found = new List<(string, Material)>();
            using (var saved = new SerializedObject(owner))
            {
                var seen = new HashSet<long>();
                var at = saved.GetIterator();
                for (bool more = at.Next(true); more; more = at.Next(GoesDeeper(at, seen)))
                    if (at.propertyType == SerializedPropertyType.ObjectReference && at.objectReferenceValue is Material material) found.Add((at.propertyPath, material));
            }
            foreach (var one in found) yield return one;
        }

        /// <summary>Not into texts and long lists of numbers, and not twice into an object that is referred to more than once: such references can go in a circle.</summary>
        static bool GoesDeeper(SerializedProperty at, HashSet<long> seen)
        {
            if (at.propertyType == SerializedPropertyType.ManagedReference) return seen.Add(at.managedReferenceId);
            if (at.propertyType != SerializedPropertyType.Generic) return false;
            if (!at.isArray) return true;
            string element = at.arrayElementType;
            return element.StartsWith("PPtr<", StringComparison.Ordinal) ? element.Contains("Material") || element.Contains("Object") : !s_plain.Contains(element);
        }

        static readonly HashSet<string> s_plain = new HashSet<string> { "int", "uint", "float", "double", "bool", "char", "string", "long", "ulong", "short", "ushort", "sbyte", "byte", "UInt8", "SInt8", "SInt16", "UInt16", "SInt64", "UInt64", "Enum" };

        // ── One material ──

        /// <param name="keep">False for one that is its file's main asset and may be unloaded again.</param>
        FoundMaterial Add(Material material, bool keep = true)
        {
            FoundMaterial found;
            if (EditorUtility.IsPersistent(material) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long id))
            {
                if (_byFile.TryGetValue((guid, id), out found)) return found;
                found = _byFile[(guid, id)] = new FoundMaterial(keep ? material : null, guid, id);
            }
            else
            {
                if (_inMemory.TryGetValue(material, out found)) return found;
                found = _inMemory[material] = new FoundMaterial(material, null, 0);
            }
            found.Name = material.name;
            found.Broken = MaterialHealth.Check(material, _health);
            found.ShaderName = MaterialHealth.IsMissing(material.shader) ? null : material.shader.name;
            found.Detected = ShaderFamilies.Detect(MaterialAccess.Open(material));
            Found.Add(found);
            return found;
        }

        void AddUser(FoundMaterial found, Component owner, string path)
        {
            var user = new MaterialUser(owner, path);
            if (_uses.Add((found, user))) found.Users.Add(user);
        }

        void AddFile(string path)
        {
            if (!IsMaterialFile(path))
            {
                foreach (var material in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>()) Add(material);
                return;
            }
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (_byFile.ContainsKey((guid, kMainMaterial))) return;

            var file = Read(guid);
            var detected = TopShader(file, out string shader, out long shaderId, out bool orphan) ? ShaderFamilies.MatchGuid(shader, shaderId) : null;
            if (detected == null || detected.support == SourceSupport.Unknown)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                Loaded++;
                if (material != null) Add(material, false);
                return;
            }
            if (!_shaders.TryGetValue((shader, shaderId), out var known)) _shaders[(shader, shaderId)] = known = Look(path, shader);
            var found = _byFile[(guid, kMainMaterial)] = new FoundMaterial(null, guid, kMainMaterial)
            {
                Name = Path.GetFileNameWithoutExtension(path), ShaderName = known.name, Detected = detected,
                Broken = known.broken == BrokenKind.None && orphan ? BrokenKind.VariantBroken : known.broken
            };
            Found.Add(found);
        }

        /// <summary>Asks the shader itself, by way of the first material that has it.</summary>
        (string, BrokenKind) Look(string path, string shaderGuid)
        {
            if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(shaderGuid))) return (null, BrokenKind.ShaderMissing);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null || MaterialHealth.IsMissing(material.shader)) return (null, BrokenKind.ShaderMissing);
            var broken = MaterialHealth.Check(material, _health);
            return (material.shader.name, broken == BrokenKind.VariantBroken ? BrokenKind.None : broken);
        }

        // ── The text of a file ──

        FileInfo Read(string guid)
        {
            if (_files.TryGetValue(guid, out var info)) return info;
            string path = AssetDatabase.GUIDToAssetPath(guid), file = string.IsNullOrEmpty(path) || !IsMaterialFile(path) ? null : FileUtil.GetPhysicalPath(path);
            string block = file != null && File.Exists(file) ? MaterialFile.Block(File.ReadAllText(file), kMainMaterial.ToString()) : null;
            if (block != null)
            {
                var (shader, shaderId) = Reference(block, "m_Shader");
                info = new FileInfo(shader, shaderId, Reference(block, "m_Parent").guid);
            }
            return _files[guid] = info;
        }

        /// <summary>The shader of a variant is the one of its topmost parent; its own file can still name an older one. Orphan = one of the parents is gone. False when a parent can't be read as text.</summary>
        bool TopShader(FileInfo file, out string shader, out long shaderId, out bool orphan)
        {
            orphan = false;
            for (int depth = 0; file.parent != null && depth < 32; depth++)
            {
                orphan = string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(AssetDatabase.GUIDToAssetPath(file.parent), AssetPathToGUIDOptions.OnlyExistingAssets));
                if (orphan) break;
                file = Read(file.parent);
                if (!file.read) break;
            }
            shader = file.shader; shaderId = file.shaderId;
            return shader != null;
        }

        static (string guid, long fileId) Reference(string block, string name)
        {
            var m = Regex.Match(block, @"\b" + name + @":\s*\{\s*fileID:\s*(-?\d+),\s*guid:\s*([0-9a-fA-F]{32})");
            return m.Success && long.TryParse(m.Groups[1].Value, out long id) ? (m.Groups[2].Value, id) : (null, 0L);
        }
    }
}
