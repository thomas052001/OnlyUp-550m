Shader "CourseZones/GlowRing"
{
    Properties
    {
        [HDR] _RingColor ("Ring Color", Color) = (1, 0.85, 0.1, 1)
        _InnerRadius ("Inner Radius", Range(0, 0.5)) = 0.37
        _OuterRadius ("Outer Radius", Range(0, 0.5)) = 0.47
        _EdgeSoftness ("Edge Softness", Range(0.001, 0.1)) = 0.02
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
            Name "UnlitGlowRing"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _RingColor;
                float _InnerRadius;
                float _OuterRadius;
                float _EdgeSoftness;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float dist = distance(input.uv, float2(0.5, 0.5));
                float inner = min(_InnerRadius, _OuterRadius);
                float outer = max(_InnerRadius, _OuterRadius);
                float softness = max(_EdgeSoftness, 0.0001);

                float innerMask = inner <= 0.0001
                    ? 1.0
                    : smoothstep(inner - softness, inner + softness, dist);
                float outerMask = 1.0 - smoothstep(outer - softness, outer + softness, dist);

                float ringMask = saturate(innerMask * outerMask);
                half alpha = saturate((half)(ringMask * _RingColor.a));

                return half4((half3)_RingColor.rgb, alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
