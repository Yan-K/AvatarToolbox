using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>Any shader, by the names of its properties (ShaderProfile): what has the same name and type is moved as it is, the rest goes through the model as far as the names tell.
    /// Not a family of its own: it is not in ShaderFamilies.All and recognizes nothing, so it never wins over a family. It reads what nobody knows and writes any shader that is picked by name.
    /// Its variant is the shader: "GUID:fileID", or the shader's name when it has no file.</summary>
    internal sealed partial class GenericFamily : UnityFamily
    {
        public const string FamilyId = "generic";

        public override string Id => FamilyId;
        public override string DisplayName => "Any Shader";
        public override int Order => int.MaxValue;
        public override IReadOnlyList<VariantInfo> Variants() => Array.Empty<VariantInfo>();
        public override DetectResult MatchGuid(string guid, long fileId) => null;
        public override DetectResult Detect(IMaterialAccess source) => null;
        public override IEnumerable<VariantInfo> Discover(ShaderIndex shaders) => Array.Empty<VariantInfo>();

        // ── The shader as a variant ──

        /// <summary>The variant id of a shader. Null for none.</summary>
        public static string IdOf(Shader shader)
        {
            if (shader == null) return null;
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long fileId) && !string.IsNullOrEmpty(guid) ? guid + ":" + fileId : shader.name;
        }

        /// <summary>The shader of a variant id; null when it is gone.</summary>
        public static Shader Load(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            int colon = id.IndexOf(':');
            if (colon == 32 && long.TryParse(id.Substring(colon + 1), out long fileId))
            {
                string guid = id.Substring(0, colon);
                string path = guid == VariantInfo.BuiltInGuid ? "Resources/unity_builtin_extra" : AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) return null;
                var main = guid == VariantInfo.BuiltInGuid ? null : AssetDatabase.LoadMainAssetAtPath(path) as Shader;
                if (main != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(main, out _, out long mainId) && mainId == fileId) return main;
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (asset is Shader s && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(s, out _, out long id2) && id2 == fileId) return s;
                return main;
            }
            return Shader.Find(id);
        }

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var shader = Load(options.variant);
            variant = IdOf(shader);
            return shader;
        }

        public override TargetCaps Caps(string variant)
        {
            var to = ShaderProfile.Of(Load(variant));
            var exact = new List<ModelField> { ModelField.SurfaceTransparent, ModelField.SurfaceCutout };
            void Add(Slot slot, ModelField field) { if (to[slot] != null && !exact.Contains(field)) exact.Add(field); }
            Add(Slot.BaseMap, ModelField.BaseMap); Add(Slot.BaseColor, ModelField.BaseColor); Add(Slot.NormalMap, ModelField.NormalMap); Add(Slot.Cull, ModelField.SurfaceCull);
            Add(Slot.Metallic, ModelField.PbrMetallic); Add(Slot.Smoothness, ModelField.PbrSmoothness); Add(Slot.Roughness, ModelField.PbrSmoothness); Add(Slot.Specular, ModelField.PbrSpecularWorkflow);
            Add(Slot.HeightMap, ModelField.Height); Add(Slot.EmissionColor, ModelField.Emission); Add(Slot.EmissionMap, ModelField.Emission);
            if (to.MapOf(Part.Occlusion) != null) exact.Add(ModelField.Occlusion);
            if (to.MapOf(Part.Metallic) != null && !exact.Contains(ModelField.PbrMetallic)) exact.Add(ModelField.PbrMetallic);
            var bake = to[Slot.BaseMap] == null ? new ModelField[0] : new[] { ModelField.DetailAlbedo, ModelField.Layers, ModelField.AlphaMask, ModelField.BaseAdjust };
            return Can(to[Slot.EmissionColor] != null || to[Slot.EmissionMap] != null ? 1 : 0, exact.ToArray(), new ModelField[0], bake);
        }

        /// <summary>Unity's own function that sets keywords from the properties, for the writer.</summary>
        internal static void ValidateMaterial(Material material) => Validate(material);
    }
}
