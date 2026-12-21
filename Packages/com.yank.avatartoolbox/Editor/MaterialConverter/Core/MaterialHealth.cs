using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Why a material does not show as it should.</summary>
    internal static class MaterialHealth
    {
        static readonly ShaderTagId s_pipelineTag = new ShaderTagId("RenderPipeline"), s_lightMode = new ShaderTagId("LightMode");

        /// <summary>Unity puts this one in the place of a shader that is gone; it is not null.</summary>
        public static bool IsMissing(Shader shader) => shader == null || shader.name == "Hidden/InternalErrorShader";

        /// <param name="cache">For a whole list of materials: keep one for the scan and drop it when a shader or the pipeline changes.</param>
        public static BrokenKind Check(Material material, Dictionary<Shader, BrokenKind> cache = null)
        {
            var shader = material.shader;
            if (IsMissing(shader)) return BrokenKind.ShaderMissing;
            if (cache == null || !cache.TryGetValue(shader, out var kind))
            {
                kind = CheckShader(shader);
                if (cache != null) cache[shader] = kind;
            }
            return kind == BrokenKind.None && material.isVariant && material.parent == null ? BrokenKind.VariantBroken : kind;
        }

        static BrokenKind CheckShader(Shader shader)
        {
            if (ShaderUtil.ShaderHasError(shader)) return BrokenKind.CompileError;
            if (!FitsPipeline(shader, ActivePipeline.Current)) return BrokenKind.WrongPipeline;
            return shader.isSupported ? BrokenKind.None : BrokenKind.NotSupported;
        }

        /// <summary>One SubShader is enough, or a fallback that fits. A project with a pipeline of its own is never called wrong: nothing is known about it.</summary>
        internal static bool FitsPipeline(Shader shader, PipelineMask pipeline, int depth = 0)
        {
            if (pipeline == PipelineMask.None) return true;
            bool open = false;
            var data = ShaderUtil.GetShaderData(shader);
            int count = data.SerializedSubshaderCount, loaded = data.SubshaderCount;   // all in the file; SubshaderCount only has the loaded ones
            int next = 0;   // the loaded ones are some of those in the file, in the same order
            for (int i = 0; i < count; i++)
            {
                string tag = data.GetSerializedSubshader(i).FindTagValue(s_pipelineTag).name;
                // Only a loaded SubShader has passes to ask about: past their count Unity logs an error (HDRP loads one of NonToon's two). One that is not loaded draws nothing.
                var live = next < loaded && (count == loaded || data.GetSubshader(next).FindTagValue(s_pipelineTag).name == tag) ? data.GetSubshader(next++) : null;
                if (string.IsNullOrEmpty(tag)) { open = true; if (pipeline == PipelineMask.BuiltIn || live != null && HasPassWithoutBuiltInLight(live, pipeline)) return true; }
                else if (pipeline == PipelineMask.Urp && tag == "UniversalPipeline" || pipeline == PipelineMask.Hdrp && tag == "HDRenderPipeline") return true;
                // URP draws a pass without a LightMode even where the SubShader names another pipeline.
                else if (pipeline == PipelineMask.Urp && live != null && HasPassWithoutBuiltInLight(live, PipelineMask.None)) return true;
            }
            // Unity takes a SubShader without a tag before it looks at the fallback, even if nothing of it is drawn.
            if (count == 0 || open) return count == 0;
            string name = new SerializedObject(shader).FindProperty("m_ParsedForm.m_FallbackName")?.stringValue;
            var fallback = string.IsNullOrEmpty(name) ? null : Shader.Find(name);
            return fallback != null && depth < 4 && !fallback.name.EndsWith("FallbackError", System.StringComparison.Ordinal) && FitsPipeline(fallback, pipeline, depth + 1);
        }

        /// <summary>Without a pipeline tag a shader still draws in URP and HDRP with such a pass (Unlit, Sprites). Their ForwardBase and the like are drawn pink.</summary>
        static bool HasPassWithoutBuiltInLight(ShaderData.Subshader sub, PipelineMask pipeline)
        {
            for (int i = 0; i < sub.PassCount; i++)
            {
                string mode = sub.GetPass(i).FindTagValue(s_lightMode).name;
                if (string.IsNullOrEmpty(mode) || mode == "SRPDefaultUnlit") return true;
                if (pipeline == PipelineMask.Urp && (mode == "UniversalForward" || mode == "UniversalForwardOnly")) return true;
            }
            return false;
        }
    }
}
