Shader "Quest2DTo3D/BeachSand"
{
    Properties
    {
        [Header(Dry Sand PBR Maps)]
        _DryAlbedo ("Dry Sand Albedo", 2D) = "white" {}
        _DryNormal ("Dry Sand Normal", 2D) = "bump" {}
        _DryORH ("Dry Sand ORH (R=AO G=Rough B=Height)", 2D) = "white" {}

        [Header(Wet Tidal Sand PBR Maps)]
        _WetAlbedo ("Wet Sand Albedo", 2D) = "white" {}
        _WetNormal ("Wet Sand Normal", 2D) = "bump" {}
        _WetORH ("Wet Sand ORH (R=AO G=Rough B=Height)", 2D) = "gray" {}

        [Header(Close Up Sand Grain Micro Detail)]
        _GrainNormal ("Micro Sand Grain Normal", 2D) = "bump" {}
        _GrainScale ("Micro Grain Tile Scale", Float) = 3.8
        _GrainStrength ("Micro Grain Normal Strength", Range(0.0, 2.0)) = 0.58
        _SparkleStrength ("Silica Micro Glint Strength", Range(0.0, 1.5)) = 0.18

        [Header(PBR Tuning and Parallax Relief)]
        _DryTint ("Dry Sand Tint", Color) = (1.06, 0.96, 0.84, 1)
        _WetTint ("Wet Sand Tint", Color) = (0.58, 0.52, 0.46, 1)
        _TileScale ("Primary UV Scale", Float) = 0.34
        _NormalStrength ("Sand Normal Strength", Range(0.1, 2.5)) = 1.15
        _ParallaxHeight ("Ripple Parallax Depth", Range(0.0, 0.08)) = 0.011
        _ParallaxShadow ("Ripple Self Shadow Strength", Range(0.0, 1.0)) = 0.28
        _DryRoughnessMin ("Dry Roughness Min", Range(0.4, 1.0)) = 0.76
        _DryRoughnessMax ("Dry Roughness Max", Range(0.5, 1.0)) = 0.95
        _AOStrength ("Texture AO Strength", Range(0.0, 1.0)) = 0.78
        _WetPorosity ("Wet Sand Porosity Darkening", Range(1.0, 2.5)) = 1.55
        _WetGloss ("Wet Shoreline Clearcoat Strength", Range(0.0, 2.0)) = 1.05

        [Header(Steep Grazing Angle Reflections)]
        _GrazingReflStrength ("Grazing Angle Reflection Strength", Range(0.0, 2.0)) = 0.72
        _GrazingReflPower ("Grazing Fresnel Falloff", Range(1.5, 8.0)) = 3.4
        _GrazingReflRoughness ("Grazing Reflection Blur", Range(0.05, 0.85)) = 0.26

        [Header(Shoreline and Atmosphere)]
        _ShoreBaseZ ("Shoreline Base Z", Float) = 9.7
        _CoveCurvature ("Cove Bay Curvature", Float) = 0.01
        _HorizonFogColor ("Horizon Atmospheric Blend", Color) = (0.56, 0.64, 0.72, 1)
        _AtmosphereDensity ("Atmosphere Haze Density", Range(0.0, 1.0)) = 0.16
        [HideInInspector] _XRMotionVectorsPass("_XRMotionVectorsPass", Float) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
            "UniversalMaterialType" = "Lit"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            // Lean Quest + PC variant set (no unused Forward+/additional-shadow/probe-blend bloat!)
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_DryAlbedo);   SAMPLER(sampler_DryAlbedo);
            TEXTURE2D(_DryNormal);   SAMPLER(sampler_DryNormal);
            TEXTURE2D(_DryORH);      SAMPLER(sampler_DryORH);

            TEXTURE2D(_WetAlbedo);   SAMPLER(sampler_WetAlbedo);
            TEXTURE2D(_WetNormal);   SAMPLER(sampler_WetNormal);
            TEXTURE2D(_WetORH);      SAMPLER(sampler_WetORH);

            TEXTURE2D(_GrainNormal); SAMPLER(sampler_GrainNormal);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                half4 color : TEXCOORD2;
                float fogFactor : TEXCOORD3;
                nointerpolation half dayLift : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _DryTint;
                float4 _WetTint;
                float4 _HorizonFogColor;
                float _ShoreBaseZ;
                float _CoveCurvature;
                float _TileScale;
                float _NormalStrength;
                float _WetGloss;
                float _AtmosphereDensity;
                float _GrainScale;
                float _GrainStrength;
                float _SparkleStrength;
                float _ParallaxHeight;
                float _ParallaxShadow;
                float _DryRoughnessMin;
                float _DryRoughnessMax;
                float _AOStrength;
                float _WetPorosity;
                float _GrazingReflStrength;
                float _GrazingReflPower;
                float _GrazingReflRoughness;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldNormal = TransformObjectToWorldNormal(IN.normalOS);
                OUT.color = (half4)IN.color;
                OUT.positionHCS = TransformWorldToHClip(OUT.worldPos);
                OUT.fogFactor = ComputeFogFactor(OUT.positionHCS.z);
                half3 shUp = (half3)SampleSH(float3(0.0, 1.0, 0.0));
                OUT.dayLift = saturate(dot(shUp, half3(0.3h, 0.6h, 0.1h)) * 2.2h);
                return OUT;
            }

            // Reoriented Normal Mapping (RNM) for crisp micro-grain detail over sand ripples
            inline half3 BlendNormalsRNM(half3 n1, half3 n2)
            {
                half3 t = n1 + half3(0.0h, 0.0h, 1.0h);
                half3 u = n2 * half3(-1.0h, -1.0h, 1.0h);
                return normalize(t * dot(t, u) - u * t.z);
            }

            // High-frequency hash for stochastic silica quartz grain micro-glints
            inline float3 Hash32(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yzz) * p3.zyx);
            }

            // Dual-tier Centered Parallax Occlusion Mapping:
            //   - Meta Quest / Mobile (SHADER_API_MOBILE): fast 1-tap offset-limiting parallax (5x fewer fetches,
            //     preserves crisp ripple relief & zero shimmer at 1.40x SSAA + 4x MSAA!)
            //   - PC / Desktop: 8-step POM with secant refinement
            inline float2 ComputeSandParallax(float2 baseUV, float3 viewTS, float camDist, float parallaxScale, out half3 outDryORH)
            {
                #if defined(SHADER_API_MOBILE)
                    outDryORH = SAMPLE_TEXTURE2D(_DryORH, sampler_DryORH, baseUV).rgb;
                    float distFade = 1.0 - smoothstep(3.5, 11.0, camDist);
                    float angleFade = smoothstep(0.14, 0.45, viewTS.z);
                    float effectiveScale = parallaxScale * distFade * angleFade;
                    if (effectiveScale < 0.0005)
                        return baseUV;

                    float h = (float)outDryORH.b - 0.5;
                    float2 offset = (viewTS.xy / max(viewTS.z, 0.42)) * (h * effectiveScale);
                    return baseUV + offset;
                #else
                    const float maxPomDist = 18.0;
                    const int numSteps = 8;

                    float distFade = 1.0 - smoothstep(4.0, maxPomDist, camDist);
                    float angleFade = smoothstep(0.10, 0.42, viewTS.z);
                    float effectiveScale = parallaxScale * distFade * angleFade;
                    if (effectiveScale < 0.0004)
                    {
                        outDryORH = SAMPLE_TEXTURE2D(_DryORH, sampler_DryORH, baseUV).rgb;
                        return baseUV;
                    }

                    float2 maxOffset = (viewTS.xy / max(viewTS.z, 0.35)) * effectiveScale;
                    float2 uvStart = baseUV + maxOffset * 0.5;

                    const float layerDepth = 1.0 / (float)numSteps;
                    float2 deltaUV = maxOffset * layerDepth;

                    float currentLayerDepth = 0.0;
                    float2 currentUV = uvStart;
                    float currentHeight = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, currentUV, 0).b;

                    [unroll]
                    for (int i = 0; i < numSteps; ++i)
                    {
                        if (currentLayerDepth >= (1.0 - currentHeight))
                            break;
                        currentUV -= deltaUV;
                        currentHeight = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, currentUV, 0).b;
                        currentLayerDepth += layerDepth;
                    }

                    float2 prevUV = currentUV + deltaUV;
                    float prevHeight = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, prevUV, 0).b;
                    float afterDepth = (1.0 - currentHeight) - currentLayerDepth;
                    float beforeDepth = (1.0 - prevHeight) - (currentLayerDepth - layerDepth);
                    float denom = afterDepth - beforeDepth;
                    float weight = abs(denom) > 1e-5 ? saturate(afterDepth / denom) : 0.5;

                    float2 finalUV = lerp(currentUV, prevUV, weight);
                    outDryORH = SAMPLE_TEXTURE2D(_DryORH, sampler_DryORH, finalUV).rgb;
                    return finalUV;
                #endif
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 geomN = normalize(IN.worldNormal);
                float3 toCam = _WorldSpaceCameraPos.xyz - posWS;
                float camDist = length(toCam);
                float3 viewDir = toCam / max(camDist, 1e-4);

                // Geometrically exact world tangent basis matching posWS.xz UVs:
                // +U aligns with +X (tWS), +V aligns with +Z (bWS), +Z aligns with geomN
                float3 tWS = normalize(cross(geomN, float3(0.0, 0.0, 1.0)));
                float3 bWS = normalize(cross(tWS, geomN));
                float3 viewTS = float3(dot(viewDir, tWS), dot(viewDir, bWS), dot(viewDir, geomN));

                // World-space primary & rotated anti-tiling macro UVs
                float2 uvRaw = posWS.xz * _TileScale;
                float2 uvMacro = float2(posWS.x * 0.078 + posWS.z * 0.052, -posWS.x * 0.052 + posWS.z * 0.078);

                // Single-packed ORH (R=AO, G=Roughness, B=Height) + distance-adaptive parallax
                half3 dryORH;
                float2 uvPrimary = ComputeSandParallax(uvRaw, viewTS, camDist, _ParallaxHeight, dryORH);
                half dryAO = dryORH.r;
                half dryRoughMap = dryORH.g;
                float dryHeight = (float)dryORH.b;

                // Organic shoreline wet zone modulated by wave wash AND ripple height (troughs collect moisture first!)
                float shoreZ = _ShoreBaseZ + min(10.0, (posWS.x * posWS.x) * _CoveCurvature);
                float waveWashOffset = 0.55 * sin(_Time.y * 1.15 + posWS.x * 0.22)
                                     + 0.18 * sin(_Time.y * 2.05 - posWS.x * 0.51);
                float distToWater = shoreZ - posWS.z;
                float heightWetBias = (0.5 - dryHeight) * 0.85;

                half wetMask = (half)(1.0 - smoothstep(-0.35, 3.10 + waveWashOffset * 0.55 + heightWetBias, distToWater));
                half mirrorFilm = (half)(1.0 - smoothstep(-0.20, 1.75 + waveWashOffset * 0.65 + heightWetBias * 0.65, distToWater));

                // -----------------------------------------------------------------
                // 1. DRY SAND PBR MAPS (Albedo + Packed ORH + Multi-scale Normals)
                // -----------------------------------------------------------------
                half3 dryA = SAMPLE_TEXTURE2D(_DryAlbedo, sampler_DryAlbedo, uvPrimary).rgb;
                #if defined(SHADER_API_MOBILE)
                    half3 dryCol = dryA * (half3)_DryTint.rgb;
                    half dryRough = lerp((half)_DryRoughnessMin, (half)_DryRoughnessMax, dryRoughMap);
                #else
                    half3 dryMacro = SAMPLE_TEXTURE2D(_DryAlbedo, sampler_DryAlbedo, uvMacro).rgb;
                    half3 dryCol = lerp(dryA, dryA * (dryMacro * 1.38h + 0.30h), 0.45h) * (half3)_DryTint.rgb;
                    half dryMacroRough = SAMPLE_TEXTURE2D(_DryORH, sampler_DryORH, uvMacro).g;
                    half dryRough = lerp((half)_DryRoughnessMin, (half)_DryRoughnessMax, lerp(dryRoughMap, dryMacroRough, 0.25h));
                #endif

                half3 nDry = UnpackNormalScale(SAMPLE_TEXTURE2D(_DryNormal, sampler_DryNormal, uvPrimary), (half)_NormalStrength);

                // Close-up tactile individual sand grain normal (PC only; saves 1 texture tap + RNM blend per close sand pixel on Quest!)
                #if !defined(SHADER_API_MOBILE)
                const float grainMaxDist = 22.0;
                const float grainFadeStart = 4.5;
                UNITY_BRANCH
                if (camDist < grainMaxDist)
                {
                    half grainFade = (half)(1.0 - smoothstep(grainFadeStart, grainMaxDist, camDist));
                    float2 uvGrain = posWS.xz * _GrainScale + (uvPrimary - uvRaw) * (_GrainScale / max(_TileScale, 0.01));
                    half3 nGrain = UnpackNormalScale(SAMPLE_TEXTURE2D(_GrainNormal, sampler_GrainNormal, uvGrain), (half)_GrainStrength * grainFade);
                    nDry = BlendNormalsRNM(nDry, nGrain);
                }
                #endif

                // -----------------------------------------------------------------
                // 2. WET TIDAL SAND PBR BLEND (Skipped on ~85% dry beach!)
                // -----------------------------------------------------------------
                half3 albedo = dryCol;
                half texAO = dryAO;
                half roughness = dryRough;
                half3 tsNormal = nDry;
                half clearCoatMask = 0.0h;
                half clearCoatSmoothness = 0.0h;

                UNITY_BRANCH
                if (wetMask > 0.005h)
                {
                    float2 uvWet = uvPrimary * 1.15;
                    half3 wetScanCol = SAMPLE_TEXTURE2D(_WetAlbedo, sampler_WetAlbedo, uvWet).rgb * (half3)_WetTint.rgb;
                    half3 porousDark = pow(max(dryCol, half3(0.001h, 0.001h, 0.001h)), (half)_WetPorosity) * 0.92h;
                    half3 wetCol = lerp(porousDark, wetScanCol, 0.58h);

                    half3 wetORH = SAMPLE_TEXTURE2D(_WetORH, sampler_WetORH, uvWet).rgb;
                    half wetAO = wetORH.r;
                    half wetRoughMap = wetORH.g;
                    half wetHeight = wetORH.b;

                    half3 nWet = UnpackNormalScale(SAMPLE_TEXTURE2D(_WetNormal, sampler_WetNormal, uvWet), (half)(_NormalStrength * 0.55));

                    half filmLeveling = saturate(mirrorFilm * 0.68h + (1.0h - wetHeight) * mirrorFilm * 0.22h);
                    albedo = lerp(dryCol, wetCol, wetMask);
                    texAO = lerp(dryAO, wetAO, wetMask);
                    tsNormal = normalize(lerp(nDry, nWet, wetMask));
                    tsNormal = normalize(lerp(tsNormal, half3(0.0h, 0.0h, 1.0h), filmLeveling));

                    half wetBaseRough = lerp(0.46h, 0.14h, saturate(1.0h - wetRoughMap * 0.55h + mirrorFilm * 0.35h));
                    roughness = lerp(dryRough, wetBaseRough, wetMask);

                    clearCoatMask = saturate(mirrorFilm * (half)_WetGloss * lerp(0.55h, 1.0h, 1.0h - wetRoughMap * 0.45h));
                    clearCoatSmoothness = saturate(lerp(0.84h, 0.96h, mirrorFilm));
                }

                // Transform tangent-space normal into world space using right-handed basis
                float3 normalWS = normalize(tWS * tsNormal.x + bWS * tsNormal.y + geomN * tsNormal.z);

                // Geometric Specular Anti-Aliasing (fast distance-based on Quest mobile, Toksvig ddx/ddy on PC)
                #if defined(SHADER_API_MOBILE)
                    half variance = (half)(smoothstep(12.0, 70.0, camDist) * 0.28);
                #else
                    float3 dndu = ddx(normalWS);
                    float3 dndv = ddy(normalWS);
                    half variance = (half)saturate(max(dot(dndu, dndu), dot(dndv, dndv)) * 2.5);
                #endif
                half aaRoughness = saturate(roughness + variance * 0.22h);
                half smoothness = saturate(1.0h - aaRoughness);
                clearCoatSmoothness = saturate(clearCoatSmoothness - variance * 0.28h);

                // -----------------------------------------------------------------
                // 3. MAIN LIGHT, RIPPLE SELF-SHADOW (PC) & QUARTZ MICRO-GLINTS
                // -----------------------------------------------------------------
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionHCS);
                Light mainLight = GetMainLight(shadowCoord);

                half rippleShadow = 1.0h;
                #if !defined(SHADER_API_MOBILE)
                UNITY_BRANCH
                if (_ParallaxShadow > 0.01 && _ParallaxHeight > 0.001 && camDist < 18.0)
                {
                    float pomShadowFade = 1.0 - smoothstep(5.0, 18.0, camDist);
                    float3 lightTS = float3(
                        dot(mainLight.direction, tWS),
                        dot(mainLight.direction, bWS),
                        max(dot(mainLight.direction, geomN), 0.22));
                    float2 lStep = (lightTS.xy / lightTS.z) * (_ParallaxHeight * 0.95);
                    float h1 = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, uvPrimary + lStep * 0.45, 0).b;
                    float h2 = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, uvPrimary + lStep * 0.95, 0).b;
                    float h3 = SAMPLE_TEXTURE2D_LOD(_DryORH, sampler_DryORH, uvPrimary + lStep * 0.70, 0).b;
                    float occ = saturate(max(max(h1 - dryHeight - 0.05, (h3 - dryHeight - 0.09) * 0.78), (h2 - dryHeight - 0.14) * 0.58) * 2.8);
                    rippleShadow = (half)(1.0 - occ * _ParallaxShadow * pomShadowFade * (1.0 - (float)mirrorFilm * 0.75));
                }
                #endif

                half3 sparkleEmission = half3(0.0h, 0.0h, 0.0h);
                #if !defined(SHADER_API_MOBILE)
                const float sparkleMaxDist = 12.0;
                const float sparkleFadeStart = 2.5;
                UNITY_BRANCH
                if (_SparkleStrength > 0.005 && camDist < sparkleMaxDist && wetMask < 0.75h)
                {
                    half sparkleFade = (half)(1.0 - smoothstep(sparkleFadeStart, sparkleMaxDist, camDist)) * (1.0h - wetMask);
                    float2 grainCell = floor(posWS.xz * 220.0);
                    float3 rnd = Hash32(grainCell);
                    float3 microFacetN = normalize(normalWS + (rnd * 2.0 - 1.0) * 0.38);
                    float3 halfVec = normalize(mainLight.direction + viewDir);
                    float ndh = saturate(dot(microFacetN, halfVec));
                    float glint = pow(ndh, 320.0) * step(0.88, rnd.z);
                    half shadowVis = (half)(mainLight.shadowAttenuation * saturate(dot(normalWS, mainLight.direction) * 2.0));
                    sparkleEmission = (half3)mainLight.color * (half)(glint * _SparkleStrength * (float)sparkleFade) * shadowVis;
                }
                #endif

                // Combined ambient occlusion (Poly Haven AO * vertex AO * ripple micro-shadow * URP SSAO)
                half vertAO = lerp(0.82h, 1.0h, saturate(IN.color.g));
                half combinedAO = vertAO * lerp(1.0h, texAO, (half)_AOStrength) * lerp(0.70h, 1.0h, rippleShadow);
                AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(screenUV, combinedAO);
                mainLight.color *= aoFactor.directAmbientOcclusion;

                // -----------------------------------------------------------------
                // 4. COOK-TORRANCE GGX PBR + SINGLE-CUBEMAP IBL & GRAZING REFLECTION
                // -----------------------------------------------------------------
                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo * lerp(0.76h, 1.0h, rippleShadow);
                surfaceData.metallic = 0.0h;
                surfaceData.specular = half3(0.0h, 0.0h, 0.0h);
                surfaceData.smoothness = smoothness;
                surfaceData.normalTS = tsNormal;
                surfaceData.emission = sparkleEmission;
                surfaceData.occlusion = combinedAO;
                surfaceData.alpha = 1.0h;

                BRDFData brdfData;
                InitializeBRDFData(surfaceData, brdfData);

                // Indirect Diffuse GI (Surface Cache GI on PC, single SampleSH + vertex dayLift on Quest!)
                #if defined(_SCREEN_SPACE_IRRADIANCE)
                    half3 bakedGI = (half3)SampleScreenSpaceGI(IN.positionHCS.xy);
                #else
                    half3 bakedGI = (half3)SampleSH(normalWS) * 1.18h + half3(0.045h, 0.042h, 0.038h) * IN.dayLift;
                #endif

                half3 vDirH = (half3)viewDir;
                half3 nWSH = (half3)normalWS;
                half ndv = saturate(dot(nWSH, vDirH));
                half fresnelTerm = Pow4(1.0h - ndv);

                // Unified SINGLE cubemap sample + live analytical sky fill (guarantees crisp Quest reflections on frame 1!)
                float3 grazingN = normalize(lerp(normalWS, geomN, lerp(0.35, 0.65, (float)mirrorFilm)));
                half ndvGrazing = saturate((half)dot(grazingN, viewDir));
                half grazingFresnel = Pow4(1.0h - ndvGrazing);

                float3 reflDir = normalize(reflect(-viewDir, grazingN));
                reflDir.y = max(0.02, reflDir.y);

                half grazingRough = saturate(lerp((half)_GrazingReflRoughness, (half)_GrazingReflRoughness * 0.45h, wetMask) + variance * 0.25h);
                half wetFilmRough = 1.0h - clearCoatSmoothness;
                half sharedReflRough = lerp(aaRoughness, grazingRough, saturate(grazingFresnel * 1.35h));
                sharedReflRough = lerp(sharedReflRough, wetFilmRough, clearCoatMask);

                // Live analytical coastal sky gradient (reused directly on dry sand on Quest to save a cubemap fetch!)
                half invRY = 1.0h - saturate((half)reflDir.y);
                half reflHoriz = invRY * invRY * invRY;
                half3 analyticalSky = lerp(bakedGI * 1.15h, (half3)_HorizonFogColor.rgb * 1.15h, reflHoriz) * aoFactor.indirectAmbientOcclusion;
                #if defined(SHADER_API_MOBILE)
                    half3 envIrradiance = analyticalSky;
                    UNITY_BRANCH
                    if (clearCoatMask > 0.01h)
                    {
                        half3 probeEnv = GlossyEnvironmentReflection((half3)reflDir, sharedReflRough, aoFactor.indirectAmbientOcclusion);
                        half probeLum = dot(probeEnv, half3(0.3h, 0.6h, 0.1h));
                        half probeValid = saturate(probeLum * 6.0h);
                        envIrradiance = lerp(analyticalSky, probeEnv, probeValid);
                    }
                #else
                    half3 probeEnv = GlossyEnvironmentReflection((half3)reflDir, sharedReflRough, aoFactor.indirectAmbientOcclusion);
                    half probeLum = dot(probeEnv, half3(0.3h, 0.6h, 0.1h));
                    half probeValid = saturate(probeLum * 6.0h);
                    half3 envIrradiance = lerp(analyticalSky, probeEnv, probeValid);
                #endif

                // Standard URP PBR Indirect Lighting (Diffuse GI + GGX IBL Specular)
                half3 indirectColor = bakedGI * brdfData.diffuse * aoFactor.indirectAmbientOcclusion
                                    + envIrradiance * EnvironmentBRDFSpecular(brdfData, fresnelTerm);

                // Direct Cook-Torrance GGX Main Light
                half3 directColor = LightingPhysicallyBased(brdfData, mainLight, nWSH, vDirH);

                // Wet Shoreline Physical Clear Coat Direct + Mirror IBL (only evaluated on wet swash zone!)
                UNITY_BRANCH
                if (clearCoatMask > 0.01h)
                {
                    half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * Pow4(1.0h - ndvGrazing);
                    half coatWeight = clearCoatMask * coatFresnel;
                    // Energy-conserving attenuation of underlying sand under thin seawater sheet
                    indirectColor = indirectColor * (1.0h - coatWeight * 0.65h) + envIrradiance * coatWeight;

                    // Crisp GGX sun/moon specular highlight on wet seawater film
                    half3 hVec = SafeNormalize((half3)mainLight.direction + vDirH);
                    half ndhCoat = saturate(dot((half3)grazingN, hVec));
                    half ldhCoat = saturate(dot((half3)mainLight.direction, hVec));
                    half a2Coat = max(wetFilmRough * wetFilmRough * wetFilmRough * wetFilmRough, 0.0008h);
                    half dDenom = ndhCoat * ndhCoat * (a2Coat - 1.0h) + 1.0h;
                    half coatSpec = (a2Coat / max(dDenom * dDenom * max(0.1h, ldhCoat * ldhCoat) * (wetFilmRough * 4.0h + 2.0h), 0.001h));
                    half ndlCoat = saturate(dot((half3)grazingN, (half3)mainLight.direction));
                    directColor += (half3)mainLight.color * (coatSpec * ndlCoat * clearCoatMask * (half)mainLight.shadowAttenuation * 0.25h);
                }

                // Additional PBR Lights (Campfire, Coastal Lanterns, Cinema Screen Bounce Light)
                #if defined(_ADDITIONAL_LIGHTS)
                    uint pixelLightCount = GetAdditionalLightsCount();
                    for (uint li = 0u; li < pixelLightCount; ++li)
                    {
                        Light addLight = GetAdditionalLight(li, posWS);
                        addLight.color *= aoFactor.directAmbientOcclusion;
                        directColor += LightingPhysicallyBased(brdfData, addLight, nWSH, vDirH);
                    }
                #endif

                half3 pbrRgb = indirectColor + directColor + sparkleEmission;

                // Steep / Grazing-Angle Sky & Sun Sheen (fast algebraic 32nd power, zero pow()!)
                UNITY_BRANCH
                if (_GrazingReflStrength > 0.005)
                {
                    half rdl = saturate((half)dot(reflDir, mainLight.direction));
                    half r2 = rdl * rdl; half r4 = r2 * r2; half r8 = r4 * r4; half r16 = r8 * r8;
                    half sunGrazing = (r16 * r16) * (half)mainLight.shadowAttenuation;
                    half3 grazingSpec = envIrradiance * 0.92h + (half3)mainLight.color * (sunGrazing * 0.65h);
                    half patchWeight = lerp(1.12h, 0.68h, dryRoughMap);
                    half grazingWeight = saturate(grazingFresnel * (half)_GrazingReflStrength * patchWeight * (1.0h - clearCoatMask * 0.65h)) * aoFactor.indirectAmbientOcclusion;
                    pbrRgb = lerp(pbrRgb, grazingSpec, saturate(grazingWeight * 0.65h));
                }

                // Horizon aerial perspective + URP fog
                half hazeF = (half)(smoothstep(75.0, 210.0, camDist) * _AtmosphereDensity);
                half3 finalRgb = lerp(pbrRgb, (half3)_HorizonFogColor.rgb * 0.86h, hazeF);
                finalRgb = (half3)MixFog((float3)finalRgb, IN.fogFactor);

                return half4(finalRgb, 1.0h);
            }
            ENDHLSL
        }

        // DepthOnly pass for clean URP depth prepass & visionOS glass refraction
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex DepthOnlyVert
            #pragma fragment DepthOnlyFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthOnlyVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }

            half DepthOnlyFrag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                return IN.positionCS.z;
            }
            ENDHLSL
        }

        // Normal-mapped DepthNormals pass so PC SSAO & Surface Cache GI see sand ripples (skipped on Quest!)
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex DepthNormVert
            #pragma fragment DepthNormFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_DryNormal); SAMPLER(sampler_DryNormal);

            CBUFFER_START(UnityPerMaterial)
                float4 _DryTint;
                float4 _WetTint;
                float4 _HorizonFogColor;
                float _ShoreBaseZ;
                float _CoveCurvature;
                float _TileScale;
                float _NormalStrength;
                float _WetGloss;
                float _AtmosphereDensity;
                float _GrainScale;
                float _GrainStrength;
                float _SparkleStrength;
                float _ParallaxHeight;
                float _ParallaxShadow;
                float _DryRoughnessMin;
                float _DryRoughnessMax;
                float _AOStrength;
                float _WetPorosity;
                float _GrazingReflStrength;
                float _GrazingReflPower;
                float _GrazingReflRoughness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthNormVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.worldPos);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 DepthNormFrag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 geomN = normalize(IN.normalWS);
                float3 tWS = normalize(cross(geomN, float3(0.0, 0.0, 1.0)));
                float3 bWS = normalize(cross(tWS, geomN));
                half3 tsN = UnpackNormalScale(SAMPLE_TEXTURE2D(_DryNormal, sampler_DryNormal, IN.worldPos.xz * _TileScale), (half)(_NormalStrength * 0.75));
                float3 normalWS = normalize(tWS * tsN.x + bWS * tsN.y + geomN * tsN.z);
                return half4(NormalizeNormalPerPixel(normalWS), 0.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "XRMotionVectors"
            Tags { "LightMode" = "XRMotionVectors" }
            ColorMask RGBA

            Stencil
            {
                WriteMask 1
                Ref 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local_vertex _ADD_PRECOMPUTED_VELOCITY
            #define APPLICATION_SPACE_WARP_MOTION 1

            #include "Packages/com.unity.render-pipelines.universal/Shaders/BakedLitInput.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
}
