using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>What both ways to a material share: converting the numbers, defaults, tags, keywords. Below this, values are as the material stores them.</summary>
    internal abstract class MaterialAccess : IMaterialAccess
    {
        readonly MaterialAccess _owner;
        BrokenKind? _broken;
        MaterialFile _file;
        bool _fileRead;

        protected MaterialAccess(Material material, MaterialAccess owner = null) { Material = material; _owner = owner; }

        /// <summary>A material to read. Nothing can be written through it. Open the original asset: a copy of a material whose shader is gone no longer knows which shader that was.</summary>
        public static MaterialAccess Open(Material material)
        {
            if (material == null) throw new ArgumentNullException(nameof(material));
            return MaterialHealth.IsMissing(material.shader) ? (MaterialAccess)new SavedMaterialAccess(material, null) : new LiveMaterialAccess(material, false);
        }

        /// <summary>A new material in memory to write to. Whoever asked for it destroys it, or saves it.</summary>
        public static LiveMaterialAccess Create(Shader shader, string name) => new LiveMaterialAccess(new Material(shader) { name = name }, true);

        /// <summary>Flags of properties no shader declares; the family's <see cref="ShaderFamily.SavedFlags"/>. The conversion sets it once the family is known.</summary>
        public Func<string, ShaderPropertyFlags> SavedFlags;

        /// <summary>Textures that were asked for and whose file is gone: property → guid.</summary>
        public readonly Dictionary<string, string> MissingTextures = new Dictionary<string, string>();

        // ── How a material keeps its values ──

        protected abstract bool TryNumber(string property, out float value);
        protected abstract bool TryVector(string property, out Vector4 value);
        protected abstract bool TryTexture(string property, out Texture texture, out Vector2 tiling, out Vector2 offset);
        protected abstract SavedMaterial State { get; }
        protected abstract IEnumerable<(string name, NativeType type)> Properties();
        /// <summary>Null when it is gone.</summary>
        protected abstract Shader LiveShader { get; }

        // ── The material itself ──

        public Material Material { get; }
        public string ShaderName => LiveShader != null ? LiveShader.name : null;
        public string ShaderGuid => ShaderRef.guid;
        public long ShaderFileId => ShaderRef.fileId;
        public BrokenKind Broken => _owner != null ? _owner.Broken : _broken ??= MaterialHealth.Check(Material);
        public abstract IMaterialAccess Saved { get; }

        /// <summary>The guid of the parent of a material variant, also when that file is gone; null = no variant.</summary>
        public string ParentGuid
        {
            get
            {
                if (!Material.isVariant) return null;
                string path = Material.parent != null ? AssetDatabase.GetAssetPath(Material.parent) : null;
                return string.IsNullOrEmpty(path) ? File?.parent.guid : AssetDatabase.AssetPathToGUID(path);
            }
        }

        MaterialFile.Ref ShaderRef
        {
            get
            {
                if (!EditorUtility.IsPersistent(Material)) return default;
                if (LiveShader == null) return File?.RootShader ?? default;
                return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(LiveShader, out string guid, out long id) ? new MaterialFile.Ref(guid, id) : default;
            }
        }

        MaterialFile File
        {
            get
            {
                if (_owner != null) return _owner.File;
                if (!_fileRead) { _file = MaterialFile.Read(Material); _fileRead = true; }
                return _file;
            }
        }

        // ── Reading ──

        public abstract bool Has(string property);
        public bool Keyword(string keyword) => State.keywords.Contains(keyword);
        public void GetTiling(string property, out Vector2 tiling, out Vector2 offset) { if (!TryTexture(property, out _, out tiling, out offset)) { tiling = Vector2.one; offset = Vector2.zero; } }
        public string GetTag(string tag) => State.tags.TryGetValue(tag, out string value) ? value : null;
        public int RawQueue => State.queue;
        // These read what is stored, as the getters of Material would answer: those can make Unity validate a source (see LiveMaterialAccess.Values).
        public int RenderQueue { get { int raw = RawQueue; return raw >= 0 || LiveShader == null ? raw : LiveShader.renderQueue; } }
        public bool PassEnabled(string lightMode) => !State.disabledPasses.Exists(pass => string.Equals(pass, lightMode, StringComparison.OrdinalIgnoreCase));
        public bool Instancing => State.instancing;
        public bool DoubleSidedGI => State.doubleSidedGI;
        public MaterialGlobalIlluminationFlags GlobalIllumination => State.gi;

        public float GetFloat(string property, float fallback, ValueEncoding encoding = ValueEncoding.Auto) =>
            TryNumber(property, out float stored) ? PropertyEncoding.ToLinear(stored, encoding, Converts(property, ShaderPropertyType.Float)) : fallback;

        public int GetInt(string property, int fallback) =>
            TryNumber(property, out float stored) ? Mathf.RoundToInt(PropertyEncoding.ToLinear(stored, ValueEncoding.Auto, Converts(property, ShaderPropertyType.Float))) : fallback;

        public Vector4 GetVector(string property, Vector4 fallback) =>
            TryVector(property, out var stored) ? PropertyEncoding.ToLinear(stored, ValueEncoding.Auto, Converts(property, ShaderPropertyType.Vector)) : fallback;

        public ColorValue GetColor(string property, ColorValue fallback, out float alpha, ValueEncoding encoding = ValueEncoding.Auto)
        {
            alpha = 1f;
            if (!TryVector(property, out var stored)) return fallback;
            var linear = PropertyEncoding.ToLinear(stored, encoding, Converts(property, ShaderPropertyType.Color));
            alpha = linear.w;
            return new ColorValue(linear.x, linear.y, linear.z);
        }

        public TexInput GetTexture(string property, TexRole role, UvBase uvBase, bool usesOwnTiling = true)
        {
            if (!TryTexture(property, out var texture, out var tiling, out var offset)) return null;
            string gone = texture == null ? GoneTexture(property) : null;
            if (texture == null && gone == null) return null;
            var input = new TexInput { texture = texture, missingGuid = gone, sourceProperty = property, role = role, uvBase = uvBase };
            if (usesOwnTiling) { input.transform.tiling = tiling; input.transform.offset = offset; }
            if (gone != null) { MissingTextures[property] = gone; return input; }
            input.wrapU = texture.wrapModeU; input.wrapV = texture.wrapModeV; input.filter = texture.filterMode;
            return input;
        }

        public bool IsDefault(string property)
        {
            int i = Index(property);
            if (i < 0) return false;
            var shader = LiveShader;
            switch (shader.GetPropertyType(i))
            {
                case ShaderPropertyType.Texture:
                    return TryTexture(property, out var texture, out var tiling, out var offset) && texture == null && tiling == Vector2.one && offset == Vector2.zero && GoneTexture(property) == null;
                case ShaderPropertyType.Color:
                case ShaderPropertyType.Vector:
                    return TryVector(property, out var vector) && vector == shader.GetPropertyDefaultVectorValue(i);
                case ShaderPropertyType.Int:
                    return TryNumber(property, out float whole) && (int)whole == shader.GetPropertyDefaultIntValue(i);
                default:
                    return TryNumber(property, out float number) && Mathf.Approximately(number, shader.GetPropertyDefaultFloatValue(i));
            }
        }

        public NativeBag CaptureNative(string compatKey)
        {
            var state = State;
            var bag = new NativeBag { compatKey = compatKey, renderQueue = state.queue };
            bag.keywords.AddRange(state.keywords);
            bag.disabledPasses.AddRange(state.disabledPasses);
            foreach (var tag in state.tags) bag.overrideTags[tag.Key] = tag.Value;
            foreach (var (name, type) in Properties())
            {
                var flags = Flags(name);
                var prop = new NativeProp { name = name, type = type, hdr = (flags & ShaderPropertyFlags.HDR) != 0, gamma = (flags & ShaderPropertyFlags.Gamma) != 0, isDefault = IsDefault(name) };
                if (type == NativeType.Texture)
                {
                    TryTexture(name, out prop.texture, out prop.tiling, out prop.offset);
                    if (prop.texture == null) prop.textureGuid = GoneTexture(name);
                }
                else if (type == NativeType.Color || type == NativeType.Vector) TryVector(name, out prop.value);
                else if (TryNumber(name, out float number)) prop.value.x = number;
                bag.props.Add(prop);
            }
            return bag;
        }

        /// <summary>The guid in the file of a texture that is no longer there. A variant only names what it changed, so its parents are asked too.</summary>
        string GoneTexture(string property)
        {
            for (var file = File; file != null; file = file.Parent)
                if (file.textures.TryGetValue(property, out var reference)) return reference.guid;
            return null;
        }

        protected int Index(string property) => LiveShader != null ? LiveShader.FindPropertyIndex(property) : -1;

        ShaderPropertyFlags Flags(string property)
        {
            int i = Index(property);
            if (i >= 0) return LiveShader.GetPropertyFlags(i);
            var ask = _owner?.SavedFlags ?? SavedFlags;
            return ask != null ? ask(property) : ShaderPropertyFlags.None;
        }

        /// <param name="undeclared">What to take it for when no shader says: the file keeps colours and vectors in one list.</param>
        bool Converts(string property, ShaderPropertyType undeclared)
        {
            int i = Index(property);
            return PropertyEncoding.Converts(i >= 0 ? LiveShader.GetPropertyType(i) : undeclared, Flags(property));
        }

        // ── Writing: only a material made by Create ──

        static InvalidOperationException ReadOnly() => new InvalidOperationException("A source material is read-only.");
        public virtual void SetFloat(string property, float linear, ValueEncoding encoding = ValueEncoding.Auto) => throw ReadOnly();
        public virtual void SetInt(string property, int value) => throw ReadOnly();
        public virtual void SetVector(string property, Vector4 value) => throw ReadOnly();
        public virtual void SetColor(string property, ColorValue linear, float alpha, ValueEncoding encoding = ValueEncoding.Auto) => throw ReadOnly();
        public virtual void SetTexture(string property, TexInput tex) => throw ReadOnly();
        public virtual void SetBaked(string property, Texture texture) => throw ReadOnly();
        public virtual void SetTiling(string property, Vector2 tiling, Vector2 offset) => throw ReadOnly();
        public virtual void SetKeyword(string keyword, bool on) => throw ReadOnly();
        public virtual void SetPass(string lightMode, bool enabled) => throw ReadOnly();
        public virtual void SetTag(string tag, string value) => throw ReadOnly();
        public virtual void SetQueue(int queue) => throw ReadOnly();
        public virtual bool SetNative(NativeProp prop) => throw ReadOnly();
    }

    /// <summary>A material whose shader is there. Only what that shader declares can be seen: the file may still hold values of shaders it had before.</summary>
    internal sealed class LiveMaterialAccess : MaterialAccess
    {
        readonly bool _writable;
        /// <summary>No SubShader of a source's shader can be used in this project: one for another pipeline that requires its package, as MToon's URP shader does. Unity keeps no values for its materials then, and gives 0 for every number.
        /// What is saved is still right, and the shader still knows the default of what is not.</summary>
        readonly bool _onlySaved;
        SavedMaterial _state;
        SavedMaterialAccess _saved;

        internal LiveMaterialAccess(Material material, bool writable) : base(material)
        {
            _writable = writable;
            if (writable) return;
            _state = new SavedMaterial(material);
            _onlySaved = !material.shader.isSupported;
        }

        // ── A source is read from a copy ──
        // The first property anyone asks a loaded material for makes Unity validate it: what its inspector does not allow is changed, and the material is then one with unsaved changes. Only looking at somebody's materials must not do that.
        // A copy in memory is never validated. There is one at a time, for the source that was read last.
        static Material s_copy;
        static LiveMaterialAccess s_copyOf;

        static LiveMaterialAccess() => AssemblyReloadEvents.beforeAssemblyReload += DropCopy;

        Material Values
        {
            get
            {
                if (_writable) return Material;
                if (s_copyOf == this && s_copy != null) return s_copy;
                DropCopy();
                s_copy = Material.isVariant ? Rebuilt() : new Material(Material);
                s_copy.hideFlags = HideFlags.HideAndDontSave;
                s_copyOf = this;
                return s_copy;
            }
        }

        /// <summary>A variant is not copied: a copy of one is validated when read (MeasuredFactsTests: Standard logs "Render queue value outside…" and the copy loses ZWrite and _NORMALMAP), and one whose parent is gone logs the missing parent once more.
        /// What its files hold is laid over a copy of its topmost parent, which is a plain material, or over the shader's defaults when there is none.</summary>
        Material Rebuilt()
        {
            var shader = Material.shader;
            var root = Material;
            for (int i = 0; i < 64 && root.parent != null; i++) root = root.parent;
            var copy = root != Material && !root.isVariant && root.shader == shader ? new Material(root) : new Material(shader);
            var state = State;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Texture:
                        if (state.textures.TryGetValue(name, out var t)) { copy.SetTexture(name, t.texture); copy.SetTextureScale(name, t.tiling); copy.SetTextureOffset(name, t.offset); }
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        if (state.vectors.TryGetValue(name, out var vector)) copy.SetVector(name, vector);
                        break;
                    case ShaderPropertyType.Int:
                        if (state.numbers.TryGetValue(name, out float whole)) copy.SetInteger(name, Mathf.RoundToInt(whole));
                        break;
                    default:
                        if (state.numbers.TryGetValue(name, out float number)) copy.SetFloat(name, number);
                        break;
                }
            }
            return copy;
        }

        /// <summary>Frees the copy. Not needed for the next one, only when nothing is going to be read for a while.</summary>
        internal static void DropCopy()
        {
            if (s_copy != null) UnityEngine.Object.DestroyImmediate(s_copy);
            s_copy = null; s_copyOf = null;
        }

        /// <summary>Properties that were written but that the shader does not have, or has as another type (VRChat Toon's _ColorMask is a texture): another version of it, a misspelt name, a name used for something else.
        /// Nothing was stored for them; a write never throws for that.</summary>
        public readonly HashSet<string> Undeclared = new HashSet<string>();

        protected override Shader LiveShader => Material.shader;
        protected override SavedMaterial State => _writable ? new SavedMaterial(Material) : _state ??= new SavedMaterial(Material);
        public override IMaterialAccess Saved => _saved ??= new SavedMaterialAccess(Material, this);
        public override bool Has(string property) => Index(property) >= 0;

        protected override bool TryNumber(string property, out float value)
        {
            value = 0f;
            var type = TypeOf(property);
            if (_onlySaved && (type == ShaderPropertyType.Int || type == ShaderPropertyType.Float || type == ShaderPropertyType.Range))
            {
                if (!State.numbers.TryGetValue(property, out value)) value = type == ShaderPropertyType.Int ? LiveShader.GetPropertyDefaultIntValue(Index(property)) : LiveShader.GetPropertyDefaultFloatValue(Index(property));
                return true;
            }
            switch (type)
            {
                case ShaderPropertyType.Int: value = Values.GetInteger(property); return true;
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range: value = Exact(Values.GetFloat(property), State.numbers.TryGetValue(property, out float saved) ? saved : (float?)null); return true;
                default: return false;
            }
        }

        protected override bool TryVector(string property, out Vector4 value)
        {
            var type = TypeOf(property);
            bool ok = type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector;
            if (ok && _onlySaved) { if (!State.vectors.TryGetValue(property, out value)) value = LiveShader.GetPropertyDefaultVectorValue(Index(property)); return true; }
            value = ok ? Values.GetVector(property) : default;
            if (ok && State.vectors.TryGetValue(property, out var saved)) for (int i = 0; i < 4; i++) value[i] = Exact(value[i], saved[i]);
            return ok;
        }

        /// <summary>Of a property it converts, the material has only the converted number at hand: what it gives out went there and back, which costs the last digit and everything below 0. The stored one is the number itself.
        /// It is only taken where both agree, as the material knows about locked properties of variants.</summary>
        static float Exact(float given, float? saved) =>
            saved is float s && (Mathf.Abs(given - s) <= 1e-5f * Mathf.Max(1f, Mathf.Abs(s)) || s < 0f && given == 0f) ? s : given;

        protected override bool TryTexture(string property, out Texture texture, out Vector2 tiling, out Vector2 offset)
        {
            bool ok = TypeOf(property) == ShaderPropertyType.Texture;
            if (ok && _onlySaved) { (texture, tiling, offset) = State.textures.TryGetValue(property, out var found) ? found : (null, Vector2.one, Vector2.zero); return true; }
            texture = ok ? Values.GetTexture(property) : null;
            tiling = ok ? Values.GetTextureScale(property) : Vector2.one;
            offset = ok ? Values.GetTextureOffset(property) : Vector2.zero;
            return ok;
        }

        protected override IEnumerable<(string name, NativeType type)> Properties()
        {
            var shader = Material.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                var type = shader.GetPropertyType(i);
                yield return (shader.GetPropertyName(i), type == ShaderPropertyType.Texture ? NativeType.Texture : type == ShaderPropertyType.Color ? NativeType.Color
                    : type == ShaderPropertyType.Vector ? NativeType.Vector : type == ShaderPropertyType.Int ? NativeType.Integer : NativeType.Float);
            }
        }

        ShaderPropertyType? TypeOf(string property)
        {
            int i = Index(property);
            return i < 0 ? (ShaderPropertyType?)null : Material.shader.GetPropertyType(i);
        }

        /// <summary>The type of a property that may be written; null when the shader does not have it.</summary>
        ShaderPropertyType? Target(string property, out ShaderPropertyFlags flags)
        {
            if (!_writable) throw new InvalidOperationException("A source material is read-only.");
            int i = Index(property);
            flags = i < 0 ? ShaderPropertyFlags.None : Material.shader.GetPropertyFlags(i);
            if (i < 0) { Undeclared.Add(property); return null; }
            return Material.shader.GetPropertyType(i);
        }

        void StoreNumber(string property, ShaderPropertyType type, float stored)
        {
            if (type == ShaderPropertyType.Int) Material.SetInteger(property, Mathf.RoundToInt(stored));
            else if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range) Material.SetFloat(property, stored);
            else Undeclared.Add(property);
        }

        void StoreVector(string property, ShaderPropertyType type, Vector4 stored)
        {
            if (type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector) Material.SetVector(property, stored);
            else Undeclared.Add(property);
        }

        public override void SetFloat(string property, float linear, ValueEncoding encoding = ValueEncoding.Auto)
        {
            if (Target(property, out var flags) is ShaderPropertyType type) StoreNumber(property, type, PropertyEncoding.ToStored(linear, encoding, PropertyEncoding.Converts(type, flags)));
        }

        public override void SetInt(string property, int value) => SetFloat(property, value);

        public override void SetVector(string property, Vector4 value)
        {
            if (Target(property, out var flags) is ShaderPropertyType type) StoreVector(property, type, PropertyEncoding.ToStored(value, ValueEncoding.Auto, PropertyEncoding.Converts(type, flags)));
        }

        public override void SetColor(string property, ColorValue linear, float alpha, ValueEncoding encoding = ValueEncoding.Auto)
        {
            if (Target(property, out var flags) is ShaderPropertyType type)
                StoreVector(property, type, PropertyEncoding.ToStored(new Vector4(linear.r, linear.g, linear.b, alpha), encoding, PropertyEncoding.Converts(type, flags)));
        }

        public override void SetTexture(string property, TexInput tex) => SetBaked(property, tex?.texture);

        public override void SetBaked(string property, Texture texture)
        {
            if (!(Target(property, out _) is ShaderPropertyType type)) return;
            if (type != ShaderPropertyType.Texture) { Undeclared.Add(property); return; }
            Material.SetTexture(property, texture);
        }

        public override void SetTiling(string property, Vector2 tiling, Vector2 offset)
        {
            if (Target(property, out _) != ShaderPropertyType.Texture) return;
            Material.SetTextureScale(property, tiling);
            Material.SetTextureOffset(property, offset);
        }

        Material Own => _writable ? Material : throw new InvalidOperationException("A source material is read-only.");
        public override void SetKeyword(string keyword, bool on) { if (on) Own.EnableKeyword(keyword); else Own.DisableKeyword(keyword); }
        public override void SetPass(string lightMode, bool enabled) => Own.SetShaderPassEnabled(lightMode, enabled);
        public override void SetTag(string tag, string value) => Own.SetOverrideTag(tag, value ?? "");
        public override void SetQueue(int queue) => Own.renderQueue = queue;

        public override bool SetNative(NativeProp prop)
        {
            if (!(Target(prop.name, out var flags) is ShaderPropertyType type) || (type == ShaderPropertyType.Texture) != (prop.type == NativeType.Texture)) return false;
            if (type == ShaderPropertyType.Texture)
            {
                Material.SetTexture(prop.name, prop.texture);
                Material.SetTextureScale(prop.name, prop.tiling);
                Material.SetTextureOffset(prop.name, prop.offset);
                return true;
            }
            bool vector = type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector;
            if (vector != (prop.type == NativeType.Color || prop.type == NativeType.Vector)) return false;
            // Same name, same kind of property: only the flags can differ. (A file without its shader can't even tell a colour from a vector.)
            var sourceFlags = (prop.hdr ? ShaderPropertyFlags.HDR : 0) | (prop.gamma ? ShaderPropertyFlags.Gamma : 0);
            bool from = PropertyEncoding.Converts(type, sourceFlags), to = PropertyEncoding.Converts(type, flags);
            var value = prop.value;
            if (from != to) value = PropertyEncoding.ToStored(PropertyEncoding.ToLinear(value, ValueEncoding.Auto, from), ValueEncoding.Auto, to);
            if (vector) StoreVector(prop.name, type, value); else StoreNumber(prop.name, type, value.x);
            return true;
        }
    }

    /// <summary>A material as its file has it, for one whose shader is gone and for <see cref="IMaterialAccess.Saved"/>.</summary>
    internal sealed class SavedMaterialAccess : MaterialAccess
    {
        SavedMaterial _state;

        internal SavedMaterialAccess(Material material, MaterialAccess owner) : base(material, owner)
        {
            LiveShader = MaterialHealth.IsMissing(material.shader) ? null : material.shader;
        }

        protected override Shader LiveShader { get; }
        protected override SavedMaterial State => _state ??= new SavedMaterial(Material);
        public override IMaterialAccess Saved => this;
        public override bool Has(string property) => State.Has(property);
        protected override bool TryNumber(string property, out float value) => State.numbers.TryGetValue(property, out value);
        protected override bool TryVector(string property, out Vector4 value) => State.vectors.TryGetValue(property, out value);

        protected override bool TryTexture(string property, out Texture texture, out Vector2 tiling, out Vector2 offset)
        {
            bool ok = State.textures.TryGetValue(property, out var found);
            texture = found.texture; tiling = ok ? found.tiling : Vector2.one; offset = found.offset;
            return ok;
        }

        protected override IEnumerable<(string name, NativeType type)> Properties()
        {
            foreach (string name in State.textures.Keys) yield return (name, NativeType.Texture);
            foreach (string name in State.numbers.Keys) yield return (name, State.integers.Contains(name) ? NativeType.Integer : NativeType.Float);
            foreach (string name in State.vectors.Keys) yield return (name, NativeType.Color);
        }
    }
}
