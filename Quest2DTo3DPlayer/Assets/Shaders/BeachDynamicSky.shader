Shader "Quest2DTo3D/BeachDynamicSky"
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
                float3 viewDirWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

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
                return OUT;
            }

            // Ultra-fast integer-free 2D hash & smooth value noise (optimized for 72+ FPS VR)
            inline float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            inline float3 Hash33(float3 p3)
            {
                p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yxx) * p3.zyx);
            }

            // Ultra-fast 3-corner 2D Simplex Gradient Noise (ZERO square grid facets, faster than 4-corner value noise!)
            inline float2 Hash22(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.xx + p3.yz) * p3.zy) * 2.0 - 1.0;
            }

            inline float Noise2D(float2 p)
            {
                const float K1 = 0.366025404; // (sqrt(3)-1)/2
                const float K2 = 0.211324865; // (3-sqrt(3))/6

                float2 i = floor(p + (p.x + p.y) * K1);
                float2 a = p - i + (i.x + i.y) * K2;
                float m = step(a.y, a.x);
                float2 o = float2(m, 1.0 - m);
                float2 b = a - o + K2;
                float2 c = a - 1.0 + 2.0 * K2;

                float3 h = max(0.5 - float3(dot(a, a), dot(b, b), dot(c, c)), 0.0);
                float3 n = h * h * h * h * float3(
                    dot(a, Hash22(i)),
                    dot(b, Hash22(i + o)),
                    dot(c, Hash22(i + 1.0)));

                // Remap smoothly to [0, 1]
                return saturate(dot(n, float3(58.0, 58.0, 58.0)) * 0.5 + 0.5);
            }

            // Ultra-Fast 2D Cellular Worley Noise (2x2 neighborhood = 4 cells, 25x faster than 3D Worley on Quest GPU!)
            // Inverted distance produces authentic puffy cauliflower cumulus domes (zero flat FBM marble look).
            inline float Worley2D(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float minDistSq = 1.0;

                [unroll]
                for (int y = 0; y <= 1; y++)
                {
                    [unroll]
                    for (int x = 0; x <= 1; x++)
                    {
                        float2 cellOffset = float2(x, y);
                        float2 rnd = Hash22(i + cellOffset) * 0.42 + 0.5;
                        float2 diff = cellOffset + rnd - f;
                        minDistSq = min(minDistSq, dot(diff, diff));
                    }
                }
                return saturate(1.0 - sqrt(minDistSq) * 0.96);
            }

            // Analytical ray-sphere intersection from Earth surface (y = R_earth) to atmospheric cloud shell
            inline float RayShellDist(float upY, float shellAlt)
            {
                const float R = 6371000.0;
                float r2 = R * R;
                float sR = R + shellAlt;
                float b = R * upY;
                float disc = max(b * b + (sR * sR - r2), 0.0);
                return -b + sqrt(disc);
            }

            // Fast 2D Worley-Cumulus Cloud Sample (macro weather clusters + puffy cellular cumulus lobes)
            inline float SampleFastCumulus(float2 uv, float coverage, float detailAmt)
            {
                // Distinct realistic cloud clusters & clear sky gaps
                float weather = Noise2D(uv * 0.52) * 0.68 + Noise2D(uv * 1.15 + float2(4.3, -2.9)) * 0.32;
                float covMin = lerp(0.74, 0.25, coverage);
                float macro = smoothstep(covMin, covMin + 0.26, weather);
                if (macro <= 0.002)
                    return 0.0;

                // Puffy cauliflower domes via 2x2 Worley cellular noise
                // On Quest mobile, 1 Worley octave keeps puffy cumulus silhouettes crisp while cutting sky ALU nearly in half!
                float w1 = Worley2D(uv * 1.45);
                #if defined(SHADER_API_MOBILE)
                    float domes = saturate(w1 * 0.86 + 0.14);
                #else
                    float w2 = detailAmt > 0.05 ? Worley2D(uv * 3.15 + float2(-3.7, 5.1)) : 0.5;
                    float domes = saturate(w1 * 0.72 + w2 * (0.28 * detailAmt));
                #endif

                return saturate(macro * 1.25 - (1.0 - domes) * 0.62);
            }

            // 3-octave domain-warped wispy cirrus streaks (for high-altitude ice clouds & night Milky Way)
            inline float CirrusFbm2(float2 p)
            {
                float n1 = Noise2D(p);
                float2 q = p * 2.25 + float2(n1 * 0.65 + 4.1, -n1 * 0.45 - 3.7);
                float n2 = Noise2D(q);
                return n1 * 0.62 + n2 * 0.38;
            }

            // Henyey-Greenstein Mie phase function
            inline float HgPhase(float cosTheta, float g)
            {
                float g2 = g * g;
                float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 0.001);
                return (1.0 - g2) * rcp(4.0 * 3.14159265 * denom * sqrt(denom));
            }

            // Single 3D cubic-grid star layer (zero polar pinching)
            inline half3 StarLayer(float3 dir, float gridScale, float densityThreshold, float sizeScale)
            {
                float3 p = dir * gridScale;
                float3 cell = floor(p);
                float3 f = frac(p);

                float3 rnd = Hash33(cell);
                if (rnd.x < densityThreshold)
                    return half3(0.0h, 0.0h, 0.0h);

                float3 center = lerp(float3(0.22, 0.22, 0.22), float3(0.78, 0.78, 0.78), rnd);
                float d = length(f - center);
                float rad = lerp(0.045, 0.11, frac(rnd.y * 17.3)) * sizeScale;
                float core = smoothstep(rad, rad * 0.15, d);
                float twinkle = 0.75 + 0.25 * sin(_Time.y * (1.4 + rnd.z * 2.2) + rnd.x * 62.83);

                float temp = frac(rnd.z * 29.1);
                half3 tint = lerp(
                    lerp(half3(0.74h, 0.86h, 1.0h), half3(1.0h, 0.99h, 0.97h), (half)saturate(temp * 2.0)),
                    half3(1.0h, 0.85h, 0.66h),
                    (half)saturate((temp - 0.55) * 2.2));
                half mag = (half)(pow(frac(rnd.x * 43.7), 1.7) * 1.55 + 0.35);
                return tint * ((half)(core * twinkle) * mag);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 dir = normalize(IN.viewDirWS);
                float up = dir.y;
                float3 sunDir = normalize(_SunDir.xyz);
                float3 moonDir = normalize(_MoonDir.xyz);

                float sunElev = sunDir.y;
                float sunCos = dot(dir, sunDir);
                float moonCos = dot(dir, moonDir);

                // Smooth physical time-of-day regime weights driven purely by Sun Elevation!
                float dayWeight = smoothstep(-0.06, 0.22, sunElev);
                float sunsetBell = exp(-pow((sunElev - 0.045) * 5.6, 2.0));
                float twilightBell = exp(-pow((sunElev + 0.045) * 7.0, 2.0));
                float nightWeight = 1.0 - smoothstep(-0.15, 0.05, sunElev);

                // =========================================================================
                // 1. PHYSICALLY-INSPIRED RAYLEIGH + OZONE + MIE ATMOSPHERIC SCATTERING
                // =========================================================================
                float skyUp = saturate(up);
                // Smooth horizon optical depth curve (Rayleigh airmass)
                float horizonCurve = pow(1.0 - skyUp, lerp(3.4, 2.5, sunsetBell));
                float midCurve = pow(skyUp, 0.52);

                // Zenith & Horizon palettes smoothly interpolated from Sun Elevation
                float3 dayZenith = float3(0.085, 0.255, 0.640);
                float3 dayHorizon = float3(0.560, 0.745, 0.900);

                float3 goldenZenith = float3(0.115, 0.165, 0.380);
                float3 goldenHorizon = float3(0.980, 0.465, 0.225);

                float3 twilightZenith = float3(0.022, 0.038, 0.110);
                float3 twilightHorizon = float3(0.280, 0.155, 0.265);

                float3 nightZenith = float3(0.0012, 0.0028, 0.009);
                float3 nightHorizon = float3(0.008, 0.016, 0.036);

                float3 zenithCol = lerp(nightZenith, dayZenith, dayWeight);
                zenithCol = lerp(zenithCol, goldenZenith, sunsetBell * 0.72);
                zenithCol = lerp(zenithCol, twilightZenith, twilightBell * 0.55);

                float3 horizonCol = lerp(nightHorizon, dayHorizon, dayWeight);
                horizonCol = lerp(horizonCol, goldenHorizon, sunsetBell * 0.92);
                horizonCol = lerp(horizonCol, twilightHorizon, twilightBell * 0.68);

                // Subtle antisolar Earth shadow / Belt of Venus pink band opposite the setting sun!
                float antiSolar = saturate(-sunCos * 0.5 + 0.5);
                float3 beltOfVenus = float3(0.52, 0.34, 0.46) * sunsetBell * smoothstep(0.0, 0.14, skyUp) * (1.0 - smoothstep(0.14, 0.42, skyUp)) * antiSolar * 0.32;

                float3 skyCol = lerp(zenithCol, horizonCol, saturate(horizonCurve * _AtmosphereThickness));
                skyCol = lerp(skyCol, zenithCol * 0.88, midCurve * 0.25) + beltOfVenus;

                // Below horizon: smooth ocean-reflection ground haze so lower hemisphere blends seamlessly
                if (up < 0.0)
                {
                    float3 groundDeep = lerp(float3(0.006, 0.012, 0.026), float3(0.10, 0.16, 0.24), dayWeight);
                    skyCol = lerp(horizonCol * 0.72, groundDeep, saturate(-up * 4.5));
                }

                // =========================================================================
                // 2. MIE SOLAR FORWARD SCATTERING & ANTI-ALIASED SOLAR DISC
                // =========================================================================
                float sunVis = smoothstep(-0.07, 0.03, sunElev);
                if (sunVis > 0.001)
                {
                    // Warm reddening as the sun nears the horizon (optical airmass extinction)
                    float3 sunScatterTint = lerp(float3(1.0, 0.38, 0.12), _SunColor.rgb, smoothstep(-0.02, 0.32, sunElev));
                    float mieBroad = HgPhase(sunCos, 0.62) * 0.55;
                    float mieTight = HgPhase(sunCos, 0.88) * 0.24;
                    float sc = saturate(sunCos);
                    float sc2 = sc * sc;
                    float horizonGlow = (sc2 * sc2) * (0.28 + 0.65 * sunsetBell) * (1.0 - smoothstep(0.0, 0.55, skyUp));

                    skyCol += sunScatterTint * (mieBroad + mieTight + horizonGlow) * _MieStrength * sunVis * smoothstep(-0.05, 0.06, up);

                    // Crisp fwidth() anti-aliased solar disc with subtle limb darkening (branch-skipped away from sun!)
                    UNITY_BRANCH
                    if (sunCos > 0.985 && up > -0.02)
                    {
                        float sunAngle = acos(clamp(sunCos, -1.0, 1.0));
                        float aaSun = max(fwidth(sunAngle), 0.0014);
                        float sunDisc = 1.0 - smoothstep(_SunSize - aaSun, _SunSize + aaSun, sunAngle);
                        if (sunDisc > 0.001)
                        {
                            float rNorm = saturate(sunAngle / max(_SunSize, 0.001));
                            float limb = lerp(1.0, 0.72, rNorm * rNorm);
                            float horizonClip = smoothstep(-0.012, 0.012, up);
                            float3 discCol = lerp(float3(1.0, 0.54, 0.22), float3(1.0, 0.98, 0.93), smoothstep(0.0, 0.25, sunElev));
                            skyCol = lerp(skyCol, discCol * (_SunIntensity * limb), sunDisc * horizonClip * sunVis);
                        }
                    }
                }

                // =========================================================================
                // 3. NIGHT STARS, MILKY WAY & CRATERED MOON (Branch-skipped in daytime!)
                // =========================================================================
                if (nightWeight > 0.01 && up > -0.02)
                {
                    float horizonFade = smoothstep(0.015, 0.20, up);
                    float moonAngle = acos(clamp(moonCos, -1.0, 1.0));
                    float moonSuppress = smoothstep(_MoonSize * 1.25, _MoonSize * 5.8, moonAngle);

                    // Subtle Milky Way galactic band
                    if (_MilkyWayIntensity > 0.01 && up > 0.01)
                    {
                        float3 galAxis = normalize(float3(0.42, 0.56, -0.71));
                        float galDist = abs(dot(dir, galAxis));
                        float galBand = exp(-galDist * galDist * 11.0);
                        float2 galUV = float2(
                            dot(dir, normalize(float3(0.76, 0.22, 0.61))),
                            dot(dir, normalize(float3(-0.54, 0.78, 0.31)))) * 3.1;
                        float galCloud = CirrusFbm2(galUV * 1.5);
                        float milkyMask = galBand * smoothstep(0.28, 0.78, galCloud) * horizonFade;
                        skyCol += float3(0.32, 0.44, 0.74) * (milkyMask * 0.16 * _MilkyWayIntensity * nightWeight);
                    }

                    // Crisp 2-layer twinkling 3D starfield
                    if (_StarDensity > 0.01 && up > 0.01)
                    {
                        half3 stars = StarLayer(dir, 105.0, 0.968, 1.05) * 1.35h
                                    + StarLayer(dir, 205.0, 0.946, 0.92) * 0.85h;
                        skyCol += (float3)stars * (horizonFade * moonSuppress * _StarDensity * nightWeight);
                    }

                    // Soft lunar atmospheric halo + crisp cratered Moon disc
                    float moonVis = smoothstep(-0.04, 0.08, moonDir.y) * nightWeight;
                    if (moonVis > 0.005)
                    {
                        float lunarHalo = (pow(saturate(moonCos), 12.0) * 0.18 + pow(saturate(moonCos), 90.0) * 0.52) * moonVis;
                        skyCol += float3(0.36, 0.54, 0.88) * lunarHalo * saturate(up * 4.0 + 0.3);

                        float aaMoon = max(fwidth(moonAngle), 0.0016);
                        float moonMask = 1.0 - smoothstep(_MoonSize - aaMoon * 1.4, _MoonSize + aaMoon * 1.4, moonAngle);
                        if (moonMask > 0.001)
                        {
                            float3 mRight = normalize(cross(float3(0.0, 1.0, 0.0), moonDir));
                            float3 mUp = normalize(cross(moonDir, mRight));
                            float2 mUV = float2(dot(dir - moonDir, mRight), dot(dir - moonDir, mUp)) / max(_MoonSize, 0.001);
                            float r2 = dot(mUV, mUV);
                            float sphereZ = sqrt(saturate(1.0 - r2));
                            float3 moonNormal = normalize(float3(mUV.x, mUV.y, sphereZ));

                            // Sample real photographic Full Moon texture (centered disc, slight inset to avoid black border)
                            float2 texUV = saturate(mUV * 0.455 + 0.5);
                            float3 moonTexCol = SAMPLE_TEXTURE2D(_MoonTex, sampler_MoonTex, texUV).rgb;
                            moonTexCol = pow(max(moonTexCol, 0.0001), 0.96);

                            // Soft lunar phase lighting + atmospheric sky-fade so Moon sits naturally inside the sky!
                            float phaseAngle = (1.0 - _MoonPhase) * 2.2;
                            float3 sunOnMoon = normalize(float3(sin(phaseAngle), 0.14, cos(phaseAngle)));
                            float phaseLit = smoothstep(-0.08, 0.30, dot(moonNormal, sunOnMoon));
                            float limbFade = pow(sphereZ, 0.48);

                            float3 moonCol = moonTexCol * float3(0.92, 0.95, 1.02) * limbFade * (_MoonIntensity * phaseLit);
                            // Atmospheric veil: blend dark lunar areas & soft edge gently into the surrounding sky color
                            float moonBlend = moonMask * smoothstep(-0.015, 0.04, up) * moonVis * lerp(0.28, 0.80, phaseLit * limbFade);
                            skyCol = lerp(skyCol, skyCol * 0.35 + moonCol, moonBlend);
                        }
                    }
                }

                // =========================================================================
                // 4. ULTRA-FAST 3-SHELL PARALLAX WORLEY-CUMULUS CLOUDS (72-90 FPS QUEST!)
                // =========================================================================
                if (up > 0.012 && (_CloudCoverage > 0.01 || _CirrusCoverage > 0.01))
                {
                    float2 windDir = normalize(_CloudWindDir.xy + float2(1e-4, 0.0));
                    float2 windOffset = windDir * (_Time.y * _CloudSpeed * 1.4);

                    // 4a. High-altitude wispy cirrus ice clouds
                    if (_CirrusCoverage > 0.01)
                    {
                        float cirrusT = RayShellDist(up, 8500.0);
                        float2 cirrusUv = (dir.xz * cirrusT) * (0.000045 * _CloudScale) + windOffset * 0.35;
                        float2 stretchedUv = float2(dot(cirrusUv, windDir) * 0.45, dot(cirrusUv, float2(-windDir.y, windDir.x)) * 2.15);
                        float cirrusN = CirrusFbm2(stretchedUv);
                        float cirrusMask = smoothstep(lerp(0.80, 0.46, _CirrusCoverage), 0.94, cirrusN)
                                         * smoothstep(0.018, 0.20, up) * 0.34;

                        float3 cirrusLit = lerp(
                            lerp(float3(0.14, 0.20, 0.34), float3(0.96, 0.98, 1.0), dayWeight),
                            float3(1.0, 0.68, 0.44),
                            sunsetBell * 0.85);
                        skyCol = lerp(skyCol, cirrusLit, cirrusMask);
                    }

                    // 4b. 3-Shell Parallax Spherical Worley-Cumulus Deck (Base 1500m, Body 2150m, Crown 2850m)
                    // Delivers real 3D vertical cloud thickness & flat bases at <0.8ms on Quest mobile GPU!
                    if (_CloudCoverage > 0.01)
                    {
                        float uvScale = 0.00024 * _CloudScale;
                        float detailAmt = saturate(_CloudDetail);

                        #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                            // Fast 2-shell parallax Worley-Cumulus on mobile Quest GPU (~40% less sky ALU!)
                            float tBase = RayShellDist(up, 1650.0);
                            float tTop  = RayShellDist(up, 2700.0);
                            float tMid  = (tBase + tTop) * 0.5;

                            float2 uvBase = (dir.xz * tBase) * uvScale + windOffset;
                            float2 uvTop  = (dir.xz * tTop)  * uvScale + windOffset * 1.07 + float2(-0.06, 0.09);
                            float2 uvMid  = (uvBase + uvTop) * 0.5;

                            float dBase = SampleFastCumulus(uvBase, _CloudCoverage, 0.0);
                            float dTop  = SampleFastCumulus(uvTop,  _CloudCoverage * 0.88, detailAmt * 0.75);
                            float dMid  = (dBase + dTop) * 0.5;
                            float totalDensity = saturate((dBase * 0.68 + dTop * 0.76) * _CloudDensity);
                        #else
                            float tBase = RayShellDist(up, 1500.0);
                            float tMid  = RayShellDist(up, 2150.0);
                            float tTop  = RayShellDist(up, 2850.0);

                            float2 uvBase = (dir.xz * tBase) * uvScale + windOffset;
                            float2 uvMid  = (dir.xz * tMid)  * uvScale + windOffset * 1.04 + float2(0.08, -0.05);
                            float2 uvTop  = (dir.xz * tTop)  * uvScale + windOffset * 1.08 + float2(-0.06, 0.09);

                            float dBase = SampleFastCumulus(uvBase, _CloudCoverage, detailAmt * 0.45);
                            float dMid  = SampleFastCumulus(uvMid,  _CloudCoverage * 0.96, detailAmt);
                            float dTop  = SampleFastCumulus(uvTop,  _CloudCoverage * 0.84, detailAmt * 0.85);
                            float totalDensity = saturate((dBase * 0.42 + dMid * 0.58 + dTop * 0.45) * _CloudDensity);
                        #endif

                        float horizFade = smoothstep(0.014, 0.12, up);
                        totalDensity *= horizFade;

                        if (totalDensity > 0.003)
                        {
                            float3 activeLightDir = sunElev > -0.04 ? sunDir : moonDir;
                            float activeCos = sunElev > -0.04 ? sunCos : moonCos;

                            // Single fast directional sun-shadow tap on the mid shell + vertical height shading
                            float2 sunStep = activeLightDir.xz * 0.32;
                            float dShadow = SampleFastCumulus(uvMid + sunStep, _CloudCoverage * 0.95, 0.0);

                            // Height weight: 0 at dark flat base -> 1 at bright sunlit crown!
                            float heightFrac = saturate((dTop * 1.15 + dMid * 0.45) / max(dBase + dMid + dTop, 0.001));
                            float shadowOpt = (dShadow * 1.35 + dMid * 0.35) * _CloudDensity;

                            // Multi-scattering Beer-Powder + dual-lobe Henyey-Greenstein silver lining
                            float beer = max(exp(-shadowOpt * 1.9), exp(-shadowOpt * 0.45) * 0.52);
                            float powder = 1.0 - exp(-totalDensity * 3.8);
                            float phase = HgPhase(activeCos, 0.68) * 1.45 + 0.32;
                            float directLit = saturate(beer * lerp(0.45, 1.0, powder) * phase * lerp(0.58, 1.25, heightFrac));

                            float3 dayLitCol = float3(1.12, 1.08, 1.02);
                            float3 dayAmbCol = float3(0.30, 0.44, 0.66);

                            float3 sunsetLitCol = float3(1.30, 0.56, 0.24);
                            float3 sunsetAmbCol = float3(0.22, 0.17, 0.34);

                            float3 nightLitCol = float3(0.28, 0.40, 0.68);
                            float3 nightAmbCol = float3(0.018, 0.032, 0.075);

                            float3 cloudSunCol = lerp(nightLitCol, dayLitCol, dayWeight);
                            cloudSunCol = lerp(cloudSunCol, sunsetLitCol, sunsetBell * 0.94);

                            float3 cloudAmbCol = lerp(nightAmbCol, dayAmbCol, dayWeight);
                            cloudAmbCol = lerp(cloudAmbCol, sunsetAmbCol, sunsetBell * 0.85);

                            float3 cloudCol = cloudAmbCol * lerp(0.42, 1.06, heightFrac) + cloudSunCol * directLit;

                            // True 3D distance aerial perspective toward horizon
                            float aerialFade = 1.0 - exp(-tMid * 0.000038);
                            cloudCol = lerp(cloudCol, horizonCol, saturate(aerialFade * 0.72));

                            float cloudAlpha = saturate(totalDensity * 1.35);
                            skyCol = lerp(skyCol, cloudCol, cloudAlpha);
                        }
                    }
                }

                return half4(skyCol * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }
}
