using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    internal sealed partial class GenericFamily
    {
        /// <summary>Same name and type first, then what the model holds for the slots the names tell. Reads model.native for the first, the only writer that may.</summary>
        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => new Writer(model, target, options, result).Run();

        /// <summary>The switch is _EMISSION where the shader has it; without it, or when the shader's own settings turn it on again, the color has to keep it dark.</summary>
        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant)
        {
            var shader = target.Material.shader; var to = ShaderProfile.Of(shader);
            string color = to[Slot.EmissionColor], mapName = to[Slot.EmissionMap], strength = to[Slot.EmissionStrength], main = to[Slot.BaseMap];
            // A texture alone would light up.
            if (color == null || !UnityWriter.Dark(dark, out var map, out var value) || map != null && mapName == null || !UnityWriter.Fits(map, main != null ? LilUv.Of(target, main) : new UvTransform())) return false;
            target.SetColor(color, value, 1f);
            if (strength != null) target.SetFloat(strength, 1f);
            if (map != null) target.SetTexture(mapName, map);
            bool switches = Declares(shader, "_EMISSION");
            if (switches) target.SetKeyword("_EMISSION", !dark.off);
            to.ApplyDrawers(target);
            target.Material.globalIlluminationFlags = DarkFlags(dark, ActivePipeline.Current == PipelineMask.Urp);
            Validate(target.Material);
            if (!switches || target.Keyword("_EMISSION")) target.SetColor(color, ColorValue.Black, 1f);
            return true;
        }

        sealed class Writer
        {
            readonly MaterialModel m;
            readonly IMaterialAccess t;
            readonly WriteOptions o;
            readonly WriteResult res;
            readonly ShaderProfile to;
            readonly UnityWriter w;
            readonly SurfaceMode mode;
            readonly UvTransform uv;
            readonly Matrix4x4 uvMatrix;
            readonly bool lit;
            EmissionBlock emitted;

            public Writer(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
            {
                m = model; t = target; o = options; res = result;
                to = ShaderProfile.Of(target.Material.shader);
                mode = UnityWriter.ModeOf(model);
                w = new UnityWriter(model, target, mode, options, result);
                uv = w.uv; uvMatrix = BakeJobs.Matrix(uv);
                lit = (to.shaderName ?? "").IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) < 0;
            }

            bool Blends => mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout;
            bool HasEmission => to[Slot.EmissionColor] != null || to[Slot.EmissionMap] != null;

            public void Run()
            {
                CopyByName();
                var plan = w.PlanBase(true, !HasEmission && !lit, m.surface.mode == SurfaceMode.PremultipliedTexture);
                bool inAlpha = Shine(plan);
                Base(plan, inAlpha);
                Normal();
                Emission();
                Height();
                Surface();
                w.LoseRest(lit);
                w.LostIf(m.normal?.second != null, ModelField.NormalSecond);
                res.finish = Finish;
            }

            // ── Report ──

            void Off(BakeKinds kind, ModelField field, string member, Grade grade = Grade.Dropped) =>
                res.report.Add(new ReportEntry { grade = grade, field = field, member = member, code = "bakeOff", args = new[] { kind.ToString() } });

            static void Failed(ReportEntry entry, BakeHandle handle) { entry.grade = Grade.Dropped; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

            // ── Textures ──

            static TexInput Live(TexInput x) => x != null && x.texture != null ? x : null;

            static ScalarInput Live(ScalarInput v)
            {
                if (v == null) return null;
                if (Live(v.tex) == v.tex && (v.times == null || Live(v.times) == v.times)) return v;
                return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
            }

            static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

            static bool Same(Matrix4x4 a, Matrix4x4 b)
            {
                for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
                return true;
            }

            /// <summary>The texture can go into the slot as it is: same UV set and the same place on it as the main texture.</summary>
            bool Direct(TexInput x) => x != null && x.texture != null && x.uv == UvSource.Uv0 && x.slice < 0 && Same(BakeJobs.UvMatrix(x, uv), uvMatrix);

            static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

            /// <summary>Channel c of its texture with a multiplier k, nothing else.</summary>
            static bool Reads(ScalarInput v, int c, out float k)
            {
                k = v == null ? 1f : v.scale;
                return v?.tex != null && v.SingleChannel == c && v.offset == 0f && v.times == null && v.scale > 0f && v.scale <= 1f;
            }

            static Vector4 Rest(BakeHandle h)
            {
                var k = h.IsConstant ? h.Constant : Vector4.one;
                for (int i = 0; i < 4; i++)
                {
                    if (h.Remaining?[i] != null) k[i] *= h.Remaining[i].Scale * h.Remaining[i].Scale2;
                    if (i < 3) k[i] *= h.HdrScale[i];
                }
                return k;
            }

            BakeRequest Bake(BakeJob job, string property, BakeKinds kind, ModelField field, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, bool canScale = false)
            {
                var request = new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, apply = apply, slot = new TargetSlot { ReadsChannels = reads, CanScale = canScale } };
                res.bakes.Add(request);
                return request;
            }

            static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

            // ── Same name, same type ──

            void CopyByName()
            {
                if (m.native == null) return;
                foreach (var p in m.native.props)
                {
                    if (ShaderProfile.IsInternal(p.name) || ShaderProfile.IsRenderState(p.name) || to.Owns(p.name) || !to.Has(p.name)) continue;
                    if (t.SetNative(p)) res.copied.Add(p.name);
                }
                if (res.copied.Count > 0)
                    res.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "sameName", property = string.Join(", ", res.copied), args = new[] { res.copied.Count.ToString() } });
            }

            // ── Base color ──

            void Base(BasePlan plan, bool inAlpha)
            {
                string map = to[Slot.BaseMap], color = to[Slot.BaseColor];
                if (map != null) { w.WriteBase(plan, map, color, inAlpha); return; }
                if (color != null) { t.SetColor(color, plan.color, plan.opacity); w.Kept(ModelField.BaseColor, nameof(BaseBlock.color), color); }
                else w.LostIf(!plan.color.Equals(ColorValue.White), ModelField.BaseColor, nameof(BaseBlock.color));
                w.LostIf(plan.map != null, ModelField.BaseMap, nameof(BaseBlock.map));
            }

            // ── Metallic, smoothness, specular, occlusion ──

            /// <summary>What each part is in the model, after the workflow of the target.</summary>
            Dictionary<Part, ScalarInput> _parts;
            ScalarInput[] _f0;

            /// <summary>Returns whether smoothness stays in the alpha of the main texture.</summary>
            bool Shine(BasePlan plan)
            {
                _parts = new Dictionary<Part, ScalarInput>();
                var ao = Live(m.occlusion);
                if (ao != null && !(ao.IsConstant && ao.Constant >= 0.999f)) _parts[Part.Occlusion] = ao;
                if (m.pbr == null && m.blinnPhong == null) return false;
                bool spec = to[Slot.Specular] != null || to.MapOf(Part.Specular) != null, metal = to[Slot.Metallic] != null || to.MapOf(Part.Metallic) != null;
                bool smooth = to[Slot.Smoothness] != null || to[Slot.Roughness] != null || to.MapOf(Part.Smoothness) != null || to.MapOf(Part.Roughness) != null;
                if (!spec && !metal && !smooth)
                {
                    if (m.pbr != null) { w.Lost(m.pbr.workflow == PbrWorkflow.Metallic ? ModelField.PbrMetallic : ModelField.PbrSpecularWorkflow); w.Lost(ModelField.PbrSmoothness); }
                    w.LostIf(m.blinnPhong != null, ModelField.BlinnPhong);
                    return false;
                }
                var s = w.Shines(spec && (!metal || UnityWriter.NeedsSpecular(m)), plan);
                if (s.flow != null)
                {
                    // The bake that turns one workflow into the other gives Standard's layout; only the base color takes it.
                    plan.flow = null;
                    w.Near(s.specular ? ModelField.PbrSpecularWorkflow : ModelField.PbrMetallic, null, null, "workflow");
                }
                if (s.specular) _f0 = s.f0; else _parts[Part.Metallic] = s.metallic;
                var gloss = Live(s.smoothness);
                if (!OnUv0(gloss)) { w.Near(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), null, "uvSet"); gloss = ScalarInput.Const(Middle(gloss)); }
                _parts[Part.Smoothness] = gloss;
                if (Has("_SpecularHighlights")) w.Switch("_SpecularHighlights", s.highlight, ModelField.PbrHighlight, nameof(PbrBlock.highlight));
                string reflections = Has("_GlossyReflections") ? "_GlossyReflections" : Has("_EnvironmentReflections") ? "_EnvironmentReflections" : null;
                if (reflections != null) w.Switch(reflections, s.environment, ModelField.PbrEnvironment, nameof(PbrBlock.environment));

                // Smoothness in the alpha of the main texture, where the target can take it from there.
                bool inAlpha = Has("_SmoothnessTextureChannel") && plan.map != null && !plan.Bakes && (plan.ignoreMapAlpha || !Blends) && Reads(gloss, 3, out _) && gloss.tex.texture == plan.map.texture;
                if (Has("_SmoothnessTextureChannel")) t.SetFloat("_SmoothnessTextureChannel", inAlpha ? 1f : 0f);
                if (inAlpha)
                {
                    string scale = Has("_GlossMapScale") ? "_GlossMapScale" : to[Slot.Smoothness];
                    if (scale != null) t.SetFloat(scale, gloss.scale);
                    w.Kept(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), scale);
                    _parts.Remove(Part.Smoothness);
                }
                Parts();
                return inAlpha;
            }

            /// <summary>Render states and switches are numbers: a property of that name of another type is something else (VRChat Toon's _ColorMask is a texture).</summary>
            bool Has(string property) => to.Property(property)?.IsNumber == true;

            ScalarInput PartIn(Part part, int channel)
            {
                if (part == Part.Specular) return _f0?[Mathf.Min(channel, 2)];
                if (part == Part.Roughness) return _parts.TryGetValue(Part.Smoothness, out var g) ? Invert(g) : null;
                return _parts.TryGetValue(part, out var v) ? v : null;
            }

            static ScalarInput Invert(ScalarInput v) => v.times != null ? null : new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = -v.scale, offset = 1f - v.offset, clamp01 = v.clamp01, sourceProperty = v.sourceProperty };

            static ModelField FieldOf(Part part) => part == Part.Metallic ? ModelField.PbrMetallic : part == Part.Specular ? ModelField.PbrSpecularWorkflow : part == Part.Occlusion ? ModelField.Occlusion : ModelField.PbrSmoothness;
            static string MemberOf(Part part) => part == Part.Metallic ? nameof(PbrBlock.metallic) : part == Part.Specular ? nameof(PbrBlock.specular) : part == Part.Occlusion ? null : nameof(PbrBlock.smoothness);

            /// <summary>Its number property, set to what multiplies a texture, or to the value itself.</summary>
            string ValueOf(Part part) => part == Part.Metallic ? to[Slot.Metallic] : part == Part.Smoothness ? to[Slot.Smoothness] : part == Part.Roughness ? to[Slot.Roughness] : part == Part.Occlusion ? to[Slot.OcclusionStrength] : to[Slot.Specular];

            void Value(Part part, ScalarInput v, bool viaMap)
            {
                string name = ValueOf(part);
                if (name == null)
                {
                    // Smoothness can stand as roughness, and the other way round.
                    if (part == Part.Smoothness && to[Slot.Roughness] != null && !viaMap) { Value(Part.Roughness, Invert(v) ?? ScalarInput.Const(1f - Middle(v)), false); return; }
                    if (!viaMap && !(part == Part.Occlusion)) w.Lost(FieldOf(part), MemberOf(part));
                    return;
                }
                if (part == Part.Specular)
                {
                    t.SetColor(name, viaMap ? ColorValue.White : new ColorValue(Middle(_f0[0]), Middle(_f0[1]), Middle(_f0[2])), 1f);
                    w.Kept(ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specular), name);
                    return;
                }
                // With a texture, the number multiplies it, or does nothing (Standard); 1 is right for both.
                float value = viaMap ? 1f : part == Part.Occlusion ? 1f : Middle(v);
                t.SetFloat(name, value);
                if (viaMap || v.IsConstant) w.Kept(FieldOf(part), MemberOf(part), name); else w.Near(FieldOf(part), MemberOf(part), name, "average");
            }

            /// <summary>Can stand as a number without a texture. Occlusion can't: without a texture there is nothing to darken.</summary>
            bool AsNumber(Part part) => part == Part.Specular ? to[Slot.Specular] != null : part != Part.Occlusion && ValueOf(part) != null;

            /// <summary>Channel c of its texture and a multiplier; occlusion as lerp(1, c, k), the way its strength works.</summary>
            static bool ReadsPart(Part part, ScalarInput v, int c, out float k)
            {
                if (part == Part.Occlusion && v?.tex != null && v.SingleChannel == c && v.times == null && v.scale > 0f && v.scale <= 1f && Mathf.Abs(v.scale + v.offset - 1f) < 1e-4f) { k = v.scale; return true; }
                return Reads(v, c, out k);
            }

            /// <summary>Every texture of numbers the target has: the original when all of it is where the target looks, otherwise a new one; the rest as numbers.</summary>
            void Parts()
            {
                var done = new HashSet<Part>();
                foreach (var map in to.maps)
                {
                    var inputs = new ScalarInput[4];
                    for (int c = 0; c < 4; c++) if (map.channels[c] != Part.None) inputs[c] = PartIn(map.channels[c], c);
                    if (Enumerable.Range(0, 4).All(c => inputs[c] == null || inputs[c].IsConstant && AsNumber(map.channels[c]))) continue;
                    var parts = Enumerable.Range(0, 4).Where(c => inputs[c] != null).Select(c => map.channels[c]).Distinct().ToList();
                    if (parts.Any(done.Contains)) continue;
                    foreach (var part in parts) done.Add(part);

                    TexInput first = null;
                    bool direct = Enumerable.Range(0, 4).All(c => inputs[c] == null || ReadsPart(map.channels[c], inputs[c], c, out _) && Direct(inputs[c].tex) && (first ??= inputs[c].tex).texture == inputs[c].tex.texture);
                    if (direct)
                    {
                        t.SetTexture(map.property, first);
                        foreach (var part in parts) { Value(part, null, true); if (ValueOf(part) == null) w.Kept(FieldOf(part), MemberOf(part), map.property); }
                        for (int c = 0; c < 4; c++)
                            if (inputs[c] != null && map.channels[c] != Part.Specular && ReadsPart(map.channels[c], inputs[c], c, out float k) && k != 1f && ValueOf(map.channels[c]) is string scale) t.SetFloat(scale, k);
                        continue;
                    }
                    if (!Enumerable.Range(0, 4).All(c => OnUv0(inputs[c]))) { foreach (var part in parts) w.Lost(FieldOf(part), MemberOf(part), code: "uvSet"); continue; }
                    if (!o.CanBake(BakeKinds.Masks))
                    {
                        foreach (var part in parts) { Value(part, PartIn(part, 0), false); Off(BakeKinds.Masks, FieldOf(part), MemberOf(part), Grade.Approx); }
                        continue;
                    }
                    var notes = parts.Select(part => w.Kept(FieldOf(part), MemberOf(part), map.property)).ToList();
                    var mask = (ColorWriteMask)0;
                    for (int c = 0; c < 4; c++) if (inputs[c] != null) mask |= Only(c);
                    var kind = parts.Contains(Part.Specular) ? OutKind.ColorAlpha : OutKind.Data;
                    // A result that is one color everywhere can go into the numbers when every part has one; otherwise it stays a small texture.
                    bool numbers = parts.All(AsNumber);
                    foreach (var part in parts) if (ValueOf(part) is string name) { if (part == Part.Specular) t.SetColor(name, ColorValue.White, 1f); else t.SetFloat(name, numbers ? Middle(PartIn(part, 0)) : 1f); }
                    Bake(BakeJobs.Pack(inputs[0], inputs[1], inputs[2], inputs[3], uv, uvMatrix, kind), map.property, BakeKinds.Masks, FieldOf(parts[0]), mask, !numbers ? null : (x, h) =>
                    {
                        if (h.Error != null) { foreach (var n in notes) Failed(n, h); return; }
                        x.SetBaked(map.property, h.IsConstant ? null : h.Texture);
                        if (h.IsConstant && parts.Contains(Part.Specular)) x.SetColor(to[Slot.Specular], new ColorValue(h.Constant.x, h.Constant.y, h.Constant.z), 1f);
                        for (int c = 0; c < 4; c++)
                        {
                            if (inputs[c] == null || map.channels[c] == Part.Specular || !(ValueOf(map.channels[c]) is string name)) continue;
                            x.SetFloat(name, h.IsConstant ? h.Constant[c] : 1f);
                        }
                    });
                }
                foreach (var part in new[] { Part.Metallic, Part.Smoothness })
                    if (!done.Contains(part) && _parts.TryGetValue(part, out var v) && v != null) Value(part, v, false);
                if (_f0 != null && !done.Contains(Part.Specular)) Value(Part.Specular, null, false);
                if (_parts.ContainsKey(Part.Occlusion) && !done.Contains(Part.Occlusion) && to.MapOf(Part.Occlusion) == null) w.Lost(ModelField.Occlusion);
            }

            // ── Normal, height ──

            void Normal()
            {
                var first = m.normal?.first; var map = Live(first?.map);
                if (map == null) return;
                string name = to[Slot.NormalMap], scaleName = to[Slot.NormalScale];
                if (name == null || !lit) { w.Lost(ModelField.NormalMap); return; }
                if (name == "_BumpMap" && (scaleName == null || scaleName == "_BumpScale")) { w.Normal(scaleName != null); return; }
                if (map.uv != UvSource.Uv0 || !OnUv0(first.mask)) { w.Lost(ModelField.NormalMap, code: "uvSet"); return; }
                bool plain = first.mask == null && (scaleName != null || first.scale == 1f);
                if (scaleName != null) t.SetFloat(scaleName, first.scale);
                if (plain && Direct(map))
                {
                    t.SetTexture(name, map);
                    w.Kept(ModelField.NormalMap, nameof(NormalLayer.map), name);
                    if (scaleName != null) w.Kept(ModelField.NormalMap, nameof(NormalLayer.scale), scaleName);
                    return;
                }
                if (!o.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, ModelField.NormalMap, nameof(NormalLayer.map)); return; }
                var block = new NormalBlock { first = new NormalLayer { map = map, scale = first.scale, mask = Live(first.mask) }, srpScale = m.normal.srpScale };
                Bake(BakeJobs.Normal(block, uv, uvMatrix), name, BakeKinds.Normal, ModelField.NormalMap, ColorWriteMask.All, (x, h) =>
                {
                    if (h.Error != null) return;
                    x.SetBaked(name, h.IsConstant ? null : h.Texture);
                    if (scaleName != null) x.SetFloat(scaleName, 1f);
                });
            }

            void Height()
            {
                var h = m.height; var map = Live(h?.map);
                if (map == null || map.IsConstant || h.amplitude == 0f) return;
                string name = to[Slot.HeightMap], amount = to[Slot.Height];
                if (name == null || !lit) { w.Lost(ModelField.Height); return; }
                if (name == "_ParallaxMap" && amount == "_Parallax") { w.Height(); return; }
                if (amount != null) { t.SetFloat(amount, h.amplitude); w.Kept(ModelField.Height, nameof(HeightBlock.amplitude), amount); }
                // A height map is gray: R, G and B are the same one. Only the alpha is another.
                int channel = to.ChannelOf(Slot.HeightMap), from = map.SingleChannel;
                bool same = from == channel || from >= 0 && from < 3 && channel < 3;
                if (Reads(map, from, out float k) && k == 1f && same && Direct(map.tex)) { t.SetTexture(name, map.tex); w.Kept(ModelField.Height, nameof(HeightBlock.map), name); return; }
                if (!OnUv0(map)) { w.Lost(ModelField.Height, code: "uvSet"); return; }
                if (!o.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, ModelField.Height, nameof(HeightBlock.map)); return; }
                Bake(BakeJobs.Pack(map, map, map, channel == 3 ? map : null, uv, uvMatrix), name, BakeKinds.Masks, ModelField.Height, ColorWriteMask.All, null);
            }

            // ── Emission ──

            void Emission()
            {
                string color = to[Slot.EmissionColor], mapName = to[Slot.EmissionMap], strength = to[Slot.EmissionStrength];
                if (color != null) t.SetColor(color, ColorValue.Black, 1f);
                var list = new List<(EmissionBlock e, int i)>();
                for (int i = 0; i < m.emissions.Count; i++)
                {
                    var e = m.emissions[i];
                    float k = e.strength * (e.blink?.max ?? 1f);
                    if (e.color.IsBlack || k <= 0f) continue;
                    if (Live(e.map) != null && e.map.uv != UvSource.Uv0 || !OnUv0(e.mask)) { w.Lost(ModelField.Emission, null, i, "uvSet"); continue; }
                    w.LostIf(e.blink != null, ModelField.EmissionBlink, null, i);
                    w.LostIf(e.colorOverTime != null, ModelField.Emission, nameof(EmissionBlock.colorOverTime), i);
                    w.LostIf(e.fluorescence > 0f, ModelField.Emission, nameof(EmissionBlock.fluorescence), i);
                    list.Add((new EmissionBlock { color = e.color * k, map = Live(e.map), useMapAlpha = e.useMapAlpha && Live(e.map) != null, mask = Live(e.mask), albedoTint = e.albedoTint, fadeWithAlpha = e.fadeWithAlpha, gi = e.gi }, i));
                }
                if (list.Count == 0) return;
                if (!HasEmission)
                {
                    // An unlit target has it in its base color already (PlanBase).
                    if (lit) foreach (var (_, i) in list) w.Lost(ModelField.Emission, null, i);
                    return;
                }
                if (color == "_EmissionColor" && mapName == "_EmissionMap" && strength == null) { w.Emission(UnityWriter.Fades(m)); emitted = w.emitted; return; }
                if (strength != null) t.SetFloat(strength, 1f);
                var (first, at) = list[0];
                bool plain = list.Count == 1 && first.mask == null && !first.useMapAlpha && first.albedoTint == 0f;
                if (plain && (first.map == null || mapName != null && Direct(first.map)) && (color != null || first.map != null && first.color.Equals(ColorValue.White)))
                {
                    if (color != null) { t.SetColor(color, first.color, 1f); w.Kept(ModelField.Emission, nameof(EmissionBlock.color), color, at); }
                    if (first.map != null) { t.SetTexture(mapName, first.map); w.Kept(ModelField.Emission, nameof(EmissionBlock.map), mapName, at); }
                    emitted = first;
                    return;
                }
                if (mapName == null || !o.CanBake(BakeKinds.Emission))
                {
                    if (mapName != null) foreach (var (_, i) in list) Off(BakeKinds.Emission, ModelField.Emission, null);
                    else foreach (var (_, i) in list) w.Lost(ModelField.Emission, null, i);
                    return;
                }
                var notes = list.Select(x => w.Kept(ModelField.Emission, null, mapName, x.i)).ToList();
                emitted = first;
                Bake(BakeJobs.EmissionStack(list.Select(x => x.e).ToList(), m.baseColor, uv, uvMatrix), mapName, BakeKinds.Emission, ModelField.Emission, ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue, (x, h) =>
                {
                    if (h.Error != null) { foreach (var n in notes) Failed(n, h); return; }
                    var k = Rest(h);
                    x.SetBaked(mapName, h.IsConstant ? null : h.Texture);
                    if (color != null) x.SetColor(color, new ColorValue(k.x, k.y, k.z), 1f);
                }, color != null);
            }

            // ── Render state ──

            void Surface()
            {
                var s = m.surface;
                bool clips = s.cutoff != null, blendProps = Has("_SrcBlend") && Has("_DstBlend");
                string cutoff = to[Slot.Cutoff];
                if (clips && cutoff != null) { t.SetFloat(cutoff, s.cutoff.Value); w.Kept(ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff), cutoff); }
                else if (clips && !Declares(t.Material.shader, "_ALPHATEST_ON")) w.Lost(ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff));
                if (Has("_AlphaClip")) t.SetFloat("_AlphaClip", clips ? 1f : 0f);
                if (Has("_Surface")) t.SetFloat("_Surface", Blends ? 1f : 0f);
                if (Has("_Blend")) t.SetFloat("_Blend", mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive ? 2f : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x ? 3f : mode == SurfaceMode.PremultipliedTexture ? 1f : 0f);
                if (Has("_Mode")) t.SetFloat("_Mode", Blends ? (UnityWriter.Fades(m) ? 2f : 3f) : clips ? 1f : 0f);
                if (blendProps)
                {
                    var src = Blends ? s.srcColor : BlendMode.One; var dst = Blends ? s.dstColor : BlendMode.Zero;
                    t.SetFloat("_SrcBlend", (float)src); t.SetFloat("_DstBlend", (float)dst);
                    if (Has("_SrcBlendAlpha")) t.SetFloat("_SrcBlendAlpha", (float)(Blends ? s.srcAlpha : BlendMode.One));
                    if (Has("_DstBlendAlpha")) t.SetFloat("_DstBlendAlpha", (float)(Blends ? s.dstAlpha : BlendMode.Zero));
                    if (Has("_BlendOp")) t.SetFloat("_BlendOp", (float)s.colorOp);
                    if (Blends) w.Kept(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SrcBlend");
                }
                else if (Has("_Surface") && Has("_Blend") && mode != SurfaceMode.Custom) { if (Blends) w.Kept(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Surface"); }
                else if (Blends) w.LoseBlend();
                bool canBlend = blendProps || Has("_Surface") || Has("_Mode") || to.renderType == "Transparent" || to.queue >= 2500;
                if (Blends && !canBlend) res.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "surfaceFixed" });
                if (Has("_ZWrite")) t.SetFloat("_ZWrite", s.zWrite ?? !Blends ? 1f : 0f);
                if (Has("_ZTest")) t.SetFloat("_ZTest", (float)s.zTest); else w.LostIf(s.zTest != CompareFunction.LessEqual, ModelField.None, nameof(SurfaceBlock.zTest));
                if (Has("_ColorMask")) t.SetFloat("_ColorMask", (float)s.colorMask); else w.LostIf(s.colorMask != ColorWriteMask.All, ModelField.None, nameof(SurfaceBlock.colorMask));
                if (Has("_AlphaToMask")) t.SetFloat("_AlphaToMask", s.alphaToMask ? 1f : 0f);
                var st = s.stencil;
                if (st != null && !st.IsDefault)
                {
                    if (!Has("_StencilRef")) w.Lost(ModelField.SurfaceStencil);
                    else
                    {
                        t.SetFloat("_StencilRef", st.reference);
                        if (Has("_StencilReadMask")) t.SetFloat("_StencilReadMask", st.readMask);
                        if (Has("_StencilWriteMask")) t.SetFloat("_StencilWriteMask", st.writeMask);
                        if (Has("_StencilComp")) t.SetFloat("_StencilComp", (float)st.compare);
                        if (Has("_StencilPass")) t.SetFloat("_StencilPass", (float)st.pass);
                        if (Has("_StencilFail")) t.SetFloat("_StencilFail", (float)st.fail);
                        if (Has("_StencilZFail")) t.SetFloat("_StencilZFail", (float)st.zFail);
                        w.Kept(ModelField.SurfaceStencil, null, "_StencilRef");
                    }
                }
                string cull = to[Slot.Cull];
                if (cull != null) t.SetFloat(cull, (float)s.cull);
                if (s.cull != CullMode.Back) { if (cull != null) w.Kept(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), cull); else w.Lost(ModelField.SurfaceCull, nameof(SurfaceBlock.cull)); }
                w.LostIf(s.dither, ModelField.SurfaceDither);
                w.LostIf(s.backFace != null && s.cull != CullMode.Back, ModelField.SurfaceBackFace);
                w.LostIf(s.depthPrepass, ModelField.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
                w.LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, ModelField.None, nameof(SurfaceBlock.offsetUnits));
                w.LoseCasterBias();

                int standard = StandardQueue(Blends ? SurfaceMode.Transparent : mode);
                t.SetQueue(standard == to.queue && s.queueOffset == 0 ? -1 : standard + s.queueOffset);
                if (s.queueOffset != 0) w.Kept(ModelField.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
            }

            // ── After the textures ──

            void Keyword(IMaterialAccess x, string keyword, bool on) { if (Declares(x.Material.shader, keyword)) x.SetKeyword(keyword, on); }

            void Finish(IMaterialAccess x)
            {
                bool clips = m.surface.cutoff != null;
                Keyword(x, "_ALPHATEST_ON", clips);
                Keyword(x, "_SURFACE_TYPE_TRANSPARENT", Blends);
                Keyword(x, "_ALPHABLEND_ON", Blends && UnityWriter.Fades(m));
                Keyword(x, "_ALPHAPREMULTIPLY_ON", Blends && !UnityWriter.Fades(m));
                Keyword(x, "_NORMALMAP", to[Slot.NormalMap] != null && HasTexture(x, to[Slot.NormalMap]));
                Keyword(x, "_METALLICGLOSSMAP", to.MapOf(Part.Metallic) is PackedMap metal && HasTexture(x, metal.property));
                Keyword(x, "_SPECGLOSSMAP", to.MapOf(Part.Specular) is PackedMap spec && HasTexture(x, spec.property));
                Keyword(x, "_OCCLUSIONMAP", to.MapOf(Part.Occlusion) is PackedMap ao && HasTexture(x, ao.property));
                Keyword(x, "_PARALLAXMAP", to[Slot.HeightMap] != null && HasTexture(x, to[Slot.HeightMap]));
                Keyword(x, "_EMISSION", emitted != null);
                to.ApplyDrawers(x);
                x.Material.globalIlluminationFlags = EmissionFlags(emitted, ActivePipeline.Current == PipelineMask.Urp);
                Validate(x.Material);
                NotWritten(x);
            }

            /// <summary>What the access left out because the shader has no such property of that type was not written, whatever the line said.</summary>
            void NotWritten(IMaterialAccess x)
            {
                if (!(x is LiveMaterialAccess a) || a.Undeclared.Count == 0) return;
                foreach (var entry in res.report)
                    if (entry.kind == ReportKind.Field && entry.property != null && entry.grade != Grade.Dropped && a.Undeclared.Contains(entry.property)) { entry.grade = Grade.Dropped; entry.code = "notInTarget"; }
            }
        }
    }
}
