using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class UnityWriter
    {
        /// <summary>One channel of HDRP's mask map: what goes into the texture, and the remap the shader lays over it. raw null = the remap alone gives the value.</summary>
        struct Remapped { public ScalarInput raw; public float min, max; }

        static bool Unit(float v) => v >= 0f && v <= 1f;

        /// <summary>v = raw · (max − min) + min. A channel with a multiplier and an offset keeps its texture as it is; anything else is put into the texture whole.</summary>
        static Remapped Remap(ScalarInput v, float none)
        {
            if (v == null) return new Remapped { min = none, max = none };
            if (v.IsConstant) return new Remapped { min = v.Constant, max = v.Constant };
            float k = v.times == null ? 1f : v.times.IsConstant ? v.times.Constant : -1f;
            float min = v.offset * k, max = (v.scale + v.offset) * k;
            if (k >= 0f && v.SingleChannel >= 0 && Unit(v.offset) && Unit(v.scale + v.offset) && Unit(min) && Unit(max))
            {
                var raw = Copy(v); raw.scale = 1f; raw.offset = 0f; raw.times = null;
                return new Remapped { raw = raw, min = min, max = max };
            }
            return new Remapped { raw = v, min = 0f, max = 1f };
        }

        static float At(Remapped r, float x) => r.min + (r.max - r.min) * x;

        static bool OnUvSet(TexInput t) => t.uv <= UvSource.Uv3;

        // ── HDRP Lit: metallic, smoothness, occlusion ──

        /// <summary>Metallic (R), occlusion (G), the mask of the detail (B) and smoothness (A) share one texture, each but the mask with a remap (q2 §6.5). The Specular workflow has a color and a texture of its own.</summary>
        /// <param name="detailMask">B, when there is a detail texture; null = everywhere.</param>
        public void WriteHdrpShine(Shine s, bool hasDetail, ScalarInput detailMask)
        {
            var pbr = model.pbr;
            int id = s.specular ? 4 : 1;
            if (pbr != null)
            {
                LostIf(s.highlight < 1f, PbrHighlight, nameof(PbrBlock.highlight));
                LostIf(s.environment < 1f, PbrEnvironment, nameof(PbrBlock.environment));
                if (pbr.specularAA) { target.SetFloat("_EnableGeometricSpecularAA", 1f); Kept(PbrHighlight, nameof(PbrBlock.specularAA), "_EnableGeometricSpecularAA"); }
                if (pbr.anisotropy != 0f && s.specular) Lost(PbrAnisotropy, nameof(PbrBlock.anisotropy));
                else if (pbr.anisotropy != 0f)
                {
                    id = 2;
                    target.SetFloat("_Anisotropy", Mathf.Clamp(pbr.anisotropy, -1f, 1f));
                    Near(PbrAnisotropy, nameof(PbrBlock.anisotropy), "_Anisotropy", "anisotropyClose");
                }
            }
            target.SetFloat("_MaterialID", id);
            if (s.specular) WriteSpecularColor(s);

            var ao = Live(model.occlusion);
            if (ao != null && !OnUv0(ao)) { Lost(ModelField.Occlusion, code: "uvSet"); ao = null; }
            if (ao != null && ao.IsConstant && ao.Constant >= 0.999f) ao = null;
            if (ao != null && ao.IsConstant) { Lost(ModelField.Occlusion, nameof(ScalarInput.scale)); ao = null; }
            var mask = hasDetail ? Live(detailMask) : null;
            if (mask != null && !OnUv0(mask)) { Near(DetailAlbedo, nameof(DetailBlock.mask), null, "uvSet"); mask = null; }
            if (mask != null && mask.IsConstant && mask.Constant >= 0.999f) mask = null;

            var r = Remap(s.specular ? null : s.metallic, 0f); var g = Remap(ao, 1f); var a = Remap(s.smoothness, 0f);
            // What counts when there is no texture: the middle of each.
            target.SetFloat("_Metallic", s.specular ? 0f : Middle(s.metallic));
            target.SetFloat("_Smoothness", Middle(s.smoothness));
            target.SetFloat("_MetallicRemapMin", r.min); target.SetFloat("_MetallicRemapMax", r.max);
            target.SetFloat("_SmoothnessRemapMin", a.min); target.SetFloat("_SmoothnessRemapMax", a.max);
            target.SetFloat("_AORemapMin", g.min); target.SetFloat("_AORemapMax", g.max);

            var field = s.specular ? PbrSpecularWorkflow : PbrMetallic;
            ReportEntry Metal(string property) => pbr == null || s.specular ? null : Kept(PbrMetallic, nameof(PbrBlock.metallic), property);
            ReportEntry Smooth(string property) => pbr == null ? null : Kept(PbrSmoothness, nameof(PbrBlock.smoothness), property);
            ReportEntry Ao(string property) => ao == null ? null : Kept(ModelField.Occlusion, null, property);
            if (r.raw == null && g.raw == null && a.raw == null && mask == null)
            {
                Metal("_Metallic"); Smooth("_Smoothness");
                return;
            }

            // The textures of all four, when they are one and in their places already (HDRP's own, or Standard's metallic one without occlusion and detail).
            var parts = new[] { r.raw, g.raw, mask, a.raw };
            var first = parts.First(p => p != null).tex;
            bool same = parts.Select((p, i) => p == null ? i != 2 || !hasDetail : ReadsHere(p, i) && p.tex.texture == first.texture).All(ok => ok);
            void Numbers(IMaterialAccess t) { t.SetFloat("_Metallic", r.max); t.SetFloat("_Smoothness", a.max); }
            if (same)
            {
                target.SetTexture("_MaskMap", first);
                Numbers(target);
                Metal("_MaskMap"); Smooth("_MaskMap"); Ao("_AORemapMin");
                if (mask != null) Kept(DetailAlbedo, nameof(DetailBlock.mask), "_MaskMap");
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks))
            {
                if (r.raw != null && pbr != null && !s.specular) Off(BakeKinds.Masks, PbrMetallic, nameof(PbrBlock.metallic), "_Metallic", grade: Grade.Approx); else Metal("_Metallic");
                if (a.raw != null && pbr != null) Off(BakeKinds.Masks, PbrSmoothness, nameof(PbrBlock.smoothness), "_Smoothness", grade: Grade.Approx); else Smooth("_Smoothness");
                if (ao != null) Off(BakeKinds.Masks, ModelField.Occlusion);
                if (mask != null) Off(BakeKinds.Masks, DetailAlbedo, nameof(DetailBlock.mask), grade: Grade.Approx);
                return;
            }
            var notes = new[] { Metal("_MaskMap"), Smooth("_MaskMap"), Ao("_MaskMap"), mask == null ? null : Kept(DetailAlbedo, nameof(DetailBlock.mask), "_MaskMap") }.Where(e => e != null).ToList();
            var reads = (r.raw != null ? Only(0) : 0) | (g.raw != null ? Only(1) : 0) | (hasDetail ? Only(2) : 0) | (a.raw != null ? Only(3) : 0);
            Bake(BakeJobs.Pack(r.raw, g.raw, mask, a.raw, uv, _uvMatrix), "_MaskMap", BakeKinds.Masks, r.raw != null ? field : a.raw != null ? PbrSmoothness : ModelField.Occlusion, reads, (t, h) =>
            {
                if (h.Error != null) { foreach (var entry in notes) Failed(entry, h, entry.field == ModelField.Occlusion ? Grade.Dropped : Grade.Approx); return; }
                if (h.IsConstant)
                {
                    // One value everywhere: the numbers say it, without a texture.
                    t.SetFloat("_Metallic", r.raw == null ? r.max : At(r, h.Constant.x));
                    t.SetFloat("_Smoothness", a.raw == null ? a.max : At(a, h.Constant.w));
                    t.SetFloat("_MetallicRemapMin", 0f); t.SetFloat("_MetallicRemapMax", 1f); t.SetFloat("_SmoothnessRemapMin", 0f); t.SetFloat("_SmoothnessRemapMax", 1f);
                    return;
                }
                t.SetBaked("_MaskMap", Baked(h));
                Numbers(t);
            });
        }

        /// <summary>HDRP's specular color is a color times a texture, like the model's.</summary>
        void WriteSpecularColor(Shine s)
        {
            target.SetFloat("_EnergyConservingSpecularColor", 1f);
            var f0 = s.f0;
            bool source = model.pbr != null, map = Live(model.pbr?.specularMap) != null;
            string member = map ? nameof(PbrBlock.specularMap) : nameof(PbrBlock.specular);
            target.SetColor("_SpecularColor", new ColorValue(Middle(f0[0]), Middle(f0[1]), Middle(f0[2])), 1f);
            if (f0.All(v => v.IsConstant)) { if (source) Kept(PbrSpecularWorkflow, member, "_SpecularColor"); return; }
            var tex = f0[0].tex;
            bool direct = tex != null && FitOf(tex) == Fit.Direct && Enumerable.Range(0, 3).All(i => f0[i].tex?.texture == tex.texture && f0[i].SingleChannel == i && f0[i].offset == 0f && f0[i].times == null && f0[i].scale >= 0f);
            if (direct)
            {
                target.SetTexture("_SpecularColorMap", tex);
                target.SetColor("_SpecularColor", new ColorValue(f0[0].scale, f0[1].scale, f0[2].scale), 1f);
                if (source) Kept(PbrSpecularWorkflow, member, "_SpecularColorMap");
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, PbrSpecularWorkflow, member, "_SpecularColor", grade: Grade.Approx); return; }
            Bake(BakeJobs.Pack(f0[0], f0[1], f0[2], null, uv, _uvMatrix, OutKind.Color), "_SpecularColorMap", BakeKinds.Masks, PbrSpecularWorkflow, Rgb, (t, h) =>
            {
                if (h.Error != null) return;
                var k = Rest(h);
                t.SetBaked("_SpecularColorMap", Baked(h));
                t.SetColor("_SpecularColor", new ColorValue(k.x, k.y, k.z), 1f);
            });
        }

        /// <summary>Strength only: the coat of HDRP is always smooth.</summary>
        public void WriteHdrpCoat()
        {
            var coat = model.pbr?.clearCoat;
            if (coat == null) return;
            var strength = Live(coat.strength) ?? ScalarInput.Const(1f);
            if (!OnUv0(strength)) { Near(PbrClearCoat, nameof(ClearCoatBlock.strength), null, "uvSet"); strength = ScalarInput.Const(Middle(strength)); }
            var smooth = Live(coat.smoothness);
            LostIf(smooth == null || !smooth.IsConstant || smooth.Constant < 0.99f, PbrClearCoat, nameof(ClearCoatBlock.smoothness));
            float k = Pull(ref strength);
            target.SetFloat("_CoatMask", k * Middle(strength));
            Kept(PbrClearCoat, nameof(ClearCoatBlock.strength), "_CoatMask");
            if (strength == null) return;
            if (ReadsHere(strength, 0)) { target.SetTexture("_CoatMaskMap", strength.tex); target.SetFloat("_CoatMask", k); Kept(PbrClearCoat, "map", "_CoatMaskMap"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, PbrClearCoat, "map", grade: Grade.Approx); return; }
            Bake(BakeJobs.Pack(strength, null, null, null, uv, _uvMatrix), "_CoatMaskMap", BakeKinds.Masks, PbrClearCoat, Only(0), (t, h) =>
            {
                if (h.Error != null) return;
                t.SetBaked("_CoatMaskMap", Baked(h));
                t.SetFloat("_CoatMask", h.IsConstant ? k * h.Constant.x : k);
            });
        }

        // ── HDRP Lit: detail and height ──

        /// <summary>HDRP's detail texture: R = albedo as an overlay around .5, G and A = the normal, B = smoothness. Anything else is baked into that form: the official upgrade copies a detail texture of Standard as it is, which is wrong (q2 §6.5).</summary>
        public void WriteHdrpDetail()
        {
            var d = model.detail; var n = model.normal?.second;
            var color = Live(d?.albedo); var bumps = Live(n?.map);
            if (color != null && !OnUvSet(color)) { Lost(DetailAlbedo, code: "uvSet"); color = null; }
            if (bumps != null && (!OnUvSet(bumps) || color != null && color.uv != bumps.uv)) { Lost(NormalSecond, code: "uvSet"); bumps = null; }
            var lead = color ?? bumps;
            if (lead == null) return;
            if (lead.transform.HasMotion || lead.transform.rotation != 0f) Near(color != null ? DetailAlbedo : NormalSecond, nameof(TexInput.transform), null, "uvMotion");
            var at = DetailMapping(lead);

            bool together = color == null || bumps == null || bumps.texture == color.texture && Same(BakeJobs.UvMatrix(bumps, uv), BakeJobs.UvMatrix(color, uv));
            float albedo = color != null ? Mathf.Clamp(d.strength, 0f, 2f) : 0f, bump = bumps != null ? Mathf.Clamp(n.scale, 0f, 2f) : 0f;
            bool native = color != null && d.mode == DetailMode.HdrpOverlay && color.slice < 0 && together && albedo == d.strength && (bumps == null || bump == n.scale && bumps.normalAG);
            if (native)
            {
                target.SetTexture("_DetailMap", color);
                target.SetFloat("_DetailAlbedoScale", albedo);
                target.SetFloat("_DetailNormalScale", bump);
                Kept(DetailAlbedo, nameof(DetailBlock.albedo), "_DetailMap");
                Kept(DetailAlbedo, nameof(DetailBlock.strength), "_DetailAlbedoScale");
                if (bumps != null) { Kept(NormalSecond, nameof(NormalLayer.scale), "_DetailNormalScale"); DetailBlend(n); }
                return;
            }
            var kind = color != null ? BakeKinds.MainColor : BakeKinds.Normal;
            if (!_options.CanBake(kind))
            {
                if (color != null) Off(BakeKinds.MainColor, DetailAlbedo, nameof(DetailBlock.albedo));
                if (bumps != null) Off(kind, NormalSecond, nameof(NormalLayer.map));
                return;
            }
            // Without a color the red of the normal's texture stands in, and its strength is 0. Smoothness stays as it is.
            var block = color != null ? new DetailBlock { albedo = Still(color), mode = d.mode, strength = d.strength } : new DetailBlock { albedo = Still(bumps), mode = DetailMode.HdrpOverlay };
            var normal = bumps == null ? null : new NormalLayer { map = Still(bumps), scale = n.scale };
            target.SetFloat("_DetailAlbedoScale", color != null ? 1f : 0f);
            target.SetFloat("_DetailNormalScale", bumps != null ? 1f : 0f);
            target.SetFloat("_DetailSmoothnessScale", 0f);
            if (bumps != null) DetailBlend(n);
            if (color != null && bumps != null && !Alike(Live(d.mask), Live(n.mask))) Near(NormalSecond, nameof(NormalLayer.mask), "_MaskMap", "sharedMask");
            Bake(BakeJobs.Detail(block, normal, DetailMode.HdrpOverlay, 1f, model.baseColor.color, uv, at), "_DetailMap", kind, color != null ? DetailAlbedo : NormalSecond, ColorWriteMask.All, (t, h) =>
            {
                if (h.Error == null) t.SetBaked("_DetailMap", Baked(h));
            });
        }

        void DetailBlend(NormalLayer n)
        {
            bool blends = model.normal.secondBlend == NormalBlend.Rnm && (n.mask == null || model.normal.secondMaskLerp);
            if (blends) Kept(NormalSecond, nameof(NormalLayer.map), "_DetailMap"); else Near(NormalSecond, nameof(NormalLayer.map), "_DetailMap", "normalBlend");
        }

        /// <summary>The UV set and ST of the detail texture. On top of the base's when the source has it so (_LinkDetailsWithBase), otherwise on its own. Returns what the target does to the UV, for a texture baked for it.</summary>
        Matrix4x4 DetailMapping(TexInput lead)
        {
            int set = (int)lead.uv;
            target.SetFloat("_UVDetail", set);
            target.SetVector("_UVDetailsMappingMask", HdrpSurface.OneHot(set));
            if (set != 0) Kept(TexUvSet, null, "_UVDetail");
            Vector2 tiling = lead.transform.tiling, offset = lead.transform.offset;
            bool link = lead.uvBase == UvBase.Main && uv.tiling.x != 0f && uv.tiling.y != 0f;
            // HDRP: detail first, then the base: (uv · D + d) · B + b. The model: base first, then its own.
            if (link) offset = new Vector2((offset.x + uv.offset.x * tiling.x - uv.offset.x) / uv.tiling.x, (offset.y + uv.offset.y * tiling.y - uv.offset.y) / uv.tiling.y);
            else if (lead.uvBase == UvBase.Main) { offset += Vector2.Scale(uv.offset, tiling); tiling = Vector2.Scale(uv.tiling, tiling); }
            target.SetFloat("_LinkDetailsWithBase", link ? 1f : 0f);
            target.SetTiling("_DetailMap", tiling, offset);
            Kept(TexOwnTiling, null, "_DetailMap_ST");
            var st = UvMath.St(new Vector4(tiling.x, tiling.y, offset.x, offset.y));
            return link ? BakeJobs.Then(st, _uvMatrix) : st;
        }

        /// <param name="tessellation">The target moves the vertices instead (LitTessellation, which has no parallax).</param>
        public void WriteHdrpHeight(bool tessellation)
        {
            var h = model.height; var map = Live(h?.map);
            if (map == null || map.IsConstant || h.amplitude == 0f) return;
            float amplitude = h.amplitude, center = h.center;
            if (map.times == null && map.scale > 0f && map.offset >= 0f && map.scale + map.offset <= 1f)
            {
                amplitude *= map.scale; center = (center - map.offset) / map.scale;
                map = Copy(map); map.scale = 1f; map.offset = 0f;
            }
            if (!Channel(map, 0, "_HeightMap", ModelField.Height, nameof(HeightBlock.map))) return;
            // HDRP counts in centimeters (model.md §2.1).
            float cm = amplitude * 100f;
            if (tessellation)
            {
                target.SetFloat("_DisplacementMode", 3f);
                target.SetFloat("_HeightMapParametrization", 1f);
                target.SetFloat("_HeightTessAmplitude", cm);
                target.SetFloat("_HeightTessCenter", center);
                Near(ModelField.Height, nameof(HeightBlock.amplitude), "_HeightTessAmplitude", "heightClose");
                return;
            }
            target.SetFloat("_DisplacementMode", 2f);
            target.SetFloat("_HeightPoMAmplitude", cm);
            Near(ModelField.Height, nameof(HeightBlock.amplitude), "_HeightPoMAmplitude", "heightClose");
            // Parallax occlusion always counts the top as the surface.
            if (Mathf.Abs(center - 1f) > 1e-3f) Near(ModelField.Height, nameof(HeightBlock.center), null, "heightCenter");
        }

        // ── HDRP emission ──

        /// <param name="lit">HDRP Lit: its own UV set or the mapping of the base, and the base color tints it. Unlit: only an ST on the first UV set.</param>
        public void WriteHdrpEmission(bool lit)
        {
            target.SetColor("_EmissiveColor", ColorValue.Black, 1f);
            // As bright on screen as the color says, whatever the exposure of the camera.
            target.SetFloat("_EmissiveExposureWeight", 0f);
            target.SetFloat("_UseEmissiveIntensity", 0f);
            var list = Emissions();
            if (list.Count == 0) return;
            var (first, at) = list[0];
            // HDRP adds emission to the diffuse light, which fades with alpha.
            if (Blends) foreach (var (e, i) in list) if (!e.fadeWithAlpha) Near(ModelField.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);

            bool plain = list.Count == 1 && first.mask == null && !first.useMapAlpha && (lit || first.albedoTint == 0f);
            if (plain && (first.map == null || EmissionMapping(first.map, lit, at)))
            {
                EmitHdrp(target, first, first.color, first.map?.texture, lit ? first.albedoTint : 0f);
                Kept(ModelField.Emission, nameof(EmissionBlock.color), "_EmissiveColor", at);
                if (first.map != null) Kept(ModelField.Emission, nameof(EmissionBlock.map), "_EmissiveColorMap", at);
                if (first.albedoTint != 0f) Kept(ModelField.Emission, nameof(EmissionBlock.albedoTint), "_AlbedoAffectEmissive", at);
                return;
            }
            if (_options.CanBake(BakeKinds.Emission))
            {
                BaseMapping(lit);
                var color = list.Count == 1 ? first.color : ColorValue.White;
                var parts = list.Select(x => x.e).ToList();
                if (list.Count == 1) parts[0] = new EmissionBlock { color = ColorValue.White, map = first.map, useMapAlpha = first.useMapAlpha, mask = first.mask, albedoTint = first.albedoTint, gi = first.gi };
                var notes = list.Count == 1 ? new List<ReportEntry> { Kept(ModelField.Emission, nameof(EmissionBlock.color), "_EmissiveColor", at) } : list.Select(x => Merged(ModelField.Emission, x.i)).ToList();
                Bake(BakeJobs.EmissionStack(parts, model.baseColor, uv, _uvMatrix), "_EmissiveColorMap", BakeKinds.Emission, ModelField.Emission, Rgb, (t, h) =>
                {
                    if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                    var k = Rest(h);
                    EmitHdrp(t, first, new ColorValue(color.r * k.x, color.g * k.y, color.b * k.z), Baked(h), 0f);
                }, true).index = list.Count == 1 ? at : -1;
                return;
            }
            // Without textures: what can stand alone.
            foreach (var (e, i) in list)
            {
                bool shows = emitted == null && e.mask == null && (lit || e.albedoTint == 0f) && (e.map == null || EmissionMapping(e.map, lit, i));
                if (shows) { EmitHdrp(target, e, e.color, e.map?.texture, lit ? e.albedoTint : 0f); Off(BakeKinds.Emission, ModelField.Emission, index: i, grade: Grade.Approx); }
                else Off(BakeKinds.Emission, ModelField.Emission, index: i);
            }
        }

        void EmitHdrp(IMaterialAccess t, EmissionBlock e, ColorValue color, Texture map, float tint)
        {
            if (color.IsBlack) return;
            t.SetColor("_EmissiveColor", color, 1f);
            t.SetBaked("_EmissiveColorMap", map);
            t.SetFloat("_AlbedoAffectEmissive", tint);
            emitted = e;
        }

        /// <summary>WriteDarkEmission for HDRP. There is no switch: the color is what keeps it dark, and that is black already. The keywords go by the texture, as HDRP's validation has them.</summary>
        public static bool DarkHdrp(EmissionBlock dark, IMaterialAccess target, bool lit)
        {
            if (!Dark(dark, out var map, out _)) return false;
            if (map == null) return true;
            var w = new UnityWriter(new MaterialModel { mainUv = LilUv.Of(target, lit ? "_BaseColorMap" : "_UnlitColorMap") }, target, SurfaceMode.Opaque, new WriteOptions(), new WriteResult());
            if (map.slice >= 0 || map.transform.HasMotion || !w.EmissionMapping(map, lit, 0)) return false;
            target.SetTexture("_EmissiveColorMap", map);
            target.SetKeyword("_EMISSIVE_COLOR_MAP", true);
            if (lit) target.SetKeyword("_EMISSIVE_MAPPING_BASE", target.GetFloat("_UVEmissive", 0f) == 6f);
            return true;
        }

        /// <summary>The emission texture on the main UV, as a baked one is. Lit then samples it with the base map's mapping: its own tiling is unused and hidden, and stays as it was.</summary>
        void BaseMapping(bool lit)
        {
            if (!lit) { target.SetTiling("_EmissiveColorMap", uv.tiling, uv.offset); return; }
            target.SetFloat("_UVEmissive", 6f);
            target.SetVector("_UVMappingMaskEmissive", HdrpSurface.OneHot(0));
        }

        /// <summary>Sets the UV of the emission texture when the target can sample it as the source does. False = it can't, nothing was written.</summary>
        bool EmissionMapping(TexInput map, bool lit, int index)
        {
            if (map.transform.rotation != 0f || map.uv > (lit ? UvSource.Uv3 : UvSource.Uv0)) return false;
            if (map.transform.HasMotion) Near(ModelField.Emission, nameof(TexInput.transform), null, "uvMotion", index);
            // Same as base: the mapping of the base texture, its ST included.
            if (lit && map.uv == UvSource.Uv0 && map.uvBase == UvBase.Main && map.transform.tiling == Vector2.one && map.transform.offset == Vector2.zero) { BaseMapping(true); return true; }
            var m = BakeJobs.UvMatrix(map, uv);
            target.SetTiling("_EmissiveColorMap", new Vector2(m.m00, m.m11), new Vector2(m.m02, m.m12));
            if (m.m00 != 1f || m.m11 != 1f || m.m02 != 0f || m.m12 != 0f) Kept(EmissionOwnUv, nameof(TexInput.transform), "_EmissiveColorMap_ST", index);
            if (!lit) return true;
            target.SetFloat("_UVEmissive", (float)map.uv);
            target.SetVector("_UVMappingMaskEmissive", HdrpSurface.OneHot((int)map.uv));
            if (map.uv != UvSource.Uv0) Kept(TexUvSet, null, "_UVEmissive", index);
            return true;
        }
    }
}
