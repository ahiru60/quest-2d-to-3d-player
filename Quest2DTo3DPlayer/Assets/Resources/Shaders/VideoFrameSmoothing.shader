Shader "Quest2DTo3D/VideoFrameSmoothing"
{
    Properties
    {
        _MainTex ("Source Texture", 2D) = "black" {}
        _PrevLumaTex ("Previous Luma", 2D) = "black" {}
        _CurrLumaTex ("Current Luma", 2D) = "black" {}
        _PrevMotionTex ("Previous Motion", 2D) = "black" {}
        _MotionTex ("Smoothed Motion", 2D) = "black" {}
        _PrevFrameTex ("Previous Frame", 2D) = "black" {}
        _CurrFrameTex ("Current Frame", 2D) = "black" {}
        _InterpPhase ("Interpolation Phase", Float) = 1.0
        _SceneCutFactor ("Scene Cut Factor", Float) = 0.0
        _MotionStrength ("Motion Strength", Range(0.0, 1.0)) = 0.70
        _MaxExtrapolation ("Max Extrapolation", Range(0.0, 0.5)) = 0.0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        // =========================================================================
        // Pass 0: 4-tap Box-Filtered Luma Downsample (128x72 R8/RHalf)
        // =========================================================================
        Pass
        {
            Name "LumaDownsamplePass"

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

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 o = max(_MainTex_TexelSize.xy * 1.5, float2(1.0 / 256.0, 1.0 / 144.0));
                float3 c0 = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(IN.uv + float2(-o.x, -o.y)), 0).rgb;
                float3 c1 = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(IN.uv + float2( o.x, -o.y)), 0).rgb;
                float3 c2 = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(IN.uv + float2(-o.x,  o.y)), 0).rgb;
                float3 c3 = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(IN.uv + float2( o.x,  o.y)), 0).rgb;
                float3 avg = (c0 + c1 + c2 + c3) * 0.25;
                float luma = dot(avg, float3(0.2126, 0.7152, 0.0722));
                return half4((half)luma, 0.0h, 0.0h, 1.0h);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 1: Strict Artifact-Safe 2D Motion Vector Estimation (128x72)
        // Convention: Curr(uv) ~= Prev(uv - mv), i.e. object moved by +mv from Prev to Curr.
        // =========================================================================
        Pass
        {
            Name "MotionEstimatePass"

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

            TEXTURE2D(_PrevLumaTex);
            SAMPLER(sampler_PrevLumaTex);
            float4 _PrevLumaTex_TexelSize;

            TEXTURE2D(_CurrLumaTex);
            SAMPLER(sampler_CurrLumaTex);
            float4 _CurrLumaTex_TexelSize;

            TEXTURE2D(_PrevMotionTex);
            SAMPLER(sampler_PrevMotionTex);

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            inline float SampleCurrL(float2 uv)
            {
                return SAMPLE_TEXTURE2D_LOD(_CurrLumaTex, sampler_CurrLumaTex, saturate(uv), 0).r;
            }

            inline float SamplePrevL(float2 uv)
            {
                return SAMPLE_TEXTURE2D_LOD(_PrevLumaTex, sampler_PrevLumaTex, saturate(uv), 0).r;
            }

            // 5-tap cross patch SAD between Curr(uv) and Prev(uv - mv)
            inline float EvalPatchSad(float2 uv, float2 mv, float2 ts, float c0, float cL, float cR, float cU, float cD)
            {
                float2 pUv = uv - mv;
                float s = abs(c0 - SamplePrevL(pUv));
                s += abs(cL - SamplePrevL(pUv - float2(ts.x, 0.0)));
                s += abs(cR - SamplePrevL(pUv + float2(ts.x, 0.0)));
                s += abs(cU - SamplePrevL(pUv + float2(0.0, ts.y)));
                s += abs(cD - SamplePrevL(pUv - float2(0.0, ts.y)));
                return s * 0.2;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 ts = _CurrLumaTex_TexelSize.xy;

                float c0 = SampleCurrL(uv);
                float cL = SampleCurrL(uv - float2(ts.x, 0.0));
                float cR = SampleCurrL(uv + float2(ts.x, 0.0));
                float cU = SampleCurrL(uv + float2(0.0, ts.y));
                float cD = SampleCurrL(uv - float2(0.0, ts.y));

                float contrast = abs(cL - cR) + abs(cU - cD);
                float zeroSad = EvalPatchSad(uv, float2(0.0, 0.0), ts, c0, cL, cR, cU, cD);
                float bestSad = zeroSad;
                float2 bestMv = float2(0.0, 0.0);

                // Static or flat regions -> zero motion (prevents background/subtitle shimmer)
                if (zeroSad < 0.008 || contrast < 0.015)
                {
                    float confStatic = saturate(1.0 - zeroSad * 8.0);
                    return half4(0.0h, 0.0h, (half)confStatic, (half)saturate(zeroSad));
                }

                // Candidate 1: Temporal predictor from previous frame's smoothed motion
                float4 prevMvData = SAMPLE_TEXTURE2D_LOD(_PrevMotionTex, sampler_PrevMotionTex, uv, 0);
                float2 predMv = clamp(prevMvData.xy * 0.80, float2(-0.025, -0.025), float2(0.025, 0.025));
                if (dot(predMv, predMv) > 1e-7)
                {
                    float predSad = EvalPatchSad(uv, predMv, ts, c0, cL, cR, cU, cD);
                    if (predSad < bestSad * 0.94)
                    {
                        bestSad = predSad;
                        bestMv = predMv;
                    }
                }

                // Stage 1: Coarse 8-direction search at +/- 2.5 texels
                float2 coarseStep = ts * 2.5;
                float2 baseMv = bestMv;

                [unroll]
                for (int iy = -1; iy <= 1; iy++)
                {
                    [unroll]
                    for (int ix = -1; ix <= 1; ix++)
                    {
                        if (ix == 0 && iy == 0) continue;
                        float2 candMv = baseMv + float2((float)ix, (float)iy) * coarseStep;
                        float sad = EvalPatchSad(uv, candMv, ts, c0, cL, cR, cU, cD);
                        if (sad < bestSad)
                        {
                            bestSad = sad;
                            bestMv = candMv;
                        }
                    }
                }

                // Stage 2: Fine 4-neighbor refinement at +/- 1 texel
                float sadL = EvalPatchSad(uv, bestMv - float2(ts.x, 0.0), ts, c0, cL, cR, cU, cD);
                float sadR = EvalPatchSad(uv, bestMv + float2(ts.x, 0.0), ts, c0, cL, cR, cU, cD);
                float sadD = EvalPatchSad(uv, bestMv - float2(0.0, ts.y), ts, c0, cL, cR, cU, cD);
                float sadU = EvalPatchSad(uv, bestMv + float2(0.0, ts.y), ts, c0, cL, cR, cU, cD);

                if (sadL < bestSad) { bestSad = sadL; bestMv.x -= ts.x; }
                else if (sadR < bestSad) { bestSad = sadR; bestMv.x += ts.x; }

                if (sadD < bestSad) { bestSad = sadD; bestMv.y -= ts.y; }
                else if (sadU < bestSad) { bestSad = sadU; bestMv.y += ts.y; }

                float denomX = max(sadL + sadR - 2.0 * bestSad, 1e-4);
                float denomY = max(sadD + sadU - 2.0 * bestSad, 1e-4);
                float subX = clamp(0.5 * (sadL - sadR) / denomX, -0.5, 0.5);
                float subY = clamp(0.5 * (sadD - sadU) / denomY, -0.5, 0.5);
                bestMv += float2(subX, subY) * ts;

                // Strict improvement gate: reject motion unless it beats zero-motion decisively (eliminates false MVs!)
                if (bestSad >= zeroSad * 0.78 - 0.005 || bestSad > 0.095)
                {
                    bestMv = float2(0.0, 0.0);
                    bestSad = zeroSad;
                }

                // Conservative displacement clamp (2.8% screen max) prevents jelly/tearing on fast close-ups
                bestMv = clamp(bestMv, float2(-0.028, -0.028), float2(0.028, 0.028));

                float conf = saturate(1.0 - bestSad * 8.5);
                float edgeMask = smoothstep(0.0, 0.08, uv.x) * smoothstep(1.0, 0.92, uv.x)
                               * smoothstep(0.0, 0.08, uv.y) * smoothstep(1.0, 0.92, uv.y);
                bestMv *= edgeMask;

                return half4((half)bestMv.x, (half)bestMv.y, (half)conf, (half)saturate(zeroSad));
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 2: Confidence-Weighted Spatial Motion Denoise (128x72)
        // =========================================================================
        Pass
        {
            Name "MotionSmoothPass"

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

            TEXTURE2D(_MotionTex);
            SAMPLER(sampler_MotionTex);
            float4 _MotionTex_TexelSize;

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 ts = _MotionTex_TexelSize.xy;

                float4 mC = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, uv, 0);
                float4 mL = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, saturate(uv - float2(ts.x, 0.0)), 0);
                float4 mR = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, saturate(uv + float2(ts.x, 0.0)), 0);
                float4 mU = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, saturate(uv + float2(0.0, ts.y)), 0);
                float4 mD = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, saturate(uv - float2(0.0, ts.y)), 0);

                // Suppress motion vectors right on sharp motion discontinuities (foreground/background silhouettes)
                // to eliminate halo/morphing artifacts around moving people!
                float mvGrad = max(
                    max(length(mL.xy - mC.xy), length(mR.xy - mC.xy)),
                    max(length(mU.xy - mC.xy), length(mD.xy - mC.xy))
                );
                float silhouetteGuard = 1.0 - smoothstep(0.008, 0.022, mvGrad);

                float wC = 2.0 * (0.20 + mC.z);
                float wL = (0.20 + mL.z) * rcp(1.0 + length(mL.xy - mC.xy) * 65.0);
                float wR = (0.20 + mR.z) * rcp(1.0 + length(mR.xy - mC.xy) * 65.0);
                float wU = (0.20 + mU.z) * rcp(1.0 + length(mU.xy - mC.xy) * 65.0);
                float wD = (0.20 + mD.z) * rcp(1.0 + length(mD.xy - mC.xy) * 65.0);

                float wSum = max(wC + wL + wR + wU + wD, 1e-4);
                float2 avgMv = (mC.xy * wC + mL.xy * wL + mR.xy * wR + mU.xy * wU + mD.xy * wD) / wSum;
                float avgConf = (mC.z * wC + mL.z * wL + mR.z * wR + mU.z * wU + mD.z * wD) / wSum;

                float avgDiff = (mC.w + mL.w + mR.w + mU.w + mD.w) * 0.2;
                float cutSuppress = 1.0 - smoothstep(0.14, 0.28, avgDiff);

                float finalGate = cutSuppress * silhouetteGuard;
                avgMv *= finalGate;
                avgConf *= finalGate;

                return half4((half)avgMv.x, (half)avgMv.y, (half)avgConf, (half)avgDiff);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 3: Artifact-Free Motion-Compensated Frame Interpolation
        // Strictly interpolates in [0, 1] (zero blind extrapolation) and ALWAYS falls
        // back to the clean UNWARPED frame whenever warped Prev/Curr disagree!
        // =========================================================================
        Pass
        {
            Name "MotionCompensatedInterpolatePass"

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

            TEXTURE2D(_PrevFrameTex);
            SAMPLER(sampler_PrevFrameTex);

            TEXTURE2D(_CurrFrameTex);
            SAMPLER(sampler_CurrFrameTex);

            TEXTURE2D(_MotionTex);
            SAMPLER(sampler_MotionTex);

            CBUFFER_START(UnityPerMaterial)
                float _InterpPhase;
                float _SceneCutFactor;
                float _MotionStrength;
                float _MaxExtrapolation;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float t = saturate(_InterpPhase);

                // Endpoints or hard scene cut -> clean unwarped frame (1 fetch)
                if (_SceneCutFactor > 0.5 || _MotionStrength <= 0.001 || t >= 0.985)
                {
                    half3 directCurr = SAMPLE_TEXTURE2D_LOD(_CurrFrameTex, sampler_CurrFrameTex, uv, 0).rgb;
                    return half4(directCurr, 1.0h);
                }
                if (t <= 0.015)
                {
                    half3 directPrev = SAMPLE_TEXTURE2D_LOD(_PrevFrameTex, sampler_PrevFrameTex, uv, 0).rgb;
                    return half4(directPrev, 1.0h);
                }

                float4 mvData = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, uv, 0);
                float conf = smoothstep(0.45, 0.85, mvData.z);
                float2 mv = mvData.xy * (_MotionStrength * conf);

                // Clean unwarped current frame used as guaranteed artifact-free fallback
                half3 rawCurr = SAMPLE_TEXTURE2D_LOD(_CurrFrameTex, sampler_CurrFrameTex, uv, 0).rgb;

                // If motion vector is negligible or low confidence, skip warping completely (zero jelly/distortion)
                if (dot(mv, mv) < 1e-7)
                {
                    half3 rawPrev = SAMPLE_TEXTURE2D_LOD(_PrevFrameTex, sampler_PrevFrameTex, uv, 0).rgb;
                    half rawDiff = dot(abs(rawPrev - rawCurr), half3(0.299h, 0.587h, 0.114h));
                    // Subtle temporal blend only on gentle motion; snap cleanly on fast changes/captions
                    half safeBlend = 1.0h - smoothstep(0.05h, 0.14h, rawDiff);
                    half3 cleanFallback = lerp(rawCurr, lerp(rawPrev, rawCurr, (half)t), safeBlend);
                    return half4(cleanFallback, 1.0h);
                }

                float2 uvPrev = saturate(uv - mv * t);
                float2 uvCurr = saturate(uv + mv * (1.0 - t));

                half3 cPrev = SAMPLE_TEXTURE2D_LOD(_PrevFrameTex, sampler_PrevFrameTex, uvPrev, 0).rgb;
                half3 cCurr = SAMPLE_TEXTURE2D_LOD(_CurrFrameTex, sampler_CurrFrameTex, uvCurr, 0).rgb;

                // Strict artifact guard: if warped Prev and Curr disagree at all (fast foreground,
                // occlusion, text/HUD, silhouette edge), blend cleanly to UNWARPED rawCurr instead of warped pixels!
                half warpedDiff = dot(abs(cPrev - cCurr), half3(0.299h, 0.587h, 0.114h));
                half validWarp = (1.0h - smoothstep(0.055h, 0.145h, warpedDiff)) * (half)conf;

                half3 warpedInterp = lerp(cPrev, cCurr, (half)t);
                half3 outRgb = lerp(rawCurr, warpedInterp, validWarp);
                return half4(outRgb, 1.0h);
            }
            ENDHLSL
        }
    }
}
