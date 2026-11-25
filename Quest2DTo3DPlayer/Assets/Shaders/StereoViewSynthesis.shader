Shader "Quest2DTo3D/StereoViewSynthesis"
{
    Properties
    {
        _MainTex ("2D Video RGB", 2D) = "black" {}
        _DepthTex ("Smoothed Depth (Near=1, Far=0)", 2D) = "gray" {}
        _DepthStrength ("3D Disparity Strength", Range(0.0, 0.08)) = 0.025
        _Convergence ("Zero-Parallax Convergence", Range(0.0, 1.0)) = 0.5
        _RaymarchSteps ("Epipolar Raymarch Steps", Range(1, 8)) = 6
        [KeywordEnum(VR_Stereo, SBS_Preview, Depth_Debug, Anaglyph_Preview)] _ViewMode ("View Mode", Float) = 0
        _InvertDepth ("Invert Depth", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "StereoSynthesisPass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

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

            TEXTURE2D(_DepthTex);
            SAMPLER(sampler_DepthTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float _DepthStrength;
                float _Convergence;
                float _RaymarchSteps;
                float _ViewMode;
                float _InvertDepth;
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

            inline float SampleNormalizedDepth(float2 uv)
            {
                float d = SAMPLE_TEXTURE2D(_DepthTex, sampler_DepthTex, saturate(uv)).r;
                return _InvertDepth > 0.5 ? (1.0 - d) : d;
            }

            // Multi-step epipolar depth-aware backward warp to minimize disocclusion tearing
            float3 SynthesizeEyeColor(float2 baseUv, float eyeSign)
            {
                // eyeSign: -1.0 for Left Eye, +1.0 for Right Eye
                int steps = clamp((int)_RaymarchSteps, 1, 8);
                float maxShift = _DepthStrength * eyeSign;

                // Iterative fixed-point refinement along the horizontal epipolar line:
                // finds the source pixel whose depth projects cleanly onto baseUv.
                float2 warpedUv = baseUv;
                float bestDepth = SampleNormalizedDepth(baseUv);

                [loop]
                for (int i = 0; i < steps; i++)
                {
                    float d = SampleNormalizedDepth(warpedUv);
                    float disparity = (d - _Convergence) * maxShift;
                    float2 candidateUv = float2(baseUv.x + disparity, baseUv.y);
                    // Prefer foreground (higher depth) occluders to prevent background bleed
                    float candDepth = SampleNormalizedDepth(candidateUv);
                    warpedUv = lerp(warpedUv, candidateUv, 0.65);
                    bestDepth = max(bestDepth, candDepth);
                }

                // Final foreground-biased disparity sample
                float finalDepth = SampleNormalizedDepth(warpedUv);
                float2 finalUv = float2(saturate(baseUv.x + (finalDepth - _Convergence) * maxShift), baseUv.y);

                // Subtle edge vignette fade at horizontal screen borders to hide clamped edge pixels
                float borderMask = smoothstep(0.0, 0.015, finalUv.x) * smoothstep(1.0, 0.985, finalUv.x);
                float3 rgb = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, finalUv).rgb;
                return rgb * lerp(0.85, 1.0, borderMask);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 uv = IN.uv;
                int mode = (int)round(_ViewMode);

                // Mode 2: Depth Debug visualization
                if (mode == 2)
                {
                    float d = SampleNormalizedDepth(uv);
                    return half4(d, d, d, 1.0);
                }

                // Mode 1: Side-by-Side (SBS) Preview (Left half = Left eye, Right half = Right eye)
                if (mode == 1)
                {
                    bool isRightHalf = uv.x >= 0.5;
                    float2 sbsUv = float2(frac(uv.x * 2.0), uv.y);
                    float eyeSign = isRightHalf ? 1.0 : -1.0;
                    return half4(SynthesizeEyeColor(sbsUv, eyeSign), 1.0);
                }

                // Mode 3: Red/Cyan Anaglyph Preview for desktop testing without headset
                if (mode == 3)
                {
                    float3 leftCol = SynthesizeEyeColor(uv, -1.0);
                    float3 rightCol = SynthesizeEyeColor(uv, 1.0);
                    return half4(leftCol.r, rightCol.g, rightCol.b, 1.0);
                }

                // Mode 0 (Default): Native Meta Quest Single-Pass Instanced Stereo VR
                // unity_StereoEyeIndex == 0 -> Left Eye (-1.0), 1 -> Right Eye (+1.0)
                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    float vrEyeSign = (unity_StereoEyeIndex == 0) ? -1.0 : 1.0;
                #else
                    // Single-camera Editor fallback: show Left eye
                    float vrEyeSign = -1.0;
                #endif

                return half4(SynthesizeEyeColor(uv, vrEyeSign), 1.0);
            }
            ENDHLSL
        }
    }
}
