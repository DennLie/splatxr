Shader "Hidden/SplatXR/QuestScanWings"
{
    SubShader
    {
        Tags { "SplatXRWingLayout" = "1" "SplatXRWingTarget" = "PrivateD16Linear" "SplatXRWingFacePairs" = "1" }
        // Depth stays in the isolated scan or a private D16. Never alter the headset
        // depth buffer or the user's scene objects.
        Pass
        {
            Name "SxrWingCover"
            ColorMask 0
            ZWrite On
            ZTest LEqual
            Cull Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex SxrWingCoverVertex
            #pragma fragment SxrWingCoverFragment
            #pragma multi_compile_local _ SXR_WING_FIRE SXR_WING_SILK
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #define SXR_WING_DRAW 1
            #define SXR_WING_COVER 1
            #include "UnityCG.cginc"
            #include "WingKinematics.cginc"
            #include "WingFoil.cginc"
            #include "QuestWingProjection.cginc"
            ENDCG
        }
        Pass
        {
            Name "SxrWingSurface"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex SxrWingVertex
            #pragma fragment SxrWingFragment
            #pragma multi_compile_local _ SXR_WING_FIRE SXR_WING_SILK
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #define SXR_WING_DRAW 1
            #include "UnityCG.cginc"
            #include "WingKinematics.cginc"
            #include "WingFoil.cginc"
            #include "QuestWingProjection.cginc"
            ENDCG
        }
        // Low resolution, logarithmic foreground envelope for translucent room geometry.
        Pass
        {
            Name "SxrWingEnvelope"
            ColorMask R
            ZWrite Off
            ZTest Always
            Blend One One
            BlendOp Max
            Cull Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex SxrWingCoverVertex
            #pragma fragment SxrWingCoverFragment
            #pragma multi_compile_local _ SXR_WING_FIRE SXR_WING_SILK
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #define SXR_WING_DRAW 1
            #define SXR_WING_COVER 1
            #define SXR_WING_ENVELOPE 1
            #include "UnityCG.cginc"
            #include "WingKinematics.cginc"
            #include "WingFoil.cginc"
            #include "QuestWingProjection.cginc"
            ENDCG
        }
        Pass
        {
            Name "SxrWingTranslucent"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex SxrWingVertex
            #pragma fragment SxrWingFragment
            #pragma multi_compile_local _ SXR_WING_FIRE SXR_WING_SILK
            #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
            #define SXR_WING_DRAW 1
            #define SXR_WING_SOFT 1
            #include "UnityCG.cginc"
            #include "WingKinematics.cginc"
            #include "WingFoil.cginc"
            #include "QuestWingProjection.cginc"
            ENDCG
        }
    }
}
