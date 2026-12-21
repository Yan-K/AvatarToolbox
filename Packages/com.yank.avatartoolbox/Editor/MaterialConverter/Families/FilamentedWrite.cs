using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class FilamentedShaders
    {
        /// <summary>Standard's writer for what they share (q9 §3.3), then what Filamented does otherwise: cull, Alpha to Coverage, deeper parallax, light volumes, LTCGI and the sheen of Cloth.</summary>
        sealed class Writer
        {
            readonly MaterialModel m;
            readonly IMaterialAccess t;
            readonly string variant;
            readonly WriteOptions o;
            readonly WriteResult r;

            public Writer(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) { m = model; t = target; this.variant = variant; o = options; r = result; }

            List<ReportEntry> Since(int mark) => r.report.Skip(mark).ToList();

            public void Write()
            {
                var from = UnityWriter.ModeOf(m);
                var mode = from == SurfaceMode.Opaque || from == SurfaceMode.Cutout ? from : SurfaceMode.Transparent;
                var w = new UnityWriter(m, t, mode, o, r);
                bool blends = mode == SurfaceMode.Transparent, fades = UnityWriter.Fades(m), cloth = variant == Cloth;

                // Filamented's Transparent adds the color as it is (Filament wants it premultiplied); its Fade multiplies all of it by alpha.
                var plan = w.PlanBase(false, false, false);
                int menu = mode == SurfaceMode.Opaque ? 0 : mode == SurfaceMode.Cutout ? 1
                    : from == SurfaceMode.PremultipliedTexture ? 3 : fades ? 2 : from != SurfaceMode.Transparent || Premultiply(w, plan) ? 3 : 2;
                int mark = r.report.Count;
                var shine = w.Shines(variant == Specular || cloth, plan, true);
                ColorValue? sheen = cloth ? Sheen(w, shine, plan, mark) : null;
                bool smoothInAlpha = false;
                if (variant == Roughness) w.WriteRoughness(shine, plan);
                else smoothInAlpha = w.WriteShine(shine, PbrNames.Standard, plan, true);
                if (cloth) ClothWorkflow(mark, sheen != null);
                w.WriteBase(plan, "_MainTex", "_Color", smoothInAlpha);
                w.Normal(true);
                w.Detail(false);
                Height(w);
                w.Occlusion();
                w.Emission(!blends || fades);
                var pbr = m.pbr;
                w.LostIf(pbr?.clearCoat != null, F.PbrClearCoat);
                w.LostIf(pbr != null && pbr.anisotropy != 0f, F.PbrAnisotropy);
                if (pbr?.specularAA == true) w.Kept(F.PbrHighlight, nameof(PbrBlock.specularAA), "_specularAntiAliasingVariance");

                var s = m.surface;
                w.Surface("_CullMode");
                // Back faces of a double-sided surface get the normal turned round, those of Cull Front do not.
                w.LostIf(s.cull != CullMode.Back && s.flipBackNormal != (s.cull == CullMode.Off), F.SurfaceFlipBackNormal);
                w.LoseBlend();
                mark = r.report.Count;
                w.LoseRest(true);
                Light(w, mark);
                w.LostIf(m.lighting.receiveShadow < 1f, F.LightingReceiveShadow);
                if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); w.Kept(F.VrcFallback, null, null); }
                Own();

                int queue = StandardQueue(mode) + s.queueOffset;
                t.SetFloat("_Mode", menu);
                if (from == mode && menu > 0) w.Kept(blends ? F.SurfaceTransparent : F.SurfaceCutout, nameof(SurfaceBlock.mode), "_Mode");
                if (from == SurfaceMode.PremultipliedTexture) w.Kept(F.SurfacePremultipliedTexture, nameof(SurfaceBlock.mode), "_Mode");
                if (mode == SurfaceMode.Cutout) { t.SetFloat("_Cutoff", s.cutoff ?? 0.5f); w.Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
                else w.LostIf(s.cutoff > 0.01f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
                if (s.queueOffset != 0) w.Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
                t.SetInt("_AlphaToMaskMode", s.alphaToMask ? 1 : 0);
                if (s.alphaToMask) w.Kept(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AlphaToMaskMode");

                bool zWrite = s.zWrite ?? !blends;
                // The inspector sets both from the menu when it is first opened. The queue it keeps.
                if (zWrite == blends) w.Warn("inspectorResets", "_ZWrite");
                if (s.alphaToMask != (menu == 1)) w.Warn("inspectorResets", "_AlphaToMaskMode");

                bool castShadow = s.castShadow;
                r.finish = x =>
                {
                    x.SetTag("RenderType", blends ? "Transparent" : menu == 1 ? "TransparentCutout" : "");
                    x.SetFloat("_SrcBlend", (float)(menu == 2 ? BlendMode.SrcAlpha : BlendMode.One));
                    x.SetFloat("_DstBlend", (float)(blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                    x.SetFloat("_ZWrite", zWrite ? 1f : 0f);
                    x.Material.globalIlluminationFlags = EmissionFlags(w.emitted, false);
                    if (sheen is ColorValue color) x.SetColor("_SpecColor", color, 1f);
                    SetKeywords(x, variant, menu, w.emitted != null);
                    x.SetPass("ShadowCaster", castShadow);
                    x.SetQueue(queue == 2000 ? -1 : Mathf.Clamp(queue, 0, 5000));
                };
            }

            // ── Standard's Transparent ──

            /// <summary>The diffuse color multiplied by alpha, the highlights not: in Filamented's Transparent the color has to go in multiplied.
            /// Where that can't be baked, Fade: the color is right, the highlights fade too.</summary>
            bool Premultiply(UnityWriter w, BasePlan plan)
            {
                bool holes = plan.map != null && !plan.ignoreMapAlpha && NonToon.HasHoles(plan.map);
                bool may = o.CanBake(BakeKinds.MainColor);
                if (plan.alpha != null || plan.layers.Count > 0 || m.baseColor.vertexAlpha > 0f || holes && (!may || plan.adjust?.mask != null))
                {
                    var why = holes && !may ? "bakeOff" : null;
                    r.report.Add(new ReportEntry { grade = Grade.Approx, field = F.PbrFadeSplit, member = nameof(PbrBlock.fadeWithAlpha), code = why, args = why == null ? null : new[] { BakeKinds.MainColor.ToString() } });
                    return false;
                }
                plan.color *= plan.opacity;
                if (!holes) return true;
                // Brightness 0 where alpha is 0: lerp(color, 0, 1 − alpha) = color · alpha. Last, after the source's own adjustments.
                var ops = plan.adjust != null ? new List<ColorOp>(plan.adjust.ops) : new List<ColorOp>();
                ops.Add(new ColorOp { kind = ColorOpKind.Brightness, amount = 0f, mask = ScalarInput.From(plan.map, 3, -1f, 1f) });
                plan.adjust = new AdjustBlock { ops = ops };
                var merged = new ReportEntry { grade = Grade.Baked, field = F.PbrFadeSplit, member = nameof(PbrBlock.fadeWithAlpha), code = "merged" };
                r.report.Add(merged);
                plan.merged.Add(merged);
                return true;
            }

            // ── Cloth ──

            /// <summary>The texture's RGB multiplies the sheen color, so it goes in white and the color is written last. Without a sheen in the source the specular color becomes it.</summary>
            ColorValue? Sheen(UnityWriter w, Shine shine, BasePlan plan, int mark)
            {
                if (!(m.pbr?.sheen is ColorValue sheen)) return null;
                foreach (var e in Since(mark).Where(e => e.field == F.PbrSheen && e.grade == Grade.Dropped)) r.report.Remove(e);
                if (shine.flow != null)
                {
                    // A metallic texture would have been worked into the base color: cloth has no metal.
                    shine.flow = null; plan.flow = null;
                    w.Lost(F.PbrMetallic, nameof(PbrBlock.metallic));
                }
                shine.f0 = new[] { ScalarInput.Const(1f), ScalarInput.Const(1f), ScalarInput.Const(1f) };
                shine.f0Map = null;
                w.Kept(F.PbrSheen, nameof(PbrBlock.sheen), "_SpecColor");
                return sheen;
            }

            /// <summary>What the writer said of metal and specular color, which cloth does not have.</summary>
            void ClothWorkflow(int mark, bool sheen)
            {
                bool noMetal = m.pbr == null || m.pbr.workflow == PbrWorkflow.Metallic && m.pbr.metallic.IsConstant && m.pbr.metallic.Constant == 0f;
                foreach (var e in Since(mark).Where(e => e.grade == Grade.Exact && (e.field == F.PbrMetallic || e.field == F.PbrSpecularWorkflow)))
                {
                    if (e.field == F.PbrMetallic && noMetal) continue;
                    if (sheen) { e.grade = Grade.Dropped; e.code = "notInTarget"; }
                    else { e.grade = Grade.Approx; e.code = "shadingClose"; }
                }
            }

            // ── Parallax ──

            /// <summary>Traced in steps into the surface, from its top, and up to .25 deep: Standard's writer clamps at .08 and judges the center by .5, so that is said again here.</summary>
            void Height(UnityWriter w)
            {
                int mark = r.report.Count;
                w.Height();
                var added = Since(mark);
                var depth = added.FirstOrDefault(e => e.field == F.Height && e.member == nameof(HeightBlock.amplitude));
                if (depth == null) return;
                var h = m.height; var map = h.map;
                float amplitude = h.amplitude, center = h.center;
                if (map.times == null && map.scale > 0f && map.offset >= 0f && map.scale + map.offset <= 1f) { amplitude *= map.scale; center = (center - map.offset) / map.scale; }
                float value = Mathf.Clamp(amplitude, 0.005f, 0.25f);
                t.SetFloat("_Parallax", value);
                depth.grade = value == amplitude ? Grade.Exact : Grade.Approx;
                depth.code = value == amplitude ? null : "clamped";
                foreach (var e in added.Where(e => e.field == F.Height && (e.member == nameof(HeightBlock.center) || e.member == nameof(HeightBlock.steepParallax)))) r.report.Remove(e);
                if (Mathf.Abs(center - 1f) > 1e-3f) w.Near(F.Height, nameof(HeightBlock.center), null, "heightCenter");
                if (!h.steepParallax) w.Near(F.Height, nameof(HeightBlock.steepParallax), null, "heightSteps");
            }

            // ── Light ──

            /// <summary>Light Volumes are built in. LTCGI needs its package, without which the shader does not compile with it on.</summary>
            void Light(UnityWriter w, int mark)
            {
                foreach (var e in Since(mark).Where(e => e.field == F.None && (e.member == nameof(ExtraBlock.lightVolumes) || e.member == nameof(ExtraBlock.ltcgi)))) r.report.Remove(e);
                bool volumes = m.extra.lightVolumes == true;
                t.SetInt("_VRCLV", volumes ? 1 : 0);
                if (volumes) w.Kept(F.None, nameof(ExtraBlock.lightVolumes), "_VRCLV");
                if (m.extra.ltcgi != true) return;
                if (HasLtcgi) { t.SetInt("_LTCGI", 1); w.Kept(F.None, nameof(ExtraBlock.ltcgi), "_LTCGI"); }
                else w.Lost(F.None, nameof(ExtraBlock.ltcgi), code: "ltcgiMissing");
            }

            /// <summary>The settings of a Filamented source go back in as they were.</summary>
            void Own()
            {
                if (!(m.native?.familyData is FilamentedOwn own)) return;
                foreach (var p in own.props) if (t.Has(p.name)) t.SetNative(p);
                foreach (var note in own.notes) m.extra.unsupported.Remove(note);
            }
        }
    }
}
