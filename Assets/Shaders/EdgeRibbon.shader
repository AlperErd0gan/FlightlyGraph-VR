// All graph edges in one mesh (GraphLoader). Each arc point is duplicated into two
// vertices that the vertex shader pushes sideways, perpendicular to both the arc
// and the view direction, so every edge is a camera-facing ribbon (like a
// LineRenderer) without any per-frame CPU work.
//
// Vertex layout written by GraphLoader.BuildEdgeMesh:
//   POSITION  arc point (world space; the edge object has an identity transform)
//   NORMAL    arc direction at that point
//   TEXCOORD0 x = side (-1 / +1), y = ribbon width in metres (0 hides the edge)
//   COLOR     edge colour (LDR); _Tint multiplies it, >1 for an HDR glow with Bloom
//   TEXCOORD1 route flow (TASKS B14): x = metres along the route from its source end,
//             y = strength of the dots flowing source -> target, z = target -> source (0 = none)
// With _FlowAmount = 0 (the default) the output is exactly the plain ribbon.
Shader "FlightlyVR/EdgeRibbon"
{
    Properties
    {
        [HDR] _Tint ("Tint (HDR multiplier)", Color) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5  // SrcAlpha
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10 // OneMinusSrcAlpha (1 = One: additive)

        // Route flow (B14): set by GraphLoader.ApplyRouteFlow.
        _FlowAmount ("Flow amount (0 = off)", Float) = 0
        _FlowMinWidth ("Flow only on ribbons wider than (m)", Float) = 0
        _FlowFrom ("Flow only from this route strength", Float) = 0
        _FlowSpacing ("Flow spacing busiest / quietest (m)", Vector) = (0.14, 0.5, 0, 0)
        _FlowSpeed ("Flow speed quietest / busiest (m/s)", Vector) = (0.18, 0.55, 0, 0)
        [HDR] _FlowColor ("Flow colour", Color) = (1, 0.97, 0.85, 1)
        _FlowSharpness ("Flow dot sharpness", Float) = 10
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "EdgeRibbon"
            Tags { "LightMode" = "UniversalForward" }

            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float _FlowAmount;
                float _FlowMinWidth;
                float _FlowFrom;
                float4 _FlowSpacing;
                float4 _FlowSpeed;
                half4 _FlowColor;
                float _FlowSharpness;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 tangentOS  : NORMAL;
                float2 uv         : TEXCOORD0;
                float3 flow       : TEXCOORD1;
                half4 color       : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float3 flow       : TEXCOORD0;   // x = metres along the route, y / z = strength forward / backward
                float gate        : TEXCOORD1;   // 1 where the flow may show (ribbon wide enough), else 0
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 positionWS = TransformObjectToWorld(v.positionOS);
                float3 tangentWS = TransformObjectToWorldDir(v.tangentOS, false);
                // Per eye in stereo, so each eye sees a ribbon facing it.
                float3 toCamera = GetCameraPositionWS() - positionWS;
                float3 side = cross(tangentWS, toCamera);
                float sideLength = length(side);
                // Degenerate (zero-length arc, or looking straight along it): keep the vertex in place.
                side = sideLength > 1e-6 ? side / sideLength : float3(0, 0, 0);
                positionWS += side * (v.uv.x * 0.5 * v.uv.y);

                o.positionCS = TransformWorldToHClip(positionWS);
                o.color = v.color * _Tint;
                o.flow = v.flow;
                // Width 0 = hidden edge. With _FlowMinWidth 0 the flow shows on every visible ribbon,
                // else only on those drawn wider than at rest (the selection's highlight).
                o.gate = saturate((v.uv.y - _FlowMinWidth) / max(_FlowMinWidth * 0.5, 1e-5));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half4 c = i.color;
                if (_FlowAmount > 0.0 && i.gate > 0.0)
                {
                    // Dots: a sharp front and a fading tail behind it, moving along the route. frac() of each
                    // term first, so the phase stays precise after hours of run time.
                    float t = _TimeParameters.x;
                    float flow = 0.0;
                    if (i.flow.y > max(_FlowFrom, 0.001))
                    {
                        float q = i.flow.y;
                        float spacing = lerp(_FlowSpacing.y, _FlowSpacing.x, q);
                        float speed = lerp(_FlowSpeed.x, _FlowSpeed.y, q);
                        float phase = frac(frac(i.flow.x / spacing) - frac(t * speed / spacing));
                        flow = max(flow, pow(phase, _FlowSharpness) * lerp(0.5, 1.0, q));
                    }
                    if (i.flow.z > max(_FlowFrom, 0.001))
                    {
                        float q = i.flow.z;
                        float spacing = lerp(_FlowSpacing.y, _FlowSpacing.x, q);
                        float speed = lerp(_FlowSpeed.x, _FlowSpeed.y, q);
                        float phase = frac(frac(i.flow.x / spacing) + frac(t * speed / spacing));
                        flow = max(flow, pow(1.0 - phase, _FlowSharpness) * lerp(0.5, 1.0, q));
                    }
                    flow *= i.gate * _FlowAmount;
                    // _Tint.a carries the route fade / dimming (GraphLoader.ApplyEdgeTint).
                    c.rgb = lerp(c.rgb, _FlowColor.rgb, (half)flow);
                    c.a = lerp(c.a, _Tint.a, (half)flow);
                }
                return c;
            }
            ENDHLSL
        }
    }
}
