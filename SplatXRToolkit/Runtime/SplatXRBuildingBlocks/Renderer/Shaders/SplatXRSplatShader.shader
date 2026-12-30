// Gaussian splat projection and rasterization adapted from GaussianSplats3D
// by Mark Kellogg (https://github.com/mkkellogg/GaussianSplats3D).
// MIT License, Copyright (c) 2023 Mark Kellogg. See THIRD_PARTY_NOTICES.md.
Shader "SplatXR/SplatShader"
{
    Properties
    {
        [HideInInspector] _SplatTaggedOrderV1 ("Signed LoD order layout", Float) = 1

        _ScaleFactor ("Scale Factor", Float) = 1.0
        [HideInInspector] _SplatPaintOffset ("Shared paint order", Integer) = 0
        [HideInInspector] _SplatProxyFade0 ("LoD transition 0", Vector) = (0,0,0,0)
        [HideInInspector] _SplatProxyFade1 ("LoD transition 1", Vector) = (0,0,0,0)
        [HideInInspector] _SplatProxyFade2 ("LoD transition 2", Vector) = (0,0,0,0)
        [HideInInspector] _SplatProxyFade3 ("LoD transition 3", Vector) = (0,0,0,0)
        [HideInInspector] _SplatProxyFade4 ("LoD transition 4", Vector) = (0,0,0,0)

        [HideInInspector] _SplatHitTint ("Local hit color", Vector) = (0,0,0,0)
        [HideInInspector] _SplatSecondTint ("Second hit color", Vector) = (0,0,0,0)

        [HideInInspector] _SplatWaveTint ("Moving light", Vector) = (0,0,0,0)
        [HideInInspector] _SplatFieldClock ("Music field", Vector) = (0,0,0,0)

        [Header(Color Adjustments)]
        _ColorTint ("Color Tint", Color) = (1,1,1,1)
        _Brightness ("Brightness", Range(0,3)) = 1
        _Contrast ("Contrast", Range(0,3)) = 1
        _Saturation ("Saturation", Range(0,3)) = 1
        _Temperature ("Temperature", Range(-1,1)) = 0
        _Transparency ("Transparency", Range(0,1)) = 1

        [Header(ASC CDL Color Correction)]
        _ASC_CDL_Slope ("ASC-CDL Slope (RGB)", Vector) = (1,1,1,0)
        _ASC_CDL_Offset ("ASC-CDL Offset (RGB)", Vector) = (0,0,0,0)
        _ASC_CDL_Power ("ASC-CDL Power (RGB)", Vector) = (1,1,1,0)
        _ASC_CDL_Enable ("Enable ASC-CDL", Float) = 0
    }
    SubShader
    {
        Tags {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }
        LOD 100

        ZWrite Off
        ZTest Less
        Cull Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ SPLATXR_BUFFERED
            #pragma multi_compile_local _ SPLATXR_PACKED
            #pragma multi_compile_local_vertex _ SPLATXR_PAGED
            #pragma multi_compile_local_vertex _ SPLATXR_TRIM
            #pragma multi_compile_local _ SPLATXR_DENSE_PROXIES
            #pragma target 4.5 SPLATXR_BUFFERED

            #pragma multi_compile_local_vertex _ SPLATXR_FILTER_THIN
            #pragma multi_compile_local_vertex _ SPLATXR_SCAN_FOCUS
            #pragma multi_compile_local_vertex _ SPLATXR_DIRECTIONAL
            #pragma multi_compile_local_vertex _ SPLATXR_GAME_COLOR SPLATXR_GAME_PULSE SPLATXR_GAME_TWIST SPLATXR_GAME_DUAL_PULSE SPLATXR_FIELD_FLOW SPLATXR_FIELD_CELLS SPLATXR_FIELD_ORBIT SPLATXR_FIELD_BURST SPLATXR_FIELD_MECHANICS SPLATXR_FIELD_NATURE SPLATXR_FIELD_OPTICS SPLATXR_FIELD_STAGE SPLATXR_FIELD_SCULPTURE SPLATXR_FIELD_RESONANCE SPLATXR_FIELD_STUDIO SPLATXR_FIELD_CANVAS SPLATXR_FIELD_KINETIC SPLATXR_FIELD_EARTH SPLATXR_FIELD_SPACE SPLATXR_FIELD_SWARM SPLATXR_FIELD_BAND SPLATXR_FIELD_ILLUSION SPLATXR_FIELD_CITY SPLATXR_FIELD_PHYSICS
            #pragma multi_compile_local_vertex _ SPLATXR_SPHERE_SHADOW

            #define SPLATXR_BASE_PROJECTION
            #include "SplatXRProjection.cginc"
            #ifndef SPLATXR_TAGGED_ORDER_V1
            #error Expected a matching SplatXRProjection.cginc with signed LoD indices.
            #endif
            ENDCG
        }
    }
}
