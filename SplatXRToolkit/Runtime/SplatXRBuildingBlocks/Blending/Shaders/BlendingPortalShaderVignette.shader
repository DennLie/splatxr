Shader "SplatXR/BlendingPortalShaderVignette"
{
    Properties
    {
        _LeftEyeTex("Left Eye Texture", 2D) = "white" {}
        _RightEyeTex("Right Eye Texture", 2D) = "white" {}
        _EdgeSoftness("Edge Softness", Range(0.0, 0.5)) = 0.1
        [ToggleUI] _PortalPremultiplied("Premultiplied Eye Textures", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Blend One OneMinusSrcAlpha
            ZWrite Off 

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _LeftEyeTex;
            sampler2D _RightEyeTex;
            float _EdgeSoftness;
            float _PortalPremultiplied;

            struct appdata {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID 
            };

            struct v2f {
                float4 vertex   : SV_POSITION;
                float4 xy       : TEXCOORD0;
                float2 uv       : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID 
                UNITY_VERTEX_OUTPUT_STEREO     
            };
            
            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.vertex = UnityObjectToClipPos(v.vertex);
                o.xy     = ComputeScreenPos(o.vertex);
                o.uv     = v.uv; 
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 screenUV = i.xy.xy / i.xy.w;
                half4 col = (unity_StereoEyeIndex == 0) ? tex2D(_LeftEyeTex, screenUV) : tex2D(_RightEyeTex, screenUV);

                // The splat pass already multiplies RGB by coverage. Straight
                // inputs need it once. Fade both RGB and A at the aperture.
                if (_PortalPremultiplied < 0.5) col.rgb *= col.a;
                float2 edge = min(i.uv, 1.0 - i.uv);
                float2 mask = smoothstep(0.0, max(1e-6, _EdgeSoftness), edge);
                return _EdgeSoftness > 0.0 ? col * (mask.x * mask.y) : col;
            }
            ENDCG
        }
    }
}