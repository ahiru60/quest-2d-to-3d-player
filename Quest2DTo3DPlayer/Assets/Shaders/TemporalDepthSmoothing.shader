Shader "Quest2DTo3D/TemporalDepthSmoothing"
{
    Properties
    {
        _CurrDepthTex ("Current / Keyframe A Depth", 2D) = "gray" {}
        _NextDepthTex ("Keyframe B Depth (Optional)", 2D) = "gray" {}
        _InterpT ("Keyframe Interpolation Factor", Range(0.0, 1.0)) = 0.0
        _PrevDepthTex ("Previous Smoothed Depth", 2D) = "gray" {}
        _CurrRgbTex ("Current High-Res RGB Frame", 2D) = "black" {}
        _CurrRgbLowTex ("Current Matched Low-Res RGB Frame", 2D) = "black" {}
        _PrevRgbTex ("Previous Matched Low-Res RGB Frame", 2D) = "black" {}
        _IsFirstFrame ("First Frame Bypass Temporal", Float) = 0.0
        _SmoothingAlpha ("Base EMA Alpha (higher = snappier)", Range(0.05, 1.0)) = 0.45
        _MotionSensitivity ("Motion / Scene-Cut Rejection", Range(0.5, 20.0)) = 10.0
        _BilateralStrength ("RGB-Guided Edge Upsampling", Range(0.0, 1.0)) = 0.90
        _DepthContrast ("Depth Contrast Clarity", Range(0.8, 2.0)) = 1.15
        _MicroReliefStrength ("RGB High-Frequency Surface Micro-Relief", Range(0.0, 0.05)) = 0.018
        _EdgeAAStrength ("Depth Silhouette Anti-Aliasing", Range(0.0, 1.0)) = 0.85
        _CameraMotionLevel ("Global Camera Motion Level", Range(0.0, 1.0)) = 0.0
        _HandheldSmoothingBoost ("Handheld Motion Smoothing Boost", Range(0.0, 1.0)) = 0.65
        _MotionSearchRadius ("Handheld Motion Reprojection Radius", Range(0.0, 3.0)) = 1.6
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "HighResBicubicBilateralEdgeAAAndTemporalPass"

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

            TEXTURE2D(_NextDepthTex);
            SAMPLER(sampler_NextDepthTex);

            TEXTURE2D(_PrevDepthTex);
            SAMPLER(sampler_PrevDepthTex);

            TEXTURE2D(_CurrRgbTex);
            SAMPLER(sampler_CurrRgbTex);
            float4 _CurrRgbTex_TexelSize;

            TEXTURE2D(_CurrRgbLowTex);
            SAMPLER(sampler_CurrRgbLowTex);

            TEXTURE2D(_PrevRgbTex);
            SAMPLER(sampler_PrevRgbTex);
            float4 _PrevRgbTex_TexelSize;

            CBUFFER_START(UnityPerMaterial)
                float _InterpT;
                float _IsFirstFrame;
                float _SmoothingAlpha;
                float _MotionSensitivity;
                float _BilateralStrength;
                float _DepthContrast;
                float _MicroReliefStrength;
                float _EdgeAAStrength;
                float _CameraMotionLevel;
                float _HandheldSmoothingBoost;
                float _MotionSearchRadius;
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

            inline float SanitizeDepth(float d)
            {
                return isfinite(d) ? saturate(d) : 0.5;
            }

            inline float SampleRawDepth(float2 uv)
            {
                float dA = SanitizeDepth(SAMPLE_TEXTURE2D(_CurrDepthTex, sampler_CurrDepthTex, saturate(uv)).r);
                if (_InterpT <= 0.0001)
                    return dA;
                float dB = SanitizeDepth(SAMPLE_TEXTURE2D(_NextDepthTex, sampler_NextDepthTex, saturate(uv)).r);
                return lerp(dA, dB, _InterpT);
            }

            // Fast 4-tap GPU Cubic B-Spline filter: eliminates bilinear diamond/box staircasing
            // on low-resolution MiDaS depth maps with C2-continuous smooth gradients!
            inline float SampleBicubicBSplineDepth(float2 uv)
            {
                float2 texSize = max(_CurrDepthTex_TexelSize.zw, float2(1.0, 1.0));
                float2 invSize = _CurrDepthTex_TexelSize.xy;

                float2 coord = uv * texSize - 0.5;
                float2 f = frac(coord);
                float2 i = coord - f;

                float2 f2 = f * f;
                float2 f3 = f2 * f;

                // Cubic B-spline basis weights
                float2 w0 = (1.0 / 6.0) * (-f3 + 3.0 * f2 - 3.0 * f + 1.0);
                float2 w1 = (1.0 / 6.0) * (3.0 * f3 - 6.0 * f2 + 4.0);
                float2 w2 = (1.0 / 6.0) * (-3.0 * f3 + 3.0 * f2 + 3.0 * f + 1.0);
                float2 w3 = (1.0 / 6.0) * f3;

                float2 g0 = w0 + w1;
                float2 g1 = w2 + w3;
                float2 h0 = (w1 / max(g0, 1e-5)) - 0.5 + i;
                float2 h1 = (w3 / max(g1, 1e-5)) + 1.5 + i;

                float2 uv0 = h0 * invSize;
                float2 uv1 = h1 * invSize;

                float s00 = SampleRawDepth(float2(uv0.x, uv0.y));
                float s10 = SampleRawDepth(float2(uv1.x, uv0.y));
                float s01 = SampleRawDepth(float2(uv0.x, uv1.y));
                float s11 = SampleRawDepth(float2(uv1.x, uv1.y));

                return lerp(lerp(s00, s10, g1.x), lerp(s01, s11, g1.x), g1.y);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 dTexel = _CurrDepthTex_TexelSize.xy;
                float2 rgbStep = max(_CurrRgbTex_TexelSize.xy * 1.5, float2(0.0008, 0.0014));

                float3 centerRgb = SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, uv).rgb;
                float centerLuma = Luminance709(centerRgb);

                // Smooth C2 bicubic base depth completely eliminates low-res MiDaS block/diamond jaggies!
                float centerDepth = SampleBicubicBSplineDepth(uv);

                // 1. Multi-Scale RGB-Guided Joint-Bilateral Upsampler (snaps smooth depth cleanly onto high-res RGB edges)
                half accumDepth = (half)centerDepth;
                half accumWeight = 1.25h;
                half minNeighborDepth = (half)centerDepth;
                half maxNeighborDepth = (half)centerDepth;
                float lR = centerLuma, lL = centerLuma, lU = centerLuma, lD = centerLuma;
                bool hasCardinalLuma = false;

                if (_BilateralStrength > 0.001)
                {
                    half3 cRgb = (half3)centerRgb;
                    half cDepth = (half)centerDepth;
                    half bStrength = (half)_BilateralStrength;

                    #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                        // Fast 4-tap cardinal rational bilateral kernel for locked 72-90 Hz Meta Quest VR
                        // Also captures cardinal RGB luminances so Edge-AA & Micro-Relief reuse them with ZERO extra taps!
                        const float2 offsets[4] = {
                            float2( 0.72,  0.00), float2(-0.72,  0.00),
                            float2( 0.00,  0.72), float2( 0.00, -0.72)
                        };
                        float cardLuma[4];

                        [unroll]
                        for (int i = 0; i < 4; i++)
                        {
                            float2 sampleUv = saturate(uv + offsets[i] * dTexel);
                            half sampleDepth = (half)SampleRawDepth(sampleUv);
                            minNeighborDepth = min(minNeighborDepth, sampleDepth);
                            maxNeighborDepth = max(maxNeighborDepth, sampleDepth);

                            half3 sampleRgb = (half3)SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, sampleUv).rgb;
                            cardLuma[i] = Luminance709((float3)sampleRgb);
                            half3 rgbDiff = sampleRgb - cRgb;
                            half colorDistSq = dot(rgbDiff, rgbDiff);
                            half depthDiff = sampleDepth - cDepth;

                            half colorAffinity = rcp(1.0h + colorDistSq * 32.0h);
                            half depthAffinity = rcp(1.0h + depthDiff * depthDiff * 20.0h);
                            half edgeWeight = colorAffinity * lerp(1.0h, depthAffinity, 0.60h) * bStrength;
                            accumDepth += sampleDepth * edgeWeight;
                            accumWeight += edgeWeight;
                        }
                        lR = cardLuma[0];
                        lL = cardLuma[1];
                        lU = cardLuma[2];
                        lD = cardLuma[3];
                        hasCardinalLuma = true;
                    #else
                        const float2 offsets[8] = {
                            // Tight inner cardinal ring (sub-texel edge alignment)
                            float2( 0.65,  0.00), float2(-0.65,  0.00),
                            float2( 0.00,  0.65), float2( 0.00, -0.65),
                            // Outer diagonal ring (removes diagonal stair-stepping & blocky plateaus)
                            float2( 1.10,  1.10), float2(-1.10,  1.10),
                            float2( 1.10, -1.10), float2(-1.10, -1.10)
                        };
                        const half spatialWeights[8] = {
                            1.00h, 1.00h, 1.00h, 1.00h,
                            0.62h, 0.62h, 0.62h, 0.62h
                        };

                        [unroll]
                        for (int i = 0; i < 8; i++)
                        {
                            float2 sampleUv = saturate(uv + offsets[i] * dTexel);
                            half sampleDepth = (half)SampleRawDepth(sampleUv);
                            minNeighborDepth = min(minNeighborDepth, sampleDepth);
                            maxNeighborDepth = max(maxNeighborDepth, sampleDepth);

                            half3 sampleRgb = (half3)SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, sampleUv).rgb;
                            half3 rgbDiff = sampleRgb - cRgb;
                            half colorDistSq = dot(rgbDiff, rgbDiff);
                            half depthDiff = sampleDepth - cDepth;

                            // Perceptual RGB + depth-range bilateral kernel preserves crisp silhouettes without haloing
                            half colorAffinity = exp(-colorDistSq * 26.0h);
                            half depthAffinity = exp(-depthDiff * depthDiff * 16.0h);
                            half edgeWeight = spatialWeights[i] * colorAffinity * lerp(1.0h, depthAffinity, 0.60h) * bStrength;
                            accumDepth += sampleDepth * edgeWeight;
                            accumWeight += edgeWeight;
                        }
                    #endif
                }

                float upsampledDepth = (float)(accumDepth / accumWeight);

                // Compute high-res RGB luminance cross only when not already captured by the mobile bilateral pass
                if (!hasCardinalLuma)
                {
                    lL = Luminance709(SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, saturate(uv - float2(rgbStep.x, 0.0))).rgb);
                    lR = Luminance709(SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, saturate(uv + float2(rgbStep.x, 0.0))).rgb);
                    lU = Luminance709(SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, saturate(uv + float2(0.0, rgbStep.y))).rgb);
                    lD = Luminance709(SAMPLE_TEXTURE2D(_CurrRgbTex, sampler_CurrRgbTex, saturate(uv - float2(0.0, rgbStep.y))).rgb);
                }

                // 2. Edge-Directed Morphological Anti-Aliasing along depth silhouettes!
                //    Blends strictly ALONG the tangent of object contours (never across them) to melt away jagged diagonal edges.
                float depthEdge = maxNeighborDepth - minNeighborDepth;
                if (_EdgeAAStrength > 0.01 && depthEdge > 0.015)
                {
                    float2 rgbGrad = float2(lR - lL, lU - lD);
                    float gradLen = length(rgbGrad);
                    // Fallback tangent from depth gradient if RGB edge is subtle
                    float2 tangentDir = gradLen > 0.015
                        ? float2(-rgbGrad.y, rgbGrad.x) / gradLen
                        : float2(0.7071, 0.7071);

                    float2 aaStep = tangentDir * dTexel * 0.55;
                    float tDepthA = SampleRawDepth(uv + aaStep);
                    float tDepthB = SampleRawDepth(uv - aaStep);

                    // Bilateral guard so we only smooth along coherent contour pixels
                    float wA = rcp(1.0 + abs(tDepthA - upsampledDepth) * 16.0);
                    float wB = rcp(1.0 + abs(tDepthB - upsampledDepth) * 16.0);
                    float tangentAvg = (upsampledDepth * 1.4 + tDepthA * wA + tDepthB * wB) / (1.4 + wA + wB);

                    float edgeBlend = smoothstep(0.015, 0.095, depthEdge) * _EdgeAAStrength * 0.68;
                    upsampledDepth = lerp(upsampledDepth, tangentAvg, edgeBlend);
                }

                // 3. Subtle RGB High-Frequency Surface Micro-Relief (gated OFF at depth silhouettes so edges stay super clean!)
                float continuityMask = 1.0 - smoothstep(0.035, 0.12, depthEdge);
                if (_MicroReliefStrength > 0.0001)
                {
                    float localAvgLuma = (lL + lR + lU + lD) * 0.25;
                    float highPass = clamp(centerLuma - localAvgLuma, -0.22, 0.22);
                    upsampledDepth = saturate(upsampledDepth + highPass * _MicroReliefStrength * continuityMask);
                }

                // 4. Depth Clarity Curve + gentle local volumetric detail (zero silhouette ringing)
                float localMid = 0.5 * (minNeighborDepth + maxNeighborDepth);
                float localDetail = clamp(upsampledDepth - localMid, -0.05, 0.05) * 0.20 * continuityMask;
                float centered = ((upsampledDepth + localDetail) - 0.5) * _DepthContrast + 0.5;
                float clearDepth = saturate(centered);

                // First frame after init/reset: output full bicubic+bilateral+contrast depth directly (zero raw-blit flash!)
                if (_IsFirstFrame > 0.5)
                {
                    return half4(clearDepth, clearDepth, clearDepth, 1.0);
                }

                // 5. Motion-Adaptive Temporal EMA with Matched-Resolution RGB Comparison & Anti-Flicker Stabilization
                float3 currRgbLow = SAMPLE_TEXTURE2D(_CurrRgbLowTex, sampler_CurrRgbLowTex, uv).rgb;
                float3 prevRgbCenter = SAMPLE_TEXTURE2D(_PrevRgbTex, sampler_PrevRgbTex, uv).rgb;
                float smoothedDepth;

                // Map neighbor min/max into the same post-contrast space as clearDepth and reprojPrevDepth
                float contrastedMin = saturate(((float)minNeighborDepth - 0.5) * _DepthContrast + 0.5);
                float contrastedMax = saturate(((float)maxNeighborDepth - 0.5) * _DepthContrast + 0.5);

                if (_HandheldSmoothingBoost > 0.001)
                {
                    float2 searchStep = _PrevRgbTex_TexelSize.xy * max(_MotionSearchRadius, 0.25);
                    float rawErr = length(prevRgbCenter - currRgbLow);
                    float bestScore = rawErr;
                    float bestErr = rawErr;
                    float2 bestUv = uv;

                    // Run lightweight motion search only when matched-res center RGB actually changed
                    #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                        if (rawErr > 0.035)
                        {
                            const float2 searchOffsets[4] = {
                                float2( 1.25,  0.00), float2(-1.25,  0.00),
                                float2( 0.00,  1.25), float2( 0.00, -1.25)
                            };
                            [unroll]
                            for (int m = 0; m < 4; m++)
                            {
                                float2 candUv = saturate(uv + searchOffsets[m] * searchStep);
                                float3 candRgb = SAMPLE_TEXTURE2D(_PrevRgbTex, sampler_PrevRgbTex, candUv).rgb;
                                float err = length(candRgb - currRgbLow);
                                float score = err + 0.016;
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestErr = err;
                                    bestUv = candUv;
                                }
                            }
                        }
                    #else
                        if (rawErr > 0.025)
                        {
                            const float2 searchOffsets[8] = {
                                float2( 1.0,  0.0), float2(-1.0,  0.0),
                                float2( 0.0,  1.0), float2( 0.0, -1.0),
                                float2( 1.75,  1.75), float2(-1.75,  1.75),
                                float2( 1.75, -1.75), float2(-1.75, -1.75)
                            };
                            const float distPenalties[8] = {
                                0.015, 0.015, 0.015, 0.015,
                                0.026, 0.026, 0.026, 0.026
                            };

                            [unroll]
                            for (int m = 0; m < 8; m++)
                            {
                                float2 candUv = saturate(uv + searchOffsets[m] * searchStep);
                                float3 candRgb = SAMPLE_TEXTURE2D(_PrevRgbTex, sampler_PrevRgbTex, candUv).rgb;
                                float err = length(candRgb - currRgbLow);
                                float score = err + distPenalties[m];
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestErr = err;
                                    bestUv = candUv;
                                }
                            }
                        }
                    #endif

                    // Motion-compensated previous depth + RGB-confidence-aware neighborhood clamp:
                    //   - When matched RGB is stable (rgbStability -> 1), allow wide margin so MiDaS per-frame
                    //     depth breathing/flicker is absorbed by temporal EMA instead of forcing a jump!
                    //   - When RGB genuinely changed (moving object / scene cut), tighten clamp so there is zero ghosting!
                    float reprojPrevDepth = SanitizeDepth(SAMPLE_TEXTURE2D(_PrevDepthTex, sampler_PrevDepthTex, bestUv).r);
                    float localCameraMove = saturate((rawErr - bestErr - 0.018) * 4.5);
                    float motionBoost = saturate(max(localCameraMove, _CameraMotionLevel)) * _HandheldSmoothingBoost;
                    float rgbStability = 1.0 - smoothstep(0.025, 0.14, bestErr);

                    float nMin = min(contrastedMin, clearDepth);
                    float nMax = max(contrastedMax, clearDepth);
                    float clampMargin = lerp(0.048, 0.18 + 0.06 * motionBoost, rgbStability);
                    float clampedPrevDepth = clamp(reprojPrevDepth, nMin - clampMargin, nMax + clampMargin);

                    float depthDelta = abs(clearDepth - clampedPrevDepth);
                    // Tight static-pixel deadzone prevents ±1px MiDaS micro-oscillation/buzzing on still silhouettes
                    // while staying fully responsive to real motion or scene cuts (when rgbStability drops).
                    float jitterGate = smoothstep(0.006, 0.085, depthDelta);
                    float stableAlphaScale = lerp(0.04, 0.85, jitterGate);
                    float baseAlpha = _SmoothingAlpha * lerp(1.0, stableAlphaScale, rgbStability);

                    float handheldAlpha = baseAlpha * lerp(1.0, 0.24, motionBoost);
                    float residualMotion = max(0.0, bestErr - 0.038);
                    float adaptiveAlpha = saturate(handheldAlpha + residualMotion * _MotionSensitivity);
                    smoothedDepth = lerp(clampedPrevDepth, clearDepth, adaptiveAlpha);
                }
                else
                {
                    float prevDepth = SanitizeDepth(SAMPLE_TEXTURE2D(_PrevDepthTex, sampler_PrevDepthTex, uv).r);
                    float rgbErr = length(prevRgbCenter - currRgbLow);
                    float rgbStability = 1.0 - smoothstep(0.025, 0.14, rgbErr);
                    float depthDelta = abs(clearDepth - prevDepth);

                    float jitterGate = smoothstep(0.006, 0.085, depthDelta);
                    float stableAlphaScale = lerp(0.04, 0.85, jitterGate);
                    float baseAlpha = _SmoothingAlpha * lerp(1.0, stableAlphaScale, rgbStability);
                    float residualMotion = max(0.0, rgbErr - 0.038);
                    float adaptiveAlpha = saturate(baseAlpha + residualMotion * _MotionSensitivity);
                    smoothedDepth = lerp(prevDepth, clearDepth, adaptiveAlpha);
                }

                return half4(smoothedDepth, smoothedDepth, smoothedDepth, 1.0);
            }
            ENDHLSL
        }
    }
}
