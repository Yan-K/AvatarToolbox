using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What a material has on top of lilToon, and its way into another variant (q4 §4). It is kept in <see cref="NativeBag.familyData"/>: nobody but lilToon's family looks at it.
    /// Effects drawn from the depth or from a light of the scene only go to a variant that has the same kind of effect; for every other shader they are lost.</summary>
    internal sealed class LilExtras
    {
        /// <summary>An effect that is on.</summary>
        sealed class Feature
        {
            public string id, property;                            // the property that switches it
            public F field;                                        // the place the model has for it; None = only the id says what it is
            public FeatureNote note;                               // in the model's list of what it can't take; null = the model has it
        }

        enum AoMethod { Screen, Ray, Gtao, Patch, Soft }

        /// <summary>Ambient occlusion from the depth of the screen, as far as the variants mean the same by it. How far it reaches is measured differently in each, so that is not in here.</summary>
        sealed class ScreenAo
        {
            public AoMethod method;
            public float strength = 1f, density = 1f, contrast;    // contrast 0 = unchanged
            public int quality = 1;                                // 0–3
            public ColorValue color;                               // multiplied, or taken off with subtract; linear
            public bool subtract, invertMask;
            public Texture mask;                                   // R, on the main UV
            public float maskStrength = 1f, fadeStart, fadeEnd;    // meters; end ≤ start = it does not fade
        }

        delegate float Number(string property, float usual);
        delegate void Keep(F field, string member, string property, int index = -1, string code = null);

        public LilBrand brand;                                     // null = lilToon itself, or a variant nobody knows
        public string container = "", file;                        // container with its slash; "" = lilToon itself
        readonly List<Feature> _features = new List<Feature>();
        readonly List<NativeProp> _own = new List<NativeProp>();   // the values of what lilToon does not have
        ScreenAo _ao;
        // What of the model comes from the variant's own properties:
        readonly List<LayerBlock> _layers = new List<LayerBlock>(), _adjusted = new List<LayerBlock>();
        NormalLayer _thirdNormal;

        bool Has(string property) => brand != null && brand.Owns(property);
        /// <summary>Of the variant alone: a brand's by its names; of a variant nobody knows, what lilToon's own shader does not have.</summary>
        bool Mine(string property) => brand != null ? brand.Owns(property) : _own.Any(p => p.name == property);
        /// <summary>Whether the new shader has this property of ours as well.</summary>
        bool Stays(string property, string toContainer, LilBrand to) => toContainer == container || to != null && to.Owns(property);

        // ── Reading ──

        /// <summary>After lilToon's own reader.</summary>
        public static void Read(IMaterialAccess s, DetectResult detected, LilShape shape, ReadResult result)
        {
            var m = result.model;
            var x = new LilExtras { container = LilShape.ContainerOf(detected.variant) };
            x.file = detected.variant.Substring(x.container.Length);
            if (m.native != null) m.native.familyData = x;
            // Not installed, but its GUID says what it was.
            if (x.container.Length == 0 && LilVariantNames.TryFind(s.ShaderGuid, out string container, out _)) x.container = container + "/";
            bool custom = detected.evidence == "shaderName";
            x.brand = LilVariants.Of(x.container) ?? (custom || detected.evidence == "fingerprint" ? Guess(s) : null);
            if (x.brand == null)
            {
                if (custom && s.ShaderName != null) x.ReadUnknown(s, m);
                return;
            }
            if (m.native != null) x._own.AddRange(m.native.props.Where(p => x.brand.Owns(p.name)));
            x.ReadKnown(s, shape, result);
            if (x.Has("_IsOn")) x.UndoPcss(s, m);
        }

        static readonly (string container, string property)[] s_marks =
        {
            (LilVariantNames.Ssao, "_SSAOStrength"), (LilVariantNames.Ssrt, "_LilSSRTAO"), (LilVariantNames.Pcss, "PCF_Samples"), (LilVariantNames.Mcr, "_MCR_Active"), (LilVariantNames.FresnelAlphaEx, "_UseMain4thTex"),
            (LilVariantNames.Ntc, "_UseVrcNtc")
        };

        /// <summary>By its properties, if they are those of one brand only.</summary>
        static LilBrand Guess(IMaterialAccess s)
        {
            var found = s_marks.Where(k => s.Has(k.property)).ToList();
            return found.Count != 1 ? null : LilVariants.Of(s.Has("_lilMCRPCSS_Enable") ? LilVariantNames.McrPcss : found[0].container);
        }

        /// <summary>One line for all of it: what its properties mean is not known.</summary>
        void ReadUnknown(IMaterialAccess s, MaterialModel m)
        {
            var added = new HashSet<string>(LilVariants.Added(s.Material.shader, LilToonFamily.OwnShader(file)));
            if (m.native != null) _own.AddRange(m.native.props.Where(p => added.Contains(p.name)));
            var changed = added.Where(p => !s.IsDefault(p)).ToList();
            if (changed.Count > 0) Lose(m, true, "variantOwn", string.Join(", ", changed));
        }

        void Lose(MaterialModel m, bool on, string id, string property)
        {
            if (!on) return;
            var note = new FeatureNote { id = id, property = property };
            _features.Add(new Feature { id = id, property = property, note = note });
            m.extra.unsupported.Add(note);
        }

        void ReadKnown(IMaterialAccess s, LilShape shape, ReadResult result)
        {
            var m = result.model;
            float Value(string property, float usual) => s.GetFloat(property, usual);
            bool On(string property, float usual = 0f) => Value(property, usual) != 0f;
            void Keeps(F field, string member, string property, int index, string code)
            {
                _features.Add(new Feature { property = property, field = field });
                result.report.Add(new ReportEntry { field = field, member = member, property = property, index = index, grade = code == null ? Grade.Exact : Grade.Approx, code = code });
            }

            // Fur declares it, but does not use it.
            if (Has("_SSAO") && On("_SSAO") && !shape.fur && Value("_SSAOStrength", 1f) > 0f) { ReadSsao(s); Lose(m, true, "screenAo", "_SSAO"); }
            if (Has("_LilSSRTAO"))
            {
                if (On("_LilSSRTAO") && Value("_LilSSRTAOStrength", 1f) > 0f) { ReadSsrt(s); Lose(m, true, "screenAo", "_LilSSRTAO"); }
                Lose(m, On("_FakeBounceLight"), "bounceLight", "_FakeBounceLight");
            }
            if (Has("_IsOn")) Lose(m, On("_IsOn", 1f) || On("_PCSSWorldLight"), "softShadow", "_IsOn");
            Lose(m, Has("_lilMCRPCSS_Enable") && On("_lilMCRPCSS_Enable"), "softShadow", "_lilMCRPCSS_Enable");
            Lose(m, Has("_UseVrcNtc") && On("_UseVrcNtc", 1f), "packedTextures", "_UseVrcNtc");
            if (Has("_MCR_Active")) ReadMcr(s, shape, m, Value, Keeps);
            if (Has("_AlphaFresnel")) ReadFresnelAlphaEx(s, shape, m, Value, Keeps);
        }

        void ReadMcr(IMaterialAccess s, LilShape shape, MaterialModel m, Number value, Keep keep)
        {
            // Its adjustments of the 2nd and 3rd main color.
            int index = 0;
            foreach (string which in new[] { "2nd", "3rd" })
            {
                if (shape.lite || shape.gem || value("_UseMain" + which + "Tex", 0f) == 0f || index >= m.layers.Count) continue;
                string property = "_MCR_Main" + which + "TexHSVG";
                var v = s.GetVector(property, new Vector4(0f, 1f, 1f, 1f));
                var adjust = new AdjustBlock();
                void Op(ColorOpKind kind, float amount, float nothing) { if (amount != nothing) adjust.ops.Add(new ColorOp { kind = kind, amount = amount }); }
                Op(ColorOpKind.Gamma, v.w, 1f); Op(ColorOpKind.HueHsv, v.x * 360f, 0f); Op(ColorOpKind.SaturationHsv, v.y, 1f); Op(ColorOpKind.Brightness, v.z, 1f);
                if (adjust.ops.Count > 0)
                {
                    m.layers[index].adjust = adjust;
                    _adjusted.Add(m.layers[index]);
                    keep(F.Layers, nameof(LayerBlock.adjust), property, index);
                }
                index++;
            }
            bool On(string property, float usual) => value(property, usual) != 0f;
            if (!On("_MCR_Active", 1f)) return;

            if (On("_MCR_OccEnable", 1f) && value("_MCR_OccAmount", 1f) > 0f) { ReadMcrAo(s); Lose(m, true, "screenAo", "_MCR_OccEnable"); }
            Lose(m, On("_MCR_ShadowEnable", 1f) && value("_MCR_ShadowIntensity", 0.5f) > 0f, "contactShadow", "_MCR_ShadowEnable");
            Lose(m, On("_MCR_UzuEnable", 1f), "nearCamera", "_MCR_UzuEnable");
            Lose(m, On("_MCR_SkinEnable", 0f), "skinDetail", "_MCR_SkinEnable");
            Lose(m, On("_MCR_IndentEnable", 0f), "touchDents", "_MCR_IndentEnable");
            Lose(m, value("_MCR_FinishGT7", 0f) > 0f, "toneMapping", "_MCR_FinishGT7");
            bool adjusts = new[] { ("_MCR_AdjBrightness", 1f), ("_MCR_AdjFixedBrightness", 0f), ("_MCR_AdjLightColorInfluence", 1f), ("_MCR_AdjTemperature", 0f), ("_MCR_AdjSaturation", 1f), ("_MCR_AdjLightStrength", 0f) }
                .Any(p => value(p.Item1, p.Item2) != p.Item2);
            Lose(m, adjusts && On("_MCR_AdjActive", 1f), "lightAdjust", "_MCR_AdjActive");
            if (!On("_MCR_DepthRimEnable", 0f)) return;
            // Its width is in pixels, so it stays open here.
            var color = s.GetColor("_MCR_DepthRimColor", ColorValue.White, out float alpha);
            m.extra.depthRim = new DepthRimBlock { color = color, strength = alpha * value("_MCR_DepthRimIntensity", 0.85f) };
            keep(F.DepthRim, null, "_MCR_DepthRimEnable");
        }

        // ── FresnelAlphaEx: the only variant whose additions are all in the material ──

        /// <summary>Its layers and the fading by view angle are part of the alpha mask's code, which opaque shaders, Lite, fur and gems don't have.</summary>
        public static bool HasFresnelCode(LilShape shape) => shape.body != LilBody.Opaque && !shape.lite && !shape.fur && !shape.gem;
        static readonly string[] s_extraLayers = { "4th", "5th", "6th" };

        void ReadFresnelAlphaEx(IMaterialAccess s, LilShape shape, MaterialModel m, Number value, Keep keep)
        {
            if (!shape.lite && value("_UseBump3rdMap", 0f) != 0f && s.GetTexture("_Bump3rdMap", TexRole.Normal, UvBase.Raw) is TexInput bump && bump.texture != null)
            {
                bump.uv = (UvSource)Mathf.Clamp(s.GetInt("_Bump3rdMap_UVMode", 0), 0, 3);
                m.normal ??= new NormalBlock();
                if (m.normal.second == null)
                {
                    m.normal.second = _thirdNormal = new NormalLayer { map = bump, scale = value("_Bump3rdScale", 1f) };
                    keep(F.NormalSecond, null, "_UseBump3rdMap");
                }
                else Lose(m, true, "thirdNormal", "_UseBump3rdMap");
            }
            if (!HasFresnelCode(shape)) return;

            // lilToon's own mask follows the main texture, this one has a UV set of its own.
            if (m.alpha?.mask?.tex is TexInput mask) { mask.uvBase = UvBase.Raw; mask.uv = (UvSource)Mathf.Clamp(s.GetInt("_AlphaMask_UVMode", 0), 0, 3); }
            bool invert = value("_AlphaFresnelInvert", 0f) != 0f;
            if (value("_AlphaFresnel", 0f) != 0f && (value("_AlphaFresnelAlpha", 0f) != 0f || invert))
            {
                m.alpha ??= new AlphaBlock();
                m.alpha.fresnel = new FresnelAlphaBlock { strength = value("_AlphaFresnelAlpha", 0f), sharpness = value("_AlphaFresnelSharpness", 0.5f), width = value("_AlphaFresnelWidth", 0.5f), invert = invert };
                keep(F.AlphaFresnel, null, "_AlphaFresnel");
                foreach (string p in new[] { "_AlphaFresnelBlendMask1", "_AlphaFresnelBlendMask2" }) Lose(m, s.GetTexture(p, TexRole.Data, UvBase.Raw) != null && !_features.Any(f => f.id == "fresnelMask"), "fresnelMask", p);
            }
            foreach (string which in s_extraLayers) if (value("_UseMain" + which + "Tex", 0f) != 0f) ReadLayer(s, which, m, value, keep);
        }

        /// <summary>Like lilToon's 2nd and 3rd main color, but how much is seen is squared, unless the layer changes alpha.</summary>
        void ReadLayer(IMaterialAccess s, string which, MaterialModel m, Number value, Keep keep)
        {
            string n = "_Main" + which, t = n + "Tex";
            bool On(string property) => value(property, 0f) != 0f;
            int i = m.layers.Count, alpha = s.GetInt(t + "AlphaMode", 0);
            var layer = new LayerBlock { blend = (BlendKind)s.GetInt(t + "BlendMode", 0), map = s.GetTexture(t, TexRole.Color, UvBase.Raw) };
            layer.color = s.GetColor("_Color" + which, ColorValue.White, out layer.strength);
            if (alpha > 0) layer.alphaCombine = (AlphaCombine)(alpha - 1); else layer.strength *= layer.strength;
            if (layer.map != null)
            {
                int uv = s.GetInt(t + "_UVMode", 0);
                layer.map.uv = uv == 4 ? UvSource.MatCap : (UvSource)Mathf.Clamp(uv, 0, 3);
                var motion = s.GetVector(t + "_ScrollRotate", Vector4.zero);
                var x = layer.map.transform;
                x.order = UvOrder.RotateThenTile; x.rotation = value(t + "Angle", 0f) * Mathf.Rad2Deg; x.scroll = new Vector2(motion.x, motion.y); x.rotationSpeed = motion.w * Mathf.Rad2Deg;
            }
            int maskUv = s.GetInt(n + "BlendMask_UVMode", 0);
            if (s.GetTexture(n + "BlendMask", TexRole.Data, maskUv == 0 ? UvBase.Main : UvBase.Raw, false) is TexInput mask)
            {
                if (maskUv > 0) mask.uv = maskUv == 5 ? UvSource.MatCap : (UvSource)(maskUv - 1);
                layer.mask = ScalarInput.From(mask, 0);
            }
            int hides = s.GetInt(t + "_Cull", 0);
            layer.faces = hides == 1 ? FaceSide.Back : hides == 2 ? FaceSide.Front : FaceSide.Both;
            layer.clipToRect = On(t + "IsDecal");
            if (layer.clipToRect) layer.side = On(t + "IsLeftOnly") ? LayerSide.LeftOnly : On(t + "IsRightOnly") ? LayerSide.RightOnly : LayerSide.Both;
            layer.mirror = (On(t + "ShouldCopy") ? LayerMirror.Copy : 0) | (On(t + "ShouldFlipCopy") ? LayerMirror.FlipCopy : 0) | (On(t + "ShouldFlipMirror") ? LayerMirror.FlipMirrored : 0);
            var grid = s.GetVector(t + "DecalAnimation", new Vector4(1f, 1f, 1f, 30f)); var part = s.GetVector(t + "DecalSubParam", new Vector4(1f, 1f, 0f, 1f));
            if (grid.x != 1f || grid.y != 1f || grid.z != 1f || part.x != 1f || part.y != 1f)
                layer.flipbook = new FlipbookBlock { columns = Mathf.RoundToInt(grid.x), rows = Mathf.RoundToInt(grid.y), frames = Mathf.RoundToInt(grid.z), fps = grid.w, frameScale = part };
            m.layers.Add(layer);
            _layers.Add(layer);
            keep(F.Layers, null, "_UseMain" + which + "Tex", i, alpha == 0 && (layer.map != null || layer.mask != null) ? "layerSoft" : null);
            Lose(m, On(t + "IsMSDF"), "msdf", t + "IsMSDF");
            Lose(m, s.GetVector(n + "DistanceFade", Vector4.zero).z != 0f, "layerDistanceFade", n + "DistanceFade");
        }

        // ── PCSS4lilToon also changes properties of lilToon ──

        // What it writes, and what lilToon starts with.
        static readonly (string property, float pcss, float lilToon)[] s_pcssLight = { ("_AlphaBoostFA", 1f, 10f), ("_BlendOpFA", 0f, 4f) };
        static readonly (string property, float pcss, float lilToon)[] s_pcssStencil = { ("_StencilRef", 125f, 0f), ("_StencilPass", 2f, 0f), ("_StencilComp", 8f, 8f) };

        /// <summary>What to put back. Only what is exactly as PCSS4lilToon writes it; anything else is the user's.</summary>
        static Dictionary<string, float> PcssStates(Func<string, float> value)
        {
            var back = s_pcssLight.Where(p => value(p.property) == p.pcss).ToList();
            if (s_pcssStencil.All(p => value(p.property) == p.pcss)) back.AddRange(s_pcssStencil);
            return back.ToDictionary(p => p.property, p => p.lilToon);
        }

        /// <summary>The same in the model, so that no other shader gets them either.</summary>
        void UndoPcss(IMaterialAccess s, MaterialModel m)
        {
            var back = PcssStates(p => s.GetFloat(p, float.NaN));
            if (m.native != null) _own.AddRange(m.native.props.Where(p => back.ContainsKey(p.name)));
            void Forget(string id, string property) => m.extra.unsupported.RemoveAll(n => n.id == id && n.property == property);
            if (back.ContainsKey("_BlendOpFA")) { m.lighting.additiveMax = true; Forget("twoPassPre", "_PreBlendOpFA"); }
            if (back.ContainsKey("_AlphaBoostFA")) Forget("additionalLights", "_AlphaBoostFA");
            if (!back.ContainsKey("_StencilRef")) return;
            m.surface.stencil = null;
            Forget("twoPassPre", "_PreStencilRef");
        }

        // ── Copied as it is: leaving one container, arriving in another ──

        /// <summary>The original properties without what belongs to the old variant. Nothing of that is reported here: <see cref="Arrive"/> says what is lost.</summary>
        public NativeBag Leave(NativeBag bag, string toContainer, LilBrand to)
        {
            // lilMCR and lilMCR PCSS have the same keywords and passes.
            bool kin = brand?.keywords != null && brand.keywords == to?.keywords;
            var values = bag.props.Where(p => p.type == NativeType.Float || p.type == NativeType.Integer).GroupBy(p => p.name).ToDictionary(g => g.Key, g => g.First().value.x);
            var back = Has("_IsOn") ? PcssStates(p => values.TryGetValue(p, out float v) ? v : float.NaN) : new Dictionary<string, float>();
            var left = new NativeBag { compatKey = bag.compatKey, renderQueue = bag.renderQueue, familyData = this };
            foreach (var p in bag.props)
            {
                if (Mine(p.name) && !Stays(p.name, toContainer, to)) continue;
                if (!back.TryGetValue(p.name, out float usual)) { left.props.Add(p); continue; }
                var plain = Copy(p, p.name);
                plain.value = new Vector4(usual, 0f, 0f, 0f); plain.isDefault = true;
                left.props.Add(plain);
            }
            // lilToon itself has none: its inspector takes every keyword off a material. The pass "Always" is only there in variants.
            if (kin) left.keywords.AddRange(bag.keywords);
            left.disabledPasses.AddRange(bag.disabledPasses.Where(p => kin || p != "Always"));
            foreach (var tag in bag.overrideTags)
                if (kin || brand?.tags == null || !tag.Key.StartsWith(brand.tags, StringComparison.Ordinal)) left.overrideTags[tag.Key] = tag.Value;
            return left;
        }

        static NativeProp Copy(NativeProp p, string name) => new NativeProp
        {
            name = name, type = p.type, hdr = p.hdr, gamma = p.gamma, value = p.value, texture = p.texture, textureGuid = p.textureGuid, tiling = p.tiling, offset = p.offset, isDefault = p.isDefault
        };

        /// <summary>After lilToon's own values were copied: puts over what the new variant has under another name, and reports the rest.</summary>
        public void Arrive(NativeBag bag, IMaterialAccess target, string toContainer, LilBrand to, LilShape shape, WriteResult result)
        {
            foreach (var f in _features)
            {
                // What only a variant nobody knows has goes nowhere else; it is one line, as through the model (detection.md §1.4).
                if (f.id != "variantOwn" && (Stays(f.property, toContainer, to) || MoveAo(f, target, to, result))) continue;
                if (f.field == F.Layers && f.property.StartsWith("_UseMain", StringComparison.Ordinal) && MoveLayer(bag, f.property.Substring(8, 3), target, result)) continue;
                if (f.field == F.NormalSecond && MoveNormal(bag, target)) continue;
                result.report.Add(f.field == F.None ? new ReportEntry { grade = Grade.Dropped, property = f.property, code = "unsupported", args = new[] { f.id } }
                    : new ReportEntry { grade = Grade.Dropped, field = f.field, property = f.property, code = "notInTarget" });
            }
            MoveMasks(target, to);

            if (!Has("_AlphaMask_UVMode") || Stays("_AlphaMask_UVMode", toContainer, to) || !HasFresnelCode(shape) || !Masks(target)) return;
            if ((bag.props.FirstOrDefault(p => p.name == "_AlphaMask_UVMode")?.value.x ?? 0f) == 0f) return;
            target.SetFloat("_AlphaMaskMode", 0f);
            result.report.Add(new ReportEntry { grade = Grade.Dropped, field = F.AlphaMask, property = "_AlphaMask", code = "uvSet" });
        }

        static bool Masks(IMaterialAccess target) => target.Has("_AlphaMask") && target.GetFloat("_AlphaMaskMode", 0f) != 0f && target.GetTexture("_AlphaMask", TexRole.Data, UvBase.Raw) != null;

        bool MoveAo(Feature f, IMaterialAccess target, LilBrand to, WriteResult result)
        {
            if (f.id != "screenAo" || _ao == null || to == null) return false;
            if (to.Owns("_SSAO")) WriteSsao(target);
            else if (to.Owns("_LilSSRTAO")) WriteSsrt(target);
            else if (to.Owns("_MCR_OccEnable")) WriteMcrAo(target);
            else return false;
            result.report.Add(new ReportEntry { grade = Grade.Approx, code = "screenAoMoved" });
            return true;
        }

        /// <summary>Into a free layer of lilToon, so far as it stays above the others.</summary>
        static bool MoveLayer(NativeBag bag, string which, IMaterialAccess target, WriteResult result)
        {
            bool Free(string layer) => target.Has("_UseMain" + layer + "Tex") && target.GetFloat("_UseMain" + layer + "Tex", 0f) == 0f;
            string to = !Free("3rd") ? null : Free("2nd") ? "2nd" : "3rd";
            if (to == null) return false;
            // What was left behind in there would come back with it.
            if (target.Has("_Main" + to + "DissolveParams")) target.SetVector("_Main" + to + "DissolveParams", new Vector4(0f, 0f, 0.5f, 0.1f));
            if (target.Has("_Main" + to + "EnableLighting")) target.SetFloat("_Main" + to + "EnableLighting", 1f);
            if (target.Has("_AudioLink2Main" + to)) target.SetFloat("_AudioLink2Main" + to, 0f);
            bool squared = bag.props.FirstOrDefault(p => p.name == "_Main" + which + "TexAlphaMode")?.value.x == 0f;
            foreach (var p in bag.props.Where(p => p.name.Contains(which)))
            {
                var moved = Copy(p, p.name.Replace(which, to));
                if (squared && p.name == "_Color" + which) moved.value.w *= moved.value.w;
                if (target.Has(moved.name)) target.SetNative(moved);
            }
            result.report.Add(new ReportEntry { grade = Grade.Approx, code = "layerMoved" });
            return true;
        }

        /// <summary>The third normal map works like lilToon's second.</summary>
        static bool MoveNormal(NativeBag bag, IMaterialAccess target)
        {
            if (!target.Has("_UseBump2ndMap") || target.GetFloat("_UseBump2ndMap", 0f) != 0f) return false;
            foreach (var p in bag.props.Where(p => p.name.Contains("Bump3rd")))
            {
                var moved = Copy(p, p.name.Replace("3rd", "2nd"));
                if (target.Has(moved.name)) target.SetNative(moved);
            }
            if (target.Has("_Bump2ndScaleMask")) target.SetTexture("_Bump2ndScaleMask", null);
            return true;
        }

        // PCSS4lilToon ↔ lilMCR PCSS. Only these mean the same. Each needs a light of its own, so neither is switched on.
        static readonly (string pcss, string mcr)[] s_shadowMasks =
        {
            ("_ReceiveMaskTex", "_lilMCRPCSS_Mask"), ("_ReceiveMaskStrength", "_lilMCRPCSS_MaskAmount"), ("_CastMaskTex", "_lilMCRPCSS_CasterMask"), ("_CastMaskStrength", "_lilMCRPCSS_CasterMaskAmount")
        };

        void MoveMasks(IMaterialAccess target, LilBrand to)
        {
            bool forth = Has("_IsOn") && to != null && to.Owns("_lilMCRPCSS_Enable"), back = Has("_lilMCRPCSS_Enable") && to != null && to.Owns("_IsOn");
            if (!forth && !back) return;
            foreach (var (pcss, mcr) in s_shadowMasks)
            {
                string from = forth ? pcss : mcr, name = forth ? mcr : pcss;
                var p = _own.FirstOrDefault(x => x.name == from);
                if (p != null && target.Has(name)) target.SetNative(Copy(p, name));
            }
        }

        // ── Through the model ──

        /// <summary>Around lilToon's writer: what the variant has a place of its own for is kept from it, and written afterwards.</summary>
        /// <param name="extras">Null when the source is of another family.</param>
        public static void Write(MaterialModel m, LilExtras extras, IMaterialAccess target, string toContainer, LilBrand to, LilShape shape, WriteOptions options, WriteResult result, Action writeLilToon)
        {
            bool Both(string property) => extras != null && toContainer.Length > 0 && extras.Has(property) && extras.Stays(property, toContainer, to);
            bool fresnelCode = to != null && to.Owns("_AlphaFresnel") && HasFresnelCode(shape), stays = fresnelCode && Both("_AlphaFresnel");
            var layers = m.layers.ToList(); var adjusts = layers.Select(l => l.adjust).ToList();
            var rim = m.extra.depthRim; var second = m.normal?.second; var fresnel = m.alpha?.fresnel; var mask = m.alpha?.mask?.tex; var maskUv = mask?.uv ?? UvSource.Uv0;

            if (fresnelCode && fresnel != null) m.alpha.fresnel = null;
            if (stays)
            {
                m.layers.RemoveAll(extras._layers.Contains);
                if (mask != null) mask.uv = UvSource.Uv0;
            }
            if (Both("_UseBump3rdMap") && extras._thirdNormal != null) m.normal.second = null;
            if (Both("_MCR_Active")) { m.extra.depthRim = null; foreach (var l in extras._adjusted) l.adjust = null; }

            writeLilToon();

            m.layers.Clear(); m.layers.AddRange(layers); m.extra.depthRim = rim;
            for (int i = 0; i < layers.Count; i++) layers[i].adjust = adjusts[i];
            if (second != null) m.normal.second = second;
            if (fresnel != null) m.alpha.fresnel = fresnel;
            if (mask != null) mask.uv = maskUv;

            if (fresnelCode && fresnel != null && !stays) WriteFresnel(fresnel, target, result);
            if (extras == null || toContainer.Length == 0) return;
            foreach (var p in extras._own)
            {
                // The stencil of PCSS4lilToon is a render state like any other.
                if (p.name.StartsWith("_Stencil", StringComparison.Ordinal) && (options.copy & CopyState.Stencil) == 0) continue;
                bool changedByPcss = !extras.Has(p.name) && extras.brand != null;
                if (changedByPcss ? Both("_IsOn") : extras.Stays(p.name, toContainer, to)) target.SetNative(p);
            }
            foreach (var f in extras._features)
                if (f.note != null && (extras.Stays(f.property, toContainer, to) || extras.MoveAo(f, target, to, result))) m.extra.unsupported.Remove(f.note);
            extras.MoveMasks(target, to);
        }

        static void WriteFresnel(FresnelAlphaBlock f, IMaterialAccess target, WriteResult result)
        {
            target.SetFloat("_AlphaFresnel", 1f); target.SetFloat("_AlphaFresnelAlpha", f.strength); target.SetFloat("_AlphaFresnelSharpness", f.sharpness); target.SetFloat("_AlphaFresnelWidth", f.width);
            target.SetFloat("_AlphaFresnelInvert", f.invert ? 1f : 0f);
            result.report.Add(new ReportEntry { field = F.AlphaFresnel, property = "_AlphaFresnel" });
            var finish = result.finish;
            result.finish = t =>
            {
                // lilToon leaves the code of the alpha mask out of an upload when no material uses one, and this is part of it. An empty mask that multiplies changes nothing.
                if (t.GetFloat("_AlphaMaskMode", 0f) == 0f)
                {
                    t.SetTexture("_AlphaMask", null);
                    t.SetFloat("_AlphaMaskMode", 2f); t.SetFloat("_AlphaMaskScale", 1f); t.SetFloat("_AlphaMaskValue", 0f);
                }
                finish?.Invoke(t);
            };
        }

        /// <summary>lilToon's alpha mask follows the tiling of the main texture, the one of FresnelAlphaEx does not. Last of all, when every texture is in its place.</summary>
        /// <param name="had">Whether the tiling in the target is meant for FresnelAlphaEx.</param>
        public static void FitAlphaMask(IMaterialAccess target, bool had, LilBrand to, LilShape shape, WriteResult result)
        {
            bool has = to != null && to.Owns("_AlphaMask_UVMode");
            if (had == has || !HasFresnelCode(shape) || !Masks(target)) return;
            var own = target.Material;
            Vector2 tiling = own.GetTextureScale("_MainTex"), offset = own.GetTextureOffset("_MainTex"), maskTiling = own.GetTextureScale("_AlphaMask"), maskOffset = own.GetTextureOffset("_AlphaMask");
            if (has) { maskOffset += Vector2.Scale(offset, maskTiling); maskTiling.Scale(tiling); }
            else
            {
                if (tiling.x == 0f || tiling.y == 0f) return;
                maskTiling = new Vector2(maskTiling.x / tiling.x, maskTiling.y / tiling.y); maskOffset -= Vector2.Scale(offset, maskTiling);
            }
            target.SetTiling("_AlphaMask", maskTiling, maskOffset);
            if (target.GetVector("_MainTex_ScrollRotate", Vector4.zero) != Vector4.zero) result.report.Add(new ReportEntry { grade = Grade.Approx, field = F.AlphaMask, property = "_AlphaMask", code = "uvMotion" });
        }

        // ── Ambient occlusion, as each variant has it (q4 §4.2) ──

        /// <summary>lilSSRT has its ambient occlusion in other shaders. Null when there is none to put there.</summary>
        public string SsrtContainer => _ao == null ? null : _ao.method == AoMethod.Gtao ? LilVariantNames.SsrtGtao : LilVariantNames.SsrtRtao;

        void ReadAoMask(IMaterialAccess s, string mask, string invert, string strength)
        {
            _ao.mask = s.GetTexture(mask, TexRole.Data, UvBase.Main, false)?.texture;
            _ao.invertMask = s.GetFloat(invert, 0f) != 0f;
            _ao.maskStrength = strength == null ? 1f : s.GetFloat(strength, 1f);
        }

        void ReadSsao(IMaterialAccess s)
        {
            // It multiplies by its strength twice.
            float strength = s.GetFloat("_SSAOStrength", 1f), samples = s.GetFloat("_SSAOSamples", 4f);
            _ao = new ScreenAo
            {
                method = AoMethod.Screen, strength = strength <= 1f ? strength * strength : strength, quality = samples < 3f ? 0 : samples < 6f ? 1 : samples < 9f ? 2 : 3, subtract = s.GetInt("_SSAOBlendMode", 0) == 2,
                color = s.GetColor("_SSAOColor", ColorValue.Black, out _), fadeStart = s.GetFloat("_SSAODistanceFadeMin", 3f), fadeEnd = s.GetFloat("_SSAODistanceFadeMax", 5f)
            };
            ReadAoMask(s, "_SSAOMask", "_SSAOInvertMask", null);
        }

        void ReadSsrt(IMaterialAccess s)
        {
            int method = s.GetInt("_LilSSRTAOAlgorithm", 0);
            _ao = new ScreenAo
            {
                method = method == 1 ? AoMethod.Gtao : method == 5 ? AoMethod.Patch : AoMethod.Ray, strength = s.GetFloat("_LilSSRTAOStrength", 1f), quality = Mathf.Clamp(s.GetInt("_LilSSRTAOQuality", 2), 0, 3),
                contrast = s.GetFloat("_LilSSRTAOContrast", 1f) - 1f, fadeStart = s.GetFloat("_LilSSRTAODistanceFadeMin", 7f), fadeEnd = s.GetFloat("_LilSSRTAODistanceFadeMax", 10f)
            };
            _ao.color = s.GetColor(s.GetFloat("_LilSSRTAOUseBandColors", 0f) != 0f ? "_LilSSRTAOColor" : "_LilSSRTAOSingleColor", ColorValue.Black, out _ao.density);
            ReadAoMask(s, "_LilSSRTAOMask", "_LilSSRTAOInvertMask", "_LilSSRTAOMaskStrength");
        }

        void ReadMcrAo(IMaterialAccess s)
        {
            int method = s.GetInt("_MCR_OccMethod", 1);
            var fade = s.GetVector("_MCR_FadeDistance", new Vector4(0f, 5f, 0f, 0f));
            _ao = new ScreenAo
            {
                method = method == 0 ? AoMethod.Screen : method == 2 ? AoMethod.Gtao : method == 3 ? AoMethod.Soft : AoMethod.Ray, strength = s.GetFloat("_MCR_OccAmount", 1f) * s.GetFloat("_MCR_Amount", 1f),
                quality = Mathf.Clamp(s.GetInt("_MCR_OccQuality", 1), 0, 3), contrast = s.GetFloat("_MCR_OccContrast", 0f), subtract = s.GetInt("_MCR_OccBlend", 0) == 1, fadeStart = fade.x, fadeEnd = fade.y
            };
            _ao.color = s.GetColor("_MCR_OccTintNear", ColorValue.Gray(0.113f), out _ao.density);   // 0.37 in sRGB
            // Here the color says what stays, in lilSSAO what is taken off.
            if (_ao.subtract) _ao.color = Rest(_ao.color);
            ReadAoMask(s, "_MCR_OccMask", "_MCR_OccMaskFlip", "_MCR_OccMaskAmount");
        }

        static ColorValue Rest(ColorValue c) => new ColorValue(Mathf.Max(0f, 1f - c.r), Mathf.Max(0f, 1f - c.g), Mathf.Max(0f, 1f - c.b));

        void WriteSsao(IMaterialAccess t)
        {
            // It has no place for how dense the color is, nor for how strong the mask is.
            float strength = _ao.strength * _ao.density;
            t.SetFloat("_SSAO", 1f);
            t.SetFloat("_SSAOStrength", Mathf.Clamp(strength <= 1f ? Mathf.Sqrt(Mathf.Max(0f, strength)) : strength, 0f, 5f));
            t.SetFloat("_SSAOSamples", new[] { 2f, 4f, 7f, 10f }[_ao.quality]);
            t.SetInt("_SSAOBlendMode", _ao.subtract ? 2 : 0);
            t.SetColor("_SSAOColor", _ao.color, 1f);
            t.SetBaked("_SSAOMask", _ao.mask); t.SetFloat("_SSAOInvertMask", _ao.invertMask ? 1f : 0f);
            t.SetFloat("_SSAODistanceFadeMin", _ao.fadeStart); t.SetFloat("_SSAODistanceFadeMax", _ao.fadeEnd);
        }

        void WriteSsrt(IMaterialAccess t)
        {
            t.SetFloat("_LilSSRTAO", 1f);
            t.SetInt("_LilSSRTAOAlgorithm", _ao.method == AoMethod.Gtao ? 1 : _ao.method == AoMethod.Patch ? 5 : 0);
            t.SetFloat("_LilSSRTAOStrength", Mathf.Clamp(_ao.strength, 0f, 5f)); t.SetFloat("_LilSSRTAOContrast", Mathf.Clamp(_ao.contrast + 1f, 0f, 2f)); t.SetInt("_LilSSRTAOQuality", _ao.quality);
            t.SetFloat("_LilSSRTAOUseBandColors", 0f);
            // It can only multiply.
            t.SetColor("_LilSSRTAOSingleColor", _ao.subtract ? Rest(_ao.color) : _ao.color, _ao.density);
            t.SetBaked("_LilSSRTAOMask", _ao.mask); t.SetFloat("_LilSSRTAOInvertMask", _ao.invertMask ? 1f : 0f); t.SetFloat("_LilSSRTAOMaskStrength", _ao.maskStrength);
            t.SetFloat("_LilSSRTAODistanceFadeMin", _ao.fadeStart);
            // Exactly 3 and 5 is an old default to its inspector, which then writes 7 and 10.
            t.SetFloat("_LilSSRTAODistanceFadeMax", _ao.fadeStart == 3f && _ao.fadeEnd == 5f ? 5.001f : _ao.fadeEnd);
        }

        void WriteMcrAo(IMaterialAccess t)
        {
            t.SetFloat("_MCR_OccEnable", 1f);
            t.SetFloat("_MCR_OccMethod", _ao.method == AoMethod.Screen ? 0f : _ao.method == AoMethod.Gtao ? 2f : _ao.method == AoMethod.Soft ? 3f : 1f);
            t.SetFloat("_MCR_OccAmount", Mathf.Clamp(_ao.strength, 0f, 4f)); t.SetFloat("_MCR_OccContrast", Mathf.Clamp(_ao.contrast, -1f, 1f)); t.SetFloat("_MCR_OccQuality", _ao.quality);
            t.SetFloat("_MCR_OccBlend", _ao.subtract ? 1f : 0f);
            var color = _ao.subtract ? Rest(_ao.color) : _ao.color;
            t.SetColor("_MCR_OccTintNear", color, _ao.density); t.SetColor("_MCR_OccTintFar", color, _ao.density);
            // The others don't mix the main color into the dark.
            t.SetFloat("_MCR_OccAlbedoTint", 0f);
            t.SetBaked("_MCR_OccMask", _ao.mask); t.SetFloat("_MCR_OccMaskFlip", _ao.invertMask ? 1f : 0f); t.SetFloat("_MCR_OccMaskAmount", _ao.maskStrength);
            t.SetVector("_MCR_FadeDistance", _ao.fadeEnd > _ao.fadeStart ? new Vector4(_ao.fadeStart, _ao.fadeEnd, 0f, 0f) : Vector4.zero);
        }
    }
}
