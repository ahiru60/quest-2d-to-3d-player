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
                    AddGerstnerWave(posWS.xz, float2(0.45, -0.89), 6.8, 0.055 * amp, 1.45, t, disp, slope);
                }

                posWS += disp;

                OUT.worldPos = posWS;
                OUT.waveNormal = (half3)normalize(float3(-slope.x, 1.0, -slope.y));
                OUT.waveCrest = (half)saturate(disp.y * 4.5 + 0.35);
                OUT.positionHCS = TransformWorldToHClip(posWS);
                OUT.fogFactor = ComputeFogFactor(OUT.positionHCS.z);
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 camDelta = _WorldSpaceCameraPos.xyz - posWS;
                float camDist = length(camDelta);
                half3 viewDir = (half3)(camDelta / max(camDist, 1e-4));

                float shoreZ = GetShoreZ(posWS.x);
                float distFromShore = max(0.0, posWS.z - shoreZ);
                float t = _Time.y;

                float2 uv1 = posWS.xz * 0.075 + float2(t * 0.018, -t * 0.042);
                float2 uv2 = posWS.xz * 0.165 + float2(-t * 0.026, -t * 0.031);

                half3 n1 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv1));
                half3 n2 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv2));
                half2 detailXY = n1.xy * 0.60h + n2.xy * 0.40h;

                // Branch-skip high-frequency micro-ripple tap beyond 28m on mobile / 48m on PC
                #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                    const float microRippleMaxDist = 28.0;
                #else
                    const float microRippleMaxDist = 48.0;
                #endif
                UNITY_BRANCH
                if (camDist < microRippleMaxDist)
                {
                    half microFade = (half)(1.0 - smoothstep(12.0, microRippleMaxDist, camDist));
                    float2 uv3 = posWS.xz * 0.340 + float2(t * 0.012, -t * 0.052);
                    half3 n3 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv3));
                    detailXY += n3.xy * (0.22h * microFade);
                }

                // Distance-based normal softening eliminates horizon specular aliasing completely!
                half distSmooth = (half)(1.0 - smoothstep(60.0, 190.0, camDist) * 0.55);
                detailXY *= (half)_NormalStrength * distSmooth;

                half3 normalWS = normalize(half3(
                    IN.waveNormal.x + detailXY.x,
                    IN.waveNormal.y,
                    IN.waveNormal.z + detailXY.y));

                // Beer-Lambert coastal depth absorption
                half depthFactor = (half)(1.0 - exp(-distFromShore * 0.075));
                half3 waterBody = lerp((half3)_ShallowColor.rgb, (half3)_DeepColor.rgb, sqrt(depthFactor) * 0.35h + depthFactor * 0.65h);

                float3 sunDirF = normalize(_SunDir.xyz);
                float3 moonDirF = normalize(_MoonDir.xyz);
                half3 sunDir = (half3)sunDirF;
                half3 moonDir = (half3)moonDirF;

                // Exact time-of-day regime weights synced 1:1 with BeachDynamicSky.shader
                float sunElev = sunDirF.y;
                float dayWeight = smoothstep(-0.06, 0.22, sunElev);
                float sunsetBell = exp(-pow((sunElev - 0.045) * 5.6, 2.0));
                float twilightBell = exp(-pow((sunElev + 0.045) * 7.0, 2.0));
                float nightWeight = 1.0 - smoothstep(-0.15, 0.05, sunElev);

                float sunVis = smoothstep(-0.07, 0.04, sunElev);
                float moonVis = nightWeight * smoothstep(-0.02, 0.08, moonDirF.y);

                // Subsurface wave crest scattering from active celestial light
                half3 activeCelestialDir = sunElev > -0.04 ? sunDir : moonDir;
                half backLight = pow(saturate(dot(viewDir, -activeCelestialDir + normalWS * 0.45h)), 3.0h);
                half sssMask = saturate(IN.waveCrest * 0.75h + (1.0h - depthFactor) * 0.45h);
                waterBody += (half3)_SSSColor.rgb * (backLight * 0.50h + 0.10h) * sssMask;

                // Exact real-time analytical sky reflection synced instantaneously with Day / Sunset / Night!
                // (Eliminates stale baked/cubemap daytime sky reflections when switching to night or moving the sun.)
                float3 reflDir = reflect(-(float3)viewDir, (float3)normalWS);
                reflDir.y = max(0.015, reflDir.y);
                reflDir = normalize(reflDir);

                float reflUp = saturate(reflDir.y);
                float reflHorizCurve = pow(1.0 - reflUp, lerp(3.2, 2.4, sunsetBell));

                float3 dayZenith = float3(0.085, 0.255, 0.640);
                float3 dayHorizon = float3(0.560, 0.745, 0.900);
                float3 goldenZenith = float3(0.115, 0.165, 0.380);
                float3 goldenHorizon = float3(0.980, 0.465, 0.225);
                float3 twilightZenith = float3(0.022, 0.038, 0.110);
                float3 twilightHorizon = float3(0.280, 0.155, 0.265);
                float3 nightZenith = float3(0.004, 0.009, 0.026);
                float3 nightHorizon = float3(0.024, 0.046, 0.095);

                float3 zenithCol = lerp(nightZenith, dayZenith, dayWeight);
                zenithCol = lerp(zenithCol, goldenZenith, sunsetBell * 0.72);
                zenithCol = lerp(zenithCol, twilightZenith, twilightBell * 0.55);

                float3 horizonCol = lerp(nightHorizon, dayHorizon, dayWeight);
                horizonCol = lerp(horizonCol, goldenHorizon, sunsetBell * 0.92);
                horizonCol = lerp(horizonCol, twilightHorizon, twilightBell * 0.68);

                float3 skyReflF = lerp(zenithCol, horizonCol, saturate(reflHorizCurve * 1.05));

                // Solar Mie glow reflected in the water during Day & Sunset
                if (sunVis > 0.001)
                {
                    float rSunCos = saturate(dot(reflDir, sunDirF));
                    float rSun2 = rSunCos * rSunCos;
                    float rSun4 = rSun2 * rSun2;
                    float rSun8 = rSun4 * rSun4;
                    float rSun16 = rSun8 * rSun8;
                    float3 sunReflTint = lerp(float3(1.0, 0.42, 0.14), float3(1.0, 0.94, 0.82), smoothstep(-0.02, 0.30, sunElev));
                    float sunGlowRefl = ((rSun4 * rSunCos) * (0.28 + 0.65 * sunsetBell) + (rSun16 * rSun16) * 0.45) * sunVis;
                    skyReflF += sunReflTint * sunGlowRefl;
                }

                // Cool lunar halo reflected in the water at Night
                if (moonVis > 0.001)
                {
                    float rMoonCos = saturate(dot(reflDir, moonDirF));
                    float rMoon2 = rMoonCos * rMoonCos;
                    float rMoon4 = rMoon2 * rMoon2;
                    float rMoon8 = rMoon4 * rMoon4;
                    float rMoon16 = rMoon8 * rMoon8;
                    float moonHaloRefl = (rMoon8 * 0.20 + (rMoon16 * rMoon16 * rMoon16) * 0.48) * moonVis;
                    skyReflF += float3(0.38, 0.56, 0.90) * moonHaloRefl;
                }

                half3 skyRefl = (half3)(skyReflF * _ReflectionStrength);

                // Physical Schlick Fresnel (F0 = 0.02 for water, fast algebraic 5th power)
                half ndv = saturate(dot(normalWS, viewDir));
                half om = 1.0h - ndv;
                half om2 = om * om;
                half fresnel = 0.02h + 0.98h * (om2 * om2 * om);
                half3 col = lerp(waterBody, skyRefl, saturate(fresnel * 0.90h + 0.05h));

                // Dedicated Sun & Moon crisp wavelet glitter paths with Geometric Specular Anti-Aliasing
                // (prevents grazing-angle specular fireflies / shimmering pixels across ocean waves in VR!)
                float3 nDdx = ddx((float3)normalWS);
                float3 nDdy = ddy((float3)normalWS);
                float normalVar = saturate(max(dot(nDdx, nDdx), dot(nDdy, nDdy)) * 12.0);
                float specRoughAA = saturate(normalVar + smoothstep(25.0, 140.0, camDist) * 0.45);
                half horizonMask = (half)(1.0 - smoothstep(105.0, 195.0, camDist));
                if (sunVis > 0.001)
                {
                    float3 sunHalf = normalize(sunDirF + (float3)viewDir);
                    float ndhSun = saturate(dot((float3)normalWS, sunHalf));
                    float tightExp = lerp(240.0, 22.0, specRoughAA);
                    float tightGain = lerp(2.1, 0.42, specRoughAA);
                    float tightSun = pow(ndhSun, tightExp) * tightGain;
                    float broadSun = pow(ndhSun, lerp(42.0, 14.0, specRoughAA)) * 0.38;
                    float sunsetSheen = pow(ndhSun, 14.0) * (0.16 * sunsetBell);
                    float sunStrength = sunVis * lerp(0.85, 1.35, sunsetBell);
                    col += (half3)(_SunGlowColor.rgb * (tightSun + broadSun + sunsetSheen) * sunStrength) * horizonMask;
                }

                if (moonVis > 0.001)
                {
                    float3 moonHalf = normalize(moonDirF + (float3)viewDir);
                    float ndhMoon = saturate(dot((float3)normalWS, moonHalf));
                    float tightExp = lerp(200.0, 20.0, specRoughAA);
                    float tightGain = lerp(1.9, 0.40, specRoughAA);
                    float tightMoon = pow(ndhMoon, tightExp) * tightGain;
                    float broadMoon = pow(ndhMoon, lerp(32.0, 12.0, specRoughAA)) * 0.44;
                    float moonSheen = pow(ndhMoon, 10.0) * 0.14;
                    col += (half3)(_MoonGlowColor.rgb * (tightMoon + broadMoon + moonSheen) * moonVis) * horizonMask;
                }

                // Real-time cinema screen shimmering light reflection across coastal ocean waves (front-side only!)
                UNITY_BRANCH
                if (_CinemaScreenLightColor.w > 0.5)
                {
                    float3 fromScreen = posWS - _CinemaScreenLightPos.xyz;
                    // Strict front-plane cutoff: zero screen light emitted behind the back of the screen!
                    float frontDist = dot(fromScreen, _CinemaScreenLightForward.xyz);
                    if (frontDist > 0.0 || _CinemaScreenLightForward.w < 0.5)
                    {
                        float3 toScreen = -fromScreen;
                        float screenDist = max(length(toScreen), 0.5);
                        float maxRange = max(_CinemaScreenLightPos.w * 2.4, 24.0);
                        half atten = (half)saturate(1.0 - screenDist / maxRange);
                        atten = atten * atten;

                        // Smooth cosine-hemisphere cutoff line aligned with the screen plane
                        half3 sDir = (half3)(toScreen / screenDist);
                        half frontMask = _CinemaScreenLightForward.w > 0.5
                            ? (half)(smoothstep(0.0, 0.75, frontDist) * smoothstep(0.05, 0.38, dot(fromScreen / screenDist, _CinemaScreenLightForward.xyz)))
                            : 1.0h;
                        atten *= frontMask;

                        if (atten > 0.002h)
                        {
                            half3 sHalf = normalize(sDir + viewDir);
                            half sNdh = saturate(dot(normalWS, sHalf));
                            half sTightExp = (half)lerp(56.0, 14.0, specRoughAA);
                            half sTightGain = (half)lerp(0.95, 0.34, specRoughAA);
                            half sSpec = pow(sNdh, sTightExp) * sTightGain + pow(sNdh, 12.0h) * 0.24h;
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
                    float2 foamUvB = posWS.xz * 0.52 + float2(-t * 0.020, -t * 0.035);
                    half foamPatternA = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUvA).r;
                    half foamPatternB = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUvB).r;
                    half lacyFoam = saturate(foamPatternA * 0.65h + foamPatternB * 0.55h);

                    float wavePhase = distFromShore * 1.35 - t * 1.25 + sin(posWS.x * 0.22) * 1.45;
                    half surfLine1 = (half)(smoothstep(0.55, 0.92, sin(wavePhase)) * (1.0 - smoothstep(0.0, 6.2, distFromShore)));
                    half surfLine2 = (half)(smoothstep(0.68, 0.96, sin(wavePhase * 1.7 + 2.1)) * (1.0 - smoothstep(0.0, 4.0, distFromShore)));
                    half shoreWash = (half)(1.0 - smoothstep(0.0, 1.45 + 0.45 * sin(t * 1.1 + posWS.x * 0.35), distFromShore));

                    half foamMask = saturate(
                        shoreWash * smoothstep(0.32h, 0.84h, lacyFoam + shoreWash * 0.22h) * 0.68h +
                        (surfLine1 * 0.58h + surfLine2 * 0.42h) * smoothstep(0.36h, 0.84h, lacyFoam));

                    Light mainLight = GetMainLight();
                    half3 shCol = (half3)SampleSH((float3)normalWS);
                    half3 rawFoamLit = (half3)_FoamColor.rgb * lerp(shCol * 0.78h, (half3)mainLight.color * 0.74h + shCol * 0.34h, saturate(dot(normalWS, activeCelestialDir) * 0.5h + 0.55h));
                    half3 foamLit = rawFoamLit / (1.0h + rawFoamLit * 0.38h);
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
    }
}
