Shader "Hidden/SplatXR/QuestBrushMarks"
{
    SubShader
    {
        Tags { "SplatXRBrushLayout" = "1" }
        Pass
        {
            // The same isolated, display-encoded target as the scan. One overlay
            // before its existing compositing and conversion to linear RGB.
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex SxrBrushVertex
            #pragma fragment SxrBrushFragment
            #pragma multi_compile_local_fragment _ SXR_BRUSH_PRINT SXR_BRUSH_MATERIAL SXR_BRUSH_MODERN
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #include "UnityCG.cginc"
            #if !defined(SXR_BRUSH_PRINT) && !defined(SXR_BRUSH_MATERIAL) && !defined(SXR_BRUSH_MODERN)
                #define SXR_BRUSH_PIGMENT
            #endif
            #include "SplatBrushMark.hlsl"
            #include "QuestBrushProjection.hlsl"
            ENDCG
        }
    }
}
