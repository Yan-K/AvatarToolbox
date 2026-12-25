using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Toon Standard of VRChat, with and without outline. Only names, GUIDs and the formulas of the shaders are used, never the SDK itself.
    /// Its ramp textures are never used either: the ramp is always a new one of our own (q6 §6).</summary>
    internal sealed class VRChatToonStandard : ShaderFamily
    {
        public const string Plain = "toonstandard", Outlined = "toonstandardoutline", Key = "vrc.toonstandard";

        static readonly VariantInfo[] s_variants =
        {
            VRChatShared.V(Plain, "Toon Standard", "e765db0afa7ecfc44ade2e4e2491f65a", "VRChat/Mobile/Toon Standard", Key, Plain, true),
            VRChatShared.V(Outlined, "Toon Standard (Outline)", "051a0ed2f2aedd741aa8186ae92f97e0", "VRChat/Mobile/Toon Standard (Outline)", Key, Plain, true)
        };

        public override string Id => "vrc.toonstandard";
        public override string DisplayName => "VRChat Toon Standard";
        public override string MenuName => VRChatShared.Menu;
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 60;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ShadowAlbedo" };

        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark("_ShadowAlbedo") == null ? null : new VariantInfo { displayName = shader, compatKey = Key, pipelines = PipelineMask.BuiltIn };

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => new VRChatReader(source, result).ToonStandard();

        /// <summary>The one asked for; the row and its line stand for both, and the outline comes from the model. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            bool outline = model.outline != null && model.outline.width > 0f;
            var order = new List<VariantInfo>();
            if (asked != null && asked.canWrite && asked.Group != Plain) order.Add(asked);
            order.Add(Variant(outline ? Outlined : Plain));
            order.Add(Variant(outline ? Plain : Outlined));
            order.AddRange(Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite));
            foreach (var v in order)
            {
                var shader = v?.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new VRChatToonStandardWriter(model, target, options, result).Write();

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) =>
            new VRChatToonStandardWriter(new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") }, target, new WriteOptions(), new WriteResult()).Dark(dark);

        /// <summary>From the version without outline to the one with it, the outline stays off as it was.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            if (target.Has("_OutlineThickness") && !native.props.Any(p => p.name == "_OutlineThickness")) target.SetFloat("_OutlineThickness", 0f);
            return true;
        }

        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { layers = 0, matcaps = 1, rims = 1, emissions = 1, shadeSteps = 3 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, TexOwnTiling, TexUvSet, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, BaseVertexColor, NormalMap, NormalSecond, DetailAlbedo,
                PbrMetallic, PbrSmoothness, PbrReflectance, LightingLambert, LightingFlat, ModelField.Matcap, MatcapBefore, MatcapMask, ModelField.Rim, RimUnlit, ModelField.Emission, EmissionOwnUv, VrcFallback);
            Add(WriteCap.Approx, Occlusion, PbrHighlight, PbrEnvironment, PbrSpecularWorkflow, BlinnPhong, LightingUnlit, LightingMinMax, ShadeColorMap, MatcapBlend, MatcapAfter, MatcapUnlit, RimEdge);
            Add(WriteCap.Bake, BaseAdjust, Layers, ModelField.LayerBlend, LayerDecal, ShadeStep1, ShadeStep2, ShadeStep3, ShadeRamp, ShadeColorAlbedo, ShadeBorderTint, ShadeStrengthMask, EmissionMask);
            if (variant != Plain && (variant == Outlined || Variant(variant)?.Load()?.FindPropertyIndex("_OutlineThickness") >= 0))
            {
                Add(WriteCap.Exact, ModelField.Outline, OutlineMask, OutlineUnlit);
                Add(WriteCap.Approx, OutlineMap, OutlineAlbedoTint, OutlineScreen);
            }
            return caps;
        }
    }

    /// <summary>Toon Lit and Standard Lite, written; and VRChat's other mobile shaders, which are only read.</summary>
    internal sealed class VRChatToonLit : ShaderFamily
    {
        public const string ToonLit = "toonlit", StandardLite = "standardlite", MatcapLit = "matcaplit", Diffuse = "diffuse", BumpedDiffuse = "bumpeddiffuse",
            BumpedSpecular = "bumpedspecular", BumpedSpecularWhite = "bumpedspecular2", Additive = "additive", Multiply = "multiply", AlphaBlended = "alphablended",
            Lightmapped = "lightmapped", SpritesDefault = "spritesdefault", SpritesDiffuse = "spritesdiffuse";

        static VariantInfo Source(string id, string guid, string shader) => VRChatShared.V(id, null, guid, shader, null, null, false, false);

        static readonly VariantInfo[] s_variants =
        {
            VRChatShared.V(ToonLit, "Toon Lit", "affc81f3d164d734d8f13053effb1c5c", "VRChat/Mobile/Toon Lit", "vrc.toonlit"),
            VRChatShared.V(StandardLite, "Standard Lite", "0b7113dea2069fc4e8943843eff19f70", "VRChat/Mobile/Standard Lite", "vrc.standardlite"),
            Source(MatcapLit, "3ad043b7f9839cb48a75a9238d433dec", "VRChat/Mobile/MatCap Lit"),
            Source(Diffuse, "2dcd9e0568e0a6f45b92c60ba2eb16a0", "VRChat/Mobile/Diffuse"),
            Source(BumpedDiffuse, "f8c1f8ac363df824899534a0b30eef00", "VRChat/Mobile/Bumped Diffuse"),
            // Two shaders of the same name; the second has no specular color.
            Source(BumpedSpecular, "528d55c4e8adab14b974ca665ed1b996", "VRChat/Mobile/Bumped Mapped Specular"),
            Source(BumpedSpecularWhite, "584dc70fbb9834e48beb29e3206e3ca0", "VRChat/Mobile/Bumped Mapped Specular"),
            Source(Additive, "9200bec112b65ec4fbbbd33fa89c20f4", "VRChat/Mobile/Particles/Additive"),
            Source(Multiply, "d5b89f0c74ccf5049ba803c14a090378", "VRChat/Mobile/Particles/Multiply"),
            Source(AlphaBlended, "8b39b95ac85682040beff730e0cfc77a", "VRChat/Mobile/Particles/Alpha Blended"),
            Source(Lightmapped, "b1f7ecc80417c414b9d62ce541d5bcbf", "VRChat/Mobile/Lightmapped"),
            Source(SpritesDefault, "5f8fef09682fab74fb7a29d783391edb", "VRChat/Sprites/Default"),
            Source(SpritesDiffuse, "9ae8ad653e1d98940bbc79866b9170f3", "VRChat/Sprites/Diffuse")
        };

        public override string Id => "vrc.toonlit";
        public override string DisplayName => "VRChat Toon Lit";
        public override string MenuName => VRChatShared.Menu;
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 61;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        /// <summary>Two of the shaders share a name. A material in memory has no file to take the GUID from, so it is taken from its shader.</summary>
        public override DetectResult Detect(IMaterialAccess source)
        {
            if (string.IsNullOrEmpty(source.ShaderGuid) && source.ShaderName != null
                && UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source.Material.shader, out string guid, out long fileId) && MatchGuid(guid, fileId) is DetectResult found) return found;
            return base.Detect(source);
        }

        /// <summary>Only Standard Lite has [Gamma]; nothing is HDR.</summary>
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_Metallic" ? ShaderPropertyFlags.Gamma : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => new VRChatReader(source, result).Mobile(detected.variant);

        /// <summary>Without a choice Toon Lit; Standard Lite only when asked for. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            var order = new List<VariantInfo>();
            if (asked != null && asked.canWrite) order.Add(asked);
            order.Add(Variant(ToonLit));
            order.AddRange(Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite));
            foreach (var v in order)
            {
                var shader = v?.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        static bool IsLite(string variant, IMaterialAccess target) => variant == StandardLite || variant != ToonLit && target != null && target.Has("_MetallicGlossMap");

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var w = new VRChatMobileWriter(model, target, options, result);
            if (IsLite(variant, target)) w.StandardLite(); else w.ToonLit();
        }

        /// <summary>Toon Lit has no emission.</summary>
        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => IsLite(variant, target) && UnityFamily.DarkEmission(dark, target, "_MainTex", false);

        /// <summary>Standard Lite's inspector switches emission off on the first look unless the flags say it is on (MaterialEditor.FixupEmissiveFlag).</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            if (!IsLite(variant, target)) return true;
            int queue = native.renderQueue;
            result.finish = t =>
            {
                bool emits = t.Keyword("_EMISSION") && !t.GetColor("_EmissionColor", ColorValue.Black, out _).IsBlack;
                var flags = t.Material.globalIlluminationFlags;
                t.Material.globalIlluminationFlags = emits ? flags & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack : flags | MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }

        public override TargetCaps Caps(string variant)
        {
            var v = Variant(variant ?? ToonLit);
            if (v != null && !v.canWrite) return new TargetCaps();
            bool lite = variant == StandardLite || variant != ToonLit && v?.Load()?.FindPropertyIndex("_MetallicGlossMap") >= 0;
            var caps = new TargetCaps { emissions = lite ? 1 : 0 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, SurfaceQueue, BaseMap, BaseVertexColor, VrcFallback);
            Add(WriteCap.Bake, BaseAdjust, Layers, ModelField.LayerBlend, LayerDecal, EmissionMask);
            if (lite)
            {
                Add(WriteCap.Exact, TexOwnTiling, TexUvSet, BaseColor, NormalMap, NormalSecond, DetailAlbedo, Occlusion, PbrMetallic, PbrSmoothness, PbrHighlight, PbrEnvironment, LightingLambert, ModelField.Emission);
                Add(WriteCap.Approx, PbrSpecularWorkflow, BlinnPhong);
                return caps;
            }
            Add(WriteCap.Exact, LightingFlat);
            Add(WriteCap.Approx, LightingLambert, LightingUnlit);
            Add(WriteCap.Bake, BaseColor, DetailAlbedo, ModelField.Emission, ShadeStep1, ShadeStep2, ShadeStep3, ShadeRamp);
            return caps;
        }
    }

    /// <summary>What both families share.</summary>
    internal static class VRChatShared
    {
        public const string Menu = "VRChat Toon";

        public static VariantInfo V(string id, string name, string guid, string shader, string compat, string group = null, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, shaderGuid = guid, shaderName = shader, pipelines = PipelineMask.BuiltIn, compatKey = compat, group = group, isMain = main, canWrite = write
        };

        /// <summary>The textures made for these shaders are no larger than the Max Size of the VRChat Toon settings. The ramp has a size of its own.</summary>
        public static void Limit(WriteResult result, WriteOptions options)
        {
            if (options.mobileMaxSize <= 0) return;
            foreach (var request in result.bakes) if (request.job.FixedWidth == 0) request.job.MaxSize = Mathf.Min(request.job.MaxSize, options.mobileMaxSize);
        }

        /// <summary>What none of VRChat's shaders has. lost gets the field and the member.</summary>
        public static void LoseCommon(MaterialModel m, Action<ModelField, string> lost)
        {
            var u = m.mainUv;
            if (u.HasMotion || u.rotation != 0f || m.uvMotionMask != null) lost(MainUvMotion, null);
            if (m.shiftBackfaceUv) lost(MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            if (m.height != null) lost(Height, null);
            if (m.hairSpec != null) lost(HairSpec, null);
            if (m.backlight != null) lost(Backlight, null);
            if (m.glitter != null) lost(Glitter, null);
            if (m.dissolve != null) lost(Dissolve, null);
            if (m.distanceFade != null) lost(DistanceFade, null);
            if (m.refraction != null) lost(Refraction, null);
            if (m.gem != null) lost(Gem, null);
            if (m.fur != null) lost(Fur, null);
            if (m.udim != null) lost(Udim, null);
            if (m.extra.depthRim != null) lost(DepthRim, null);
            if (m.extra.lightVolumes == true) lost(ModelField.None, nameof(ExtraBlock.lightVolumes));
            if (m.extra.ltcgi == true) lost(ModelField.None, nameof(ExtraBlock.ltcgi));
        }

        /// <summary>The tag of the source goes over as it is; without one the shader's own counts.</summary>
        public static bool KeepFallback(MaterialModel m, IMaterialAccess target)
        {
            if (m.extra.vrcFallback == null) return false;
            target.SetTag("VRCFallback", m.extra.vrcFallback);
            return true;
        }

        public static MaterialGlobalIlluminationFlags EmissionFlags(EmissionBlock emission) =>
            emission == null ? MaterialGlobalIlluminationFlags.EmissiveIsBlack : (MaterialGlobalIlluminationFlags)((int)emission.gi & ~(int)MaterialGlobalIlluminationFlags.EmissiveIsBlack);

        // ── The ramp ──

        /// <summary>The line of a ramp texture the shader reads: u from 0 to 1 at one v, through an ST. Null when it can't be read.</summary>
        public static Color[] Row(Texture map, Vector2 tiling, Vector2 offset, float v = 0.5f)
        {
            if (map == null || !TextureStats.HasGpu) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, 0));
            var read = new Texture2D(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using (GpuState.Keep())
                {
                    Graphics.Blit(map, rt, new Vector2(tiling.x, 0f), new Vector2(offset.x, v * tiling.y + offset.y));
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, RampMath.Width, 1), 0, 0, false);
                }
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); UnityEngine.Object.DestroyImmediate(read); }
        }

        /// <summary>The colors of a ramp of the model, or null when it has a texture that can't be read.</summary>
        public static Color[] Colors(RampInput ramp) =>
            ramp.samples != null && ramp.samples.Length > 0 ? ramp.samples : ramp.map?.texture == null ? null : Row(ramp.map.texture, Vector2.one, Vector2.zero, ramp.row);

        /// <summary>Shadow steps for a ramp, in h; null when there is nothing to fit.</summary>
        public static List<ShadeStep> Steps(RampInput ramp, int most)
        {
            var colors = Colors(ramp);
            if (colors == null) return null;
            var fit = RampMath.FindSteps(colors, most);
            float width = ramp.range.y - ramp.range.x;
            foreach (var s in fit.steps) { s.min = ramp.range.x + s.min * width; s.max = ramp.range.x + s.max * width; s.receiveShadow = ramp.receiveShadow; s.source = ShadeSource.Albedo; }
            return fit.steps;
        }

        // ── Rim ──

        /// <summary>The rim of the model, from the edge (0) to the middle of the surface (1) by 1 − |N·V|.</summary>
        static float RimAt(RimBlock r, float x)
        {
            float v = Mathf.Pow(Mathf.Clamp01(x + r.lift), Mathf.Max(r.power, 1e-4f));
            float t = r.max > r.min ? Mathf.Clamp01((v - r.min) / (r.max - r.min)) : v >= r.min ? 1f : 0f;
            return r.curve == EdgeCurve.Smoothstep ? t * t * (3f - 2f * t) : t;
        }

        /// <summary>Range and softness of Toon Standard, smoothstep(1 − R − K, 1 − R + K, 1 − |N·V|), that come closest to the rim of the model; exact for power 1, no lift and a soft edge.
        /// Both stay within the sliders, 0–1, with some softness left: without any the shader divides by 0.</summary>
        public static bool FitRim(RimBlock r, out float range, out float soft)
        {
            bool plain = Mathf.Abs(r.power - 1f) < 1e-4f && r.lift == 0f && r.curve == EdgeCurve.Smoothstep;
            if (plain)
            {
                float c = (r.min + r.max) / 2f, k = (r.max - r.min) / 2f;
                range = Mathf.Clamp01(1f - c); soft = Mathf.Clamp(k, 0.005f, 1f);
                if (Mathf.Abs(range - (1f - c)) < 1e-5f && Mathf.Abs(soft - k) < 1e-5f) return true;
            }
            const int count = 64;
            var want = new float[count];
            for (int i = 0; i < count; i++) want[i] = RimAt(r, (i + 0.5f) / count);
            float Error(float center, float k)
            {
                float sum = 0f;
                for (int i = 0; i < count; i++)
                {
                    float x = (i + 0.5f) / count, t = Mathf.Clamp01((x - center + k) / (2f * k)), d = t * t * (3f - 2f * t) - want[i];
                    sum += d * d;
                }
                return sum;
            }
            float best = float.MaxValue, bestC = 0.5f, bestK = 0.5f;
            for (int ci = 0; ci <= 100; ci++)
                for (int ki = 1; ki <= 100; ki++)
                {
                    float c = ci / 100f, k = ki / 100f, e = Error(c, k);
                    if (e < best) { best = e; bestC = c; bestK = k; }
                }
            range = 1f - bestC; soft = Mathf.Max(bestK, 0.005f);
            return false;
        }
    }
}
