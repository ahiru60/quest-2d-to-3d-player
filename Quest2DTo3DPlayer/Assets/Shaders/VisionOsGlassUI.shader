Shader "Quest2DTo3D/VisionOsGlassUI"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _RectParams ("Rect Size (X=W, Y=H, Z=CornerRadius, W=BorderPx)", Vector) = (200, 60, 20, 1.35)
        _GlassParams ("X=RimIntensity, Y=SheenIntensity, Z=FrostAmount, W=InnerGlow", Vector) = (0.68, 0.14, 0.010, 0.10)
        _RimColor ("Specular Rim Color", Color) = (0.94, 0.97, 1.0, 1.0)
        _RefractParams ("X=RefractThickness, Y=BevelSlope, Z=BlurRadius, W=ChromaticDispersion", Vector) = (0.18, 1.50, 0.0028, 0.24)
        _GlassOptics ("X=IOR, Y=EnvReflect, Z=Vibrancy, W=BackdropRefractBlend", Vector) = (1.48, 0.24, 1.06, 0.72)

        // Standard Unity UI masking / stencil support
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
            "RenderPipeline" = "UniversalPipeline"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "VisionOsTranslucentBlurredGlass"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                half4 viewData : TEXCOORD2;        // xy = viewTangent, zw = dynLightDir
                half4 cinemaAndExtra : TEXCOORD3;  // xy = cinema tangent dir, z = base NdotV, w = invAspect
                half2 upYAndFaceY : TEXCOORD4;     // x = upWS.y, y = faceN.y (for artifact-free hemisphere env sheen)
                half3 viewDirWS : TEXCOORD5;       // world-space pixel-to-camera dir for zero-GMEM cubemap frosted backdrop
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            // Global uniforms driven at zero extra draw-call cost
            // (Blue pointer ray & pointer dot are excluded from refraction and caustics)
            float4 _CinemaScreenLightPos;     // xyz = cinema screen center world pos
            float4 _CinemaScreenLightColor;   // rgb = live smoothed movie color, a = brightness
            float  _VisionOsHasOpaqueTex;     // 1 when camera opaque texture is active, 0 fallback

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _RectParams;
                float4 _GlassParams;
                float4 _RimColor;
                float4 _RefractParams;
                float4 _GlassOptics;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float3 worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionHCS = TransformWorldToHClip(worldPos);
                OUT.screenPos = ComputeScreenPos(OUT.positionHCS);

                // Compute panel tangent basis, view parallax & cinema light direction per-vertex
                float3 rightWS = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                float3 upWS = normalize(TransformObjectToWorldDir(float3(0.0, 1.0, 0.0)));
                float3 faceN = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, -1.0)));

                float3 viewDirWS = normalize(_WorldSpaceCameraPos.xyz - worldPos);
                float ndvSigned = dot(faceN, viewDirWS);
                if (ndvSigned < 0.0)
                {
                    faceN = -faceN;
                    ndvSigned = -ndvSigned;
                }

                half2 viewTangent = half2((half)dot(viewDirWS, rightWS), (half)dot(viewDirWS, upWS));
                half2 dynLightDir = normalize(viewTangent + half2(-0.18h, 0.34h));
                OUT.viewData = half4(viewTangent, dynLightDir);

                half2 screenTangent = half2(0.0h, 1.0h);
                if (_CinemaScreenLightColor.a > 0.01)
                {
                    float3 toScreen = normalize(_CinemaScreenLightPos.xyz - worldPos);
                    half2 rawScreenT = half2((half)dot(toScreen, rightWS), (half)dot(toScreen, upWS));
                    screenTangent = normalize(rawScreenT + half2(1e-4h, 1e-4h));
                }

                half invAspect = (half)(_ScreenParams.y / max(_ScreenParams.x, 1.0));
                OUT.cinemaAndExtra = half4(screenTangent, (half)saturate(ndvSigned), invAspect);
                OUT.upYAndFaceY = half2((half)upWS.y, (half)faceN.y);
                OUT.viewDirWS = (half3)viewDirWS;

                OUT.uv = IN.uv;
                OUT.color = (half4)(IN.color * _Color);
                return OUT;
            }

            // Artifact-free 3-tap equilateral triangle frosted blur on URP's 1/4-res (_4xBox) _CameraOpaqueTexture.
            // 25% fewer texture fetches than 4-tap Kawase with complete isotropic 2D overlap (zero double-image
            // ghosting or directional banding) + zero-extra-tap chromatic edge dispersion.
            inline half3 SampleBlurredRefractedGlass3(float2 uv, float2 blurStep, float2 dispShift, half dispWeight)
            {
                float2 uv0 = clamp(uv + float2(0.0, blurStep.y) + dispShift, 0.002, 0.998);
                float2 uv1 = clamp(uv + float2( blurStep.x * 0.866025, -blurStep.y * 0.5), 0.002, 0.998);
                float2 uv2 = clamp(uv + float2(-blurStep.x * 0.866025, -blurStep.y * 0.5) - dispShift, 0.002, 0.998);

                half3 c0 = (half3)SampleSceneColor(uv0);
                half3 c1 = (half3)SampleSceneColor(uv1);
                half3 c2 = (half3)SampleSceneColor(uv2);

                half3 blurred = (c0 + c1 + c2) * 0.333333h;
                blurred.r = lerp(blurred.r, c0.r, dispWeight);
                blurred.b = lerp(blurred.b, c2.b, dispWeight);
                return blurred;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                if (IN.color.a <= 0.002h)
                    discard;

                float2 rectSize = max(_RectParams.xy, float2(2.0, 2.0));
                float2 halfExtents = rectSize * 0.5;
                float maxRadius = min(halfExtents.x, halfExtents.y);
                float cornerRadius = clamp(_RectParams.z, 0.0, maxRadius);
                float borderPx = max(_RectParams.w, 0.5);

                // Single-pass FP32 rounded-box SDF (reuses q, m, mSq cleanly without FP16 overflow/NaNs)
                float2 localPos = (IN.uv - 0.5) * rectSize;
                float2 q = abs(localPos) - (halfExtents - cornerRadius);
                float2 m = max(q, 0.0);
                float mSq = dot(m, m);
                float sdf = sqrt(mSq) + min(max(q.x, q.y), 0.0) - cornerRadius;

                // Razor-sharp fwidth() anti-aliased rounded glass silhouette
                float aa = max(fwidth(sdf), 0.42);
                half shapeMask = (half)(1.0 - smoothstep(-aa * 0.75, aa * 0.75, sdf));
                if (shapeMask <= 0.002h)
                    discard;

                // 1. FP32-Safe Curved Bevel Normal (zero NaN/overflow on large rounded pills or panels)
                float edgeDistF = max(-sdf, 0.0);
                float bevelWidth = clamp(max(cornerRadius * 0.85, borderPx * 12.0), 6.0, maxRadius * 0.82);
                half bevelT = (half)(1.0 - saturate(edgeDistF / max(bevelWidth, 1.0)));
                half rimSteepness = bevelT * bevelT;

                float2 signP = float2(localPos.x >= 0.0 ? 1.0 : -1.0, localPos.y >= 0.0 ? 1.0 : -1.0);
                float2 cornerN = m * rsqrt(max(mSq, 1e-6));
                float edgeBlend = smoothstep(-6.0, 6.0, q.x - q.y);
                float2 edgeG = float2(edgeBlend, 1.0 - edgeBlend);
                float2 edgeN = edgeG * rsqrt(max(dot(edgeG, edgeG), 1e-6));
                half2 sdfOutward = (half2)((mSq > 1e-5 ? cornerN : edgeN) * signP);

                // 2. Optimized Curved Glass Refraction + Frosted Blur
                // (3-tap isotropic triangle on panels/buttons, 1-tap fast path on tiny widgets)
                float2 screenUV = IN.screenPos.xy / max(IN.screenPos.w, 1e-5);
                half2 centeredUv = (half2)(IN.uv - 0.5);
                half2 viewTangent = IN.viewData.xy;
                half2 dynLightDir = IN.viewData.zw;
                half invAspect = IN.cinemaAndExtra.w;

                half2 refractOffset = (sdfOutward * (rimSteepness * 0.022h + bevelT * 0.004h)
                                     + centeredUv * 0.005h - viewTangent * 0.004h) * ((half)_RefractParams.x * 4.2h);
                refractOffset = clamp(refractOffset, half2(-0.030h, -0.030h), half2(0.030h, 0.030h));
                float2 aspectOffset = float2((float)(refractOffset.x * invAspect), (float)refractOffset.y);
                float2 refractedUv = clamp(screenUV + aspectOffset, 0.002, 0.998);

                half3 refractedBg;
                half bgLum;
                half hasOpaque = (half)_VisionOsHasOpaqueTex;
                half hasValidBackdrop;

                if (_VisionOsHasOpaqueTex > 0.5)
                {
                    if (_RefractParams.z > 0.0005)
                    {
                        // Tight overlap-guaranteed blur radius on 1/4-res _4xBox prevents any ghosting/doubling
                        half blurScale = min((half)_RefractParams.z, 0.0030h) * lerp(1.15h, 0.55h, rimSteepness);
                        float2 blurStep = float2((float)(blurScale * invAspect), (float)blurScale);
                        float2 dispShift = aspectOffset * (float)((half)_RefractParams.w * 0.42h * rimSteepness);
                        half dispWeight = saturate(rimSteepness * (half)_RefractParams.w * 1.25h);
                        refractedBg = SampleBlurredRefractedGlass3(refractedUv, blurStep, dispShift, dispWeight);
                    }
                    else
                    {
                        refractedBg = (half3)SampleSceneColor(refractedUv);
                    }

                    bgLum = dot(refractedBg, half3(0.2126h, 0.7152h, 0.0722h));
                    hasValidBackdrop = saturate(hasOpaque + step(0.002h, bgLum))
                                     * step(0.0005h, bgLum + 0.0001h * hasOpaque);
                }
                else
                {
                    // Zero-GMEM-flush Quest path: sample already-bound blurred environment cubemap (unity_SpecCube0)
                    // with zero CopyColorPass / MSAA resolve, while hardware alpha blending reveals the live scene in-tile.
                    half3 lookThroughDir = normalize(-IN.viewDirWS + half3(refractOffset.x * 2.4h, refractOffset.y * 2.4h, 0.0h));
                    float envBlurMip = _RefractParams.z > 0.0005 ? 5.2 : 4.2;
                    half4 encodedEnv = SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, (float3)lookThroughDir, envBlurMip);
                    refractedBg = clamp((half3)DecodeHDREnvironment(encodedEnv, unity_SpecCube0_HDR), half3(0.0h, 0.0h, 0.0h), half3(1.15h, 1.15h, 1.15h));
                    bgLum = dot(refractedBg, half3(0.2126h, 0.7152h, 0.0722h));
                    hasValidBackdrop = step(0.002h, bgLum);
                }

                // 3. Airy Translucent visionOS Glass Body (original light, clear frosted look)
                half topCatch = (half)IN.uv.y;
                half3 tintCol = IN.color.rgb * lerp(0.96h, 1.12h, topCatch);
                half colorSat = max(IN.color.r, max(IN.color.g, IN.color.b)) - min(IN.color.r, min(IN.color.g, IN.color.b));

                half3 frostedBg = lerp(bgLum.xxx, refractedBg, (half)_GlassOptics.z) * (0.98h / (1.0h + bgLum * 0.10h));
                frostedBg += half3(0.045h, 0.055h, 0.068h) * (0.55h + topCatch * 0.45h);

                half tintWeight = saturate(IN.color.a * lerp(0.28h, 0.58h, saturate(colorSat * 2.4h)));
                half3 glassWithBackdrop = lerp(frostedBg, tintCol, tintWeight);
                half3 glassFallback = tintCol + half3(0.08h, 0.10h, 0.13h) * (0.40h + topCatch * 0.35h);
                half3 glassBody = lerp(glassFallback, glassWithBackdrop, hasValidBackdrop);

                // 4. Zero-Fetch Smooth Ambient Hemisphere Reflection (0 cubemap fetches, 0 CanvasRenderer artifacts)
                half ndv = saturate(IN.cinemaAndExtra.z - rimSteepness * 0.36h);
                half om = 1.0h - ndv;
                half fresnel = 0.05h + 0.95h * (om * om * om);
                half viewTiltMag = saturate((abs(viewTangent.x) + abs(viewTangent.y)) * 1.45h);

                half reflY = saturate((IN.upYAndFaceY.y + sdfOutward.y * rimSteepness * IN.upYAndFaceY.x) * 0.5h + 0.5h);
                half3 skyRefl = min((half3)unity_AmbientSky.rgb, half3(0.85h, 0.85h, 0.85h));
                half3 gndRefl = min((half3)unity_AmbientGround.rgb, half3(0.65h, 0.65h, 0.65h));
                half3 envRefl = lerp(gndRefl, skyRefl, reflY);
                glassBody += envRefl * (fresnel * 0.24h + rimSteepness * (0.20h + viewTiltMag * 0.16h)) * (half)_GlassOptics.y;

                // 5. Dynamic Cinema Screen Ambient Light (uses vertex-computed tangent direction)
                half cinemaIntensity = saturate((half)_CinemaScreenLightColor.a * 0.45h);
                half cinemaEdgeBoost = 0.0h;
                if (cinemaIntensity > 0.005h)
                {
                    half screenEdgeAlign = saturate(dot(sdfOutward, IN.cinemaAndExtra.xy) * 0.5h + 0.5h);
                    cinemaEdgeBoost = screenEdgeAlign * rimSteepness * cinemaIntensity;
                    half3 cinemaTint = min((half3)_CinemaScreenLightColor.rgb, half3(1.0h, 1.0h, 1.0h));
                    glassBody += cinemaTint * (0.025h * cinemaIntensity + cinemaEdgeBoost * 0.12h);
                }

                // Head-tracked parallax satin sheen (smoothstep bell curve: 0 exp, 0 pow)
                half2 shiftedUv = (half2)IN.uv + viewTangent * 0.16h;
                half diagCoord = shiftedUv.x * 0.52h + (1.0h - shiftedUv.y) * 0.85h;
                half sheenD = saturate(1.0h - abs(diagCoord - 0.36h) * 2.5h);
                half sheenBand = sheenD * sheenD * (3.0h - 2.0h * sheenD) * 0.22h;
                glassBody += (half3)_RimColor.rgb * (sheenBand * (half)_GlassParams.y);

                // 6. Optimized Pure-FP16 Dynamic Refractive Edge Caustics (0 pow, 0 sin, no pointer ray/dot)
                half edgeAlign = dot(sdfOutward, dynLightDir);
                half c1 = saturate(edgeAlign * 0.65h + 0.35h);
                half causticPrimary = c1 * c1;
                half c2 = saturate(-edgeAlign * 0.72h + 0.28h);
                half causticCounter = (c2 * c2 * c2) * 0.55h;
                half dynamicCaustic = saturate(causticPrimary + causticCounter + cinemaEdgeBoost * 0.58h);

                half prismShift = edgeAlign * (half)_RefractParams.w;
                half3 prismTint = half3(
                    0.98h + 0.07h * prismShift,
                    0.99h + 0.02h * (1.0h - abs(prismShift)),
                    1.00h - 0.08h * prismShift);
                half3 dynamicEdgeColor = (half3)_RimColor.rgb * lerp(half3(1.0h, 1.0h, 1.0h), prismTint, saturate(rimSteepness * (0.50h + viewTiltMag * 0.40h)));

                half innerBevel = (1.0h - (half)smoothstep(0.0, max(borderPx * 5.6, 8.0), edgeDistF)) * (half)_GlassParams.w;
                glassBody += dynamicEdgeColor * (innerBevel * (0.26h + dynamicCaustic * 0.80h));

                half rimMask = (1.0h - (half)smoothstep(0.0, borderPx * 0.82 + aa, abs(sdf + borderPx * 0.42))) * shapeMask;
                half rimStrength = rimMask * (half)_GlassParams.x * lerp(0.28h, 1.10h, dynamicCaustic);

                half3 finalRgb = lerp(glassBody, dynamicEdgeColor * 0.96h, saturate(rimStrength * 0.84h));
                finalRgb = min(finalRgb, half3(0.96h, 0.97h, 0.99h));

                // Airy glass translucency (original clear alpha on opaque-tex path; translucent in-tile blend on zero-GMEM Quest path)
                half groupFade = saturate(IN.color.a * 4.0h);
                half fallbackAlpha = saturate(IN.color.a * 0.82h + rimStrength * 0.58h * groupFade + innerBevel * 0.16h * groupFade);
                half liveBackdropAlpha = saturate(lerp(0.66h, 0.82h, saturate(rimSteepness * 0.75h + colorSat * 0.60h)) * groupFade + rimStrength * 0.32h * groupFade);
                half cubemapBackdropAlpha = saturate(lerp(0.50h, 0.72h, saturate(IN.color.a * 0.70h + rimSteepness * 0.55h + colorSat * 0.50h)) * groupFade + rimStrength * 0.42h * groupFade);
                half backdropAlpha = lerp(cubemapBackdropAlpha, liveBackdropAlpha, hasOpaque);
                half finalAlpha = lerp(fallbackAlpha, backdropAlpha, hasValidBackdrop) * shapeMask;

                return half4(finalRgb, finalAlpha);
            }
            ENDHLSL
        }
    }
}
