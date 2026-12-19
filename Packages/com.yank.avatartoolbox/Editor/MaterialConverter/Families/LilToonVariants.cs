using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>A product that adds something to lilToon.</summary>
    internal sealed class LilBrand
    {
        public string name;                                        // in the target menu
        public string[] containers;                                // in front of the names of its shaders; the first one is for a material that uses nothing of it
        public string[] prefixes;                                  // what the names of its own properties start with
        public string[] off = Array.Empty<string>();               // switches: all at 0, it looks like lilToon itself
        public string keywords, tags;                              // what its keywords and material tags start with; null = it has none
        public PipelineMask pipelines = PipelineMask.BuiltIn | PipelineMask.Urp | PipelineMask.Hdrp;
        public bool canWrite = true;
        public string editor;                                      // the class that sets its keywords, with its assembly; null = it has none
        public (string name, object[] more)[] sync = Array.Empty<(string, object[])>();   // what to call there; the first argument is the material

        public bool Owns(string property) => Array.Exists(prefixes, p => property.StartsWith(p, StringComparison.Ordinal));
    }

    /// <summary>The variants of lilToon: those that are known, and which shaders of any of them are in the project.</summary>
    internal static class LilVariants
    {
        public const string MenuName = "lilToon Variants";
        /// <summary>For <see cref="WriteOptions.toggles"/>: start with what the variant itself starts with, instead of looking like before.</summary>
        public const string OwnDefaults = "liltoon.variantDefaults";
        /// <summary>The shape of the light of PCSS4lilToon. With the default, black, its light does nothing.</summary>
        const string PcssCookie = "48cc868204b0e5b4b9b4d997b633a668";

        static readonly (string, object[])[] s_mcrSync = { ("SyncShaderKeywords", Array.Empty<object>()), ("SyncCapturePass", Array.Empty<object>()) };

        static readonly LilBrand[] s_brands =
        {
            new LilBrand { name = "lilSSAO", containers = new[] { LilVariantNames.Ssao }, prefixes = new[] { "_SSAO" }, off = new[] { "_SSAO" }, pipelines = PipelineMask.BuiltIn | PipelineMask.Urp },
            new LilBrand
            {
                name = "lilSSRT", containers = new[] { LilVariantNames.Ssrt, LilVariantNames.SsrtGtao, LilVariantNames.SsrtRtao }, prefixes = new[] { "_LilSSRT", "_FakeBounce" },
                off = new[] { "_LilSSRTAO", "_FakeBounceLight" }, keywords = "LILSSRT_", pipelines = PipelineMask.BuiltIn,
                editor = "lilToon.SSRTMaterialVariants, lilSSRT.Editor", sync = new[] { ("Sync", new object[] { false, false }) }
            },
            new LilBrand
            {
                name = "PCSS4lilToon", containers = new[] { LilVariantNames.Pcss }, off = new[] { "_IsOn", "_PCSSWorldLight" }, pipelines = PipelineMask.BuiltIn,
                prefixes = new[]
                {
                    "_IsOn", "_PCSS", "Blocker_", "PCF_", "Softness", "Terminator", "MaxDistance", "PenumbraWithMaxSamples", "_ReceiveMask", "_CastMask", "_ShadowNormalBias", "_ShadowCasterBias", "_EnvLight", "_ShadowDistance",
                    "_ShadowClamp", "_ShadowDensity", "_SSSPenetration", "_SSSShadowColor", "_AutoShadowColorStrength", "_NdotLShadowStrength", "_NormalMapStrength", "_DropShadowColor", "_ShadowcoordzOffset",
                    "_InterpolationStrength", "_MinusNormalOffset", "_PlusNormalOffset", "_Shading", "_ShadowColorOverride", "_ShadowBiasMask", "_IgnoreCookieTexture"
                }
            },
            new LilBrand
            {
                name = "lilMCR", containers = new[] { LilVariantNames.Mcr }, prefixes = new[] { "_MCR_" }, off = new[] { "_MCR_OccEnable", "_MCR_ShadowEnable", "_MCR_UzuEnable" }, keywords = "_MCR_", tags = "MCR_",
                pipelines = PipelineMask.BuiltIn, editor = "liltoon_MCR.MacaronCore, liltoon_MCR.Editor", sync = s_mcrSync
            },
            new LilBrand
            {
                name = "lilMCR PCSS", containers = new[] { LilVariantNames.McrPcss }, prefixes = new[] { "_MCR_", "_lilMCRPCSS_" }, off = new[] { "_MCR_OccEnable", "_MCR_ShadowEnable", "_MCR_UzuEnable", "_lilMCRPCSS_Enable" },
                keywords = "_MCR_", tags = "MCR_", pipelines = PipelineMask.BuiltIn, editor = "liltoon_MCR.MacaronCore, liltoon_MCR.Editor", sync = s_mcrSync
            },
            new LilBrand
            {
                name = "FresnelAlphaEx", containers = new[] { LilVariantNames.FresnelAlphaEx },
                prefixes = new[] { "_UseMain4th", "_UseMain5th", "_UseMain6th", "_Color4th", "_Color5th", "_Color6th", "_Main4th", "_Main5th", "_Main6th", "_UseBump3rd", "_Bump3rd", "_AlphaMask_UV", "_AlphaFresnel" }
            },
            // What its own tool makes of a finished material: the textures are packed into a format only it can read.
            new LilBrand { name = "SoulFlame NTC", containers = new[] { LilVariantNames.Ntc }, prefixes = new[] { "_UseVrcNtc", "_NTC" }, canWrite = false }
        };

        public static IReadOnlyList<LilBrand> Known => s_brands;

        /// <summary>Null for lilToon itself and for a variant nobody knows.</summary>
        /// <param name="container">With or without the slash at its end.</param>
        public static LilBrand Of(string container)
        {
            string name = container?.TrimEnd('/');
            return string.IsNullOrEmpty(name) ? null : Array.Find(s_brands, b => Array.IndexOf(b.containers, name) >= 0);
        }

        // ── What is installed ──

        static List<VariantInfo> s_all;

        /// <summary>lilToon's own shaders, then those of all variants in the project.</summary>
        public static IReadOnlyList<VariantInfo> All => s_all ??= LilToonFamily.Own.Concat(Scan()).ToList();

        /// <summary>Goes by the names alone, so it finds variants nobody has seen. One shader of each is loaded, to see that it has lilToon's properties.</summary>
        static IEnumerable<VariantInfo> Scan()
        {
            var found = new SortedDictionary<string, List<(string file, string shader)>>(StringComparer.Ordinal);
            foreach (var info in ShaderUtil.GetAllShaderInfo())
            {
                if (!LilVariantNames.TryParse(info.name, out string container, out string file) || LilVariantNames.IsPassShader(file)) continue;
                if (!found.TryGetValue(container, out var shaders)) found[container] = shaders = new List<(string, string)>();
                if (!shaders.Any(s => s.file == file)) shaders.Add((file, info.name));
            }
            foreach (string gone in found.Where(f => !IsLilToon(f.Value[0].shader)).Select(f => f.Key).ToList()) found.Remove(gone);

            var listed = new HashSet<LilBrand>();
            // The first container of a brand is the one to offer.
            foreach (var pair in found.OrderBy(f => Of(f.Key)?.name ?? f.Key, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Key, StringComparer.Ordinal))
            {
                var brand = Of(pair.Key);
                var shaders = pair.Value.OrderBy(s => s.file, StringComparer.Ordinal).ToList();
                bool offer = brand == null || brand.canWrite && listed.Add(brand);
                foreach (var (file, shader) in shaders)
                {
                    var v = LilToonFamily.Info(pair.Key + "/" + file, null, shader);
                    v.menuName = MenuName;
                    v.ownName = brand?.name ?? pair.Key;
                    if (brand != null) { v.pipelines = brand.pipelines; v.canWrite &= brand.canWrite; }
                    // "lts" comes first, if there is one.
                    if (offer && v.canWrite) { v.displayName = brand?.name ?? pair.Key; offer = false; }
                    yield return v;
                }
            }
        }

        static bool IsLilToon(string name)
        {
            var shader = Shader.Find(name);
            return shader != null && shader.FindPropertyIndex("_lilToonVersion") >= 0;
        }

        sealed class Watcher : AssetPostprocessor
        {
            static readonly string[] s_kinds = { ".shader", ".lilcontainer", ".lilblock", ".shadergraph" };

            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (s_all != null && imported.Concat(deleted).Any(path => s_kinds.Any(kind => path.EndsWith(kind, StringComparison.OrdinalIgnoreCase)))) s_all = null;
            }
        }

        // ── Writing ──

        /// <summary>A new material of a variant starts out looking like lilToon itself: some switch effects on by default, and without its light in the scene PCSS4lilToon is nearly black.</summary>
        public static void Neutral(IMaterialAccess target, LilBrand brand)
        {
            foreach (string property in brand.off) if (target.Has(property)) target.SetFloat(property, 0f);
            if (!target.Has("_IgnoreCookieTexture")) return;
            string path = AssetDatabase.GUIDToAssetPath(PcssCookie);
            var cookie = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Texture>(path);
            if (cookie != null) target.SetBaked("_IgnoreCookieTexture", cookie);
        }

        /// <summary>Keywords and passes that follow from the values. Only the variant knows the rules; where its editor part can't be called, it does this itself when the material is opened and before a build.</summary>
        public static void Sync(IMaterialAccess target, LilBrand brand)
        {
            var type = brand.editor == null ? null : Type.GetType(brand.editor);
            if (type == null) return;
            int queue = target.RawQueue;
            foreach (var (name, more) in brand.sync)
            {
                var types = new[] { typeof(Material) }.Concat(more.Select(a => a.GetType())).ToArray();
                var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, types, null);
                try { method?.Invoke(null, new object[] { target.Material }.Concat(more).ToArray()); }
                catch (TargetInvocationException e) { Debug.LogException(e.InnerException ?? e); }
            }
            // It may have chosen another shader of its own, which takes the queue with it.
            if (target.RawQueue != queue) target.SetQueue(queue);
        }

        /// <summary>Switches of a variant nobody knows that are on from the start.</summary>
        public static List<string> OnByDefault(Shader shader, Shader lilToon)
        {
            var found = new List<string>();
            if (lilToon == null) return found;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                var type = shader.GetPropertyType(i);
                bool number = type == UnityEngine.Rendering.ShaderPropertyType.Float || type == UnityEngine.Rendering.ShaderPropertyType.Range, whole = type == UnityEngine.Rendering.ShaderPropertyType.Int;
                if (!number && !whole || lilToon.FindPropertyIndex(name) >= 0 || (number ? shader.GetPropertyDefaultFloatValue(i) : shader.GetPropertyDefaultIntValue(i)) == 0f) continue;
                bool toggle = shader.GetPropertyAttributes(i).Any(a => a.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0);
                if (toggle || new[] { "Enable", "Use", "IsOn", "Active" }.Any(word => name.Contains(word))) found.Add(name);
            }
            return found;
        }

        /// <summary>What a shader has that lilToon's own shader of the same kind does not. Empty when lilToon is not there to compare.</summary>
        public static IEnumerable<string> Added(Shader shader, Shader lilToon)
        {
            for (int i = 0; lilToon != null && i < shader.GetPropertyCount(); i++)
                if (lilToon.FindPropertyIndex(shader.GetPropertyName(i)) < 0) yield return shader.GetPropertyName(i);
        }
    }
}
