Shader "SplatXR/QuestFieldFragments"
{
    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local __ SPLATXR_FIELD_EMITTER SPLATXR_FIELD_PREPARED
            #pragma target 4.5 SPLATXR_FIELD_PREPARED
            #include "UnityCG.cginc"
            #include "SplatXRFlight.cginc"

            #if defined(SPLATXR_FIELD_PREPARED)
                StructuredBuffer<float4> _SplatFlightPoses;
            #endif
            float4x4 _SplatLocalToWorld;

            struct Corner
            {
                float3 corner : NORMAL;
                #if defined(SPLATXR_FIELD_PREPARED)
                    uint slot : SV_VertexID;
                #else
                    float4 source : POSITION;
                    float4 launch : TANGENT;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Piece
            {
                float4 position : SV_POSITION;
                half4 color : COLOR0;
                half3 corner : TEXCOORD0;
                half3 shade : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float2 RotateCorner(float2 p, float3 r)
            {
                return (r.x * p + r.y * float2(-p.y,p.x)) * r.z;
            }

            float3 ShapeCorner(float3 corner, float4 extent, float3 a, float3 b, float tag)
            {
                float3 d = corner * extent.xyz;
                UNITY_BRANCH if (tag < 0)
                {
                    // Narrow tail, flared head.
                    float width = .91 + .45 * corner.y;
                    d = a * (d.y * extent.w) + b * (width * d.x) - cross(a,b) * (.16 * d.z);
                }
                else
                {
                    d.xz = RotateCorner(d.xz, a);
                    d.xy = RotateCorner(d.xy, b);
                }
                return d;
            }

            Piece vert(Corner v)
            {
                Piece o = (Piece)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position = float4(-2,-2,-2,1);
                #if defined(SPLATXR_FIELD_PREPARED)
                    // Both index lists address the same eight vertices per piece.
                    uint row = (v.slot >> 3u) * 5u;
                    SplatFlightPose p;
                    p.center = _SplatFlightPoses[row];
                    if (p.center.w == 0) return o;
                    p.color = _SplatFlightPoses[row + 1];
                    p.extent = _SplatFlightPoses[row + 2];
                    p.first = _SplatFlightPoses[row + 3];
                    p.second = _SplatFlightPoses[row + 4];
                #else
                    SplatFlightPose p = SplatFlightAt(v.source.xyz, v.launch);
                    if (p.center.w == 0) return o;
                #endif
                float3 local = p.center.xyz + ShapeCorner(v.corner, p.extent, p.first.xyz, p.second.xyz, p.center.w);
                float3 wp = mul(_SplatLocalToWorld, float4(local, 1)).xyz;
                o.position = UnityWorldToClipPos(wp);
                o.corner = v.corner;
                o.color = p.color;
                o.shade = p.center.w < 0 ? float3(-1,1,1) : float3(.42,1,.72);
                return o;
            }

            half4 frag(Piece i) : SV_Target
            {
                UNITY_BRANCH if (i.shade.x < 0)
                {
                    half x = i.corner.x;
                    // Partial pixel coverage can extrapolate y below the end of
                    // a thin trail. A negative tail would re-light its outer rim.
                    half y = saturate(.5h + .5h * i.corner.y);
                    half head = saturate(1.0h - 1.45h * x * x - 24.0h * (y - .79h) * (y - .79h));
                    half hot = head * head;
                    half blur = saturate(1.0h - x * x);
                    half tail = (1 - smoothstep(.77h, 1.0h, y)) * y;
                    half core = saturate((1 - 4.8h * x * x) * tail);
                    half light = saturate(1.35h * tail * blur * blur + head + .46h * core);
                    half3 hue = i.color.rgb * (1.25h + .5h * blur);
                    half opacity = i.color.a * light;
                    // A sub-half-step source can leave colour behind when R8 alpha rounds to zero.
                    return half4(hue + hot * 1.28h + .23h * core, opacity > .5h / 255.0h ? opacity : 0.0h);
                }
                half3 v = abs(i.corner);
                // The two largest local coordinates mark edges of the cube.
                half edge = max(min(v.x,v.y),min(max(v.x,v.y),v.z));
                half face = v.y >= max(v.x,v.z) ? i.shade.y : (v.x > v.z ? i.shade.x : i.shade.z);
                half antialias = min(.38h, fwidth(edge));
                half rim = smoothstep(.79h - .55h * antialias, 1.0h + antialias, edge);
                half3 c = i.color.rgb * (face + .38h * rim);
                half covered = i.color.a * (1.0h - antialias * .46h);
                return half4(c + .17h * rim * rim, covered > .5h / 255.0h ? covered : 0.0h);
            }
            ENDCG
        }
    }
}
