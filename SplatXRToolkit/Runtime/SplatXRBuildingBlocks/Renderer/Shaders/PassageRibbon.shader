Shader "Hidden/SplatXR/PassageRibbon"
{
    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #define SPLATXR_PASSAGE_DIRECT
            #include "Passage.hlsl"

            float4 _PassageClock;
            float4 _PassageAnchor;
            float4 _PassageHead;

            struct RibbonInput
            {
                float3 corner : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct RibbonOutput
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 rgba : COLOR0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            RibbonOutput vert(RibbonInput input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                RibbonOutput output = (RibbonOutput)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = float4(-2, -2, -2, 1);
                PassageLight p = PassageBead((uint)input.corner.z, _PassageAnchor.xyz,
                                             _PassageHead.xyz, _PassageClock);
                if (p.alpha <= 0.0) return output;
                float3 world = p.center + input.corner.x * p.across;
                world.y += p.height * input.corner.y;
                output.position = UnityWorldToClipPos(world);
                output.uv = input.corner.xy;
                output.rgba = float4(p.rgb, p.alpha);
                return output;
            }

            half4 frag(RibbonOutput input) : SV_Target
            {
                return PassageGlow(input.uv, input.rgba);
            }
            ENDCG
        }
    }
}
