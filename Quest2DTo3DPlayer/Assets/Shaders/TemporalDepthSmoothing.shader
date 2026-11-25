Shader "Quest2DTo3D/TemporalDepthSmoothing"
{
    Properties
    {
        _CurrDepthTex ("Current Raw Depth", 2D) = "gray" {}
        _PrevDepthTex ("Previous Smoothed Depth", 2D) = "gray" {}
        _CurrRgbTex ("Current RGB Frame", 2D) = "black" {}
        _PrevRgbTex ("Previous RGB Frame", 2D) = "black" {}
        _SmoothingAlpha ("Base EMA Alpha (lower = smoother)", Range(0.05, 1.0)) = 0.25
        _MotionSensitivity ("Motion / Scene-Cut Rejection", Range(0.5, 20.0)) = 8.0
        _BilateralStrength ("Edge-Aware Bilateral Strength", Range(0.0, 1.0)) = 0.65
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "TemporalAndBilateralPass"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            TEXTURE2D(_CurrDepthTex);
            SAMPLER(sampler_CurrDepthTex);
            float4 _CurrDepthTex_TexelSize;

            TEXTURE2D(_PrevDepthTex);
            SAMPLER(sampler_PrevDepthTex);

            TEXTURE2D(_CurrRgbTex);
            SAMPLER(sampler_CurrRgbTex);

            TEXTURE2D(_PrevRgbTex);
            SAMPLER(sampler_PrevRgbTex);

            CBUFFER_START(UnityPerMaterial)
                float _SmoothingAlpha;
                float _MotionSensitivity;
                float _BilateralStrength;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            inline float Luminance709(float3 c)
            {
                return dot(c, float3(0.2126, 0.7152, 0.0722));
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 texel = _CurrDepthTex_TexelSize.xy;

                // 1. Fast 5-tap joint-bilateral filter guided by RGB luma to snap depth edges cleanly
                float3 centerRgb = SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, uv).rgb;
                float centerLuma = Luminance709(centerRgb);
                float centerDepth = SAMPLE_TEXTURE2D(_CurrDepthTex, sampler_CurrDepthTex, uv).r;

                float accumDepth = centerDepth;
                float accumWeight = 1.0;

                if (_BilateralStrength > 0.001)
                {
                    const float2 offsets[4] = {
                        float2( 1.0,  0.0),
                        float2(-1.0,  0.0),
                        float2( 0.0,  1.0),
                        float2( 0.0, -1.0)
                    };

                    [unroll]
                    for (int i = 0; i < 4; i++)
                    {
                        float2 sampleUv = uv + offsets[i] * texel * 1.5;
                        float sampleDepth = SAMPLE_TEXTURE2D(_CurrDepthTex, sampler_CurrDepthTex, sampleUv).r;
                        float sampleLuma = Luminance709(SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, sampleUv).rgb);
                        float lumaDiff = abs(sampleLuma - centerLuma);
                        // High weight when RGB matches (same object), near-zero across sharp RGB edges
                        float edgeWeight = exp(-lumaDiff * 18.0) * _BilateralStrength;
                        accumDepth += sampleDepth * edgeWeight;
                        accumWeight += edgeWeight;
                    }
                }

                float filteredCurrDepth = accumDepth / accumWeight;

                // 2. Motion-adaptive EMA temporal smoothing (eliminates flicker without ghost trails)
                float prevDepth = SAMPLE_TEXTURE2D(_PrevDepthTex, sampler_PrevDepthTex, uv).r;
                float prevLuma = Luminance709(SAMPLE_TEXTURE2D(_PrevRgbTex, sampler_PrevRgbTex, uv).rgb);
                float motion = abs(centerLuma - prevLuma);

                // Static regions use _SmoothingAlpha; moving edges & hard scene cuts snap to 1.0
                float adaptiveAlpha = saturate(_SmoothingAlpha + motion * _MotionSensitivity);
                float smoothedDepth = lerp(prevDepth, filteredCurrDepth, adaptiveAlpha);

                return half4(smoothedDepth, smoothedDepth, smoothedDepth, 1.0);
            }
            ENDHLSL
        }
    }
}
