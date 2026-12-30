Shader "Hidden/SplatXR/QuestScanComposite"
{
    Properties
    {
        [HideInInspector] _SplatTaggedOrderV1 ("Signed LoD order layout", Float) = 1
    }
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
            #pragma multi_compile_local_fragment _ SPLATXR_SCAN_FOCUS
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

            #if defined(SPLATXR_SCAN_FOCUS)
            float4 _SplatScanRaster; // Destination width/height, then scan width/height.
            SamplerState sampler_SplatXRScanLayer;
            #endif

            float4 frag(Output i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                #if defined(SPLATXR_SCAN_FOCUS)
                float2 scanHalf = .5 * _SplatScanRaster.zw;
                float2 offset = i.vertex.xy - .5 * _SplatScanRaster.xy;
                float4 layer;
                UNITY_BRANCH if (max(abs(offset.x), abs(offset.y)) <= 160.0)
                {
                    int2 pixel = int2(offset + scanHalf);
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    layer = _SplatXRScanLayer.Load(int4(pixel, unity_StereoEyeIndex, 0));
                    #else
                    layer = _SplatXRScanLayer.Load(int3(pixel, 0));
                    #endif
                }
                else
                {
                    float2 drop = (_SplatScanRaster.xy - _SplatScanRaster.zw) / (_SplatScanRaster.xy - 352.0);
                    float2 outside = max(abs(offset) - 160.0, 0.0);
                    float2 t = saturate(outside / 32.0);
                    float2 scan = offset - sign(offset) * drop * t * (outside - 16.0 * t);
                    float2 uv = clamp(scan + scanHalf, .5, _SplatScanRaster.zw - .5) / _SplatScanRaster.zw;
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    layer = _SplatXRScanLayer.SampleLevel(sampler_SplatXRScanLayer, float3(uv, unity_StereoEyeIndex), 0);
                    #else
                    layer = _SplatXRScanLayer.SampleLevel(sampler_SplatXRScanLayer, uv, 0);
                    #endif
                }
                #else
                int2 pixel = int2(i.vertex.xy);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                float4 layer = _SplatXRScanLayer.Load(int4(pixel, unity_StereoEyeIndex, 0));
                #else
                float4 layer = _SplatXRScanLayer.Load(int3(pixel, 0));
                #endif
                #endif
                // The scan was composited into transparent black. Undo
                // premultiplication before decoding its color, then restore it
                // so the linear background behind the scan keeps its weight.
                #if defined(SPLATXR_SCAN_FOCUS)
                // Filtering the premultiplied layer against transparent black
                // can leave positive coverage smaller than one UNorm8 step.
                float3 code = saturate(layer.rgb / (layer.a > 0.0 ? layer.a : 1.0));
                #else
                float3 code = saturate(layer.rgb / max(layer.a, 1.0 / 255.0));
                #endif
                float3 decoded = lerp(code / 12.92, pow((code + .055) / 1.055, 2.4), step(.04045, code));
                return float4(decoded * layer.a, layer.a);
            }
            ENDCG
        }
    }
}
