Shader "Quest2DTo3D/StereoViewSynthesis"
{
    Properties
    {
        _MainTex ("2D Video RGB", 2D) = "black" {}
        _DepthTex ("Smoothed Depth (Near=1, Far=0)", 2D) = "gray" {}
        _DepthStrength ("3D Disparity Strength", Range(0.0, 0.08)) = 0.032
        _Convergence ("Zero-Parallax Convergence", Range(0.0, 1.0)) = 0.5
        _RaymarchSteps ("Epipolar Raymarch Steps", Range(1, 8)) = 6
        _Sharpness ("Contrast Adaptive Sharpening", Range(0.0, 1.0)) = 0.18
        [KeywordEnum(VR_Stereo, SBS_Preview, Depth_Debug, Anaglyph_Preview)] _ViewMode ("View Mode", Float) = 0
        _InvertDepth ("Invert Depth", Float) = 0
        _CornerRadius ("Rounded Corner Radius", Range(0.0, 0.25)) = 0.052
        _ScreenAspect ("Screen Aspect Ratio (W/H)", Float) = 1.7778
        _BezelWidth ("Subtle Glass Rim Width", Range(0.0, 0.015)) = 0.0
        _BezelColor ("Subtle Rim Tint", Color) = (0.72, 0.80, 0.92, 0.0)
        _ScreenGlow ("Screen Highlight Glow (HDR)", Range(0.0, 0.8)) = 0.24
        _OffscreenEyeSign ("Offscreen Eye Sign (-1=L, +1=R)", Float) = -1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent-100"
        }

        Pass
        {
            Name "StereoSynthesisPass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _VIEWMODE_VR_STEREO _VIEWMODE_SBS_PREVIEW _VIEWMODE_DEPTH_DEBUG _VIEWMODE_ANAGLYPH_PREVIEW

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
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;

            TEXTURE2D(_DepthTex);
            SAMPLER(sampler_DepthTex);
            float4 _DepthTex_TexelSize;

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BezelColor;
                float _DepthStrength;
                float _Convergence;
                float _RaymarchSteps;
                float _Sharpness;
                float _ViewMode;
                float _InvertDepth;
                float _CornerRadius;
                float _ScreenAspect;
                float _BezelWidth;
                float _ScreenGlow;
                float _OffscreenEyeSign;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
                return OUT;
            }

            // Analytical aspect-corrected rounded rectangle SDF in normalized height space
            inline float ComputeRoundedScreenSDF(float2 uv)
            {
                float aspect = max(_ScreenAspect, 0.25);
                float2 halfExtents = float2(aspect * 0.5, 0.5);
                float2 p = (uv - 0.5) * float2(aspect, 1.0);
                float r = clamp(_CornerRadius, 0.0, min(halfExtents.x, halfExtents.y) * 0.95);
                float2 q = abs(p) - (halfExtents - r);
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            // Lightweight 5-tap Contrast Adaptive Sharpening (CAS) with explicit screen-space derivatives
            // and minification taper so minified VR video never amplifies aliasing or shimmer.
            inline float3 SampleSharpenedMain(float2 uv, float2 ddxUv, float2 ddyUv, float strength)
            {
                float3 c = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, uv, ddxUv, ddyUv).rgb;
                if (strength <= 0.001)
                    return c;

                // Measure screen-space texel footprint; taper sharpening down when minified (>1.05 video texels/pixel)
                // so high-frequency details never shimmer when moving your head in VR.
                float2 texelsPerPixel = max(abs(ddxUv), abs(ddyUv)) * _MainTex_TexelSize.zw;
                float minification = max(texelsPerPixel.x, texelsPerPixel.y);
                float effectiveStrength = strength * (1.0 - smoothstep(1.05, 1.85, minification));
                if (effectiveStrength <= 0.005)
                    return c;

                float2 ts = _MainTex_TexelSize.xy;
                float3 n = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, saturate(uv + float2(0.0, ts.y)), ddxUv, ddyUv).rgb;
                float3 s = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, saturate(uv - float2(0.0, ts.y)), ddxUv, ddyUv).rgb;
                float3 e = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, saturate(uv + float2(ts.x, 0.0)), ddxUv, ddyUv).rgb;
                float3 w = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, saturate(uv - float2(ts.x, 0.0)), ddxUv, ddyUv).rgb;

                float3 minRgb = min(c, min(min(n, s), min(e, w)));
                float3 maxRgb = max(c, max(max(n, s), max(e, w)));

                float3 amp = saturate(min(minRgb, 1.0 - maxRgb) * rcp(max(maxRgb, 0.0001)));
                amp = sqrt(amp);
                float peak = -rcp(lerp(8.0, 5.0, saturate(effectiveStrength)));
                float3 weight = amp * peak;

                float3 sharpened = (c + (n + s + e + w) * weight) * rcp(1.0 + 4.0 * weight);
                return saturate(sharpened);
            }

            inline float SampleNormalizedDepth(float2 uv)
            {
                float d = SAMPLE_TEXTURE2D(_DepthTex, sampler_DepthTex, saturate(uv)).r;
                return _InvertDepth > 0.5 ? (1.0 - d) : d;
            }

            // Edge-preserving anti-aliased depth filter (fast 3-tap rational on mobile Quest, 5-tap 2D on PC)
            inline float SampleAntiAliasedDepth(float2 uv)
            {
                float2 dt = _DepthTex_TexelSize.xy * 0.90;
                float dC = SampleNormalizedDepth(uv);
                float dL = SampleNormalizedDepth(uv - float2(dt.x, 0.0));
                float dR = SampleNormalizedDepth(uv + float2(dt.x, 0.0));

                #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                    float wL = rcp(1.0 + abs(dL - dC) * 10.0);
                    float wR = rcp(1.0 + abs(dR - dC) * 10.0);
                    float num = dC * 1.6 + (dL * wL + dR * wR) * 0.65;
                    float den = 1.6 + (wL + wR) * 0.65;
                    return num / den;
                #else
                    float wL = exp(-abs(dL - dC) * 8.0);
                    float wR = exp(-abs(dR - dC) * 8.0);
                    float dU = SampleNormalizedDepth(uv + float2(0.0, dt.y));
                    float dD = SampleNormalizedDepth(uv - float2(0.0, dt.y));
                    float wU = exp(-abs(dU - dC) * 8.0);
                    float wD = exp(-abs(dD - dC) * 8.0);

                    float num = dC * 1.6 + (dL * wL + dR * wR + dU * wU + dD * wD) * 0.65;
                    float den = 1.6 + (wL + wR + wU + wD) * 0.65;
                    return num / den;
                #endif
            }

            // Epipolar parallax raymarch with anti-aliased depth, explicit geometric UV gradients & smooth disocclusion fill
            float3 SynthesizeEyeColor(float2 baseUv, float2 ddxUv, float2 ddyUv, float eyeSign)
            {
                #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                    int steps = clamp((int)_RaymarchSteps, 1, 3);
                    const float relax = 0.64;
                #else
                    int steps = clamp((int)_RaymarchSteps, 1, 8);
                    const float relax = 0.56;
                #endif
                float maxShift = _DepthStrength * eyeSign;

                float2 warpedUv = baseUv;
                float minBgDepth = SampleNormalizedDepth(baseUv);

                [loop]
                for (int i = 0; i < steps; i++)
                {
                    float d = SampleNormalizedDepth(warpedUv);
                    minBgDepth = min(minBgDepth, d);
                    float disparity = (d - _Convergence) * maxShift;
                    float2 candidateUv = float2(baseUv.x + disparity, baseUv.y);
                    warpedUv = lerp(warpedUv, candidateUv, relax);
                }

                // Final edge-preserving AA depth sample eliminates silhouette stair-stepping
                float finalDepth = SampleAntiAliasedDepth(warpedUv);
                float2 finalUv = float2(saturate(baseUv.x + (finalDepth - _Convergence) * maxShift), baseUv.y);
                #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                    // Single hardware Trilinear + 8x Aniso sample on Quest mobile avoids 5x SAMPLE_TEXTURE2D_GRAD ALU/bandwidth hit in stereo!
                    float3 rgb = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, finalUv, ddxUv, ddyUv).rgb;
                #else
                    float3 rgb = SampleSharpenedMain(finalUv, ddxUv, ddyUv, _Sharpness * 0.65);
                #endif

                // Smooth background-side disocclusion fill (using smooth geometric derivatives!)
                float depthJump = finalDepth - minBgDepth;
                float disoccMask = smoothstep(0.12, 0.32, depthJump);
                if (disoccMask > 0.01)
                {
                    float2 bgUv = float2(saturate(baseUv.x + (minBgDepth - _Convergence) * maxShift), baseUv.y);
                    float3 bgRgb = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, bgUv, ddxUv, ddyUv).rgb;
                    rgb = lerp(rgb, bgRgb, disoccMask * 0.58);
                }

                // Subtle edge vignette fade at horizontal borders to hide clamped pixels
                float borderMask = smoothstep(0.0, 0.014, finalUv.x) * smoothstep(1.0, 0.986, finalUv.x);
                return rgb * lerp(0.88, 1.0, borderMask);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 uv = IN.uv;
                // Capture smooth geometric screen-space derivatives BEFORE any branch or depth warp
                float2 ddxUv = ddx(uv);
                float2 ddyUv = ddy(uv);

                // Analytical fwidth() anti-aliased rounded cinema screen corners (true smooth alpha blend, zero crawl!)
                float sdf = ComputeRoundedScreenSDF(uv);
                float aa = max(fwidth(sdf), 0.0004);
                float cornerAlpha = 1.0 - smoothstep(-0.75 * aa, 0.75 * aa, sdf);
                clip(cornerAlpha - 0.004);

                int mode = (int)round(_ViewMode);
                float3 outRgb;

                if (mode == 2)
                {
                    // Mode 2: Anti-Aliased Depth Debug visualization
                    float d = SampleAntiAliasedDepth(uv);
                    outRgb = float3(d, d, d);
                }
                else if (mode == 1)
                {
                    // Mode 1: Side-by-Side (SBS) Preview
                    bool isRightHalf = uv.x >= 0.5;
                    float2 sbsUv = float2(frac(uv.x * 2.0), uv.y);
                    float2 sbsDdx = float2(ddxUv.x * 2.0, ddxUv.y);
                    float2 sbsDdy = float2(ddyUv.x * 2.0, ddyUv.y);
                    float eyeSign = isRightHalf ? 1.0 : -1.0;
                    outRgb = SynthesizeEyeColor(sbsUv, sbsDdx, sbsDdy, eyeSign);
                }
                else if (mode == 3)
                {
                    // Mode 3: Red/Cyan Anaglyph Preview
                    float3 leftCol = SynthesizeEyeColor(uv, ddxUv, ddyUv, -1.0);
                    float3 rightCol = SynthesizeEyeColor(uv, ddxUv, ddyUv, 1.0);
                    outRgb = float3(leftCol.r, rightCol.g, rightCol.b);
                }
                else if (mode == 4)
                {
                    // Mode 4: Native 3D Side-by-Side (SBS) VR playback
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                        float2 eyeUv = (unity_StereoEyeIndex == 0)
                            ? float2(uv.x * 0.5, uv.y)
                            : float2(0.5 + uv.x * 0.5, uv.y);
                    #else
                        float2 eyeUv = float2(uv.x * 0.5, uv.y);
                    #endif
                    outRgb = SampleSharpenedMain(saturate(eyeUv), float2(ddxUv.x * 0.5, ddxUv.y), float2(ddyUv.x * 0.5, ddyUv.y), _Sharpness * 0.75);
                }
                else if (mode == 5)
                {
                    // Mode 5: Native 3D Over-Under / Top-Bottom (OU/TB) VR playback
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                        float2 eyeUv = (unity_StereoEyeIndex == 0)
                            ? float2(uv.x, 0.5 + uv.y * 0.5)
                            : float2(uv.x, uv.y * 0.5);
                    #else
                        float2 eyeUv = float2(uv.x, 0.5 + uv.y * 0.5);
                    #endif
                    outRgb = SampleSharpenedMain(saturate(eyeUv), float2(ddxUv.x, ddxUv.y * 0.5), float2(ddyUv.x, ddyUv.y * 0.5), _Sharpness * 0.75);
                }
                else if (mode == 6)
                {
                    // Mode 6: Crisp Flat 2D Pass-Through (single tap on Quest mobile since hardware SuperSampling sharpens in compositor)
                    #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                        outRgb = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, uv, ddxUv, ddyUv).rgb;
                    #else
                        outRgb = SampleSharpenedMain(uv, ddxUv, ddyUv, _Sharpness);
                    #endif
                }
                else
                {
                    // Mode 0 (Default): Native Single-Pass Instanced Stereo VR (AI 2D-to-3D)
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                        float vrEyeSign = (unity_StereoEyeIndex == 0) ? -1.0 : 1.0;
                    #else
                        float vrEyeSign = -1.0;
                    #endif
                    outRgb = SynthesizeEyeColor(uv, ddxUv, ddyUv, vrEyeSign);
                }

                // Subtle self-luminous HDR highlight lift (drives soft optical Bloom on HDR while keeping SDR colors accurate!)
                if (_ScreenGlow > 0.001)
                {
                    float3 brightPart = max(outRgb - 0.68, 0.0);
                    outRgb += brightPart * _ScreenGlow;
                }

                // Borderless rounded cinema screen (outline/bezel removed for clean frameless floating look)

                return half4(outRgb, cornerAlpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex DepthNormVert
            #pragma fragment DepthNormFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BezelColor;
                float _DepthStrength;
                float _Convergence;
                float _RaymarchSteps;
                float _Sharpness;
                float _ViewMode;
                float _InvertDepth;
                float _CornerRadius;
                float _ScreenAspect;
                float _BezelWidth;
                float _ScreenGlow;
                float _OffscreenEyeSign;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthNormVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 DepthNormFrag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float aspect = max(_ScreenAspect, 0.25);
                float2 halfExtents = float2(aspect * 0.5, 0.5);
                float2 p = (IN.uv - 0.5) * float2(aspect, 1.0);
                float r = clamp(_CornerRadius, 0.0, min(halfExtents.x, halfExtents.y) * 0.95);
                float2 q = abs(p) - (halfExtents - r);
                float sdf = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
                clip(-sdf);
                return half4(NormalizeNormalPerPixel(IN.normalWS), 0.0);
            }
            ENDHLSL
        }

        // Pass 2: Offscreen Composition Layer Eye Synthesis (runs once per video frame into native L/R swapchain textures!)
        // Bypasses XR eye-buffer double-resampling; Meta Quest hardware compositor handles single-pass TimeWarp + SuperSampling!
        // Custom LightMode prevents URP's DrawObjectsPass (which renders UniversalForward + SRPDefaultUnlit) from drawing
        // this ZTest-Always fullscreen blit pass onto the 3D screen mesh in Scene/Game/XR views.
        Pass
        {
            Name "OffscreenEyeSynthesisPass"
            Tags { "LightMode" = "OffscreenBlitOnly" }
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex BlitVert
            #pragma fragment BlitFrag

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

            TEXTURE2D(_DepthTex);
            SAMPLER(sampler_DepthTex);
            float4 _DepthTex_TexelSize;

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BezelColor;
                float _DepthStrength;
                float _Convergence;
                float _RaymarchSteps;
                float _Sharpness;
                float _ViewMode;
                float _InvertDepth;
                float _CornerRadius;
                float _ScreenAspect;
                float _BezelWidth;
                float _ScreenGlow;
                float _OffscreenEyeSign;
            CBUFFER_END

            Varyings BlitVert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            inline float SampleNormDepthOffscreen(float2 uv)
            {
                float d = SAMPLE_TEXTURE2D(_DepthTex, sampler_DepthTex, saturate(uv)).r;
                return _InvertDepth > 0.5 ? (1.0 - d) : d;
            }

            // Full 5-tap 2D edge-preserving depth AA (affordable even on Quest because it runs at video FPS, not 90 Hz stereo!)
            inline float SampleAADepthOffscreen(float2 uv)
            {
                float2 dt = _DepthTex_TexelSize.xy * 0.90;
                float dC = SampleNormDepthOffscreen(uv);
                float dL = SampleNormDepthOffscreen(uv - float2(dt.x, 0.0));
                float dR = SampleNormDepthOffscreen(uv + float2(dt.x, 0.0));
                float dU = SampleNormDepthOffscreen(uv + float2(0.0, dt.y));
                float dD = SampleNormDepthOffscreen(uv - float2(0.0, dt.y));

                float wL = rcp(1.0 + abs(dL - dC) * 10.0);
                float wR = rcp(1.0 + abs(dR - dC) * 10.0);
                float wU = rcp(1.0 + abs(dU - dC) * 10.0);
                float wD = rcp(1.0 + abs(dD - dC) * 10.0);

                float num = dC * 1.6 + (dL * wL + dR * wR + dU * wU + dD * wD) * 0.60;
                float den = 1.6 + (wL + wR + wU + wD) * 0.60;
                return num / den;
            }

            // Clean 1:1 CAS without head-motion shimmer (runs in video UV space before OpenXR hardware SuperSampling)
            inline float3 SampleCleanCASOffscreen(float2 uv, float strength)
            {
                float3 c = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).rgb;
                if (strength <= 0.005)
                    return c;

                float2 ts = _MainTex_TexelSize.xy;
                float3 n = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(uv + float2(0.0, ts.y)), 0).rgb;
                float3 s = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(uv - float2(0.0, ts.y)), 0).rgb;
                float3 e = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(uv + float2(ts.x, 0.0)), 0).rgb;
                float3 w = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, saturate(uv - float2(ts.x, 0.0)), 0).rgb;

                float3 minRgb = min(c, min(min(n, s), min(e, w)));
                float3 maxRgb = max(c, max(max(n, s), max(e, w)));

                float3 amp = saturate(min(minRgb, 1.0 - maxRgb) * rcp(max(maxRgb, 0.0001)));
                amp = sqrt(amp);
                float peak = -rcp(lerp(8.5, 5.5, saturate(strength)));
                float3 weight = amp * peak;

                return saturate((c + (n + s + e + w) * weight) * rcp(1.0 + 4.0 * weight));
            }

            float3 SynthesizeOffscreenEye(float2 baseUv, float eyeSign)
            {
                int steps = clamp((int)_RaymarchSteps, 1, 6);
                const float relax = 0.58;
                float maxShift = _DepthStrength * eyeSign;

                float2 warpedUv = baseUv;
                float minBgDepth = SampleNormDepthOffscreen(baseUv);

                [loop]
                for (int i = 0; i < steps; i++)
                {
                    float d = SampleNormDepthOffscreen(warpedUv);
                    minBgDepth = min(minBgDepth, d);
                    float disparity = (d - _Convergence) * maxShift;
                    float2 candidateUv = float2(baseUv.x + disparity, baseUv.y);
                    warpedUv = lerp(warpedUv, candidateUv, relax);
                }

                float finalDepth = SampleAADepthOffscreen(warpedUv);
                float2 finalUv = float2(saturate(baseUv.x + (finalDepth - _Convergence) * maxShift), baseUv.y);
                float3 rgb = SampleCleanCASOffscreen(finalUv, _Sharpness * 0.50);

                float depthJump = finalDepth - minBgDepth;
                float disoccMask = smoothstep(0.12, 0.32, depthJump);
                if (disoccMask > 0.01)
                {
                    float2 bgUv = float2(saturate(baseUv.x + (minBgDepth - _Convergence) * maxShift), baseUv.y);
                    float3 bgRgb = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, bgUv, 0).rgb;
                    rgb = lerp(rgb, bgRgb, disoccMask * 0.58);
                }

                float borderMask = smoothstep(0.0, 0.014, finalUv.x) * smoothstep(1.0, 0.986, finalUv.x);
                return rgb * lerp(0.88, 1.0, borderMask);
            }

            half4 BlitFrag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                int mode = (int)round(_ViewMode);
                bool isRightEye = _OffscreenEyeSign > 0.0;
                float3 outRgb;

                if (mode == 2)
                {
                    float d = SampleAADepthOffscreen(uv);
                    outRgb = float3(d, d, d);
                }
                else if (mode == 1)
                {
                    bool isRightHalf = uv.x >= 0.5;
                    float2 sbsUv = float2(frac(uv.x * 2.0), uv.y);
                    outRgb = SynthesizeOffscreenEye(sbsUv, isRightHalf ? 1.0 : -1.0);
                }
                else if (mode == 3)
                {
                    float3 leftCol = SynthesizeOffscreenEye(uv, -1.0);
                    float3 rightCol = SynthesizeOffscreenEye(uv, 1.0);
                    outRgb = float3(leftCol.r, rightCol.g, rightCol.b);
                }
                else if (mode == 4)
                {
                    float2 eyeUv = isRightEye ? float2(0.5 + uv.x * 0.5, uv.y) : float2(uv.x * 0.5, uv.y);
                    outRgb = SampleCleanCASOffscreen(saturate(eyeUv), _Sharpness * 0.55);
                }
                else if (mode == 5)
                {
                    float2 eyeUv = isRightEye ? float2(uv.x, uv.y * 0.5) : float2(uv.x, 0.5 + uv.y * 0.5);
                    outRgb = SampleCleanCASOffscreen(saturate(eyeUv), _Sharpness * 0.55);
                }
                else if (mode == 6)
                {
                    #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                        outRgb = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).rgb;
                    #else
                        outRgb = SampleCleanCASOffscreen(uv, _Sharpness * 0.65);
                    #endif
                }
                else
                {
                    outRgb = SynthesizeOffscreenEye(uv, isRightEye ? 1.0 : -1.0);
                }

                // Opaque full-bleed output so hardware mipmaps + Meta SuperSampling never bleed black borders;
                // UnderlayPunchHole.shader applies analytical rounded-corner AA seamlessly in the eye buffer!
                return half4(outRgb, 1.0h);
            }
            ENDHLSL
        }
    }
}
