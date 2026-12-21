using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Poiyomi Toon. Reads 7.3 to 10.0 (11 as 10.0), Pro and locked materials too; writes the Toon shaders of 10.0 and 9.3.</summary>
    internal sealed partial class PoiyomiFamily : ShaderFamily
    {
        public const string Name = "poiyomi";
        const string FakeShadowId = "Fake Shadow", Prefix = ".poiyomi/", LockedPrefix = "Hidden/Locked/";

        public override string Id => Name;
        public override string DisplayName => "Poiyomi";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 10;

        // ── Variants ──

        static readonly VariantInfo[] s_variants = PoiyomiGuids.All.Select(Info).Append(new VariantInfo
        {
            id = FakeShadowId, shaderGuid = PoiyomiGuids.FakeShadow, shaderName = ".poiyomi/Extras/Poiyomi Fake Shadow", compatKey = "poiyomi.fakeshadow", isFakeShadow = true
        }).ToArray();
        static readonly Dictionary<string, VariantInfo> s_byGuid = s_variants.ToDictionary(v => v.shaderGuid);

        static VariantInfo Info(PoiyomiGuids.Entry e)
        {
            bool written = !e.IsPro && (e.version == "10.0" || e.version == "9.3");
            bool fur = e.name.IndexOf("Fur", StringComparison.Ordinal) >= 0;
            // Fur, Grab Pass and the like are not offered: PickShader takes them when the material needs them.
            string menu = !written || e.name != "Poiyomi Toon" && e.name != "Poiyomi Toon World" && e.name != "Poiyomi Toon URP" && e.name != "Poiyomi Toon URP World" ? null
                : e.version == "10.0" ? e.name : e.name + " " + e.version;
            return new VariantInfo
            {
                id = e.Id, displayName = menu, shaderGuid = e.guid, shaderName = e.fullName, compatKey = Key(e.version), canWrite = written,
                pipelines = e.IsUrp ? PipelineMask.Urp : PipelineMask.BuiltIn,
                // One line for each version in the target list; World and URP are the same line, the pipeline picks.
                listName = !written ? null : fur ? "Poiyomi Fur" : menu != null ? "Poiyomi Toon " + e.version : null, group = !written ? null : fur ? "fur" : e.version
            };
        }

        /// <summary>Within 10 and within 9 the names and meanings are the same, older ones were renamed.</summary>
        static string Key(string version) => version.StartsWith("10.") ? "poiyomi.10" : version.StartsWith("9.") ? "poiyomi.9" : null;

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        // ── Recognizing ──

        public override DetectResult MatchGuid(string guid, long fileId) =>
            guid != null && s_byGuid.TryGetValue(guid, out var v) ? Found(v, "guid") : null;

        static DetectResult Found(VariantInfo v, string evidence) => new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = evidence };

        public override DetectResult Detect(IMaterialAccess source)
        {
            var found = MatchGuid(source.ShaderGuid, source.ShaderFileId);
            if (found != null) return found;
            string name = source.ShaderName;
            // The tags stay behind when a material gets another shader, so they only count where the shader can't be the one the material was made for.
            if (name == null || name.StartsWith("Hidden/", StringComparison.Ordinal))
            {
                string original = source.GetTag("OriginalShader"), guid = source.GetTag("OriginalShaderGUID");
                if (name != null && name.StartsWith(LockedPrefix + Prefix, StringComparison.Ordinal) && string.IsNullOrEmpty(original)) original = LockedName(name);
                var known = string.IsNullOrEmpty(guid) ? null : MatchGuid(guid, 0);
                bool named = original != null && original.Contains(Prefix);
                if (known == null && named) known = ByName(original) ?? new DetectResult();
                if (known == null) return null;
                // A locked shader only declares what is in use: copying by property would lose the rest.
                known.compatKey = null; known.evidence = "lockedTag";
                known.originalShader = !string.IsNullOrEmpty(original) ? original : s_variants.First(v => v.id == known.variant).shaderName;
                return known;
            }
            if (name.StartsWith(Prefix, StringComparison.Ordinal) || s_variants.Any(v => v.shaderName == name))
            {
                found = ByName(name);
                if (found != null) return found;
                if (name.Contains("/Extras/")) return null;
                return new DetectResult { compatKey = Key(Label(source) ?? ""), evidence = "name" };
            }
            string label = Label(source);
            return label == null ? null : new DetectResult { confidence = 0.8f, evidence = "fingerprint" };
        }

        static DetectResult ByName(string name)
        {
            var v = s_variants.FirstOrDefault(x => x.shaderName == name);
            return v == null ? null : Found(v, "name");
        }

        /// <summary>"Hidden/Locked/(name)/(hash)".</summary>
        static string LockedName(string name)
        {
            string rest = name.Substring(LockedPrefix.Length);
            int end = rest.LastIndexOf('/');
            return end > Prefix.Length ? rest.Substring(0, end) : rest;
        }

        /// <summary>The version in the headline of the inspector, "10.0". Shaders that others made from Poiyomi have it too.</summary>
        internal static string Label(IMaterialAccess source)
        {
            if (source.ShaderName == null) return null;
            var shader = source.Material.shader;
            int i = shader.FindPropertyIndex("shader_master_label");
            var match = i < 0 ? Match.Empty : Regex.Match(shader.GetPropertyDescription(i), @"Poiyomi\s+(?:\w+\s+)?V?(\d+)\.(\d+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value + "." + match.Groups[2].Value : null;
        }

        // ── Flags of properties that no shader declares ──

        static readonly HashSet<string> s_hdr = new HashSet<string>
        {
            "_EmissionColor", "_EmissionColor1", "_EmissionColor2", "_EmissionColor3", "_ReflectionColor", "_ReflectionCubeColor", "_GlitterColor",
            "_PathColorR", "_PathColorG", "_PathColorB", "_PathColorA", "_GlobalThemeColor0", "_GlobalThemeColor1", "_GlobalThemeColor2", "_GlobalThemeColor3", "_PPTint", "_SSSColor"
        };
        static readonly HashSet<string> s_hdrGamma = new HashSet<string> { "_RimColor", "_RimIndirColor", "_Rim2Color", "_Rim2IndirColor", "_BacklightColor" };

        public override ShaderPropertyFlags SavedFlags(string property) =>
            s_hdr.Contains(property) ? ShaderPropertyFlags.HDR : s_hdrGamma.Contains(property) ? ShaderPropertyFlags.HDR | ShaderPropertyFlags.Gamma
            : property == "_ClothMetallic" ? ShaderPropertyFlags.Gamma : ShaderPropertyFlags.None;

        // ── What it can do ──

        static readonly ModelField[] s_approx =
        {
            ModelField.SurfaceDither, ModelField.SurfaceBackFace, ModelField.BaseAdjust, ModelField.Height, ModelField.Occlusion, ModelField.PbrAnisotropy, ModelField.PbrSheen, ModelField.PbrSubsurface, ModelField.BlinnPhong,
            ModelField.LightingFlat, ModelField.LightingMonochrome, ModelField.LightingDirection, ModelField.HairSpec, ModelField.OutlineScreen, ModelField.OutlineDepthOffset, ModelField.Glitter, ModelField.Dissolve,
            ModelField.DistanceFade, ModelField.Refraction, ModelField.Fur, ModelField.DepthRim
        };
        static readonly ModelField[] s_none = { ModelField.None, ModelField.LayerFlipbook, ModelField.Gem };

        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { layers = 4, matcaps = 4, rims = 2, emissions = 4, shadeSteps = 3 };
            foreach (ModelField f in Enum.GetValues(typeof(ModelField)))
                if (!s_none.Contains(f)) caps.fields[f] = s_approx.Contains(f) ? WriteCap.Approx : f == ModelField.PbrSpecularWorkflow ? WriteCap.Bake : WriteCap.Exact;
            return caps;
        }
    }

    /// <summary>Locking with the ThryEditor that is installed. It is found by name, so that nothing here needs it.</summary>
    internal static class PoiyomiLock
    {
        static readonly Lazy<MethodInfo> s_lock = new Lazy<MethodInfo>(() => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Thry.ThryEditor.ShaderOptimizer") ?? a.GetType("Thry.ShaderOptimizer")).Where(t => t != null)
            .Select(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "LockMaterials" && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(IEnumerable<Material>)))
            .FirstOrDefault(m => m != null));

        public static bool IsAvailable => s_lock.Value != null;

        /// <summary>Locks the Poiyomi materials among these; call it after they are saved. Returns false when there is nothing to lock with or it failed.</summary>
        public static bool Lock(IEnumerable<Material> saved)
        {
            var method = s_lock.Value;
            var poiyomi = saved.Where(m => m != null && EditorUtility.IsPersistent(m) && m.HasProperty("_ShaderOptimizerEnabled") && m.shader.name.StartsWith(".poiyomi/", StringComparison.Ordinal)).ToList();
            if (method == null || poiyomi.Count == 0) return false;
            var args = method.GetParameters().Select((p, i) => i == 0 ? poiyomi : p.HasDefaultValue ? p.DefaultValue is object v && p.ParameterType.IsEnum ? Enum.ToObject(p.ParameterType, v) : p.DefaultValue : null).ToArray();
            try { return !(method.Invoke(null, args) is bool done) || done; }
            catch (TargetInvocationException e) { Debug.LogException(e.InnerException ?? e); return false; }
        }
    }
}
