using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>lilToon 2.x. The output always uses the normal shaders: Multi needs keywords, they do not.</summary>
    internal sealed class LilToonFamily : ShaderFamily
    {
        public const string FamilyId = "liltoon", Key = "liltoon", LiteKey = "liltoon.lite", FakeShadowKey = "liltoon.fakeshadow";

        public override string Id => FamilyId;
        public override string DisplayName => "lilToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        /// <summary>lilToon's own shaders, and those of every variant that is in the project: the same names of files behind the name of the variant, like "lilToon/lilSSAO/lts_cutout_o".</summary>
        public override IReadOnlyList<VariantInfo> Variants() => LilVariants.All;
        /// <summary>Without the variants. Always the same list.</summary>
        public static IReadOnlyList<VariantInfo> Own => s_variants;
        /// <summary>lilToon's own shader of the same kind; null when lilToon is not installed.</summary>
        public static Shader OwnShader(string file) => Own.FirstOrDefault(v => v.id == OwnId(file))?.Load();
        /// <summary>The same, for the shaders only lilSSRT has.</summary>
        static string OwnId(string file) => Own.Any(v => v.id == file) ? file : LilShape.Of(file).File;

        // The id is the name of the shader file, which says what the shader is (LilShape).
        static readonly VariantInfo[] s_variants =
        {
            V("lts", "df12117ecd77c31469c224178886498e", "lilToon", "lilToon"),
            V("lts_o", "efa77a80ca0344749b4f19fdd5891cbe", "Hidden/lilToonOutline"),
            V("lts_cutout", "85d6126cae43b6847aff4b13f4adb8ec", "Hidden/lilToonCutout"),
            V("lts_cutout_o", "3b4aa19949601f046a20ca8bdaee929f", "Hidden/lilToonCutoutOutline"),
            V("lts_trans", "165365ab7100a044ca85fc8c33548a62", "Hidden/lilToonTransparent"),
            V("lts_trans_o", "3c79b10c7e0b2784aaa4c2f8dd17d55e", "Hidden/lilToonTransparentOutline"),
            V("lts_onetrans", "b269573b9937b8340b3e9e191a3ba5a8", "Hidden/lilToonOnePassTransparent"),
            V("lts_onetrans_o", "7171688840c632447b22ec14e2bdef7e", "Hidden/lilToonOnePassTransparentOutline"),
            V("lts_twotrans", "6a77405f7dfdc1447af58854c7f43f39", "Hidden/lilToonTwoPassTransparent"),
            V("lts_twotrans_o", "9cf054060007d784394b8b0bb703e441", "Hidden/lilToonTwoPassTransparentOutline"),
            V("lts_tess", "3eef4aee6ba0de047b0d40409ea2891c", "Hidden/lilToonTessellation"),
            V("lts_tess_o", "c6d605ee23b18fc46903f38c67db701f", "Hidden/lilToonTessellationOutline"),
            V("lts_tess_cutout", "bbfffd5515b843c41a85067191cbf687", "Hidden/lilToonTessellationCutout"),
            V("lts_tess_cutout_o", "5ba517885727277409feada18effa4a6", "Hidden/lilToonTessellationCutoutOutline"),
            V("lts_tess_trans", "afa1a194f5a2fd243bda3a17bca1b36e", "Hidden/lilToonTessellationTransparent"),
            V("lts_tess_trans_o", "9b0c2630b12933248922527d4507cfa9", "Hidden/lilToonTessellationTransparentOutline"),
            V("lts_tess_onetrans", "90f83c35b0769a748abba5d0880f36d5", "Hidden/lilToonTessellationOnePassTransparent"),
            V("lts_tess_onetrans_o", "67ed0252d63362a4ab23707a720508b7", "Hidden/lilToonTessellationOnePassTransparentOutline"),
            V("lts_tess_twotrans", "7e398ea50f9b70045b1774e05b46a39f", "Hidden/lilToonTessellationTwoPassTransparent"),
            V("lts_tess_twotrans_o", "7e61dbad981ad4f43a03722155db1c6a", "Hidden/lilToonTessellationTwoPassTransparentOutline"),
            V("lts_fur", "55706696b2bdb5d4d8541b89e17085c8", "Hidden/lilToonFur"),
            V("lts_fur_cutout", "544c75f56e9af8048b29a6ace5f52091", "Hidden/lilToonFurCutout"),
            V("lts_fur_two", "54bc8b41278802d4a81b27fe402994e2", "Hidden/lilToonFurTwoPass"),
            V("lts_furonly", "33aad051c4a3a844a8f9330addb86a97", "_lil/[Optional] lilToonFurOnlyTransparent"),
            V("lts_furonly_cutout", "7ec9f85eb7ee04943adfe19c2ba5901f", "_lil/[Optional] lilToonFurOnlyCutout"),
            V("lts_furonly_two", "f8d9dfac6dbfaaf4c9c3aaf4bd8c955f", "_lil/[Optional] lilToonFurOnlyTwoPass"),
            V("lts_ref", "dce3f3e248acc7b4daeda00daf616b4d", "Hidden/lilToonRefraction"),
            V("lts_ref_blur", "3fb94a39b2685ee4d9817dcaf6542d99", "Hidden/lilToonRefractionBlur"),
            V("lts_gem", "a8d94439709469942bc7dcc9156ba110", "Hidden/lilToonGem"),
            V("lts_overlay", "94274b8ef5d3af842b9427384cba3a8f", "_lil/[Optional] lilToonOverlay"),
            V("lts_overlay_one", "33e950d038b8dfd4f824f3985c2abfb7", "_lil/[Optional] lilToonOverlayOnePass"),
            V("lts_oo", "fba17785d6b2c594ab6c0303c834da65", "_lil/[Optional] lilToonOutlineOnly"),
            V("lts_cutout_oo", "3b3957e6c393b114bab6f835b4ed8f5d", "_lil/[Optional] lilToonOutlineOnlyCutout"),
            V("lts_trans_oo", "0c762f24b85918a49812fc5690619178", "_lil/[Optional] lilToonOutlineOnlyTransparent"),
            V("lts_fakeshadow", "00795bf598b44dc4e9bd363348e77085", "_lil/[Optional] lilToonFakeShadow"),
            V("ltsl", "381af8ba8e1740a41b9768ccfb0416c2", "Hidden/lilToonLite", "lilToon Lite"),
            V("ltsl_o", "583a88005abb81a4ebbce757b4851a0d", "Hidden/lilToonLiteOutline"),
            V("ltsl_cutout", "b957dce3d03ff5445ac989f8de643c7f", "Hidden/lilToonLiteCutout"),
            V("ltsl_cutout_o", "8cf5267d397b04846856f6d3d9561da0", "Hidden/lilToonLiteCutoutOutline"),
            V("ltsl_trans", "0e3ece1bd59542743bccadb21f68318e", "Hidden/lilToonLiteTransparent"),
            V("ltsl_trans_o", "1c12a37046f07ac4486881deaf0187ea", "Hidden/lilToonLiteTransparentOutline"),
            V("ltsl_onetrans", "34c2907eba944ed45a43970e0c11bcfd", "Hidden/lilToonLiteOnePassTransparent"),
            V("ltsl_onetrans_o", "701268c07d37f5441b25b2cb99fae4b3", "Hidden/lilToonLiteOnePassTransparentOutline"),
            V("ltsl_twotrans", "82226adb1a0b8c4418f574cfdcf523da", "Hidden/lilToonLiteTwoPassTransparent"),
            V("ltsl_twotrans_o", "62df797f407281640a224388953448cc", "Hidden/lilToonLiteTwoPassTransparentOutline"),
            V("ltsl_overlay", "d28e4b78ba8368e49a44f86c0291df58", "_lil/[Optional] lilToonLiteOverlay"),
            V("ltsl_overlay_one", "dc9ded9f9d6f16c4e92cbb8f4269ae31", "_lil/[Optional] lilToonLiteOverlayOnePass"),
            V("ltsmulti", "9294844b15dca184d914a632279b24e1", "_lil/lilToonMulti"),
            V("ltsmulti_o", "51b2dee0ab07bd84d8147601ff89e511", "Hidden/lilToonMultiOutline"),
            V("ltsmulti_ref", "d7af54cdd86902d41b8c240e06b93009", "Hidden/lilToonMultiRefraction"),
            V("ltsmulti_fur", "1e50f1bc4d1b0e34cbf16b82589f6407", "Hidden/lilToonMultiFur"),
            V("ltsmulti_gem", "69f861c14129e724096c0955f8079012", "Hidden/lilToonMultiGem")
        };

        static VariantInfo V(string id, string guid, string shader, string menu = null) => Info(id, guid, shader, menu);

        public static VariantInfo Info(string id, string guid, string shader, string menu = null)
        {
            var shape = LilShape.Of(id);
            return new VariantInfo
            {
                id = id, displayName = menu, shaderGuid = guid, shaderName = shader, canWrite = !shape.multi, isFakeShadow = shape.fakeShadow,
                compatKey = KeyOf(shape), pipelines = PipelineMask.BuiltIn | PipelineMask.Urp | PipelineMask.Hdrp,
                // One line of the target list for each variant and for Lite; lilToon itself is the row.
                group = LilShape.ContainerOf(id) + (shape.lite ? "lite" : ""), isMain = id == "lts"
            };
        }

        static string KeyOf(LilShape shape) => shape.fakeShadow ? FakeShadowKey : shape.lite ? LiteKey : Key;

        // ── Recognizing the source ──

        /// <summary>What Unity calls the shader in any .lilcontainer, the files that variants are made of.</summary>
        const long ContainerFileId = -7482078289662181024;

        public override DetectResult MatchGuid(string guid, long fileId)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            var own = Array.Find(s_variants, v => v.shaderGuid == guid);
            if (own != null) return new DetectResult { variant = own.id, compatKey = own.compatKey, evidence = "guid" };
            if (!LilVariantNames.TryFind(guid, out string container, out string file)) return null;
            // Not installed: then it counts as lilToon's own shader of that kind. Read still knows the variant, by the GUID.
            string id = container + "/" + file;
            return new DetectResult { variant = Variant(id) != null ? id : OwnId(file), compatKey = KeyOf(LilShape.Of(file)), evidence = "guid" };
        }

        /// <summary>A variant that is not in any table has lilToon's properties, and says in its name what it is.</summary>
        public override DetectResult Detect(IMaterialAccess source)
        {
            var found = MatchGuid(source.ShaderGuid, source.ShaderFileId);
            if (found != null) return found;
            string name = source.ShaderName;
            var v = name == null ? null : Array.Find(s_variants, x => x.shaderName == name);
            if (v != null) return new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "name" };
            if (!source.Has("_lilToonVersion")) return null;
            if (name != null)
            {
                if (LilVariantNames.TryParse(name, out string container, out string file) && !LilVariantNames.IsPassShader(file))
                    return new DetectResult { variant = container + "/" + file, compatKey = KeyOf(LilShape.Of(file)), evidence = "shaderName" };
                var named = LilShape.OfName(name);
                return new DetectResult { variant = named.File, compatKey = KeyOf(named), confidence = 0.9f, evidence = "shaderName" };
            }
            // Without its shader only the saved values are left, and those may be older than the last change of shader.
            var shape = new LilShape
            {
                lite = source.Has("_TriMask") && !source.Has("_UseMain2ndTex"), fakeShadow = source.Has("_FakeShadowVector") && !source.Has("_UseShadow"),
                body = source.GetFloat("_DstBlend", 0f) == (float)BlendMode.OneMinusSrcAlpha ? LilBody.Transparent : source.GetFloat("_AlphaToMask", 0f) != 0f ? LilBody.Cutout : LilBody.Opaque
            };
            // With a variant it is certain that they are lilToon's, so they can be copied as they are.
            bool variant = source.ShaderFileId == ContainerFileId;
            return new DetectResult { variant = shape.File, compatKey = variant ? KeyOf(shape) : null, confidence = variant ? 0.9f : 0.6f, evidence = "fingerprint" };
        }

        public override ShaderPropertyFlags SavedFlags(string property)
        {
            switch (property)
            {
                case "_EmissionColor": case "_Emission2ndColor":
                case "_SSAOColor": case "_LilSSRTAOSingleColor": case "_LilSSRTAOColor": case "_LilSSRTAOSecondaryColor": case "_LilSSRTAOTertiaryColor": return ShaderPropertyFlags.HDR;
                case "_Metallic": case "_Reflectance": return ShaderPropertyFlags.Gamma;
                default: return ShaderPropertyFlags.None;
            }
        }

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var shape = LilShape.Of(detected.variant).In(source);
            new LilReader(source, shape, result).Read();
            LilExtras.Read(source, detected, shape, result);
        }

        // ── The target ──

        /// <summary>The standard queue of each kind (q3 §1.1). In HDRP lilToon's own importer moves everything that blends to 3000.</summary>
        public static int StandardQueue(LilShape shape)
        {
            if (!shape.gem && !shape.refraction && !shape.fakeShadow && shape.body != LilBody.Transparent) return shape.body == LilBody.Cutout ? 2450 : 2000;
            if (shape.fur || ActivePipeline.Current == PipelineMask.Hdrp) return 3000;
            return shape.fakeShadow ? 2505 : shape.gem || shape.refraction ? 2900 : 2460;
        }

        static bool IsOwn(MaterialModel model) => model.source.familyId == FamilyId && model.source.variant != null && model.native != null;

        /// <summary>The kind of shader this needs, whatever variant it is for.</summary>
        static LilShape Wanted(MaterialModel model, WriteOptions options, out bool same)
        {
            var from = IsOwn(model) ? LilShape.Of(model.source.variant) : null;
            var wanted = options.variant != null ? LilShape.Of(options.variant) : null;
            // A variant has one entry in the menu, so choosing it does not say that a Lite material should stop being one.
            bool keepsLite = from != null && wanted != null && wanted.IsPlain && !wanted.lite && LilShape.ContainerOf(options.variant).Length > 0;
            bool lite = keepsLite ? from.lite : (wanted ?? from)?.lite ?? false;
            // Nothing changes: what is copied as it is has to stay in the same shader.
            same = from != null && !from.multi && options.KeepsRenderState && (wanted == null || wanted.IsPlain && lite == from.lite);
            return same || from != null && from.fakeShadow ? from : LilShape.For(model, lite, wanted, from);
        }

        /// <summary>The variant to go to, with its slash; "" = lilToon itself.</summary>
        static string ContainerFor(MaterialModel model, WriteOptions options)
        {
            string source = IsOwn(model) ? LilShape.ContainerOf(model.source.variant) : "", asked = options.variant != null ? LilShape.ContainerOf(options.variant) : source;
            var brand = LilVariants.Of(asked);
            // The line of a product with several kinds of shaders stands for all of them; any other of its kinds was chosen as it is.
            if (brand == null || brand.containers.Length == 1 || options.variant != null && asked.TrimEnd('/') != brand.containers[0]) return asked;
            if (LilVariants.Of(source) == brand) return source;
            return (model.native?.familyData as LilExtras)?.SsrtContainer is string other ? other + "/" : asked;
        }

        /// <summary>A shader of one kind, chosen in All Shaders (cutout, outline, fur…): that one and no other. Plain shaders stand for their line in the list, which picks the kind by the material (ui.md §5).</summary>
        static bool IsExact(WriteOptions options) => options.variant != null && !LilShape.Of(options.variant).IsPlain;

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            if (IsExact(options))
            {
                var exact = Variant(options.variant)?.Load();
                variant = exact != null ? options.variant : null;
                return exact;
            }
            string container = ContainerFor(model, options);
            var shape = Wanted(model, options, out bool same);
            var ids = new List<string>();
            if (same && container == LilShape.ContainerOf(model.source.variant)) ids.Add(model.source.variant);
            ids.Add(container + shape.File);
            if (container.Length > 0)
            {
                ids.AddRange(shape.Simpler().Select(file => container + file));
                // A variant that was chosen is never left: its closest shader. Otherwise, where nothing in it comes close, like for a gem, lilToon's own keeps more of the material than another kind of shader.
                if (options.variant != null) { ids.AddRange(shape.Within().Select(file => container + file)); ids.Add(options.variant); }
                else ids.Add(shape.File);
            }
            foreach (string id in ids)
            {
                var shader = Variant(id)?.Load();
                if (shader == null) continue;
                variant = id;
                return shader;
            }
            variant = null;
            return null;
        }

        /// <summary>Says so when it is not the shader that was asked for, or the one chosen is made for another kind of material.</summary>
        static void ReportShader(string container, LilShape wanted, string variant, WriteResult result, bool exact = false)
        {
            if (container.Length > 0 && LilShape.ContainerOf(variant).Length == 0)
                result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "variantNoShader", args = new[] { LilVariants.Of(container)?.name ?? container.TrimEnd('/') } });
            else if (wanted != null && LilShape.Of(variant).File != wanted.File) result.report.Add(new ReportEntry { grade = Grade.Approx, code = exact ? "shaderAsChosen" : "variantClosest" });
        }

        /// <summary>Before anything else is written. The source's values come on top.</summary>
        static void Begin(IMaterialAccess target, string variant, LilBrand brand, WriteOptions options, WriteResult result)
        {
            string container = LilShape.ContainerOf(variant);
            if (container.Length == 0) return;
            if (brand != null) { if (!options.Toggle(LilVariants.OwnDefaults)) LilVariants.Neutral(target, brand); return; }
            var on = LilVariants.OnByDefault(target.Material.shader, OwnShader(variant.Substring(container.Length)));
            if (on.Count > 0) result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "variantDefaultOn", args = new[] { string.Join(", ", on) } });
        }

        /// <param name="hadMaskUv">Whether the tiling of the alpha mask is still the one of FresnelAlphaEx.</param>
        static void End(WriteResult result, bool hadMaskUv, LilBrand brand, LilShape shape)
        {
            if (brand == null && !hadMaskUv) return;
            var finish = result.finish;
            result.finish = target =>
            {
                finish?.Invoke(target);
                LilExtras.FitAlphaMask(target, hadMaskUv, brand, shape, result);
                if (brand != null) LilVariants.Sync(target, brand);
            };
        }

        /// <summary>What lies on top of lilToon has no place in the model; a variant gets it from <see cref="NativeBag.familyData"/>, which is there for that.</summary>
        /// <summary>The first pass of the two for transparent ones: render state that depends on the source, or is the same for every surface.</summary>
        public override bool? KeepsInMapOnly(string property) => property == "_PreCull" || property == "_PreColorMask" || property == "_PreCutoff" ? true : (bool?)null;

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var shape = LilShape.Of(variant);
            string container = LilShape.ContainerOf(variant);
            var extras = model.native?.familyData as LilExtras;
            var brand = LilVariants.Of(container) ?? (container.Length > 0 && extras?.container == container ? extras.brand : null);
            Begin(target, variant, brand, options, result);
            LilExtras.Write(model, extras, target, container, brand, shape, options, result, () => new LilWriter(model, target, shape, options, result).Write());
            ReportShader(ContainerFor(model, options), Wanted(model, options, out _), variant, result, IsExact(options));
            End(result, false, brand, shape);
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) =>
            new LilWriter(new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") }, target, LilShape.Of(variant), new WriteOptions { allowBake = false }, new WriteResult()).Dark(dark);

        // Borrowed by Multi; lilToon removes them from every other material, where they do nothing.
        static readonly string[] s_multiKeywords =
        {
            "UNITY_UI_ALPHACLIP", "UNITY_UI_CLIP_RECT", "ETC1_EXTERNAL_ALPHA", "EFFECT_HUE_VARIATION", "_COLORADDSUBDIFF_ON", "_COLORCOLOR_ON", "_SUNDISK_NONE", "GEOM_TYPE_FROND",
            "_COLOROVERLAY_ON", "_REQUIRE_UV2", "AUTO_KEY_VALUE", "ANTI_FLICKER", "_EMISSION", "GEOM_TYPE_BRANCH", "_SUNDISK_SIMPLE", "_NORMALMAP", "EFFECT_BUMP", "SOURCE_GBUFFER",
            "_GLOSSYREFLECTIONS_OFF", "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", "_SPECULARHIGHLIGHTS_OFF", "GEOM_TYPE_MESH", "_METALLICGLOSSMAP", "GEOM_TYPE_LEAF", "_SPECGLOSSMAP",
            "_PARALLAXMAP", "PIXELSNAP_ON", "_FADING_ON", "_MAPPING_6_FRAMES_LAYOUT", "_SUNDISK_HIGH_QUALITY", "GEOM_TYPE_BRANCH_DETAIL", "_DETAIL_MULX2"
        };

        /// <summary>Between lilToon and all its variants every property of lilToon is copied as it is. What belongs to the old variant stays behind, or goes where the new one has the same.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            string key = Variant(variant)?.compatKey, container = LilShape.ContainerOf(variant);
            if (string.IsNullOrEmpty(key) || native.compatKey != key) return false;
            var extras = native.familyData as LilExtras;
            var shape = LilShape.Of(variant);
            bool moves = container != (extras?.container ?? "");
            var brand = LilVariants.Of(container) ?? (moves ? null : extras?.brand);
            if (moves) Begin(target, variant, brand, options, result);
            if (!base.WriteNative(moves && extras != null ? extras.Leave(native, container, brand) : native, target, variant, options, result)) return false;
            foreach (string keyword in s_multiKeywords) if (native.keywords.Contains(keyword)) target.SetKeyword(keyword, false);
            if (moves) extras?.Arrive(native, target, container, brand, shape, result);
            var from = extras?.file == null ? null : LilShape.Of(extras.file);
            ReportShader(options.variant != null ? LilShape.ContainerOf(options.variant) : container, from == null || from.multi ? null : from, variant, result, IsExact(options));
            End(result, extras?.brand != null && extras.brand.Owns("_AlphaMask_UVMode"), brand, shape);
            return true;
        }

        // ── What it can do (model.md §3) ──

        static readonly F[] s_exact =
        {
            F.MainUvTiling, F.MainUvMotion, F.TexOwnTiling, F.TexUvSet, F.SurfaceCutout, F.SurfaceTransparent, F.SurfaceAdditive, F.SurfaceMultiply, F.SurfaceCull, F.SurfaceFlipBackNormal,
            F.SurfaceStencil, F.SurfaceQueue, F.BaseMap, F.BaseColor, F.BaseAdjust, F.AlphaMask, F.Layers, F.LayerBlend, F.LayerUnlit, F.LayerDecal, F.LayerFlipbook, F.NormalMap, F.NormalSecond,
            F.DetailAlbedo, F.PbrMetallic, F.PbrSmoothness, F.PbrReflectance, F.PbrFadeSplit, F.PbrCubemap, F.LightingUnlit, F.LightingMinMax, F.LightingMonochrome, F.LightingDirection,
            F.LightingReceiveShadow, F.ShadeStep1, F.ShadeStep2, F.ShadeStep3, F.ShadeColorAlbedo, F.ShadeColorMap, F.ShadeStrengthMask, F.ShadeBorderTint, F.ShadeBorderMap, F.ShadeSdf, F.ToonSpec,
            F.Matcap, F.MatcapBlend, F.MatcapAfter, F.MatcapUnlit, F.MatcapMask, F.MatcapCustomNormal, F.Rim, F.RimEdge, F.RimUnlit, F.RimMask, F.RimDirection, F.RimShade, F.Backlight,
            F.Emission, F.EmissionMask, F.EmissionOwnUv, F.EmissionBlink, F.Outline, F.OutlineMask, F.OutlineMap, F.OutlineUnlit, F.OutlineVertexColor, F.OutlineDepthOffset,
            F.Glitter, F.DistanceFade, F.Refraction, F.Gem, F.Fur, F.Udim, F.VrcFallback
        };

        static readonly F[] s_approx =
        {
            F.SurfaceDither, F.SurfaceBackFace, F.AlphaFresnel, F.Height, F.Occlusion, F.PbrHighlight, F.PbrEnvironment, F.PbrAnisotropy, F.BlinnPhong, F.LightingFlat, F.LightingLambert,
            F.ShadeRamp, F.HairSpec, F.MatcapBefore, F.OutlineAlbedoTint, F.OutlineScreen, F.Dissolve, F.DepthRim
        };

        static readonly F[] s_bake = { F.SurfacePremultipliedTexture, F.PbrSpecularWorkflow };

        static readonly F[] s_lite =
        {
            F.MainUvTiling, F.MainUvMotion, F.TexOwnTiling, F.TexUvSet, F.SurfaceCutout, F.SurfaceTransparent, F.SurfaceAdditive, F.SurfaceMultiply, F.SurfaceCull, F.SurfaceFlipBackNormal,
            F.SurfaceStencil, F.SurfaceQueue, F.BaseMap, F.BaseColor, F.LightingUnlit, F.LightingMinMax, F.LightingMonochrome, F.LightingDirection, F.ShadeStep1, F.ShadeStep2, F.ShadeColorMap,
            F.ShadeBorderTint, F.Matcap, F.MatcapBefore, F.MatcapMask, F.Rim, F.RimEdge, F.RimMask, F.Emission, F.EmissionMask, F.EmissionOwnUv, F.EmissionBlink,
            F.Outline, F.OutlineMask, F.OutlineMap, F.OutlineUnlit, F.OutlineVertexColor, F.OutlineDepthOffset, F.VrcFallback
        };

        static readonly F[] s_liteApprox = { F.LightingFlat, F.LightingLambert, F.ShadeRamp, F.ShadeStep3, F.MatcapAfter, F.OutlineAlbedoTint, F.OutlineScreen, F.DepthRim };
        static readonly F[] s_liteBake = { F.BaseAdjust, F.AlphaMask, F.Layers, F.LayerBlend, F.LayerDecal, F.DetailAlbedo, F.Occlusion, F.SurfacePremultipliedTexture, F.ShadeColorAlbedo };
        static readonly F[] s_outline = { F.Outline, F.OutlineMask, F.OutlineMap, F.OutlineUnlit, F.OutlineVertexColor, F.OutlineDepthOffset, F.OutlineAlbedoTint, F.OutlineScreen };

        static readonly F[] s_notOnGems =
        {
            F.SurfaceCutout, F.SurfaceTransparent, F.SurfacePremultipliedTexture, F.AlphaMask, F.AlphaFresnel, F.Layers, F.LayerBlend, F.LayerUnlit, F.LayerDecal, F.LayerFlipbook, F.DetailAlbedo,
            F.Height, F.Occlusion, F.PbrMetallic, F.PbrSpecularWorkflow, F.PbrHighlight, F.PbrFadeSplit, F.BlinnPhong, F.ToonSpec, F.HairSpec, F.ShadeStep1, F.ShadeStep2, F.ShadeStep3,
            F.ShadeColorAlbedo, F.ShadeColorMap, F.ShadeStrengthMask, F.ShadeBorderTint, F.ShadeBorderMap, F.ShadeRamp, F.ShadeSdf, F.RimShade, F.Backlight, F.Dissolve, F.DistanceFade,
            F.SurfaceBackFace, F.SurfaceDither
        };

        public override TargetCaps Caps(string variant)
        {
            var shape = LilShape.Of(variant ?? "lts");
            var caps = new TargetCaps();
            void Add(WriteCap cap, params F[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            if (shape.fakeShadow) { Add(WriteCap.Exact, F.BaseColor, F.BaseMap, F.SurfaceMultiply, F.SurfaceCull, F.SurfaceStencil, F.SurfaceQueue); return caps; }
            Add(WriteCap.Exact, shape.lite ? s_lite : s_exact);
            Add(WriteCap.Approx, shape.lite ? s_liteApprox : s_approx);
            Add(WriteCap.Bake, shape.lite ? s_liteBake : s_bake);
            caps.layers = shape.lite ? 0 : 2; caps.matcaps = shape.lite ? 1 : 2; caps.rims = 1; caps.emissions = shape.lite ? 1 : 2; caps.shadeSteps = shape.lite ? 2 : 3;
            if (LilVariants.Of(LilShape.ContainerOf(variant)) is LilBrand brand && brand.Owns("_AlphaFresnel") && LilExtras.HasFresnelCode(shape)) Add(WriteCap.Exact, F.AlphaFresnel);
            if (!shape.HasOutlineStates) foreach (var f in s_outline) caps.fields.Remove(f);
            if (shape.gem) { foreach (var f in s_notOnGems) caps.fields.Remove(f); caps.layers = caps.shadeSteps = 0; }
            return caps;
        }
    }

    internal enum LilBody { Opaque, Cutout, Transparent }

    /// <summary>What the file name of a lilToon shader says about it. Reader and writer go by this alone, so a shader made with lilToon only needs an id like "name/lts_cutout_o".</summary>
    internal sealed class LilShape
    {
        public LilBody body;
        public bool outline, lite, multi, fakeShadow, refraction, blur, gem, fur;
        // What the model has no field for, or that only some users want:
        public bool tess, onePass, twoPass, overlay, outlineOnly, furOnly;

        /// <summary>Nothing beyond normal or Lite was asked for.</summary>
        public bool IsPlain => body == LilBody.Opaque && !outline && !fakeShadow && !refraction && !gem && !fur && !tess && !onePass && !twoPass && !overlay && !outlineOnly;
        /// <summary>False for the shaders that can't draw an outline; they do not declare its render states.</summary>
        public bool HasOutlineStates => !refraction && !gem && !fur && !fakeShadow;

        /// <summary>The part in front of the file name.</summary>
        public static string ContainerOf(string id) => id == null ? "" : id.Substring(0, id.LastIndexOf('/') + 1);

        public static LilShape Of(string id)
        {
            var words = id.Substring(id.LastIndexOf('/') + 1).Split('_');
            bool Is(string word) => Array.IndexOf(words, word, 1) >= 0;
            var s = new LilShape
            {
                lite = words[0] == "ltsl", multi = words[0] == "ltsmulti", fakeShadow = Is("fakeshadow"), refraction = Is("ref"), blur = Is("blur"), gem = Is("gem"),
                furOnly = Is("furonly"), tess = Is("tess"), overlay = Is("overlay"), onePass = Is("onetrans") || Is("one"), twoPass = Is("twotrans") || Is("two"), outlineOnly = Is("oo")
            };
            s.fur = s.furOnly || Is("fur");
            s.outline = s.outlineOnly || Is("o");
            s.body = Is("cutout") ? LilBody.Cutout : s.fur || s.refraction || s.overlay || Is("trans") || s.onePass || s.twoPass ? LilBody.Transparent : LilBody.Opaque;
            return s;
        }

        /// <summary>From the display name, the way lilToon's own inspector tells its shaders apart.</summary>
        public static LilShape OfName(string name)
        {
            string last = name.Substring(name.LastIndexOf('/') + 1);
            bool Has(string word) => last.Contains(word);
            var s = new LilShape
            {
                lite = Has("Lite") || name.Contains("/Lite/"), fakeShadow = Has("FakeShadow"), refraction = Has("Refraction"), blur = Has("Blur"), gem = Has("Gem"), fur = Has("Fur"),
                furOnly = Has("FurOnly"), tess = Has("Tessellation") || name.Contains("/Tessellation/"), overlay = Has("Overlay"), onePass = Has("OnePass"), twoPass = Has("TwoPass"),
                outline = Has("Outline"), outlineOnly = Has("OutlineOnly")
            };
            s.body = Has("Cutout") ? LilBody.Cutout : s.fur || s.refraction || s.overlay || Has("Transparent") ? LilBody.Transparent : LilBody.Opaque;
            return s;
        }

        /// <summary>In Multi the material says what it is.</summary>
        public LilShape In(IMaterialAccess source)
        {
            if (!multi) return this;
            int mode = source.GetInt("_TransparentMode", 0);
            var s = (LilShape)MemberwiseClone();
            s.refraction |= mode == 3; s.fur |= mode == 4 || mode == 5; s.gem |= mode == 6;
            s.body = mode == 1 || mode == 5 ? LilBody.Cutout : s.fur || s.refraction || mode == 2 ? LilBody.Transparent : LilBody.Opaque;
            s.overlay = source.GetInt("_AsOverlay", 0) != 0;
            return s;
        }

        /// <summary>The shader that can show this model. wanted and source add what the model does not tell; both can be null.</summary>
        public static LilShape For(MaterialModel m, bool lite = false, LilShape wanted = null, LilShape source = null)
        {
            var surface = m.surface;
            bool blends = surface.mode != SurfaceMode.Opaque && surface.mode != SurfaceMode.Cutout;
            var s = new LilShape
            {
                lite = lite, gem = !lite && m.gem != null, fur = !lite && m.fur != null && m.gem == null,
                body = blends ? LilBody.Transparent : surface.mode == SurfaceMode.Cutout || surface.cutoff != null ? LilBody.Cutout : LilBody.Opaque
            };
            s.refraction = !lite && m.refraction != null && !s.gem && !s.fur;
            s.blur = s.refraction && m.refraction.blur > 0f;
            if (s.gem) { s.body = LilBody.Opaque; return s; }
            if (s.refraction) { s.body = LilBody.Transparent; return s; }
            bool Asked(Func<LilShape, bool> what) => wanted != null && what(wanted) || source != null && what(source);
            if (s.fur)
            {
                // There is no opaque fur.
                if (s.body == LilBody.Opaque) s.body = LilBody.Transparent;
                s.furOnly = Asked(x => x.furOnly);
                s.twoPass = s.body == LilBody.Transparent && surface.depthPrepass;
                return s;
            }
            s.outline = m.outline != null;
            s.twoPass = s.body == LilBody.Transparent && surface.depthPrepass;
            s.onePass = s.body == LilBody.Transparent && !s.twoPass && Asked(x => x.onePass);
            s.overlay = s.body == LilBody.Transparent && !s.outline && !s.twoPass && Asked(x => x.overlay);
            s.outlineOnly = !lite && s.outline && !s.twoPass && Asked(x => x.outlineOnly);
            s.tess = !lite && !s.overlay && !s.outlineOnly && Asked(x => x.tess);
            return s;
        }

        /// <summary>Files of shaders that show nearly the same, the closest first.</summary>
        public IEnumerable<string> Simpler()
        {
            var s = (LilShape)MemberwiseClone();
            if (s.tess) { s.tess = false; yield return s.File; }
            if (s.onePass || s.twoPass) { s.onePass = s.twoPass = false; yield return s.File; }
            if (s.overlay) { s.overlay = false; yield return s.File; }
            if (s.blur) { s.blur = false; yield return s.File; }
        }

        /// <summary>After <see cref="Simpler"/>, for a variant that must not be left: without what only lilToon's own shaders have (fur, gem, refraction), then without the outline, then not Lite.</summary>
        public IEnumerable<string> Within()
        {
            var s = new LilShape { lite = lite, body = body, outline = outline && HasOutlineStates };
            yield return s.File;
            if (s.outline) { s.outline = false; yield return s.File; }
            if (s.body != LilBody.Opaque) { s.body = LilBody.Opaque; yield return s.File; }
            if (s.lite) { s.lite = false; yield return s.File; }
        }

        public string File
        {
            get
            {
                string head = lite ? "ltsl" : "lts", cutout = body == LilBody.Cutout ? "_cutout" : "";
                if (fakeShadow) return "lts_fakeshadow";
                if (gem) return "lts_gem";
                if (refraction) return blur ? "lts_ref_blur" : "lts_ref";
                if (fur) return (furOnly ? "lts_furonly" : "lts_fur") + (twoPass ? "_two" : cutout);
                if (overlay) return head + (onePass ? "_overlay_one" : "_overlay");
                if (outlineOnly) return head + (body == LilBody.Transparent ? "_trans" : cutout) + "_oo";
                return head + (tess ? "_tess" : "") + (body != LilBody.Transparent ? cutout : twoPass ? "_twotrans" : onePass ? "_onetrans" : "_trans") + (outline ? "_o" : "");
            }
        }
    }
}
