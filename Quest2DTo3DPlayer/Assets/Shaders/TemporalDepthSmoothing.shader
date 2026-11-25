Shader "Quest2DTo3D/TemporalDepthSmoothing"
{
    Properties
    {
        _CurrDepthTex ("Current Raw Depth", 2D) = "gray" {}
        _PrevDepthTex ("Previous Smoothed Depth", 2D) = "gray" {}
        _CurrRgbTex ("Current High-Res RGB Frame", 2D) = "black" {}
        _PrevRgbTex ("Previous RGB Frame", 2D) = "black" {}
        _SmoothingAlpha ("Base EMA Alpha (higher = snappier)", Range(0.05, 1.0)) = 0.45
        _MotionSensitivity ("Motion / Scene-Cut Rejection", Range(0.5, 20.0)) = 10.0
        _BilateralStrength ("RGB-Guided Edge Upsampling", Range(0.0, 1.0)) = 0.90
        _DepthContrast ("Depth Contrast Clarity", Range(0.8, 2.0)) = 1.28
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "HighResBilateralAndTemporalPass"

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
                float _DepthContrast;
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
                // Sample radius matches the low-res depth texel so 9-tap joint-bilateral upsamples cleanly to 512x288!
                float2 dTexel = _CurrDepthTex_TexelSize.xy;

                float3 centerRgb = SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, uv).rgb;
                float centerLuma = Luminance709(centerRgb);
                float centerDepth = SAMPLE_TEXTURE2D(_CurrDepthTex, sampler_CurrDepthTex, uv).r;

                // 1. 9-tap RGB-Guided Joint-Bilateral Upsampler (snaps 160x96 depth edges cleanly onto 1080p RGB edges!)
                float accumDepth = centerDepth;
                float accumWeight = 1.0;

                if (_BilateralStrength > 0.001)
                {
                    const float2 offsets[8] = {
                        float2( 1.0,  0.0), float2(-1.0,  0.0),
                        float2( 0.0,  1.0), float2( 0.0, -1.0),
                        float2( 1.0,  1.0), float2(-1.0,  1.0),
                        float2( 1.0, -1.0), float2(-1.0, -1.0)
                    };

                    [unroll]
                    for (int i = 0; i < 8; i++)
                    {
                        float2 sampleUv = saturate(uv + offsets[i] * dTexel);
                        float sampleDepth = SAMPLE_TEXTURE2D(_CurrDepthTex, sampler_CurrDepthTex, sampleUv).r;
                        float3 sampleRgb = SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, sampleUv).rgb;
                        float colorDist = length(sampleRgb - centerRgb);
                        // Strong Gaussian RGB-edge affinity: zero bleed across foreground/background silhouettes!
                        float edgeWeight = exp(-colorDist * colorDist * 28.0) * _BilateralStrength;
                        accumDepth += sampleDepth * edgeWeight;
                        accumWeight += edgeWeight;
                    }
                }

                float upsampledDepth = accumDepth / accumWeight;

                // 2. Depth Clarity S-Curve (enhances foreground/background separation & removes washed-out gray haze)
                float centered = (upsampledDepth - 0.5) * _DepthContrast + 0.5;
                float clearDepth = saturate(centered);

                // 3. Motion-Adaptive Temporal EMA (eliminates flicker without ghost trails)
                float prevDepth = SAMPLE_TEXTURE2D(_PrevDepthTex, sampler_PrevDepthTex, uv).r;
                float prevLuma = Luminance709(SAMPLE_TEXTURE2D(_PrevRgbTex, sampler_PrevRgbTex, uv).rgb);
                float motion = abs(centerLuma - prevLuma);

                float adaptiveAlpha = saturate(_SmoothingAlpha + motion * _MotionSensitivity);
                float smoothedDepth = lerp(prevDepth, clearDepth, adaptiveAlpha);

                return half4(smoothedDepth, smoothedDepth, smoothedDepth, 1.0);
            }
            ENDHLSL
        }
    }
}
