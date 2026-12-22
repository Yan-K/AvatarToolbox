using System;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>Files = the many shaders of UnityChanToonShader 2.0, one for each combination. Srp = its shader for URP (and HDRP), which goes by keywords and lets every texture have its own ST. Uts3 = Unity Toon Shader: the same keywords, one shader for all pipelines, and the shadow and clipping textures go with the ST of the main texture.</summary>
    internal enum UtsKind { Files, Srp, Uts3 }

    /// <summary>Mask = "Clipping": cut out by the red of the Clipping Mask, what is left is opaque. Alpha = "TransClipping": cut out, and what is left is blended. Transparent = blended without an outline.</summary>
    internal enum UtsClip { None, Mask, Alpha, Transparent }

    /// <summary>The numbers of _StencilMode. Out = drawn where the number is not; Mask = writes the number.</summary>
    internal enum UtsStencil { Off, Out, Mask }

    /// <summary>What UTS2 says with the name of the file, and the others with properties and keywords (q13 §1.1, §4).</summary>
    internal sealed class UtsShape
    {
        public UtsKind kind;
        /// <summary>The Shading Grade Map workflow; otherwise Double Shade With Feather.</summary>
        public bool grade;
        public bool angelRing, outline, onlyOutline, tessellation;
        /// <summary>_OUTLINE_POS and _EMISSIVE_ANIMATION, as drawn.</summary>
        public bool fromPosition, animated;
        public UtsClip clip;
        public UtsStencil stencil;
        /// <summary>A stencil that is neither Out nor Mask; only the keyword shaders can have one.</summary>
        public bool ownStencil;

        public UtsShape Clone() => (UtsShape)MemberwiseClone();

        /// <summary>The queue of this kind of material (q13 §4.1, §4.2). The inspector of the URP shader leaves one that only clips at 2000.</summary>
        public int Queue => clip == UtsClip.Transparent ? 3000 : stencil == UtsStencil.Mask ? 2449 : stencil == UtsStencil.Out || clip != UtsClip.None && kind != UtsKind.Srp ? 2450 : 2000;

        /// <summary>Without the shift of the stencil: what a queue offset of the model counts from.</summary>
        public int PlainQueue => clip == UtsClip.Transparent ? 3000 : clip != UtsClip.None && kind != UtsKind.Srp ? 2450 : 2000;

        /// <summary>The queue the shader itself has. One pair of files says Transparent though it is TransClipping.</summary>
        public int OwnQueue => kind == UtsKind.Files && angelRing && !outline && clip == UtsClip.Alpha && stencil == UtsStencil.Off ? 3000 : Queue;

        // ── From a shader ──

        /// <summary>A file of UTS2, by its name.</summary>
        public static UtsShape OfFile(string name)
        {
            bool Is(string part) => name.IndexOf(part, StringComparison.Ordinal) >= 0;
            return new UtsShape
            {
                kind = UtsKind.Files, grade = Is("ShadingGradeMap"), angelRing = Is("AngelRing"), outline = !Is("NoOutline/"), onlyOutline = Is("OutlineObject"), tessellation = Is("Tessellation/"),
                clip = Is("_Transparent") ? UtsClip.Transparent : Is("_TransClipping") ? UtsClip.Alpha : Is("_Clipping") ? UtsClip.Mask : UtsClip.None,
                stencil = Is("_StencilOut") ? UtsStencil.Out : Is("_StencilMask") ? UtsStencil.Mask : UtsStencil.Off
            };
        }

        /// <summary>A shader made from one of UTS2, or one that is gone: by the properties it has.</summary>
        static UtsShape OfUnknownFile(IMaterialAccess s) => new UtsShape
        {
            kind = UtsKind.Files, grade = s.GetInt("_utsTechnique", 0) == 1, onlyOutline = s.GetInt("_utsTechnique", 0) == 2, angelRing = s.Has("_AngelRing"), outline = s.Has("_Outline_Width"), tessellation = s.Has("_TessEdgeLength"),
            clip = s.Has("_Tweak_transparency") ? UtsClip.Alpha : s.Has("_Clipping_Level") ? UtsClip.Mask : UtsClip.None
        };

        /// <param name="name">Of the shader; also for one that is gone. Null = not known.</param>
        /// <param name="drawn">By the keywords and passes, as it is drawn. False = by the properties, as the inspector would set them.</param>
        public static UtsShape Of(IMaterialAccess s, UtsKind kind, string name, bool drawn)
        {
            UtsShape shape;
            if (kind == UtsKind.Files)
            {
                shape = name != null && name.StartsWith(UtsShaders.Root, StringComparison.Ordinal) ? OfFile(name) : OfUnknownFile(s);
                shape.outline &= s.GetFloat("_Outline_Width", 0f) > 0f;
            }
            else
            {
                shape = new UtsShape { kind = kind, tessellation = name != null && name.IndexOf("Tessellation", StringComparison.Ordinal) >= 0 };
                bool Any(params string[] keywords) { foreach (string k in keywords) if (s.Keyword(k)) return true; return false; }
                // A material nobody has opened yet has no keywords at all.
                drawn &= Any("_SHADINGGRADEMAP", "_IS_CLIPPING_OFF", "_IS_CLIPPING_MODE", "_IS_CLIPPING_TRANSMODE", "_IS_TRANSCLIPPING_OFF", "_IS_TRANSCLIPPING_ON");
                int mode = s.GetInt("_ClippingMode", 0);
                shape.grade = drawn ? s.Keyword("_SHADINGGRADEMAP") : s.GetInt("_utsTechnique", 0) == 1;
                if (drawn) mode = shape.grade ? s.Keyword("_IS_TRANSCLIPPING_ON") ? 1 : 0 : s.Keyword("_IS_CLIPPING_TRANSMODE") ? 2 : s.Keyword("_IS_CLIPPING_MODE") ? 1 : 0;
                shape.clip = mode == 0 ? UtsClip.None : shape.grade || mode == 2 ? UtsClip.Alpha : UtsClip.Mask;
                if (s.GetInt("_TransparentEnabled", 0) != 0 && (!drawn || shape.clip == UtsClip.Alpha)) shape.clip = UtsClip.Transparent;
                shape.angelRing = shape.grade && s.GetFloat("_AngelRing", 0f) >= 0.5f;
                shape.outline = shape.clip != UtsClip.Transparent && s.GetFloat("_Outline_Width", 0f) > 0f;
                if (drawn) shape.outline &= !s.Keyword("_DISABLE_OUTLINE") && s.PassEnabled("SRPDefaultUnlit");
                if (drawn)
                {
                    var compare = (CompareFunction)s.GetInt("_StencilComp", 8); int pass = s.GetInt("_StencilOpPass", 0), fail = s.GetInt("_StencilOpFail", 0);
                    if (compare == CompareFunction.NotEqual && pass == 0 && fail == 0) shape.stencil = UtsStencil.Out;
                    else if (compare == CompareFunction.Always && pass == (int)StencilOp.Replace) shape.stencil = UtsStencil.Mask;
                    else shape.ownStencil = compare != CompareFunction.Disabled && (compare != CompareFunction.Always || pass != 0);
                }
                else shape.stencil = (UtsStencil)Mathf.Clamp(s.GetInt("_StencilMode", 0), 0, 2);
            }
            shape.fromPosition = drawn ? s.Keyword("_OUTLINE_POS") : s.GetInt("_OUTLINE", 0) == 1;
            shape.animated = drawn ? s.Keyword("_EMISSIVE_ANIMATION") : s.GetInt("_EMISSIVE", 0) == 1;
            return shape;
        }

        // ── From a model ──

        /// <summary>What a material needs. Transparent with an outline is TransClipping: the transparent kind has none.</summary>
        public static UtsShape For(MaterialModel m, UtsKind kind)
        {
            var mode = UnityWriter.ModeOf(m); var stencil = m.surface.stencil; var toon = m.lighting.model == LightingModel.Toon ? m.shade : null;
            var shape = new UtsShape { kind = kind, outline = m.outline?.width > 0f };
            shape.clip = mode == SurfaceMode.Opaque ? UtsClip.None : mode == SurfaceMode.Cutout || shape.outline ? UtsClip.Alpha : UtsClip.Transparent;
            if (stencil != null && !stencil.IsDefault)
            {
                shape.stencil = StencilOf(stencil);
                shape.ownStencil = shape.stencil == UtsStencil.Off;
            }
            if (toon == null) return shape;
            // The Shading Grade Map moves both borders. In the other workflow only the first step takes shadows, but with the Built-in pipeline Unity Toon Shader cuts out only the shadows of that one.
            bool map = toon.borderMapMode != BorderMapMode.MultiplyResult && toon.steps.Exists(x => x.borderMap != null && !x.borderMap.IsConstant && x.borderMap.tex?.texture != null);
            bool both = toon.ramp != null ? toon.ramp.receiveShadow > 0f : toon.steps.Count > 1 && toon.steps[1].receiveShadow > 0f;
            shape.grade = map || both && !(kind == UtsKind.Uts3 && shape.clip != UtsClip.None && ActivePipeline.Current == PipelineMask.BuiltIn);
            return shape;
        }

        public static UtsStencil StencilOf(StencilBlock s) =>
            s.compare == CompareFunction.Always && s.pass == StencilOp.Replace ? UtsStencil.Mask : s.compare == CompareFunction.NotEqual && s.pass == StencilOp.Keep ? UtsStencil.Out : UtsStencil.Off;

        // ── The file ──

        /// <summary>The closest combination there is a file for.</summary>
        public UtsShape AsFile()
        {
            var x = Clone();
            x.kind = UtsKind.Files; x.ownStencil = false;
            if (x.grade && x.clip == UtsClip.Mask) x.clip = UtsClip.Alpha;
            if (x.clip == UtsClip.Transparent) { x.outline = x.angelRing = false; if (x.stencil == UtsStencil.Mask) x.stencil = UtsStencil.Off; }
            if (!x.grade || x.stencil == UtsStencil.Mask) x.angelRing = false;
            return x;
        }

        /// <summary>Of a shape from <see cref="AsFile"/>.</summary>
        public string FileName => UtsShaders.Root + (outline ? "" : "NoOutline/") + (angelRing ? "AngelRing/" : "") + (outline ? "Toon_" : "ToonColor_") + (grade ? "ShadingGradeMap" : "DoubleShadeWithFeather")
            + (clip == UtsClip.Transparent ? "_Transparent" : clip == UtsClip.Alpha ? "_TransClipping" : clip == UtsClip.Mask ? "_Clipping" : "") + (stencil == UtsStencil.Mask ? "_StencilMask" : stencil == UtsStencil.Out ? "_StencilOut" : "");
    }

    /// <summary>What the inspectors of UTS2 and Unity Toon Shader set on every edit (q13 §4): render state, keywords, passes, tags and the queue, from the values a material has.</summary>
    internal static class UtsState
    {
        const string OutlinePass = "SRPDefaultUnlit";

        static readonly string[] s_keywords =
        {
            "_SHADINGGRADEMAP", "_IS_CLIPPING_OFF", "_IS_CLIPPING_MODE", "_IS_CLIPPING_TRANSMODE", "_IS_TRANSCLIPPING_OFF", "_IS_TRANSCLIPPING_ON", "_IS_OUTLINE_CLIPPING_NO", "_IS_OUTLINE_CLIPPING_YES",
            "_IS_ANGELRING_OFF", "_IS_ANGELRING_ON", "_DISABLE_OUTLINE", "UTS_RP_BUILTIN"
        };

        static readonly (string feather, string grade)[] s_borders =
        {
            ("_BaseColor_Step", "_1st_ShadeColor_Step"), ("_BaseShade_Feather", "_1st_ShadeColor_Feather"), ("_ShadeColor_Step", "_2nd_ShadeColor_Step"), ("_1st2nd_Shades_Feather", "_2nd_ShadeColor_Feather")
        };

        /// <param name="shape">Null = by the properties of the material (for a file of UTS2 by its shader).</param>
        /// <param name="queueOffset">How far the queue is from the one of its kind.</param>
        public static void Apply(IMaterialAccess t, UtsKind kind, UtsShape shape = null, int queueOffset = 0)
        {
            shape ??= UtsShape.Of(t, kind, t.ShaderName, false);
            t.SetInt("_utsTechnique", shape.onlyOutline ? 2 : shape.grade ? 1 : 0);
            // Both workflows have names of their own for the same borders; the inspector copies them.
            foreach (var (feather, grade) in s_borders)
                if (t.Has(feather) && t.Has(grade)) { if (shape.grade) t.SetFloat(feather, t.GetFloat(grade, 0f)); else t.SetFloat(grade, t.GetFloat(feather, 0f)); }
            if (t.Has("_Color") && t.Has("_BaseColor")) { var color = t.GetColor("_BaseColor", ColorValue.White, out float alpha); t.SetColor("_Color", color, alpha); }
            if (t.Has("_OUTLINE")) Switch(t, "_OUTLINE_NML", "_OUTLINE_POS", t.GetInt("_OUTLINE", 0) == 1);
            if (t.Has("_EMISSIVE")) Switch(t, "_EMISSIVE_SIMPLE", "_EMISSIVE_ANIMATION", t.GetInt("_EMISSIVE", 0) == 1);
            if (kind == UtsKind.Files)
            {
                // Below 2.09 the inspector takes _BaseMap for the main texture.
                if (t.Has("_utsVersion")) t.SetFloat("_utsVersion", 2.11f);
                t.SetQueue(shape.Queue + queueOffset);
                return;
            }

            bool transparent = shape.clip == UtsClip.Transparent, clips = shape.clip != UtsClip.None;
            t.SetInt("_TransparentEnabled", transparent ? 1 : 0);
            t.SetInt("_ClippingMode", !clips ? 0 : shape.grade || shape.clip == UtsClip.Mask ? 1 : 2);
            t.SetInt("_ZWriteMode", transparent ? 0 : 1);
            // Transparent has no outline: its pass draws the depth first.
            t.SetInt("_ZOverDrawMode", transparent ? 1 : 0); t.SetInt("_SPRDefaultUnlitColorMask", transparent ? 0 : 15); t.SetInt("_SRPDefaultUnlitColMode", (int)(transparent ? CullMode.Back : CullMode.Front));
            t.SetInt("_StencilMode", (int)shape.stencil);
            if (!shape.ownStencil)
            {
                bool mask = shape.stencil == UtsStencil.Mask;
                t.SetInt("_StencilComp", (int)(mask ? CompareFunction.Always : shape.stencil == UtsStencil.Out ? CompareFunction.NotEqual : CompareFunction.Disabled));
                t.SetInt("_StencilOpPass", (int)(mask ? StencilOp.Replace : StencilOp.Keep)); t.SetInt("_StencilOpFail", (int)(mask ? StencilOp.Replace : StencilOp.Keep));
            }

            foreach (string keyword in s_keywords) t.SetKeyword(keyword, false);
            if (shape.grade) { t.SetKeyword("_SHADINGGRADEMAP", true); t.SetKeyword(clips ? "_IS_TRANSCLIPPING_ON" : "_IS_TRANSCLIPPING_OFF", true); }
            else t.SetKeyword(!clips ? "_IS_CLIPPING_OFF" : shape.clip == UtsClip.Mask ? "_IS_CLIPPING_MODE" : "_IS_CLIPPING_TRANSMODE", true);
            t.SetKeyword(clips ? "_IS_OUTLINE_CLIPPING_YES" : "_IS_OUTLINE_CLIPPING_NO", true);
            // Unity Toon Shader has the second one only up to 0.12.
            if (shape.angelRing) t.SetKeyword("_IS_ANGELRING_ON", true); else if (GenericFamily.Declares(t.Material.shader, "_IS_ANGELRING_OFF")) t.SetKeyword("_IS_ANGELRING_OFF", true);
            // URP and HDRP switch the pass, the Built-in pipeline needs the keyword.
            bool pass = shape.outline || transparent;
            t.SetPass(OutlinePass, pass);
            if (kind == UtsKind.Uts3)
            {
                if (!pass) t.SetKeyword("_DISABLE_OUTLINE", true);
                if (ActivePipeline.Current == PipelineMask.BuiltIn) t.SetKeyword("UTS_RP_BUILTIN", true);
            }
            t.SetTag("RenderType", transparent ? "Transparent" : clips ? "TransparentCutOut" : "Opaque");
            t.SetTag("IgnoreProjection", transparent ? "True" : "False");
            t.SetInt("_AutoRenderQueue", queueOffset == 0 ? 1 : 0);
            t.SetQueue(queueOffset == 0 && shape.Queue == 2000 ? -1 : shape.Queue + queueOffset);
        }

        static void Switch(IMaterialAccess t, string off, string on, bool value) { t.SetKeyword(off, !value); t.SetKeyword(on, value); }

        /// <summary>For a material that only got textures: switches on what each of them needs to be seen, and without shadow textures the main one stands in, or the shadow is white. Call it before <see cref="Apply"/>.</summary>
        public static void Show(IMaterialAccess t, UtsKind kind)
        {
            bool Has(string texture) => t.GetTexture(texture, TexRole.Data, UvBase.Raw, false)?.texture != null;
            void On(string property) { if (t.Has(property)) t.SetFloat(property, 1f); }
            void White(string property) { if (t.GetColor(property, ColorValue.Black, out _).IsBlack) t.SetColor(property, ColorValue.White, 1f); }

            if (Has("_NormalMap")) { On("_Is_NormalMapToBase"); On("_Is_NormalMapToHighColor"); On("_Is_NormalMapToRimLight"); }
            if (Has("_MatCap_Sampler")) { On("_MatCap"); if (Has("_NormalMapForMatCap")) On("_Is_NormalMapForMatCap"); }
            if (Has("_Emissive_Tex")) White("_Emissive_Color");
            // A black color and a size of 0: both keep the highlight off.
            if (Has("_HighColor_Tex") || Has("_Set_HighColorMask")) { White("_HighColor"); if (t.GetFloat("_HighColor_Power", 0f) <= 0f) t.SetFloat("_HighColor_Power", 0.5f); }
            if (Has("_Set_RimLightMask")) On("_RimLight");
            if (Has("_AngelRing_Sampler")) On("_AngelRing");
            if (Has("_OutlineTex")) On("_Is_OutlineTex");
            if (!Has("_1st_ShadeMap")) On("_Use_BaseAs1st");
            if (!Has("_2nd_ShadeMap")) On("_Use_1stAs2nd");
            if (kind != UtsKind.Files && (Has("_ShadingGradeMap") || Has("_AngelRing_Sampler"))) t.SetInt("_utsTechnique", 1);
        }

        /// <summary>What a shader can't do with the material it got, for both ways of writing.</summary>
        public static void Notes(IMaterialAccess t, UtsShape shape, WriteResult result)
        {
            if (shape.kind == UtsKind.Files) return;
            var now = ActivePipeline.Current;
            bool builtIn = now == PipelineMask.BuiltIn, clips = shape.clip != UtsClip.None && shape.clip != UtsClip.Transparent;
            void Add(ReportKind kind, Grade grade, ModelField field, string code, string property, params string[] args) => result.report.Add(new ReportEntry { kind = kind, grade = grade, field = field, code = code, property = property, args = args });
            // Their inspector goes by what is installed, not by what is in use. 0.12 has no such keyword.
            if (shape.kind == UtsKind.Uts3 && builtIn && GenericFamily.Declares(t.Material.shader, "UTS_RP_BUILTIN") && (ActivePipeline.IsInstalled(PipelineMask.Urp) || ActivePipeline.IsInstalled(PipelineMask.Hdrp))) Add(ReportKind.Warning, Grade.Exact, ModelField.None, "utsPipelineKeyword", null);
            if (now == PipelineMask.Hdrp && (shape.stencil != UtsStencil.Off || shape.ownStencil)) Add(ReportKind.Field, Grade.Dropped, ModelField.SurfaceStencil, "notInTarget", null);
            if (!clips) return;
            if (!builtIn || shape.grade) Add(ReportKind.Field, Grade.Dropped, ModelField.None, "unsupported", null, "transparentShadow");
            if (shape.outline && builtIn && shape.kind == UtsKind.Uts3) Add(ReportKind.Field, Grade.Approx, ModelField.Outline, "outlineSolid", null);
        }
    }
}
