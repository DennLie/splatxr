Shader "Hidden/SplatXR/QuestScanEyes"
{
    Properties
    {
        [HideInInspector] _SplatTaggedOrderV1 ("Signed LoD order layout", Float) = 1
    }
    SubShader
    {
        Pass
        {
            ZTest Always
            ZWrite Off
            Cull Off
            Blend Off

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct Input
            {
                uint vertex : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 position : SV_POSITION;
                nointerpolation float4 value : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // Nine FP32 columns per eye, sampled from the render-time matrices.
            // No CPU pose copy, transformation, filtering or per-pixel blending.
            Output vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Output o;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                uint column = v.vertex / 6u;
                uint k = v.vertex % 6u;
                float right = k == 1u || k == 4u || k == 5u ? 1.0 : 0.0;
                float top = k == 2u || k == 3u || k == 5u ? 1.0 : 0.0;
                o.position = float4((column + right) * (2.0 / 9.0) - 1.0, 2.0 * top - 1.0, 0.5, 1.0);
                uint i = column & 3u;
                o.value = column < 4u ? transpose(UNITY_MATRIX_P)[i]
                        : column < 8u ? transpose(UNITY_MATRIX_V)[i]
                        : transpose(unity_CameraProjection)[1];
                return o;
            }

            float4 frag(Output i) : SV_Target { return i.value; }
            ENDCG
        }
    }
}
