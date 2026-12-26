Shader "Hidden/SplatXR/QuestScanComposite"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct Input
            {
                uint vertexID : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Output
            {
                float4 vertex : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Output vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Output o;
                UNITY_INITIALIZE_OUTPUT(Output, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float2 corner = float2((v.vertexID << 1) & 2, v.vertexID & 2);
                o.vertex = float4(corner * 2.0 - 1.0, 0.0, 1.0);
                return o;
            }

            #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
            Texture2DArray<float4> _SplatXRScanLayer;
            #else
            Texture2D<float4> _SplatXRScanLayer;
            #endif

            float4 frag(Output i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                int2 pixel = int2(i.vertex.xy);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                float4 layer = _SplatXRScanLayer.Load(int4(pixel, unity_StereoEyeIndex, 0));
                #else
                float4 layer = _SplatXRScanLayer.Load(int3(pixel, 0));
                #endif
                // The scan was composited into transparent black. Undo
                // premultiplication before decoding its color, then restore it
                // so the linear background behind the scan keeps its weight.
                float3 code = saturate(layer.rgb / max(layer.a, 1.0 / 255.0));
                float3 decoded = lerp(code / 12.92, pow((code + .055) / 1.055, 2.4), step(.04045, code));
                return float4(decoded * layer.a, layer.a);
            }
            ENDCG
        }
    }
}
