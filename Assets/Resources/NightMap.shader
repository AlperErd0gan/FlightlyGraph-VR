// Night version of the dark map textures (geomap_dark.png / globe_dark.png): deeper sea, bluish land,
// coasts and borders glowing. Swapped onto the map's materials by NightLook; the texture files stay as they are.
// In Resources so that builds include it.
Shader "FlightlyVR/NightMap"
{
    Properties
    {
        _BaseMap ("Map", 2D) = "black" {}
        _SeaColor ("Sea", Color) = (0.012, 0.027, 0.07, 1)
        _LandColor ("Land", Color) = (0.062, 0.118, 0.19, 1)
        _LineColor ("Coasts and borders", Color) = (0.27, 0.74, 1, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "NightMap"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _SeaColor;
                half4 _LandColor;
                half4 _LineColor;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                // Brightness roughly as seen (the sample is linear): sea 0.071, land 0.132 (measured in both textures), lines higher.
                half brightness = dot(sqrt(c), half3(0.299, 0.587, 0.114));
                half land = smoothstep(0.088, 0.116, brightness);
                half edge = smoothstep(0.17, 0.45, brightness);
                half3 colour = lerp(_SeaColor.rgb, _LandColor.rgb, land);
                colour = lerp(colour, _LineColor.rgb, edge);
                return half4(colour, 1);
            }
            ENDHLSL
        }
    }
}
