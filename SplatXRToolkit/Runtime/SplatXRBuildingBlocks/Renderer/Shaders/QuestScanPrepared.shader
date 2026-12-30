Shader "Hidden/SplatXR/QuestScanPrepared"
{
    Properties
    {
        [HideInInspector] _SplatTaggedOrderV1 ("Signed LoD order layout", Float) = 1
    }
    SubShader
    {
        Tags { "SplatXRProjectionLayout" = "3" }
        Pass
        {
            // Isolated, transparent scan only. Each eye was already depth-clipped.
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex PreparedVertex
            #pragma fragment frag
            #define SPLATXR_BASE_PROJECTION
            #define SPLATXR_BUFFERED
            #define SPLATXR_PACKED
            #define SPLATXR_TRIM
            #define SPLATXR_SCAN_FOCUS
            #define SPLATXR_DENSE_PROXIES
            // Share the scan's data layout, nonlinear diagonal fit and fragment filter.
            #include "SplatXRProjection.cginc"
            #ifndef SPLATXR_TAGGED_ORDER_V1
            #error Expected a matching SplatXRProjection.cginc with signed LoD indices.
            #endif
            #include "SplatXRScanRecord.cginc"

            StructuredBuffer<uint4> _SplatProjected;

            v2f PreparedVertex(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o = (v2f)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = float4(0.0, 0.0, 2.0, 1.0);
                #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                    uint batch = unity_InstanceID;
                #else
                    uint batch = v.instanceID;
                #endif
                uint i = batch * _SplatBatchSize + (uint)v.vertex.z;
                UNITY_BRANCH if (i >= _SplatOrderCount) return o;
                #if defined(UNITY_SINGLE_PASS_STEREO) || defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    uint eye = unity_StereoEyeIndex;
                #else
                    uint eye = 0;
                #endif
                uint row = i * 4u;
                uint4 meta = _SplatProjected[row + 3u];
                uint state = ScanEyeState(meta, eye);
                UNITY_BRANCH if ((state & 1u) == 0u) return o;
                float trim = ScanRecordTrim(meta);

                float4 centers = asfloat(_SplatProjected[row]);
                float2 origin = eye == 0 ? centers.xy : centers.zw;
                float4 axes = asfloat(_SplatProjected[row + 1u + eye]);
                float2 corner = v.vertex.xy * trim;
                float2 projected = axes.xy * corner.x + axes.zw * corner.y;
                o.vpositionScaled = sqrt(8.0) * corner;
                o.colorOpacity = ScanRecordColor(meta);
                o.coverage = ScanRecordCoverage(meta);

                // Without bit 1, center and axes are already in scan pixels.
                float2 warped = origin + projected;
                UNITY_BRANCH if ((state & 2u) != 0u)
                {
                    float2 drop = (_SplatScanRaster.xy - _SplatScanRaster.zw) / (_SplatScanRaster.xy - 352.0);
                    float2 outside = max(abs(origin) - 160.0, 0.0);
                    float2 t = saturate(outside / 32.0);
                    float2 center = origin - sign(origin) * drop * t * (outside - 16.0 * t);
                    float2 slope = 1.0 - drop * t;
                    warped = center + slope * projected;
                    FitScanDiagonal(v.vertex.xy, trim, origin, projected, axes.xy, axes.zw,
                        center, slope, drop, warped, o.vpositionScaled);
                }
                o.vertex = float4(warped * 2.0 / _SplatScanRaster.zw, 0.5, 1.0);
                return o;
            }
            ENDCG
        }
    }
}
