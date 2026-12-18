Shader "Hidden/Yan-K/MaterialConverter/Bake"
{
    // Everything else is set from BakeRunner. No RenderPipeline tag: it has to work in every project.
    Properties
    {
        _Acc ("", 2D) = "black" {}
        _T0 ("", 2D) = "white" {}
        _T1 ("", 2D) = "white" {}
        _T2 ("", 2D) = "white" {}
        _T3 ("", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass // 0
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragPack
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 1
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAdjust
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 2
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLayer
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 3
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragNormal
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 4
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragFlow
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 5
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragEncode
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
        Pass // 6
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLut
            #pragma target 3.5
            #pragma editor_sync_compilation
            #include "YkMaterialBake.hlsl"
            ENDCG
        }
    }
}
