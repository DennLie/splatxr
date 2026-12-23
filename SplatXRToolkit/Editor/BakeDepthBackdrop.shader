Shader "Hidden/SplatXR/BakeDepthBackdrop"
{
    SubShader
    {
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex project
            #pragma fragment capture

            // Reuse the production splat projection without changing a scene camera,
            // XR state or any global shader variables in the active Unity project.
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #include "UnityCG.cginc"
            float4x4 _BakeView, _BakeProjection, _BakeLens;
            float4 _BakeScreen;
            float _DepthScale;
            #undef UNITY_MATRIX_V
            #undef UNITY_MATRIX_P
            #undef unity_CameraProjection
            #undef _ScreenParams
            #define UNITY_MATRIX_V _BakeView
            #define UNITY_MATRIX_P _BakeProjection
            #define unity_CameraProjection _BakeLens
            #define _ScreenParams _BakeScreen
            #define SPLATXR_BUFFERED
            #define SPLATXR_PACKED
            #define SPLATXR_TRIM
            #include "../Runtime/SplatXRBuildingBlocks/Renderer/Shaders/SplatXRProjection.cginc"

            v2f project(uint id : SV_VertexID, out float inverseDepth : TEXCOORD2)
            {
                appdata v = (appdata)0;
                uint k = id % 6;
                // Two triangles per splat in back-to-front order.
                v.vertex = float4(k == 2 || k == 4 || k == 5 ? 1 : -1,
                                  k == 1 || k == 3 || k == 4 ? 1 : -1,
                                  id / 6, 1);
                v2f projected = vert(v);
                // All four corners have the center's view depth. Pass it
                // explicitly since pixel SV_POSITION.w varies across APIs.
                inverseDepth = saturate(_DepthScale / max(projected.vertex.w, 1e-20));
                return projected;
            }

            struct Pair { float4 rgba : SV_Target0; float4 depth : SV_Target1; };
            Pair capture(v2f input, float inverseDepth : TEXCOORD2)
            {
                Pair p;
                p.rgba = frag(input);
                p.depth = float4(inverseDepth * p.rgba.a, 0, 0, p.rgba.a);
                return p;
            }
            ENDCG
        }
    }
}
