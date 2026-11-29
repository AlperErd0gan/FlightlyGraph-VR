// Skybox that shows a flat (16:9) video in a window of the sky (TASKS B40: intro background).
//
// A normal panoramic skybox expects a 360 degree image; a flat video would be stretched over the whole sky.
// This one maps the video onto a limited field of view (_Fov degrees wide x high), centred on the direction
// _Yaw (degrees, 0 = +Z, 90 = +X) and _Pitch above the horizon; the edges fade to black over _Soft degrees and
// everything outside the window is black. _Brightness 0 = black (used for the fade in / out).
Shader "FlightlyVR/SkyVideo"
{
    Properties
    {
        _MainTex ("Video (render texture)", 2D) = "black" {}
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Brightness ("Brightness", Range(0, 2)) = 0
        _Fov ("Field of view (degrees: wide, high)", Vector) = (120, 68, 0, 0)
        _Yaw ("Direction (degrees)", Float) = 0
        _Pitch ("Height above the horizon (degrees)", Float) = 4
        _Soft ("Edge softness (degrees)", Float) = 18
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Background"
            "Queue" = "Background"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Skybox"
        }

        Pass
        {
            Name "SkyVideo"
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _Tint;
                float _Brightness;
                float4 _Fov;
                float _Yaw;
                float _Pitch;
                float _Soft;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir        : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // The skybox mesh's vertex positions are the view directions.
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.dir = v.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.dir);
                float az = degrees(atan2(d.x, d.z)) - _Yaw;
                az -= 360.0 * floor((az + 180.0) / 360.0);          // -180 .. 180
                float el = degrees(asin(clamp(d.y, -1.0, 1.0))) - _Pitch;

                float2 uv = float2(az / _Fov.x + 0.5, el / _Fov.y + 0.5);
                float2 edge = float2(_Fov.x * 0.5 - abs(az), _Fov.y * 0.5 - abs(el));
                float soft = max(_Soft, 0.01);
                float mask = saturate(edge.x / soft) * saturate(edge.y / soft);
                mask = mask * mask * (3.0 - 2.0 * mask);              // smoothstep

                half3 video = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(uv)).rgb;
                return half4(video * _Tint.rgb * (_Brightness * mask), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
