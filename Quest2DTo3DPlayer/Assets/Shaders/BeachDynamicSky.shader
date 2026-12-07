Shader "Quest2DTo3D/BeachDynamicSkyy"
{
    Properties
    {
        _SunDir ("Sun Direction (World Normalized)", Vector) = (0.28, 0.34, 0.90, 0)
        _MoonDir ("Moon Direction (World Normalized)", Vector) = (-0.36, 0.32, 0.87, 0)
        _SunColor ("Sun Disc Tint", Color) = (1.0, 0.95, 0.86, 1)
        _SunSize ("Sun Angular Radius", Range(0.008, 0.06)) = 0.017
        _SunIntensity ("Sun HDR Intensity", Range(1.0, 12.0)) = 5.5

        _AtmosphereThickness ("Rayleigh Atmosphere Thickness", Range(0.4, 2.2)) = 1.05
        _MieStrength ("Mie Horizon & Solar Scatter", Range(0.1, 2.0)) = 0.85
        _Exposure ("Sky Exposure", Range(0.2, 2.5)) = 1.05

        [NoScaleOffset] _CloudMap ("Cloud Panorama PNG (R=Cumulus, G=Body, B=Cirrus, A=Detail)", 2D) = "black" {}
        _CloudCoverage ("Cloud Coverage", Range(0.0, 1.0)) = 0.48
        _CloudDensity ("Cloud Optical Density", Range(0.2, 2.0)) = 1.05
        _CloudSpeed ("Cloud Wind Speed", Range(0.0, 0.25)) = 0.022
        _CloudScale ("Cloud Macro Scale", Range(0.3, 2.5)) = 0.85
        _CloudDetail ("Cloud Fine Detail", Range(0.0, 1.5)) = 1.0
        _CloudWindDir ("Cloud Wind Direction (XZ)", Vector) = (0.85, 0.52, 0, 0)
        _CirrusCoverage ("High Cirrus Wisps", Range(0.0, 1.0)) = 0.35

        [NoScaleOffset] _MoonTex ("Moon Surface Texture", 2D) = "white" {}
        _MoonSize ("Moon Angular Radius", Range(0.015, 0.08)) = 0.029
        _MoonIntensity ("Moon HDR Brightness", Range(0.5, 4.0)) = 1.45
        _MoonPhase ("Moon Phase (0=New, 1=Full)", Range(0.25, 1.0)) = 0.96
        _StarDensity ("Night Star Density", Range(0.0, 2.0)) = 1.25
        _MilkyWayIntensity ("Night Milky Way Intensity", Range(0.0, 1.5)) = 0.65
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off

        Pass
        {
            Name "BeachDynamicSkyPass"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 viewDirWS   : TEXCOORD0;

                // Frame-invariant sky & lighting data precomputed once per vertex (36 verts vs 4M+ VR pixels!)
                // Keep sunDir/moonDir in float (FP32) so small angular discs (Sun/Moon) stay razor-sharp on mobile GPUs!
                nointerpolation float4 sunDirVis     : TEXCOORD1;  // xyz = norm sunDir (FP32), w = sunVis
                nointerpolation float4 moonDirVis    : TEXCOORD2;  // xyz = norm moonDir (FP32), w = moonVis
                nointerpolation half4 regimeWeights  : TEXCOORD3;  // x = dayWeight, y = sunsetBell, z = nightWeight, w = useSun
                nointerpolation float windYaw        : TEXCOORD11; // FP32 smooth slow cloud drift (no FP16 stepping!)
                nointerpolation half4 zenithDiscR    : TEXCOORD4;  // xyz = zenithCol, w = discCol.r
                nointerpolation half4 horizonDiscG   : TEXCOORD5;  // xyz = horizonCol, w = discCol.g
                nointerpolation half4 scatterDiscB   : TEXCOORD6;  // xyz = sunScatterTint, w = discCol.b
                nointerpolation half4 cloudSunCovMin : TEXCOORD7;  // xyz = cloudSunCol, w = covMin
                nointerpolation half4 cloudAmbInvSpn : TEXCOORD8;  // xyz = cloudAmbCol, w = invCovSpan
                nointerpolation half4 cirrusLitThr   : TEXCOORD9;  // xyz = cirrusLit, w = cirrusThresh
                nointerpolation half4 groundOvc      : TEXCOORD10; // xyz = groundDeep, w = overcastScale
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_CloudMap);
            SAMPLER(sampler_CloudMap);

            TEXTURE2D(_MoonTex);
            SAMPLER(sampler_MoonTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _SunDir;
                float4 _MoonDir;
                float4 _SunColor;
                float4 _CloudWindDir;
                float _SunSize;
                float _SunIntensity;
                float _AtmosphereThickness;
                float _MieStrength;
                float _Exposure;
                float _CloudCoverage;
                float _CloudDensity;
                float _CloudSpeed;
                float _CloudScale;
                float _CloudDetail;
                float _CirrusCoverage;
                float _MoonSize;
                float _MoonIntensity;
                float _MoonPhase;
                float _StarDensity;
                float _MilkyWayIntensity;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.viewDirWS = IN.positionOS.xyz;

                float3 sunDir = normalize(_SunDir.xyz);
                float3 moonDir = normalize(_MoonDir.xyz);
                float sunElev = sunDir.y;

                // Smooth physical time-of-day regime weights driven purely by Sun Elevation
                float dayWeight    = smoothstep(-0.06, 0.22, sunElev);
                float sunsetBell   = exp(-pow((sunElev - 0.045) * 5.6, 2.0));
                float twilightBell = exp(-pow((sunElev + 0.045) * 7.0, 2.0));
                float nightWeight  = 1.0 - smoothstep(-0.15, 0.05, sunElev);

                float sunVis  = smoothstep(-0.07, 0.03, sunElev);
                float moonVis = smoothstep(-0.04, 0.08, moonDir.y) * nightWeight;

                // Zenith & Horizon palettes
                float3 dayZenith       = float3(0.085, 0.255, 0.640);
                float3 dayHorizon      = float3(0.560, 0.745, 0.900);
                float3 goldenZenith    = float3(0.115, 0.165, 0.380);
                float3 goldenHorizon   = float3(0.980, 0.465, 0.225);
                float3 twilightZenith  = float3(0.022, 0.038, 0.110);
                float3 twilightHorizon = float3(0.280, 0.155, 0.265);
                float3 nightZenith     = float3(0.0012, 0.0028, 0.009);
                float3 nightHorizon    = float3(0.008, 0.016, 0.036);

                float3 zenithCol = lerp(nightZenith, dayZenith, dayWeight);
                zenithCol = lerp(zenithCol, goldenZenith, sunsetBell * 0.72);
                zenithCol = lerp(zenithCol, twilightZenith, twilightBell * 0.55);

                float3 horizonCol = lerp(nightHorizon, dayHorizon, dayWeight);
                horizonCol = lerp(horizonCol, goldenHorizon, sunsetBell * 0.92);
                horizonCol = lerp(horizonCol, twilightHorizon, twilightBell * 0.68);

                // Shaded lower hemisphere (coastal/ocean & deep nadir tone)
                float3 groundDeep = lerp(float3(0.005, 0.012, 0.024), float3(0.14, 0.28, 0.42), dayWeight);
                groundDeep = lerp(groundDeep, float3(0.18, 0.11, 0.14), sunsetBell * 0.65);

                float3 sunScatterTint = lerp(float3(1.0, 0.38, 0.12), _SunColor.rgb, smoothstep(-0.02, 0.32, sunElev));
                float3 discCol = lerp(float3(1.0, 0.54, 0.22), float3(1.0, 0.98, 0.93), smoothstep(0.0, 0.25, sunElev));

                // Cloud & Cirrus lighting palettes
                float3 dayLitCol    = float3(1.12, 1.08, 1.02);
                float3 dayAmbCol    = float3(0.34, 0.48, 0.70);
                float3 sunsetLitCol = float3(1.32, 0.56, 0.24);
                float3 sunsetAmbCol = float3(0.24, 0.18, 0.36);
                float3 nightLitCol  = float3(0.28, 0.40, 0.68);
                float3 nightAmbCol  = float3(0.018, 0.032, 0.075);

                float3 cloudSunCol = lerp(nightLitCol, dayLitCol, dayWeight);
                cloudSunCol = lerp(cloudSunCol, sunsetLitCol, sunsetBell * 0.94);

                float3 cloudAmbCol = lerp(nightAmbCol, dayAmbCol, dayWeight);
                cloudAmbCol = lerp(cloudAmbCol, sunsetAmbCol, sunsetBell * 0.85);

                float3 cirrusLit = lerp(
                    lerp(float3(0.14, 0.20, 0.34), float3(0.96, 0.98, 1.0), dayWeight),
                    float3(1.0, 0.68, 0.44),
                    sunsetBell * 0.85);

                // Very slow, peaceful cloud drift around the 360-degree panorama (FP32 for silky-smooth VR motion)
                float windSign = (_CloudWindDir.x >= 0.0) ? 1.0 : -1.0;
                float windYaw = frac(_Time.y * _CloudSpeed * 0.012 * windSign);

                // Precompute cloud threshold & coverage terms once per vertex instead of per pixel
                float cov = saturate(_CloudCoverage);
                float covMin = lerp(0.76, 0.10, cov);
                float covMax = min(covMin + 0.34, 0.98);
                float invCovSpan = 1.0 / max(covMax - covMin, 0.001);
                float cirrusThresh = lerp(0.55, 0.08, saturate(_CirrusCoverage));
                float overcastScale = saturate((cov - 0.52) * 1.45) * 0.55;
                float useSunFlag = (sunElev > -0.04) ? 1.0 : 0.0;

                OUT.sunDirVis      = float4(sunDir, sunVis);
                OUT.moonDirVis     = float4(moonDir, moonVis);
                OUT.regimeWeights  = half4((half)dayWeight, (half)sunsetBell, (half)nightWeight, (half)useSunFlag);
                OUT.windYaw        = windYaw;
                OUT.zenithDiscR    = half4((half3)zenithCol, (half)discCol.r);
                OUT.horizonDiscG   = half4((half3)horizonCol, (half)discCol.g);
                OUT.scatterDiscB   = half4((half3)sunScatterTint, (half)discCol.b);
                OUT.cloudSunCovMin = half4((half3)cloudSunCol, (half)covMin);
                OUT.cloudAmbInvSpn = half4((half3)cloudAmbCol, (half)invCovSpan);
                OUT.cirrusLitThr   = half4((half3)cirrusLit, (half)cirrusThresh);
                OUT.groundOvc      = half4((half3)groundDeep, (half)overcastScale);
                return OUT;
            }

            // Ultra-fast integer-free 3D hash for crisp starfield
            inline float3 Hash33(float3 p3)
            {
                p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yxx) * p3.zyx);
            }

            // Fast Schlick Mie Phase approximation (zero sqrt, visually identical to Henyey-Greenstein!)
            inline half SchlickPhase(half cosTheta, half g)
            {
                half k = 1.55h * g - 0.55h * g * g * g;
                half d = max(1.0h - k * cosTheta, 0.05h);
                return (1.0h - k * k) * rcp(12.56637h * d * d);
            }

            // Fast atan2(y, x) / (2*PI) + 0.5 -> [0..1] seamless azimuth (no transcendental atan2 on mobile!)
            inline float FastAzimuth01(float x, float z)
            {
                float ax = abs(x);
                float az = abs(z);
                float mn = min(ax, az);
                float mx = max(ax, az);
                float a = mn * rcp(max(mx, 1e-6));
                float s = a * a;
                float r = ((-0.0464964749 * s + 0.15931422) * s - 0.327622764) * s * a + a;
                if (az < ax) r = 1.57079637 - r;
                if (z < 0.0) r = 3.14159274 - r;
                if (x < 0.0) r = -r;
                return r * 0.15915494 + 0.5;
            }

            // Fast asin(x) for x in [0, 1] -> [0, PI/2] (3 ALU ops, max error < 0.001 rad)
            inline half FastASin01(half x)
            {
                return 1.570796h - sqrt(max(1.0h - x, 0.0h)) * (1.570728h + x * (-0.212114h + x * (0.074261h - 0.018729h * x)));
            }

            // Fast 3D cubic-grid star layer (zero polar pinching, FP16 color/twinkle, no pow!)
            inline half3 StarLayer(float3 dir, float gridScale, float densityThreshold, half sizeScale)
            {
                float3 p = dir * gridScale;
                float3 cell = floor(p);
                float3 f = frac(p);

                float3 rnd = Hash33(cell);
                if (rnd.x < densityThreshold)
                    return half3(0.0h, 0.0h, 0.0h);

                half3 center = lerp(half3(0.22h, 0.22h, 0.22h), half3(0.78h, 0.78h, 0.78h), (half3)rnd);
                half d = length((half3)f - center);
                half rad = lerp(0.045h, 0.11h, (half)frac(rnd.y * 17.3)) * sizeScale;
                half core = smoothstep(rad, rad * 0.15h, d);
                if (core <= 0.001h)
                    return half3(0.0h, 0.0h, 0.0h);

                half twinkle = 0.75h + 0.25h * (half)sin(_Time.y * (1.4 + rnd.z * 2.2) + rnd.x * 62.83);
                half temp = (half)frac(rnd.z * 29.1);
                half3 tint = lerp(
                    lerp(half3(0.74h, 0.86h, 1.0h), half3(1.0h, 0.99h, 0.97h), saturate(temp * 2.0h)),
                    half3(1.0h, 0.85h, 0.66h),
                    saturate((temp - 0.55h) * 2.2h));
                half m = (half)frac(rnd.x * 43.7);
                half mag = (m * m) * 1.55h + 0.35h;
                return tint * (core * twinkle * mag);
            }

            // Continuous shaded lower-hemisphere helper (ocean/ground falloff + directional sun/moon shading)
            inline half3 ShadeLowerHemisphere(half up, half3 horizonCol, half3 groundDeep, half3 sunScatterTint, half sunCos, half sunVis)
            {
                half depthT = saturate(-up / 0.55h);
                half smoothDepth = depthT * depthT * (3.0h - 2.0h * depthT);
                half3 shadedLower = lerp(horizonCol * 0.94h, groundDeep, smoothDepth);

                // Subtle directional rim/glint toward the sun direction so the lower hemisphere has natural shading
                half sunGlint = pow(saturate(sunCos), 6.0h) * sunVis * (1.0h - smoothDepth * 0.7h);
                shadedLower += sunScatterTint * (sunGlint * 0.22h);
                return shadedLower;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 dirF = normalize(IN.viewDirWS);
                half3 dir = (half3)dirF;
                half up = dir.y;

                half3 horizonCol = IN.horizonDiscG.xyz;
                half3 groundDeep = IN.groundOvc.xyz;
                half3 sunScatterTint = IN.scatterDiscB.xyz;

                float3 sunDirF  = IN.sunDirVis.xyz;
                half   sunVis   = (half)IN.sunDirVis.w;
                float3 moonDirF = IN.moonDirVis.xyz;
                half   moonVis  = (half)IN.moonDirVis.w;

                half  sunsetBell  = IN.regimeWeights.y;
                half  nightWeight = IN.regimeWeights.z;
                bool  useSun      = IN.regimeWeights.w > 0.5h;
                float windYaw     = IN.windYaw;

                // Keep sunCos & moonCos in FP32 so small angular discs (Sun 0.017 rad, Moon 0.029 rad) never quantize!
                float sunCosF  = dot(dirF, sunDirF);
                float moonCosF = dot(dirF, moonDirF);
                half  sunCos   = (half)sunCosF;
                half  moonCos  = (half)moonCosF;

                // Fast early-out deep below horizon with smooth shading
                UNITY_BRANCH
                if (up < -0.22h)
                {
                    half3 deepCol = ShadeLowerHemisphere(up, horizonCol, groundDeep, sunScatterTint, sunCos, sunVis);
                    return half4(deepCol * (half)_Exposure, 1.0h);
                }

                // =========================================================================
                // 1. RAYLEIGH + OZONE ATMOSPHERIC GRADIENT (FP16, ZERO POW, ZERO SQRT!)
                // =========================================================================
                half skyUp = saturate(up);
                half invUp = 1.0h - skyUp;
                half invUp2 = invUp * invUp;
                half horizonCurve = lerp(invUp2 * invUp, invUp2, sunsetBell * 0.55h);
                half midCurve = skyUp * (2.0h - skyUp);

                half3 zenithCol = IN.zenithDiscR.xyz;

                half3 skyCol = lerp(zenithCol, horizonCol, saturate(horizonCurve * (half)_AtmosphereThickness));
                skyCol = lerp(skyCol, zenithCol * 0.88h, midCurve * 0.25h);

                // Subtle antisolar Belt of Venus pink band (only evaluated near sunset!)
                if (sunsetBell > 0.02h)
                {
                    half antiSolar = saturate(-sunCos * 0.5h + 0.5h);
                    skyCol += half3(0.52h, 0.34h, 0.46h)
                        * (sunsetBell * smoothstep(0.0h, 0.14h, skyUp) * (1.0h - smoothstep(0.14h, 0.42h, skyUp)) * antiSolar * 0.32h);
                }

                // =========================================================================
                // 2. SCHLICK MIE SOLAR FORWARD SCATTERING & ANTI-ALIASED SOLAR DISC
                // =========================================================================
                if (sunVis > 0.001h)
                {
                    half mieBroad = SchlickPhase(sunCos, 0.62h) * 0.55h;
                    half mieTight = SchlickPhase(sunCos, 0.88h) * 0.24h;
                    half sc = saturate(sunCos);
                    half sc2 = sc * sc;
                    half horizonGlow = (sc2 * sc2) * (0.28h + 0.65h * sunsetBell) * (1.0h - smoothstep(0.0h, 0.55h, skyUp));

                    skyCol += sunScatterTint * ((mieBroad + mieTight + horizonGlow) * (half)_MieStrength * sunVis * smoothstep(-0.05h, 0.06h, up));

                    // Tight branch-skip away from sun disc + FP32 small-angle sqrt(2 - 2*cos) instead of acos()!
                    UNITY_BRANCH
                    if (sunCosF > 0.985 && dirF.y > -0.02)
                    {
                        float sunAngle = sqrt(max(0.0, 2.0 - 2.0 * sunCosF));
                        float aaSun = max(fwidth(sunAngle), 0.0014);
                        half sunDisc = (half)(1.0 - smoothstep(_SunSize - aaSun, _SunSize + aaSun, sunAngle));
                        if (sunDisc > 0.001h)
                        {
                            half rNorm = (half)saturate(sunAngle * rcp(max(_SunSize, 0.001)));
                            half limb = lerp(1.0h, 0.72h, rNorm * rNorm);
                            half horizonClip = smoothstep(-0.012h, 0.012h, up);
                            half3 discCol = half3(IN.zenithDiscR.w, IN.horizonDiscG.w, IN.scatterDiscB.w);
                            skyCol = lerp(skyCol, discCol * ((half)_SunIntensity * limb), sunDisc * horizonClip * sunVis);
                        }
                    }
                }

                // =========================================================================
                // 3. SINGLE-TAP CLOUD PNG PANORAMA (ZERO ddx/ddy, ZERO 2ND SHADOW TAP!)
                // =========================================================================
                half cumulusDensity = 0.0h;
                half cirrusMask = 0.0h;
                half4 cloudRGBA = half4(0.0h, 0.0h, 0.0h, 0.0h);

                bool hasClouds = (up > -0.03h) && (_CloudCoverage > 0.01 || _CirrusCoverage > 0.01 || (nightWeight > 0.01h && _MilkyWayIntensity > 0.01));
                UNITY_BRANCH
                if (hasClouds)
                {
                    float azimU = FastAzimuth01(dirF.x, dirF.z);
                    half elevV = FastASin01(skyUp) * 0.63661977h;
                    float2 cloudUV = float2(azimU + windYaw, lerp(0.032, 0.992, (float)elevV));
                    half cloudLod = lerp(1.25h, 0.25h, saturate(skyUp * 3.0h));
                    cloudRGBA = SAMPLE_TEXTURE2D_LOD(_CloudMap, sampler_CloudMap, cloudUV, cloudLod);

                    // High-altitude wispy cirrus from B channel (zero extra texture taps!)
                    if (_CirrusCoverage > 0.01)
                    {
                        half cirrusThresh = IN.cirrusLitThr.w;
                        half cirrusFade = smoothstep(-0.03h, 0.10h, up);
                        cirrusMask = smoothstep(cirrusThresh, cirrusThresh + 0.42h, cloudRGBA.b)
                            * smoothstep(0.0h, 0.16h, up) * 0.46h * cirrusFade;
                    }

                    // Cumulus & stratocumulus density from R (puffy cumulus), G (soft body), A (fine detail/overcast)
                    if (_CloudCoverage > 0.01)
                    {
                        half cov = (half)_CloudCoverage;
                        half detailAmt = saturate((half)_CloudDetail);

                        half baseShape = max(cloudRGBA.r, cloudRGBA.g * lerp(0.45h, 0.95h, cov));
                        half detailBlend = lerp(baseShape, baseShape * (0.72h + 0.48h * cloudRGBA.a), detailAmt * 0.65h);
                        half combined = saturate(detailBlend + cloudRGBA.a * IN.groundOvc.w);

                        half tCov = saturate((combined - IN.cloudSunCovMin.w) * IN.cloudAmbInvSpn.w);
                        half smoothCov = tCov * tCov * (3.0h - 2.0h * tCov);
                        half horizFade = smoothstep(-0.025h, 0.09h, up);
                        cumulusDensity = saturate(smoothCov * (half)_CloudDensity * horizFade);
                    }
                }

                // =========================================================================
                // 4. NIGHT STARS, MILKY WAY & CRATERED MOON (Branch-skipped in daytime!)
                // =========================================================================
                UNITY_BRANCH
                if (nightWeight > 0.01h && up > -0.02h)
                {
                    half horizonFade = smoothstep(0.015h, 0.20h, up);
                    half moonSuppress = smoothstep(0.996h, 0.960h, moonCos);

                    // Milky Way galactic band using B channel of Cloud PNG (zero exp!)
                    if (_MilkyWayIntensity > 0.01 && up > 0.01h && cumulusDensity < 0.90h)
                    {
                        half galDist = abs(dot(dir, half3(0.42h, 0.56h, -0.71h)));
                        half g = saturate(1.0h - galDist * 2.8h);
                        half galBand = g * g * g;
                        half milkyMask = galBand * smoothstep(0.08h, 0.55h, cloudRGBA.b + 0.18h) * horizonFade;
                        skyCol += half3(0.32h, 0.44h, 0.74h) * (milkyMask * 0.18h * (half)_MilkyWayIntensity * nightWeight);
                    }

                    // Crisp twinkling 3D starfield (1 fast layer on Quest mobile, 2 layers on PC)
                    if (_StarDensity > 0.01 && up > 0.01h && cumulusDensity < 0.88h)
                    {
                        #if defined(SHADER_API_MOBILE)
                            half3 stars = StarLayer(dirF, 132.0, 0.946, 1.02h) * 1.35h;
                        #else
                            half3 stars = StarLayer(dirF, 105.0, 0.968, 1.05h) * 1.35h
                                        + StarLayer(dirF, 205.0, 0.946, 0.92h) * 0.85h;
                        #endif
                        skyCol += stars * (horizonFade * moonSuppress * (half)_StarDensity * nightWeight);
                    }

                    // Soft lunar atmospheric halo + crisp cratered Moon disc
                    if (moonVis > 0.005h)
                    {
                        half mc = saturate(moonCos);
                        half mc2 = mc * mc;
                        half mc4 = mc2 * mc2;
                        half mc12 = mc4 * mc4 * mc4;
                        half mc36 = mc12 * mc12 * mc12;
                        half mc72 = mc36 * mc36;
                        half lunarHalo = (mc12 * 0.18h + mc72 * 0.52h) * moonVis;
                        skyCol += half3(0.36h, 0.54h, 0.88h) * (lunarHalo * saturate(up * 4.0h + 0.3h));

                        UNITY_BRANCH
                        if (moonCosF > 0.975)
                        {
                            float moonAngle = sqrt(max(0.0, 2.0 - 2.0 * moonCosF));
                            float aaMoon = max(fwidth(moonAngle), 0.0016);
                            half moonMask = (half)(1.0 - smoothstep(_MoonSize - aaMoon * 1.4, _MoonSize + aaMoon * 1.4, moonAngle));
                            if (moonMask > 0.001h)
                            {
                                float3 mRight = normalize(cross(float3(0.0, 1.0, 0.0), moonDirF));
                                float3 mUp    = normalize(cross(moonDirF, mRight));
                                float3 dMoon  = dirF - moonDirF;
                                float2 mUV    = float2(dot(dMoon, mRight), dot(dMoon, mUp)) / max(_MoonSize, 0.001);
                                float  sphereZ = sqrt(saturate(1.0 - dot(mUV, mUV)));
                                float3 moonNormal = normalize(float3(mUV.x, mUV.y, sphereZ));

                                float2 texUV = saturate(mUV * 0.455 + 0.5);
                                half3 moonTexCol = SAMPLE_TEXTURE2D(_MoonTex, sampler_MoonTex, texUV).rgb;

                                float phaseAngle = (1.0 - _MoonPhase) * 2.2;
                                float3 sunOnMoon = normalize(float3(sin(phaseAngle), 0.14, cos(phaseAngle)));
                                half phaseLit = (half)smoothstep(-0.08, 0.30, dot(moonNormal, sunOnMoon));
                                half limbFade = (half)sqrt(sphereZ);

                                half3 moonCol = moonTexCol * half3(0.92h, 0.95h, 1.02h) * (limbFade * (half)_MoonIntensity * phaseLit);
                                half moonBlend = moonMask * smoothstep(-0.015h, 0.04h, up) * moonVis * lerp(0.28h, 0.80h, phaseLit * limbFade);
                                skyCol = lerp(skyCol, skyCol * 0.35h + moonCol, moonBlend);
                            }
                        }
                    }
                }

                // =========================================================================
                // 5. COMPOSITE PNG CIRRUS & SINGLE-TAP ANALYTICAL VOLUMETRIC CUMULUS
                // =========================================================================
                if (cirrusMask > 0.002h)
                {
                    skyCol = lerp(skyCol, IN.cirrusLitThr.xyz, cirrusMask);
                }

                if (cumulusDensity > 0.003h)
                {
                    half activeCos = useSun ? sunCos : moonCos;

                    half crownMask = saturate(cloudRGBA.r * 0.85h + cloudRGBA.a * 0.30h - cloudRGBA.g * 0.38h + 0.25h);
                    half shadowOpt = (cloudRGBA.g * 1.15h + cloudRGBA.r * 0.30h) * (half)_CloudDensity;

                    half beer = max(rcp(1.0h + shadowOpt * 2.2h), rcp(1.0h + shadowOpt * 0.55h) * 0.55h);
                    half powder = 1.0h - rcp(1.0h + cumulusDensity * 3.8h);
                    half phase = SchlickPhase(activeCos, 0.68h) * 1.45h + 0.34h;
                    half directLit = saturate(beer * lerp(0.45h, 1.0h, powder) * phase * lerp(0.62h, 1.28h, crownMask));

                    half3 cloudCol = IN.cloudAmbInvSpn.xyz * lerp(0.50h, 1.08h, crownMask) + IN.cloudSunCovMin.xyz * directLit;

                    // Distance aerial perspective mist toward the horizon
                    half aerialFade = saturate((1.0h - smoothstep(0.01h, 0.32h, up)) * 0.58h);
                    cloudCol = lerp(cloudCol, horizonCol, aerialFade);

                    half cloudAlpha = saturate(cumulusDensity * 1.28h);
                    skyCol = lerp(skyCol, cloudCol, cloudAlpha);
                }

                // =========================================================================
                // 6. SHADED LOWER-HEMISPHERE BLEND (NO HARD LINE OR STEP)
                // =========================================================================
                if (up < 0.0h)
                {
                    half3 lowerCol = ShadeLowerHemisphere(up, horizonCol, groundDeep, sunScatterTint, sunCos, sunVis);
                    half blendT = saturate(-up / 0.22h);
                    half smoothBlend = blendT * blendT * (3.0h - 2.0h * blendT);
                    skyCol = lerp(skyCol, lowerCol, smoothBlend);
                }

                return half4(skyCol * (half)_Exposure, 1.0h);
            }
            ENDHLSL
        }
    }
}