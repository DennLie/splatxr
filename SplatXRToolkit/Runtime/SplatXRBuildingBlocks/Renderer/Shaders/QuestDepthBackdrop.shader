Shader "SplatXR/QuestDepthBackdrop"
{
    Properties
    {
        [NoScaleOffset] _Layers ("Premultiplied layers (Far L/R, Mid L/R, Near L/R)", 2DArray) = "" {}
        [NoScaleOffset] _InverseZ ("Linear inverse depth (Left, Right)", 2DArray) = "" {}
        _Focal ("Focal length in UV units (X, Y)", Vector) = (0.5, 0.5, 0, 0)
        _Planes ("Anchor Z (Far, Mid, Near) and eye separation", Vector) = (32, 24, 16, 0.064)
        _DepthScale ("Inverse depth scale in anchor units", Float) = 2
        [HideInInspector] _BackdropTint ("Linear RGB and opacity", Vector) = (1,1,1,1)
        [HideInInspector] _LayerGains ("Far, middle and near brightness", Vector) = (1,1,1,0)
        [Enum(Left,0,Right,1)] _MonoEye ("Mono source eye", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent-100"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            // Clamp both arrays. Use bilinear sRGB color and point-filtered
            // linear depth. Each slice starts at the lower left of the bake.
            UNITY_DECLARE_TEX2DARRAY(_Layers);
            UNITY_DECLARE_TEX2DARRAY(_InverseZ);
            float4x4 _WorldToAnchor;
            float4 _Focal;
            float4 _Planes;
            float _DepthScale;
            float _MonoEye;
            float4 _BackdropTint;
            float4 _LayerGains;

            struct Attributes
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 ray : TEXCOORD0;
                nointerpolation float3 origin : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o;
                UNITY_INITIALIZE_OUTPUT(Varyings, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 eye = _WorldSpaceCameraPos.xyz;
                o.origin = mul(_WorldToAnchor, float4(eye, 1.0)).xyz;
                // Interpolate the unnormalized direction across the enclosure.
                o.ray = mul((float3x3)_WorldToAnchor, world - eye);
                o.position = UnityWorldToClipPos(world);
                #if defined(UNITY_REVERSED_Z)
                    o.position.z = 0.0;
                #else
                    o.position.z = o.position.w;
                #endif
                return o;
            }

            float3 probe(float2 uv, float eye)
            {
                float3 code = UNITY_SAMPLE_TEX2DARRAY_LOD(_InverseZ, float3(saturate(uv), eye), 0).rgb;
                return all(uv >= 0.0) && all(uv < 1.0) ? code : 0.0;
            }

            float4 layer(float2 uv, float slice, float2 size, float forward)
            {
                // Zero at the image boundary and outside. All texel centers
                // retain their original values, including the outermost ones.
                float2 edge = saturate(2.0 * size * min(uv, 1.0 - uv));
                float2 inset = 0.5 / size;
                float2 sampleUV = clamp(uv, inset, 1.0 - inset);
                float4 rgba = UNITY_SAMPLE_TEX2DARRAY_LOD(_Layers, float3(sampleUV, slice), 0);
                return rgba * (edge.x * edge.y * forward);
            }

            float4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                #if defined(USING_STEREO_MATRICES)
                    float eye = (float)unity_StereoEyeIndex;
                #else
                    float eye = step(0.5, _MonoEye);
                #endif

                // The source is a forward-facing perspective capture, not a panorama.
                if (i.ray.z <= 0.0) return 0.0;
                float2 slope = i.ray.xy / i.ray.z;
                float2 bakedEye = float2((eye - 0.5) * _Planes.w, 0.0);
                // Ray at anchor depth z, projected from the selected bake eye:
                // uv(z) = baseUV + deltaUV / z. Translation along Z matters too.
                float2 baseUV = 0.5 + _Focal.xy * slope;
                float2 deltaUV = _Focal.xy * (i.origin.xy - bakedEye - slope * i.origin.z);
                float3 nominal = rcp(max(_Planes.xyz, 1e-30));
                float3 code;
                code.x = probe(baseUV + deltaUV * nominal.x, eye).r;
                code.y = probe(baseUV + deltaUV * nominal.y, eye).g;
                code.z = probe(baseUV + deltaUV * nominal.z, eye).b;

                // Linear UNorm depth stores _DepthScale / z. A missing code
                // or an invalid scale keeps the nominal depth of that layer.
                float invScale = _DepthScale > 0.0 ? rcp(_DepthScale) : 0.0;
                float3 decoded = code * (isfinite(invScale) ? invScale : 0.0);
                float3 invZ = lerp(nominal, decoded, sign(decoded));
                float3 forward = 1.0 - step(1.0, i.origin.z * invZ);
                uint width, height, slices;
                _Layers.GetDimensions(width, height, slices);
                float2 size = float2(width, height);
                float4 farRGBA = layer(baseUV + deltaUV * invZ.x, eye, size, forward.x);
                float4 midRGBA = layer(baseUV + deltaUV * invZ.y, eye + 2.0, size, forward.y);
                float4 nearRGBA = layer(baseUV + deltaUV * invZ.z, eye + 4.0, size, forward.z);
                farRGBA.rgb *= _LayerGains.x;
                midRGBA.rgb *= _LayerGains.y;
                nearRGBA.rgb *= _LayerGains.z;
                float4 behind = midRGBA + farRGBA * (1.0 - midRGBA.a);
                float4 result = nearRGBA + behind * (1.0 - nearRGBA.a);
                result.rgb *= _BackdropTint.rgb;
                return result * _BackdropTint.a;
            }
            ENDCG
        }
    }
    FallBack Off
}
