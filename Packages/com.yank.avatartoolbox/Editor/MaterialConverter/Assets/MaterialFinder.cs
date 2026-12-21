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
    internal enum SourceKind { Asset, OpenScenes, Project, ProjectAndPackages }

    /// <summary>One thing the user wants the materials of: a material, an object, a prefab or model, a folder, a scene file, all open scenes, or the project.</summary>
    [Serializable]
    internal sealed class MaterialSource
    {
        public SourceKind kind;
        public Object asset;                                       // only for Asset; can also be an object in a scene

        public static MaterialSource OpenScenes => new MaterialSource { kind = SourceKind.OpenScenes };
        public static MaterialSource Project => new MaterialSource { kind = SourceKind.Project };
        public static MaterialSource ProjectAndPackages => new MaterialSource { kind = SourceKind.ProjectAndPackages };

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
        public string ShaderGuid;                                  // null for a shader in memory. Also there when the shader is gone
        public long ShaderFileId;
        public SpecialKind Special;                                // None = always listed. The finder finds all of them, the window leaves the others out unless the user wants them
        public readonly List<MaterialUser> Users = new List<MaterialUser>();

        // What Special is decided from (SpecialMaterials.Of).
        internal SpecialKind ByShader;                             // or by the file it is in
        internal bool IsSurface, IsScreen;                         // a shader that is always listed; its main texture is a render texture
        internal bool IsPicked;                                    // the user put in this very material
        internal int Uses;                                         // SpecialMaterials.UseOf of all that use it

        public FoundMaterial(Material kept, string guid, long fileId) { _kept = kept; Guid = guid; FileId = fileId; }

        /// <summary>Found in an object, so it is in memory anyway.</summary>
        public bool IsLoaded => !ReferenceEquals(_kept, null);

        /// <summary>The same for the same material in another scan, also after a script reload: a text, or the material itself when it is in no file.</summary>
        public object Key => Guid != null ? (object)(Guid + ":" + FileId) : _kept;

        /// <summary>For one inside a model: what its file was like when it was last known to be there.</summary>
        public long Stamp;
        bool _left;

        /// <summary>Null when it is gone, or only in memory.</summary>
        public string Path => Guid == null ? null : AssetDatabase.GUIDToAssetPath(Guid);

        public bool IsGone
        {
            get
            {
                if (IsLoaded) return _kept == null;
                string path = Path;
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets))) return true;
                if (MaterialFinder.IsMaterialFile(path)) return false;
                // A model can stay without it. To ask, all of the model has to be loaded, so only when its file changed.
                long now = MaterialFinder.StampOf(path);
                if (now != Stamp) { _left = Load() == null; Stamp = now; }
                return _left;
            }
        }

        /// <summary>Null when it is gone.</summary>
        public Material Load() => IsLoaded ? _kept : new MaterialRef { guid = Guid, id = FileId }.Load();

        /// <summary>Without loading it: null when it is not in memory. One inside a model can't be edited, so nobody has to ask for it.</summary>
        public Material InMemory => IsLoaded ? _kept : MaterialFinder.IsMaterialFile(Path) && AssetDatabase.IsMainAssetAtPathLoaded(Path) ? Load() : null;
    }

    /// <summary>What a scan learned about the files, for the one after a script reload: a file that has not changed is not read again, and nothing in it is loaded again. Shaders and parents are looked at anew all the same.</summary>
    [Serializable]
    internal sealed class ScanMemory
    {
        public string tool;                                        // which shaders are known can be different once the toolbox was compiled
        public PipelineMask pipeline;
        public List<ScannedFile> files = new List<ScannedFile>();

        public static string Tool => typeof(ScanMemory).Module.ModuleVersionId.ToString();
        public bool Fits => tool == Tool && pipeline == ActivePipeline.Current;
    }

    [Serializable]
    internal sealed class ScannedFile
    {
        public string guid, shader, parent;                        // Unity saves null as an empty text
        public string[] main;                                      // SpecialMaterials.MainTextures
        public long stamp, shaderId;
        public bool read, loaded;                                  // its text was read; its materials had to be loaded, and are these
        public List<ScannedMaterial> materials = new List<ScannedMaterial>();
    }

    [Serializable]
    internal sealed class ScannedMaterial
    {
        public long id;
        public string name, shader, shaderGuid, family, variant, compatKey, evidence, originalShader;
        public long shaderId;
        public SpecialKind byShader;
        public bool surface, screen;
        public BrokenKind broken;
        public SourceSupport support;
        public float confidence;

        public static ScannedMaterial Of(FoundMaterial found)
        {
            var d = found.Detected;
            return new ScannedMaterial
            {
                id = found.FileId, name = found.Name, shader = found.ShaderName, shaderGuid = found.ShaderGuid, shaderId = found.ShaderFileId, broken = found.Broken,
                byShader = found.ByShader, surface = found.IsSurface, screen = found.IsScreen,
                family = d.familyId, variant = d.variant, compatKey = d.compatKey, evidence = d.evidence, originalShader = d.originalShader, support = d.support, confidence = d.confidence
            };
        }

        public FoundMaterial Found(string guid) => new FoundMaterial(null, guid, id)
        {
            Name = name, ShaderName = OrNull(shader), ShaderGuid = OrNull(shaderGuid), ShaderFileId = shaderId, Broken = broken,
            ByShader = byShader, IsSurface = surface, IsScreen = screen,
            Detected = new DetectResult { familyId = OrNull(family), variant = OrNull(variant), compatKey = OrNull(compatKey), evidence = OrNull(evidence), originalShader = OrNull(originalShader), support = support, confidence = confidence }
        };

        internal static string OrNull(string text) => string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Finds the materials of the sources, in steps small enough for a window to draw between them. Of a material file only the text is read, unless its shader can't tell what it is.</summary>
    internal sealed class MaterialFinder
    {
        readonly struct FileInfo
        {
            public readonly bool read;                             // false: binary, or no material in it
            public readonly string shader, parent;
            public readonly long shaderId;
            public readonly string[] main;
            public FileInfo(string shader, long shaderId, string parent, string[] main) { read = true; this.shader = shader; this.shaderId = shaderId; this.parent = parent; this.main = main; }
        }

        /// <summary>What all materials of one shader have in common.</summary>
        sealed class ShaderInfo
        {
            public string name, tags;                              // name null = it is gone
            public BrokenKind broken;
            public int main = SpecialMaterials.AllMain;
            public DetectResult detected;                          // shared by its materials; null = each has to be asked itself
            public (SpecialKind kind, bool surface) special;       // only when detected is known
        }

        /// <summary>The sky of a scene: nobody put in this material.</summary>
        sealed class Sky { public Material material; }

        readonly IEnumerator _work;
        readonly Dictionary<(string, long), FoundMaterial> _byFile = new Dictionary<(string, long), FoundMaterial>();
        readonly Dictionary<Material, FoundMaterial> _inMemory = new Dictionary<Material, FoundMaterial>();
        readonly HashSet<(FoundMaterial, MaterialUser)> _uses = new HashSet<(FoundMaterial, MaterialUser)>();
        readonly Dictionary<Shader, BrokenKind> _health = new Dictionary<Shader, BrokenKind>();
        readonly Dictionary<(string, long), ShaderInfo> _shaders = new Dictionary<(string, long), ShaderInfo>();
        readonly Dictionary<string, FileInfo> _files = new Dictionary<string, FileInfo>();
        readonly Dictionary<string, long> _stamps = new Dictionary<string, long>();
        readonly Dictionary<string, List<FoundMaterial>> _loaded = new Dictionary<string, List<FoundMaterial>>();
        readonly Dictionary<string, ScannedFile> _before = new Dictionary<string, ScannedFile>();

        /// <param name="before">What an earlier scan learned, or null to read everything.</param>
        public MaterialFinder(IEnumerable<MaterialSource> sources, ScanMemory before = null)
        {
            if (before != null && before.Fits) foreach (var file in before.files) _before[file.guid] = file;
            _work = Work(sources.Where(s => !s.IsGone).ToList());
        }

        /// <summary>How many files were opened, for tests.</summary>
        internal static int Opened;

        public List<FoundMaterial> Found { get; } = new List<FoundMaterial>();
        public int Done { get; private set; }
        public int Total { get; private set; }
        /// <summary>How many materials and shaders had to be loaded only for this. A model is loaded as a whole.</summary>
        public int Loaded { get; private set; }

        /// <summary>Looks into the next component or file. Returns false when there are no more.</summary>
        public bool Step() => _work.MoveNext();

        public void RunToEnd() { while (Step()) { } }

        /// <summary>Also of a scan that was not finished.</summary>
        public ScanMemory Memory()
        {
            var memory = new ScanMemory { tool = ScanMemory.Tool, pipeline = ActivePipeline.Current };
            foreach (var stamp in _stamps)
            {
                _files.TryGetValue(stamp.Key, out var info);
                var file = new ScannedFile { guid = stamp.Key, stamp = stamp.Value, read = info.read, shader = info.shader, shaderId = info.shaderId, parent = info.parent, main = info.main };
                if (file.loaded = _loaded.TryGetValue(stamp.Key, out var all)) file.materials.AddRange(all.Select(ScannedMaterial.Of));
                memory.files.Add(file);
            }
            return memory;
        }

        /// <summary>Another number when the file or its import settings were saved.</summary>
        public static long StampOf(string path)
        {
            string file = string.IsNullOrEmpty(path) ? null : FileUtil.GetPhysicalPath(path);
            return string.IsNullOrEmpty(file) ? 0L : File.GetLastWriteTimeUtc(file).Ticks + File.GetLastWriteTimeUtc(file + ".meta").Ticks;
        }

        long Stamp(string guid, string path) => _stamps.TryGetValue(guid, out long stamp) ? stamp : _stamps[guid] = StampOf(path);

        IEnumerator Work(List<MaterialSource> sources)
        {
            var places = new List<object>();                       // materials, skies, components, paths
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
            else if (place is Material material) { if (material != null) Decide(Add(material), picked: true); }
            else if (place is Sky sky) { if (sky.material != null) Decide(Add(sky.material), SpecialMaterials.SkyUse); }
            else if (place is Component component && component != null)
            {
                int use = 0;
                foreach (var (property, used) in References(component))
                {
                    if (use == 0) use = SpecialMaterials.UseOf(component);
                    AddUser(Add(used), component, property, use);
                }
            }
        }

        // ── Where to look ──

        static IEnumerable<object> Places(MaterialSource source)
        {
            if (source.kind == SourceKind.Project) return FilesIn("Assets");
            if (source.kind == SourceKind.ProjectAndPackages) return FilesIn();
            if (source.kind == SourceKind.OpenScenes)
            {
                var all = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded).SelectMany(InScene);
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null) all = all.Concat(InObject(stage.prefabContentsRoot));
                var sky = RenderSettings.skybox;
                // Every new scene has Unity's own sky.
                return sky != null && !IsBuiltIn(sky) ? all.Append(new Sky { material = sky }) : all;
            }
            if (source.asset is GameObject root) return InObject(root);
            if (source.asset is Material material) return new object[] { material };
            string path = AssetDatabase.GetAssetPath(source.asset);
            if (!(source.asset is SceneAsset)) return FilesIn(path);
            var scene = SceneManager.GetSceneByPath(path);
            // What a closed scene uses inside models stays unknown: only the model can be seen from here, not whether its own materials are in use.
            return scene.isLoaded ? InScene(scene) : AssetDatabase.GetDependencies(path, true).Where(IsMaterialFile);
        }

        internal static bool IsMaterialFile(string path) => path != null && path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);
        static bool IsBuiltIn(Object asset) { string path = AssetDatabase.GetAssetPath(asset); return path.StartsWith("Resources/", StringComparison.Ordinal) || path.StartsWith("Library/", StringComparison.Ordinal); }
        static IEnumerable<object> InScene(Scene scene) => scene.GetRootGameObjects().SelectMany(InObject);
        static IEnumerable<object> InObject(GameObject root) => root.GetComponentsInChildren<Component>(true).Where(CanHoldMaterials);

        /// <param name="folder">Null = Assets and all packages.</param>
        static IEnumerable<object> FilesIn(string folder = null) =>
            (folder == null ? AssetDatabase.FindAssets("t:Material") : AssetDatabase.FindAssets("t:Material", new[] { folder })).Select(AssetDatabase.GUIDToAssetPath).Distinct();

        static bool CanHoldMaterials(Component c)
        {
            if (c == null) return false;
            if (c is Renderer || c is Skybox) return true;
            string type = c.GetType().FullName;
            return c is MonoBehaviour || type == "UnityEngine.Terrain" || type == "UnityEngine.Projector";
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

        /// <param name="keep">False for one that was only loaded for this, and may be unloaded again.</param>
        FoundMaterial Add(Material material, bool keep = true)
        {
            FoundMaterial found;
            string path = null;
            if (EditorUtility.IsPersistent(material) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long id))
            {
                if (_byFile.TryGetValue((guid, id), out found)) return found;
                path = AssetDatabase.GetAssetPath(material);
                found = _byFile[(guid, id)] = new FoundMaterial(keep ? material : null, guid, id);
                if (!keep) found.Stamp = Stamp(guid, path);
            }
            else
            {
                if (_inMemory.TryGetValue(material, out found)) return found;
                found = _inMemory[material] = new FoundMaterial(material, null, 0);
            }
            found.Name = material.name;
            found.Broken = MaterialHealth.Check(material, _health);
            // Opening it goes through all it has stored: only for what neither its shader nor the text of its file can tell.
            MaterialAccess access = null;
            MaterialAccess Open() => access ??= MaterialAccess.Open(material);
            if (MaterialHealth.IsMissing(material.shader)) { found.ShaderGuid = Open().ShaderGuid; found.ShaderFileId = Open().ShaderFileId; }
            else if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material.shader, out string shaderGuid, out long shaderId)) { found.ShaderGuid = shaderGuid; found.ShaderFileId = shaderId; }
            var shader = ShaderOf(found.ShaderGuid, found.ShaderFileId, path, material);
            found.ShaderName = shader.name;
            found.Detected = shader.detected ?? ShaderFamilies.Detect(Open());
            (found.ByShader, found.IsSurface) = shader.detected != null ? shader.special : SpecialMaterials.Of(found.ShaderGuid, found.ShaderFileId, shader.name, shader.tags, found.Detected);
            if (SpecialMaterials.IsInFont(path)) (found.ByShader, found.IsSurface) = (SpecialKind.Font, false);
            var file = IsMaterialFile(path) && found.FileId == MaterialRef.kMain && !EditorUtility.IsDirty(material) ? Read(found.Guid) : default;
            // A model can't have one.
            found.IsScreen = file.read ? IsScreen(file, shader) : !(path != null && AssetImporter.GetAtPath(path) is ModelImporter) && SpecialMaterials.IsScreen(Open());
            Found.Add(found);
            Decide(found);
            return found;
        }

        void AddUser(FoundMaterial found, Component owner, string path, int use)
        {
            var user = new MaterialUser(owner, path);
            if (!_uses.Add((found, user))) return;
            found.Users.Add(user);
            if ((found.Uses & use) == 0) Decide(found, use);
        }

        /// <summary>Again with everything new that is learned about a material, as what uses it is found later.</summary>
        static void Decide(FoundMaterial found, int use = 0, bool picked = false)
        {
            found.Uses |= use;
            found.IsPicked |= picked;
            found.Special = SpecialMaterials.Of(found);
        }

        /// <summary>A variant shows the main texture of its parent where it has none of its own.</summary>
        bool IsScreen(FileInfo file, ShaderInfo shader)
        {
            var files = new List<string[]> { file.main };
            for (int depth = 0; file.parent != null && depth < 32; depth++)
            {
                file = Read(file.parent);
                if (!file.read) break;
                files.Add(file.main);
            }
            return SpecialMaterials.IsScreen(files, shader.main);
        }

        void AddFile(string path)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (!IsMaterialFile(path))
            {
                if (Remember(guid, path)) return;
                Stamp(guid, path);
                _loaded[guid] = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().Select(m => Add(m, false)).ToList();
                Loaded += Math.Max(1, _loaded[guid].Count);
                return;
            }
            if (_byFile.ContainsKey((guid, MaterialRef.kMain))) return;

            // With changes that are not saved yet it is what it is in memory.
            if (AssetDatabase.IsMainAssetAtPathLoaded(path) && AssetDatabase.LoadAssetAtPath<Material>(path) is Material live && live != null && EditorUtility.IsDirty(live)) { Add(live, false); return; }

            var file = Read(guid);
            var known = TopShader(file, out string shader, out long shaderId, out bool orphan) ? ShaderOf(shader, shaderId, path) : null;
            if (known?.detected == null)
            {
                if (known != null && !orphan && _before.ContainsKey(guid) && CanStay(known.broken) && Remember(guid, path)) return;
                Stamp(guid, path);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                Loaded++;
                if (material != null) _loaded[guid] = new List<FoundMaterial> { Add(material, false) };
                return;
            }
            var found = _byFile[(guid, MaterialRef.kMain)] = new FoundMaterial(null, guid, MaterialRef.kMain)
            {
                Name = Path.GetFileNameWithoutExtension(path), ShaderName = known.name, ShaderGuid = shader, ShaderFileId = shaderId, Detected = known.detected,
                Broken = known.broken == BrokenKind.None && orphan ? BrokenKind.VariantBroken : known.broken,
                ByShader = known.special.kind, IsSurface = known.special.surface, IsScreen = IsScreen(file, known)
            };
            Found.Add(found);
            Decide(found);
        }

        /// <summary>The pipeline is the same as in the scan before, a shader that was missing need not be.</summary>
        static bool CanStay(BrokenKind broken) => broken == BrokenKind.None || broken == BrokenKind.WrongPipeline;

        /// <summary>Takes the materials of a file from the scan before. False when it changed, or when something was wrong that can be right by now.</summary>
        bool Remember(string guid, string path)
        {
            if (!_before.TryGetValue(guid, out var file) || !file.loaded || file.stamp != Stamp(guid, path) || !file.materials.All(m => CanStay(m.broken))) return false;
            var all = _loaded[guid] = new List<FoundMaterial>();
            foreach (var material in file.materials)
            {
                if (!_byFile.TryGetValue((guid, material.id), out var found))
                {
                    Found.Add(found = _byFile[(guid, material.id)] = material.Found(guid));
                    found.Stamp = file.stamp;
                    // A file that was renamed is the same file.
                    if (IsMaterialFile(path)) found.Name = Path.GetFileNameWithoutExtension(path);
                    Decide(found);
                }
                all.Add(found);
            }
            return true;
        }

        // ── One shader ──

        /// <param name="path">A material file that has it.</param>
        /// <param name="material">The material, if it is loaded anyway.</param>
        ShaderInfo ShaderOf(string guid, long id, string path, Material material = null)
        {
            if (guid != null && _shaders.TryGetValue((guid, id), out var known)) return known;
            var info = new ShaderInfo();
            var detected = ShaderFamilies.MatchGuid(guid, id);
            bool byGuid = detected.support != SourceSupport.Unknown, gone = material == null && string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid));
            // When its guid is enough the shader is loaded alone: a material brings all its textures.
            Material probe = null;
            bool same = true;
            if (material == null && !gone)
            {
                var alone = byGuid ? Load(guid, id) : null;
                material = alone != null ? probe = new Material(alone) { hideFlags = HideFlags.HideAndDontSave } : AssetDatabase.LoadAssetAtPath<Material>(path);
                Loaded++;
                // Its parent can have another shader in memory than in its file. Then this is only true of this material.
                same = probe != null || material == null || MaterialHealth.IsMissing(material.shader)
                    || AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material.shader, out string loaded, out long loadedId) && loaded == guid && loadedId == id;
            }
            try
            {
                var shader = material != null ? material.shader : null;
                if (MaterialHealth.IsMissing(shader)) info.broken = BrokenKind.ShaderMissing;
                else
                {
                    info.name = shader.name;
                    info.main = SpecialMaterials.MainOf(shader);
                    info.broken = MaterialHealth.Check(material, _health);
                    if (info.broken == BrokenKind.VariantBroken) info.broken = BrokenKind.None;
                    if (!SpecialMaterials.IsSurface(info.name)) info.tags = SpecialMaterials.TagsOf(shader);
                    // A hidden shader can be a locked one, and then only the material knows of what; unless its name says it is something special.
                    if (!byGuid && (!SpecialMaterials.IsHidden(info.name) || !IsListed(SpecialMaterials.Of(guid, id, info.name, info.tags)))) { detected = ShaderFamilies.Detect(MaterialAccess.Open(material)); byGuid = true; }
                }
            }
            finally { if (probe != null) Object.DestroyImmediate(probe); }
            if (byGuid) { info.detected = detected; info.special = SpecialMaterials.Of(guid, id, info.name, info.tags, detected); }
            return guid == null || !same ? info : _shaders[(guid, id)] = info;
        }

        static bool IsListed(SpecialKind kind) => kind == SpecialKind.None || kind == SpecialKind.Hidden;

        /// <summary>Null for Unity's built-in ones, and when the file has another one under this number.</summary>
        static Shader Load(string guid, long id)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var shader = path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal) ? AssetDatabase.LoadAssetAtPath<Shader>(path) : null;
            return shader != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string _, out long found) && found == id ? shader : null;
        }

        // ── The text of a file ──

        FileInfo Read(string guid)
        {
            if (_files.TryGetValue(guid, out var info)) return info;
            string path = AssetDatabase.GUIDToAssetPath(guid), file = string.IsNullOrEmpty(path) || !IsMaterialFile(path) ? null : FileUtil.GetPhysicalPath(path);
            if (file == null || !File.Exists(file)) return _files[guid] = info;
            long stamp = Stamp(guid, path);
            if (_before.TryGetValue(guid, out var before) && before.read && before.stamp == stamp) return _files[guid] = new FileInfo(ScannedMaterial.OrNull(before.shader), before.shaderId, ScannedMaterial.OrNull(before.parent), before.main);
            Opened++;
            string block = MaterialFile.Block(File.ReadAllText(file), MaterialRef.kMain.ToString());
            if (block != null)
            {
                var (shader, shaderId) = Reference(block, "m_Shader");
                info = new FileInfo(shader, shaderId, Reference(block, "m_Parent").guid, SpecialMaterials.MainTextures(block));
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
