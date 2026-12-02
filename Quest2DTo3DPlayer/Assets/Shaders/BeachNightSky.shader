Shader "Quest2DTo3D/BeachNightSky"
{
    Properties
    {
        _ZenithColor ("Zenith Sky Color", Color) = (0.006, 0.012, 0.036, 1)
        _MidSkyColor ("Mid Sky Color", Color) = (0.018, 0.036, 0.088, 1)
        _HorizonColor ("Horizon Glow Color", Color) = (0.045, 0.085, 0.175, 1)
        _GroundColor ("Below Horizon Color", Color) = (0.008, 0.014, 0.030, 1)

        [NoScaleOffset] _MoonTex ("Moon Surface Texture", 2D) = "white" {}
        _MoonDir ("Moon Direction (World)", Vector) = (0.36, 0.24, 0.90, 0)
        _MoonColor ("Moon Disc Color", Color) = (0.94, 0.97, 1.0, 1)
        _MoonHaloColor ("Moon Halo Glow Color", Color) = (0.36, 0.56, 0.88, 1)
        _MoonSize ("Moon Angular Radius", Range(0.015, 0.12)) = 0.044
        _MoonIntensity ("Moon HDR Brightness", Range(0.5, 6.0)) = 2.8
        _MoonPhase ("Moon Illumination Phase (0=New, 1=Full)", Range(0.25, 1.0)) = 0.96

        _StarDensity ("Star Density & Brightness", Range(0.0, 2.5)) = 1.15
        _StarTwinkleSpeed ("Star Twinkle Speed", Range(0.0, 5.0)) = 1.8
        _MilkyWayIntensity ("Milky Way Intensity", Range(0.0, 2.0)) = 0.65
        _MilkyWayColor ("Milky Way Tint", Color) = (0.36, 0.48, 0.78, 1)

        _CloudCoverage ("Night Cloud Coverage", Range(0.0, 1.0)) = 0.36
        _CloudSpeed ("Cloud Drift Speed", Range(0.0, 0.1)) = 0.008
        _Exposure ("Sky Exposure", Range(0.2, 3.0)) = 1.05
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
            Name "BeachNightSkyPass"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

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
                float4 _ZenithColor;
                float4 _MidSkyColor;
                float4 _HorizonColor;
                float4 _GroundColor;
                float4 _MoonDir;
                float4 _MoonColor;
                float4 _MoonHaloColor;
                float4 _MilkyWayColor;
                float _MoonSize;
                float _MoonIntensity;
                float _MoonPhase;
                float _StarDensity;
                float _StarTwinkleSpeed;
                float _MilkyWayIntensity;
                float _CloudCoverage;
                float _CloudSpeed;
                float _Exposure;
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

            // High-precision 3D hash for crisp, seam-free spherical starfields in VR
            inline float3 Hash33(float3 p3)
            {
                p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yxx) * p3.zyx);
            }

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            inline float Noise2D(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                // Quintic C2-continuous interpolation eliminates bilinear grid facets completely
                f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            inline float Fbm2D(float2 p)
            {
                float v = 0.0;
                float amp = 0.52;
                float2x2 rot = float2x2(0.80, -0.60, 0.60, 0.80);
                for (int i = 0; i < 4; i++)
                {
                    v += Noise2D(p) * amp;
                    p = mul(rot, p) * 2.08 + float2(13.7, 7.3);
                    amp *= 0.50;
                }
                return v;
            }

            // Single 3D cubic-grid star layer (zero polar pinching, smooth VR anti-aliasing)
            inline float3 StarLayer(float3 dir, float gridScale, float densityThreshold, float sizeScale, float twinkleAmp)
            {
                float3 p = dir * gridScale;
                float3 cell = floor(p);
                float3 f = frac(p);

                float3 rnd = Hash33(cell);
                if (rnd.x < densityThreshold)
                    return float3(0.0, 0.0, 0.0);

                // Keep star away from cell boundary so stars never clip
                float3 starCenter = lerp(float3(0.22, 0.22, 0.22), float3(0.78, 0.78, 0.78), rnd);
                float d = length(f - starCenter);

                // Anti-aliased star disc with soft optical pinpoint core
                float starRadius = lerp(0.045, 0.115, frac(rnd.y * 17.3)) * sizeScale;
                float core = smoothstep(starRadius, starRadius * 0.12, d);
                float halo = exp(-d * d / max(starRadius * starRadius * 1.4, 1e-5)) * 0.35;

                // Subtle organic twinkling
                float twinkle = 1.0 - twinkleAmp * 0.45 + twinkleAmp * 0.45 * sin(_Time.y * (_StarTwinkleSpeed * (0.7 + rnd.z * 1.4)) + rnd.x * 62.83);

                // Realistic blackbody stellar tint: blue-white, pure white, warm amber
                float temp = frac(rnd.z * 29.1);
                float3 starCol = lerp(
                    lerp(float3(0.72, 0.84, 1.0), float3(1.0, 0.99, 0.97), saturate(temp * 2.0)),
                    float3(1.0, 0.84, 0.64),
                    saturate((temp - 0.55) * 2.2)
                );

                float mag = pow(frac(rnd.x * 43.7), 1.8) * 1.65 + 0.35;
                return starCol * (core + halo) * mag * twinkle;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 dir = normalize(IN.viewDirWS);
                float up = dir.y;
                float3 moonDir = normalize(_MoonDir.xyz);

                // =====================================================================
                // 1. NIGHT ATMOSPHERIC SKY DOME GRADIENT
                // =====================================================================
                float skyH = saturate(up);
                float3 upperSky = lerp(_HorizonColor.rgb, _MidSkyColor.rgb, pow(skyH, 0.38));
                upperSky = lerp(upperSky, _ZenithColor.rgb, smoothstep(0.18, 0.82, skyH));
                float3 skyCol = up >= 0.0
                    ? upperSky
                    : lerp(_HorizonColor.rgb * 0.65, _GroundColor.rgb, saturate(-up * 4.5));

                // =====================================================================
                // 2. SUBTLE MILKY WAY GALACTIC BAND (Seam-free 3D projection for 360 VR)
                // =====================================================================
                float horizonFade = smoothstep(0.015, 0.22, up);
                float3 galAxis = normalize(float3(0.42, 0.56, -0.71));
                float galDist = abs(dot(dir, galAxis));
                float galBand = exp(-galDist * galDist * 11.5);

                float2 galUV = float2(
                    dot(dir, normalize(float3(0.76, 0.22, 0.61))),
                    dot(dir, normalize(float3(-0.54, 0.78, 0.31)))
                ) * 3.4;
                float galCloud = Fbm2D(galUV * 1.45);
                float dustRift = smoothstep(0.36, 0.74, Fbm2D(galUV * 2.9 + 4.1));
                float milkyMask = galBand * smoothstep(0.26, 0.78, galCloud) * (1.0 - dustRift * 0.52) * horizonFade;
                skyCol += _MilkyWayColor.rgb * (milkyMask * 0.17 * _MilkyWayIntensity);

                // =====================================================================
                // 3. MULTI-LAYER TWINKLING 3D STARFIELD
                // =====================================================================
                float moonCos = dot(dir, moonDir);
                float moonAngle = acos(clamp(moonCos, -1.0, 1.0));
                // Stars dim naturally inside the bright lunar halo
                float moonStarSuppress = smoothstep(_MoonSize * 1.25, _MoonSize * 6.5, moonAngle);

                float3 stars = float3(0.0, 0.0, 0.0);
                if (up > 0.005 && _StarDensity > 0.001)
                {
                    // Hero bright constellations + mid stars + dense galactic dust stars
                    stars += StarLayer(dir, 95.0,  0.968, 1.05, 0.55) * 1.45;
                    stars += StarLayer(dir, 175.0, 0.942, 0.95, 0.45) * 0.95;
                    stars += StarLayer(dir, 290.0, lerp(0.925, 0.84, milkyMask), 0.85, 0.30) * (0.55 + milkyMask * 0.85);
                    stars *= horizonFade * moonStarSuppress * _StarDensity;
                }
                skyCol += stars;

                // =====================================================================
                // 4. PHOTOREALISTIC MOON WITH LUNAR MARIA CRATERS & ATMOSPHERIC HALO
                // =====================================================================
                // Soft wide atmospheric lunar scatter + tight Mie aureole
                float haloGain = max(_MoonIntensity, 1.85) * 0.44;
                float broadHalo = pow(saturate(moonCos), 10.0) * 0.24;
                float tightCorona = pow(saturate(moonCos), 95.0) * 0.68;
                float innerAureole = exp(-pow(moonAngle / max(_MoonSize * 1.95, 0.01), 2.0)) * 0.62;
                skyCol += _MoonHaloColor.rgb * (broadHalo + tightCorona + innerAureole) * saturate(up * 5.0 + 0.35) * haloGain;

                // Crisp lunar disc with procedural lunar maria (seas & craters) + subtle limb darkening & phase
                float aaMoon = max(fwidth(moonAngle), 0.0012);
                float moonDiscMask = 1.0 - smoothstep(_MoonSize - aaMoon, _MoonSize + aaMoon, moonAngle);
                if (moonDiscMask > 0.001 && up > -0.02)
                {
                    float3 moonRight = normalize(cross(float3(0.0, 1.0, 0.0), moonDir));
                    float3 moonUp = normalize(cross(moonDir, moonRight));
                    float2 moonUV = float2(dot(dir - moonDir, moonRight), dot(dir - moonDir, moonUp)) / max(_MoonSize, 0.001);
                    float r2 = dot(moonUV, moonUV);
                    float sphereZ = sqrt(saturate(1.0 - r2));
                    float3 moonNormal = normalize(float3(moonUV.x, moonUV.y, sphereZ));

                    // Sample real photographic Full Moon texture (centered disc, slight inset to avoid black border)
                    float2 texUV = saturate(moonUV * 0.455 + 0.5);
                    float3 moonTexCol = SAMPLE_TEXTURE2D(_MoonTex, sampler_MoonTex, texUV).rgb;
                    moonTexCol = pow(max(moonTexCol, 0.0001), 0.92);

                    // Lunar phase illumination (1.0 = full moon, ~0.62 = waning gibbous for Late Night)
                    float phaseAngle = (1.0 - _MoonPhase) * 2.2;
                    float3 sunOnMoon = normalize(float3(sin(phaseAngle), 0.14, cos(phaseAngle)));
                    float phaseLit = smoothstep(-0.06, 0.26, dot(moonNormal, sunOnMoon));
                    // Keep limb darkening natural without creating a dark 1px border against the luminous halo
                    float limbDark = lerp(0.64, 1.0, pow(sphereZ, 0.34));

                    // Subtle cool earthshine on unlit lunar crescent side
                    float3 moonSurface = moonTexCol * _MoonColor.rgb * limbDark * lerp(0.055, _MoonIntensity, phaseLit);
                    skyCol = lerp(skyCol, moonSurface, moonDiscMask * smoothstep(-0.015, 0.02, up));
                }

                // =====================================================================
                // 5. DETAILED DOMAIN-WARPED MOONLIT COASTAL NIGHT CLOUDS
                // =====================================================================
                if (up > 0.03 && _CloudCoverage > 0.01)
                {
                    float2 baseUV = dir.xz / (up + 0.28) * 1.15 + float2(_Time.y * _CloudSpeed, -_Time.y * _CloudSpeed * 0.6);
                    float2 warp = float2(Fbm2D(baseUV * 1.15 + float2(3.1, 1.7)), Fbm2D(baseUV * 1.15 + float2(-4.2, 6.3))) - 0.5;
                    float2 cloudUV = baseUV + warp * 0.85;
                    float c1 = Fbm2D(cloudUV * 1.65);
                    float c2 = Fbm2D(cloudUV * 3.8 - float2(_Time.y * _CloudSpeed * 1.2, 2.3));
                    float fineWisp = Noise2D(cloudUV * 8.5 + float2(_Time.y * _CloudSpeed * 0.9, -4.1));
                    float billow = 1.0 - abs(c2 * 2.0 - 1.0);
                    float cloudNoise = c1 * 0.60 + billow * 0.28 + fineWisp * 0.12;

                    float threshold = lerp(0.76, 0.44, _CloudCoverage);
                    float rawMask = smoothstep(threshold, threshold + 0.32, cloudNoise);
                    float edgeZone = (1.0 - rawMask) * smoothstep(0.0, 0.45, rawMask);
                    float cloudMask = saturate(rawMask - edgeZone * (1.0 - fineWisp) * 0.30) * smoothstep(0.03, 0.24, up);
                    // Gently thin clouds directly over the Moon disc so lunar craters remain crisp
                    cloudMask *= lerp(0.28, 1.0, smoothstep(_MoonSize * 1.2, _MoonSize * 5.0, moonAngle));

                    // Silver moonlit rim on wispy clouds near the Moon, deep navy cloud bellies elsewhere
                    float moonSilver = pow(saturate(moonCos), 7.0) * 0.72 + pow(saturate(moonCos), 28.0) * 1.25;
                    float3 darkCloud = _MidSkyColor.rgb * 0.56;
                    float3 litCloud = _MoonHaloColor.rgb * (0.40 + moonSilver * 0.82) * (max(_MoonIntensity, 1.6) * 0.36);
                    float3 cloudCol = lerp(darkCloud, litCloud, saturate(0.22 + moonSilver * 0.72 + billow * 0.18) * (1.0 - cloudMask * 0.38));

                    skyCol = lerp(skyCol, cloudCol, cloudMask * 0.62);
                }

                return half4(skyCol * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }
}
