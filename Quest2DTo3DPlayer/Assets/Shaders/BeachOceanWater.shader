Shader "Quest2DTo3D/BeachOceanWater"
{
    Properties
    {
        _NormalMap ("Wave Normal Map", 2D) = "bump" {}
        _FoamTex ("Shoreline Foam Mask", 2D) = "white" {}
        _ShallowColor ("Shallow Coastal Turquoise", Color) = (0.04, 0.28, 0.30, 1)
        _DeepColor ("Deep Twilight Ocean", Color) = (0.012, 0.045, 0.105, 1)
        _SSSColor ("Wave Crest Subsurface Glow", Color) = (0.14, 0.44, 0.42, 1)
        _HorizonFogColor ("Horizon Atmospheric Blend", Color) = (0.56, 0.65, 0.74, 1)
        _SunGlowColor ("Sun Specular Color", Color) = (1.0, 0.86, 0.64, 1)
        _MoonGlowColor ("Moon Specular Color", Color) = (0.76, 0.88, 1.0, 1)
        _FoamColor ("Surf Foam Color", Color) = (0.95, 0.94, 0.93, 1)
        _SunDir ("Sun Direction", Vector) = (0.28, 0.34, 0.90, 0)
        _MoonDir ("Moon Direction", Vector) = (-0.36, 0.32, 0.87, 0)
        _ShoreBaseZ ("Shoreline Base Z", Float) = 7.4
        _CoveCurvature ("Cove Bay Curvature", Float) = 0.0058
        _NormalStrength ("Normal Strength", Range(0.1, 2.0)) = 0.85
        _ReflectionStrength ("HDRI Reflection Strength", Range(0.2, 2.0)) = 1.10
        _WaveScale ("Wave Swell Amplitude", Range(0.0, 2.0)) = 1.0
        _AtmosphereDensity ("Atmosphere Haze Density", Range(0.0, 1.0)) = 0.28
        [HideInInspector] _XRMotionVectorsPass("_XRMotionVectorsPass", Float) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry+10"
        }

        Pass
        {
            Name "BeachOceanWaterPass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);
            TEXTURE2D(_FoamTex);
            SAMPLER(sampler_FoamTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                half3 waveNormal : TEXCOORD1;
                half waveCrest : TEXCOORD2;
                float fogFactor : TEXCOORD3;
                // Frame-invariant celestial & sky reflection palette precomputed in Vert (zero per-pixel exp/pow!)
                nointerpolation half4 sunDirVis      : TEXCOORD4; // xyz = sunDir, w = sunVis
                nointerpolation half4 moonDirVis     : TEXCOORD5; // xyz = moonDir, w = moonVis
                nointerpolation half4 zenithSunset   : TEXCOORD6; // xyz = zenithCol, w = sunsetBell
                nointerpolation half4 horizonUseSun  : TEXCOORD7; // xyz = horizonCol, w = useSun
                nointerpolation half4 sunReflStr     : TEXCOORD8; // xyz = sunReflTint, w = sunStrength
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _SSSColor;
                float4 _HorizonFogColor;
                float4 _SunGlowColor;
                float4 _MoonGlowColor;
                float4 _FoamColor;
                float4 _SunDir;
                float4 _MoonDir;
                float _ShoreBaseZ;
                float _CoveCurvature;
                float _NormalStrength;
                float _ReflectionStrength;
                float _WaveScale;
                float _AtmosphereDensity;
            CBUFFER_END

            // Driven live by CinemaScreenLightEmitter (zero extra URP light slots!)
            float4 _CinemaScreenLightPos;
            float4 _CinemaScreenLightColor;
            float4 _CinemaScreenLightForward;

            inline float GetShoreZ(float worldX)
            {
                return _ShoreBaseZ + min(10.0, (worldX * worldX) * _CoveCurvature);
            }

            inline void AddGerstnerWave(float2 xz, float2 dir, float wavelength, float steepness, float speed, float time,
                                        inout float3 disp, inout float2 slope)
            {
                float k = 6.2831853 / wavelength;
                float2 d = normalize(dir);
                float f = k * (dot(d, xz) - speed * time);
                float a = steepness / k;
                float sinF, cosF;
                sincos(f, sinF, cosF);

                disp.x += d.x * (a * cosF);
                disp.z += d.y * (a * cosF);
                disp.y += a * sinF;
                slope += d * (steepness * cosF);
            }

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float shoreZ = GetShoreZ(posWS.x);
                float shoreDist = max(0.0, posWS.z - shoreZ);
                float shoreDamp = saturate(shoreDist * 0.14);
                float farDamp = 1.0 - smoothstep(85.0, 165.0, length(posWS.xz));
                float amp = _WaveScale * shoreDamp * farDamp;

                float3 disp = float3(0.0, 0.0, 0.0);
                float2 slope = float2(0.0, 0.0);
                float t = _Time.y;

                if (amp > 0.005)
                {
                    AddGerstnerWave(posWS.xz, float2(0.08, -1.0), 18.0, 0.095 * amp, 2.2, t, disp, slope);
                    AddGerstnerWave(posWS.xz, float2(-0.34, -0.94), 11.5, 0.075 * amp, 1.8, t, disp, slope);
                    #if !defined(SHADER_API_MOBILE)
                    AddGerstnerWave(posWS.xz, float2(0.45, -0.89), 6.8, 0.055 * amp, 1.45, t, disp, slope);
                    #endif
                }

                posWS += disp;

                OUT.worldPos = posWS;
                OUT.waveNormal = (half3)normalize(float3(-slope.x, 1.0, -slope.y));
                OUT.waveCrest = (half)saturate(disp.y * 4.5 + 0.35);
                OUT.positionHCS = TransformWorldToHClip(posWS);
                OUT.fogFactor = ComputeFogFactor(OUT.positionHCS.z);

                // Precompute time-of-day regime weights & sky reflection palette once per vertex (synced 1:1 with BeachDynamicSky)
                float3 sunDirF = normalize(_SunDir.xyz);
                float3 moonDirF = normalize(_MoonDir.xyz);
                float sunElev = sunDirF.y;
                float dayWeight = smoothstep(-0.06, 0.22, sunElev);
                float sunsetBell = exp(-pow((sunElev - 0.045) * 5.6, 2.0));
                float twilightBell = exp(-pow((sunElev + 0.045) * 7.0, 2.0));
                float nightWeight = 1.0 - smoothstep(-0.15, 0.05, sunElev);

                float sunVis = smoothstep(-0.07, 0.04, sunElev);
                float moonVis = nightWeight * smoothstep(-0.02, 0.08, moonDirF.y);

                float3 zenithCol = lerp(float3(0.004, 0.009, 0.026), float3(0.085, 0.255, 0.640), dayWeight);
                zenithCol = lerp(zenithCol, float3(0.115, 0.165, 0.380), sunsetBell * 0.72);
                zenithCol = lerp(zenithCol, float3(0.022, 0.038, 0.110), twilightBell * 0.55);

                float3 horizonCol = lerp(float3(0.024, 0.046, 0.095), float3(0.560, 0.745, 0.900), dayWeight);
                horizonCol = lerp(horizonCol, float3(0.980, 0.465, 0.225), sunsetBell * 0.92);
                horizonCol = lerp(horizonCol, float3(0.280, 0.155, 0.265), twilightBell * 0.68);

                float3 sunReflTint = lerp(float3(1.0, 0.42, 0.14), float3(1.0, 0.94, 0.82), smoothstep(-0.02, 0.30, sunElev));
                float sunStrength = sunVis * lerp(0.85, 1.35, sunsetBell);

                OUT.sunDirVis     = half4((half3)sunDirF, (half)sunVis);
                OUT.moonDirVis    = half4((half3)moonDirF, (half)moonVis);
                OUT.zenithSunset  = half4((half3)zenithCol, (half)sunsetBell);
                OUT.horizonUseSun = half4((half3)horizonCol, sunElev > -0.04 ? 1.0h : 0.0h);
                OUT.sunReflStr    = half4((half3)sunReflTint, (half)sunStrength);
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 camDelta = _WorldSpaceCameraPos.xyz - posWS;
                float camDist = length(camDelta);
                half3 viewDir = (half3)(camDelta * rcp(max(camDist, 1e-4)));

                float shoreZ = GetShoreZ(posWS.x);
                float distFromShore = max(0.0, posWS.z - shoreZ);
                float t = _Time.y;

                float2 uv1 = posWS.xz * 0.075 + float2(t * 0.018, -t * 0.042);
                float2 uv2 = posWS.xz * 0.165 + float2(-t * 0.026, -t * 0.031);

                half3 n1 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv1));
                half3 n2 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv2));
                // Fade high-frequency secondary ripple tap with distance to prevent grazing-angle ocean shimmer
                half n2DistFade = (half)(1.0 - smoothstep(18.0, 95.0, camDist) * 0.65);
                half2 detailXY = n1.xy * 0.60h + n2.xy * (0.40h * n2DistFade);

                // 3rd micro-ripple normal tap on PC only (2 taps already look crisp on Quest and save 33% texture bandwidth!)
                #if !defined(SHADER_API_MOBILE)
                const float microRippleMaxDist = 48.0;
                UNITY_BRANCH
                if (camDist < microRippleMaxDist)
                {
                    half microFade = (half)(1.0 - smoothstep(12.0, microRippleMaxDist, camDist));
                    float2 uv3 = posWS.xz * 0.340 + float2(t * 0.012, -t * 0.052);
                    half3 n3 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv3));
                    detailXY += n3.xy * (0.22h * microFade);
                }
                #endif

                // Distance-based normal softening eliminates horizon specular aliasing completely!
                half distSmooth = (half)(1.0 - smoothstep(60.0, 190.0, camDist) * 0.55);
                detailXY *= (half)_NormalStrength * distSmooth;

                half3 normalWS = normalize(half3(
                    IN.waveNormal.x + detailXY.x,
                    IN.waveNormal.y,
                    IN.waveNormal.z + detailXY.y));

                // Fast rational coastal depth absorption (zero exp(), zero sqrt()!)
                half depthRaw = (half)(distFromShore * 0.095);
                half depthFactor = depthRaw * rcp(1.0h + depthRaw);
                half3 waterBody = lerp((half3)_ShallowColor.rgb, (half3)_DeepColor.rgb, depthFactor);

                half3 sunDir = IN.sunDirVis.xyz;
                half  sunVis = IN.sunDirVis.w;
                half3 moonDir = IN.moonDirVis.xyz;
                half  moonVis = IN.moonDirVis.w;
                half  sunsetBell = IN.zenithSunset.w;
                bool  useSun = IN.horizonUseSun.w > 0.5h;

                // Subsurface wave crest scattering from active celestial light (algebraic cube, zero pow!)
                half3 activeCelestialDir = useSun ? sunDir : moonDir;
                half bl = saturate(dot(viewDir, -activeCelestialDir + normalWS * 0.45h));
                half backLight = bl * bl * bl;
                half sssMask = saturate(IN.waveCrest * 0.75h + (1.0h - depthFactor) * 0.45h);
                waterBody += (half3)_SSSColor.rgb * (backLight * 0.50h + 0.10h) * sssMask;

                // Fast FP16 analytical sky reflection using vertex-precomputed palette (zero per-pixel pow/exp!)
                half3 reflDir = reflect(-viewDir, normalWS);
                reflDir.y = max(0.015h, reflDir.y);
                reflDir = normalize(reflDir);

                half ir = 1.0h - saturate(reflDir.y);
                half ir2 = ir * ir;
                half reflHorizCurve = lerp(ir2 * ir, ir2, sunsetBell * 0.45h);
                half3 skyReflF = lerp(IN.zenithSunset.xyz, IN.horizonUseSun.xyz, saturate(reflHorizCurve * 1.05h));

                // Solar Mie glow reflected in the water during Day & Sunset
                if (sunVis > 0.001h)
                {
                    half rSunCos = saturate(dot(reflDir, sunDir));
                    half rSun2 = rSunCos * rSunCos;
                    half rSun4 = rSun2 * rSun2;
                    half rSun8 = rSun4 * rSun4;
                    half rSun16 = rSun8 * rSun8;
                    half sunGlowRefl = ((rSun4 * rSunCos) * (0.28h + 0.65h * sunsetBell) + (rSun16 * rSun16) * 0.45h) * sunVis;
                    skyReflF += IN.sunReflStr.xyz * sunGlowRefl;
                }

                // Cool lunar halo reflected in the water at Night
                if (moonVis > 0.001h)
                {
                    half rMoonCos = saturate(dot(reflDir, moonDir));
                    half rMoon2 = rMoonCos * rMoonCos;
                    half rMoon4 = rMoon2 * rMoon2;
                    half rMoon8 = rMoon4 * rMoon4;
                    half rMoon16 = rMoon8 * rMoon8;
                    half moonHaloRefl = (rMoon8 * 0.20h + (rMoon16 * rMoon16 * rMoon16) * 0.48h) * moonVis;
                    skyReflF += half3(0.38h, 0.56h, 0.90h) * moonHaloRefl;
                }

                half3 skyRefl = skyReflF * (half)_ReflectionStrength;

                // Physical Schlick Fresnel (F0 = 0.02 for water, fast algebraic 5th power)
                half ndv = saturate(dot(normalWS, viewDir));
                half om = 1.0h - ndv;
                half om2 = om * om;
                half fresnel = 0.02h + 0.98h * (om2 * om2 * om);
                half3 col = lerp(waterBody, skyRefl, saturate(fresnel * 0.90h + 0.05h));

                // Dedicated Sun & Moon wavelet glitter paths with screen-space Normal-Variance Specular AA on Quest & PC!
                // Eliminates sub-pixel ocean fireflies/shimmer at 1.1x eye resolution without needing 1.40x SSAA.
                half horizonMask = (half)(1.0 - smoothstep(105.0, 195.0, camDist));
                float3 nDdx = ddx((float3)normalWS);
                float3 nDdy = ddy((float3)normalWS);
                float normalVar = saturate(max(dot(nDdx, nDdx), dot(nDdy, nDdy)) * 14.0);
                half specRoughAA = (half)saturate(normalVar + smoothstep(18.0, 115.0, camDist) * 0.55);

                if (sunVis > 0.001h)
                {
                    half3 sunHalf = normalize(sunDir + viewDir);
                    half ndh = saturate(dot(normalWS, sunHalf));
                    half h2 = ndh * ndh;
                    half h4 = h2 * h2;
                    half h8 = h4 * h4;
                    half h16 = h8 * h8;
                    half h32 = h16 * h16;
                    half h64 = h32 * h32;
                    #if defined(SHADER_API_MOBILE)
                        half tightSun = lerp(h64, h16, specRoughAA) * lerp(1.35h, 0.32h, specRoughAA);
                    #else
                        half h128 = h64 * h64;
                        half tightSun = lerp(h128 * h64, h32, specRoughAA) * lerp(2.1h, 0.42h, specRoughAA);
                    #endif
                    half broadSun = lerp(h32, h16, specRoughAA) * 0.38h;
                    half sunsetSheen = h16 * (0.16h * sunsetBell);
                    col += (half3)_SunGlowColor.rgb * ((tightSun + broadSun + sunsetSheen) * IN.sunReflStr.w * horizonMask);
                }

                if (moonVis > 0.001h)
                {
                    half3 moonHalf = normalize(moonDir + viewDir);
                    half ndh = saturate(dot(normalWS, moonHalf));
                    half h2 = ndh * ndh;
                    half h4 = h2 * h2;
                    half h8 = h4 * h4;
                    half h16 = h8 * h8;
                    half h32 = h16 * h16;
                    half h64 = h32 * h32;
                    #if defined(SHADER_API_MOBILE)
                        half tightMoon = lerp(h64, h16, specRoughAA) * lerp(1.25h, 0.30h, specRoughAA);
                    #else
                        half h128 = h64 * h64;
                        half tightMoon = lerp(h128 * h32, h16, specRoughAA) * lerp(1.9h, 0.40h, specRoughAA);
                    #endif
                    half broadMoon = lerp(h32, h8, specRoughAA) * 0.44h;
                    half moonSheen = h8 * 0.14h;
                    col += (half3)_MoonGlowColor.rgb * ((tightMoon + broadMoon + moonSheen) * moonVis * horizonMask);
                }

                // Real-time cinema screen shimmering light reflection across coastal ocean waves (front-side only!)
                UNITY_BRANCH
                if (_CinemaScreenLightColor.w > 0.5)
                {
                    float3 fromScreen = posWS - _CinemaScreenLightPos.xyz;
                    float frontDist = dot(fromScreen, _CinemaScreenLightForward.xyz);
                    if (frontDist > 0.0 || _CinemaScreenLightForward.w < 0.5)
                    {
                        float3 toScreen = -fromScreen;
                        float screenDist = max(length(toScreen), 0.5);
                        float maxRange = max(_CinemaScreenLightPos.w * 2.4, 24.0);
                        half atten = (half)saturate(1.0 - screenDist / maxRange);
                        atten = atten * atten;

                        half3 sDir = (half3)(toScreen * rcp(screenDist));
                        half frontMask = _CinemaScreenLightForward.w > 0.5
                            ? (half)(smoothstep(0.0, 0.75, frontDist) * smoothstep(0.05, 0.38, dot(fromScreen * rcp(screenDist), _CinemaScreenLightForward.xyz)))
                            : 1.0h;
                        atten *= frontMask;

                        if (atten > 0.002h)
                        {
                            half3 sHalf = normalize(sDir + viewDir);
                            half sNdh = saturate(dot(normalWS, sHalf));
                            half s2 = sNdh * sNdh;
                            half s4 = s2 * s2;
                            half s8 = s4 * s4;
                            half s16 = s8 * s8;
                            half s32 = s16 * s16;
                            half sSpec = lerp(s32 * s16, s16, specRoughAA) * lerp(0.95h, 0.34h, specRoughAA) + s8 * s4 * 0.24h;
                            half sDiff = saturate(dot(normalWS, sDir)) * 0.16h;
                            col += (half3)_CinemaScreenLightColor.rgb * (sSpec + sDiff) * atten;
                        }
                    }
                }

                // Branch-skip shoreline surf foam fetches across 90% open ocean!
                UNITY_BRANCH
                if (distFromShore < 7.2)
                {
                    float2 foamUvA = posWS.xz * 0.24 + float2(t * 0.015, -t * 0.055);
                    half foamPatternA = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUvA).r;
                    #if defined(SHADER_API_MOBILE)
                        half lacyFoam = saturate(foamPatternA * 1.15h);
                    #else
                        float2 foamUvB = posWS.xz * 0.52 + float2(-t * 0.020, -t * 0.035);
                        half foamPatternB = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUvB).r;
                        half lacyFoam = saturate(foamPatternA * 0.65h + foamPatternB * 0.55h);
                    #endif

                    float wavePhase = distFromShore * 1.35 - t * 1.25 + sin(posWS.x * 0.22) * 1.45;
                    half surfLine1 = (half)(smoothstep(0.55, 0.92, sin(wavePhase)) * (1.0 - smoothstep(0.0, 6.2, distFromShore)));
                    half surfLine2 = (half)(smoothstep(0.68, 0.96, sin(wavePhase * 1.7 + 2.1)) * (1.0 - smoothstep(0.0, 4.0, distFromShore)));
                    half shoreWash = (half)(1.0 - smoothstep(0.0, 1.45 + 0.45 * sin(t * 1.1 + posWS.x * 0.35), distFromShore));

                    half foamMask = saturate(
                        shoreWash * smoothstep(0.32h, 0.84h, lacyFoam + shoreWash * 0.22h) * 0.68h +
                        (surfLine1 * 0.58h + surfLine2 * 0.42h) * smoothstep(0.36h, 0.84h, lacyFoam));

                    Light mainLight = GetMainLight();
                    #if defined(SHADER_API_MOBILE)
                        half3 shCol = IN.horizonUseSun.xyz * 0.55h;
                    #else
                        half3 shCol = (half3)SampleSH((float3)normalWS);
                    #endif
                    half3 rawFoamLit = (half3)_FoamColor.rgb * lerp(shCol * 0.78h, (half3)mainLight.color * 0.74h + shCol * 0.34h, saturate(dot(normalWS, activeCelestialDir) * 0.5h + 0.55h));
                    half3 foamLit = rawFoamLit * rcp(1.0h + rawFoamLit * 0.38h);
                    col = lerp(col, foamLit, foamMask * 0.72h);
                }

                half distFog = (half)(smoothstep(95.0, 230.0, camDist) * _AtmosphereDensity);
                col = lerp(col, (half3)_HorizonFogColor.rgb, distFog);

                return half4(col, 1.0h);
            }
            ENDHLSL
        }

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
            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings DepthNormVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }
            half4 DepthNormFrag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                return half4(0.0, 1.0, 0.0, 0.0);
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
