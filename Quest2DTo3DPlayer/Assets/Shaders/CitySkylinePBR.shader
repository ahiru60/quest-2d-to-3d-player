Shader "Quest2DTo3D/CitySkylinePBR"
{
    Properties
    {
        _BaseMap ("Albedo Map", 2D) = "white" {}
        _BaseColor ("Base Tint", Color) = (1, 1, 1, 1)
        _WindowMaskMap ("Window / Specular Mask (White = Window)", 2D) = "black" {}
        _RoughnessMap ("Roughness Map (Dark = Glass)", 2D) = "gray" {}

        [Toggle] _IsGround ("Is Aerial City Ground", Float) = 0

        [Header(Sun and Architectural Shadows)]
        _ShadowTint ("Shadow Face Tint", Color) = (0.30, 0.40, 0.58, 1)
        _SunsetTint ("Golden Hour Grazing Tint", Color) = (1.0, 0.60, 0.34, 1)
        _CanyonShadowStrength ("Urban Canyon Low-Sun Shadow", Range(0, 1)) = 0.62
        _GroundHeightY ("City Base World Y", Float) = -1120.0
        _SkylineHeightRange ("Skyline Height Range", Float) = 650.0
        _WindowReflectivity ("Glass Window Specular & Reflection", Range(0, 2)) = 1.10

        [Header(Night City Lights)]
        _WindowThreshold ("Window Mask Threshold", Range(0.05, 0.9)) = 0.36
        _WindowLitRatio ("Lit Window Fraction (Evening)", Range(0.05, 0.7)) = 0.24
        _WindowWorldScale ("Window World Scale (X=Bay, Y=Floor)", Vector) = (0.14, 0.085, 0, 0)
        _NightEmissionIntensity ("Night Window Emission Intensity", Range(0, 3)) = 1.15
        _WarmLightColor ("Warm Champagne / Tungsten", Color) = (1.00, 0.80, 0.56, 1)
        _NeutralLightColor ("Soft Ivory Interior", Color) = (1.00, 0.92, 0.80, 1)
        _CoolLightColor ("Cool Office White", Color) = (0.76, 0.87, 1.00, 1)
        _StreetGlowIntensity ("Night Street / Base Glow", Range(0, 2)) = 0.42

        [Header(Atmospheric Depth)]
        _AtmosphereDensity ("Aerial Perspective Density", Range(0, 0.001)) = 0.00018
        _MaxDayHaze ("Max Day Haze", Range(0, 0.9)) = 0.52
        _MaxNightHaze ("Max Night Haze", Range(0, 0.9)) = 0.42

        [HideInInspector] _XRMotionVectorsPass("_XRMotionVectorsPass", Float) = 1.0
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
            Name "CitySkylineForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
            TEXTURE2D(_WindowMaskMap);  SAMPLER(sampler_WindowMaskMap);
            TEXTURE2D(_RoughnessMap);   SAMPLER(sampler_RoughnessMap);

            // Global dynamic lighting parameters pushed by CinemaLoungeSceneBindings
            float4 _CitySunDir;          // xyz = normalized sun dir, w = 1 when driven by script
            float4 _CityMoonDir;         // xyz = normalized moon dir
            float4 _CitySunColor;        // rgb = active directional key color
            float4 _CityHorizonColor;    // rgb = horizon / aerial haze color
            float4 _CityTimeWeights;     // x = dayWeight, y = sunsetBell, z = nightWeight, w = midnightWeight
            float _CitySunIntensity;     // active key light intensity

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 worldPos    : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float4 _ShadowTint;
                float4 _SunsetTint;
                float4 _WindowWorldScale;
                float4 _WarmLightColor;
                float4 _NeutralLightColor;
                float4 _CoolLightColor;
                float _IsGround;
                float _CanyonShadowStrength;
                float _GroundHeightY;
                float _SkylineHeightRange;
                float _WindowReflectivity;
                float _WindowThreshold;
                float _WindowLitRatio;
                float _NightEmissionIntensity;
                float _StreetGlowIntensity;
                float _AtmosphereDensity;
                float _MaxDayHaze;
                float _MaxNightHaze;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldNormal = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionHCS = TransformWorldToHClip(OUT.worldPos);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.53);
                return frac(p.x * p.y);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 N = normalize(IN.worldNormal);
                float3 toCam = _WorldSpaceCameraPos.xyz - posWS;
                float camDist = length(toCam);
                float3 V = toCam / max(camDist, 0.0001);

                // Resolve sun/time uniforms (fall back cleanly to URP Main Light in Edit Mode)
                Light mainLight = GetMainLight();
                bool hasGlobal = _CitySunDir.w > 0.5;

                float3 sunDir = hasGlobal ? normalize(_CitySunDir.xyz) : normalize(mainLight.direction);
                float3 moonDir = hasGlobal ? normalize(_CityMoonDir.xyz) : normalize(float3(-0.35, 0.45, 0.82));
                float dayWeight = hasGlobal ? _CityTimeWeights.x : saturate(smoothstep(-0.06, 0.24, sunDir.y));
                float sunsetBell = hasGlobal ? _CityTimeWeights.y : exp(-pow((sunDir.y - 0.055) * 5.6, 2.0));
                float nightWeight = hasGlobal ? _CityTimeWeights.z : (1.0 - saturate(smoothstep(-0.15, 0.04, sunDir.y)));
                float midnightWeight = hasGlobal ? _CityTimeWeights.w : 0.0;

                bool useMoon = sunDir.y < -0.045;
                float3 activeLightDir = useMoon ? moonDir : sunDir;
                half3 activeLightCol = hasGlobal ? (half3)_CitySunColor.rgb : (half3)mainLight.color;
                half activeLightInt = hasGlobal ? (half)_CitySunIntensity : 1.35h;

                half3 horizonCol = hasGlobal
                    ? (half3)_CityHorizonColor.rgb
                    : lerp(half3(0.025h, 0.036h, 0.072h), half3(0.62h, 0.72h, 0.84h), (half)dayWeight);

                // Sample base albedo
                half3 albedo = (half3)SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb * (half3)_BaseColor.rgb;

                // Height factor within the skyline (0 near streets, 1 at tall skyscraper crowns)
                float heightFrac = saturate((posWS.y - _GroundHeightY) / max(_SkylineHeightRange, 1.0));

                // Urban canyon shadow: when the sun is low, neighboring towers cast long shadows over lower floors & streets
                float lowSunFactor = 1.0 - smoothstep(0.06, 0.55, max(sunDir.y, 0.0));
                float canyonAO = lerp(1.0 - _CanyonShadowStrength * lerp(0.38, 1.0, lowSunFactor), 1.0, smoothstep(0.0, 0.62, heightFrac));

                // Directional sun/moon lighting with crisp architectural shadow-side contrast
                float NdotL = dot(N, activeLightDir);
                float sunLit = saturate(NdotL);
                float diffuseTerm = smoothstep(-0.08, 0.85, NdotL);
                float shadowSideMask = 1.0 - diffuseTerm;

                // Hemisphere sky ambient (dark cool charcoal-indigo silhouettes at night)
                half3 skyAmbDay = lerp((half3)_ShadowTint.rgb * 0.65h, horizonCol * 0.92h, (half)saturate(N.y * 0.5 + 0.5));
                half3 skyAmbSunset = lerp(half3(0.18h, 0.14h, 0.24h), half3(0.72h, 0.42h, 0.34h), (half)saturate(N.y * 0.5 + 0.5));
                half3 skyAmbNight = lerp(half3(0.015h, 0.022h, 0.045h), half3(0.042h, 0.058h, 0.105h), (half)saturate(N.y * 0.5 + 0.5));
                skyAmbNight = lerp(skyAmbNight, skyAmbNight * 0.55h, (half)midnightWeight);

                half3 ambientCol = lerp(skyAmbNight, skyAmbDay, (half)dayWeight);
                ambientCol = lerp(ambientCol, skyAmbSunset, (half)(sunsetBell * 0.72));

                // Direct key contribution
                half3 directCol = activeLightCol * activeLightInt * (half)(diffuseTerm * canyonAO);
                half3 sunsetGrazing = (half3)_SunsetTint.rgb * (half)(sunLit * sunsetBell * 0.52 * lerp(0.4, 1.0, heightFrac));

                half3 litColor;
                half3 emission = half3(0.0h, 0.0h, 0.0h);
                float lightPunchMask = 0.0;

                if (_IsGround < 0.5)
                {
                    // ---------------- SKYSCRAPER BUILDINGS ----------------
                    half windowMaskRaw = SAMPLE_TEXTURE2D(_WindowMaskMap, sampler_WindowMaskMap, IN.uv).r;
                    half roughnessRaw = SAMPLE_TEXTURE2D(_RoughnessMap, sampler_RoughnessMap, IN.uv).r;

                    // Exclude rooftops (upward-facing normals) from glowing windows
                    float wallMask = 1.0 - smoothstep(0.42, 0.68, N.y);
                    float texWindowMask = smoothstep(_WindowThreshold, _WindowThreshold + 0.22, windowMaskRaw) * wallMask;

                    // Glass smoothness & Fresnel sky/sun reflection (reacts dynamically to sun angle!)
                    half smoothness = lerp(0.15h, 0.86h, (half)saturate(1.0 - roughnessRaw * 0.85));
                    smoothness = max(smoothness, (half)(texWindowMask * 0.82));

                    float3 H = normalize(activeLightDir + V);
                    float NdotH = saturate(dot(N, H));
                    float specPower = lerp(12.0, 96.0, smoothness);
                    float spec = pow(NdotH, specPower) * (0.16 + texWindowMask * 0.90) * _WindowReflectivity;
                    half3 specCol = activeLightCol * (half)(spec * activeLightInt * canyonAO * (useMoon ? 0.35 : 1.0));

                    float fresnel = pow(1.0 - saturate(dot(N, V)), 4.0);
                    half3 skyRefl = horizonCol * (half)(fresnel * texWindowMask * _WindowReflectivity * lerp(0.12, 0.68, dayWeight + sunsetBell * 0.42));

                    // Deepen building facade albedo at night so towers read as sleek dark silhouettes
                    half3 nightAlbedo = albedo * lerp(half3(0.28h, 0.32h, 0.42h), half3(1.0h, 1.0h, 1.0h), (half)dayWeight);
                    half3 ambTerm = ambientCol * (half)lerp(0.65, 1.0, canyonAO) * (half)lerp(1.0, 0.78, shadowSideMask * dayWeight);
                    litColor = nightAlbedo * (directCol + sunsetGrazing + ambTerm) + specCol + skyRefl;

                    // ---- Photorealistic World-Space Architectural Night Windows ----
                    float duskNightOn = 1.0 - smoothstep(-0.05, 0.26, sunDir.y);

                    // Project cleanly onto the vertical facade in world space so every skyscraper has
                    // fine, realistic floor heights & narrow window bays regardless of atlas UV scale!
                    float wallU = abs(N.x) > abs(N.z) ? posWS.z : posWS.x;
                    float wallV = posWS.y;

                    float2 winCoord = float2(wallU * _WindowWorldScale.x, wallV * _WindowWorldScale.y);
                    float2 winCell = floor(winCoord);
                    float2 winFrac = frac(winCoord);

                    // Crisp dark horizontal floor slabs & vertical window mullions
                    float slabMask = smoothstep(0.16, 0.28, winFrac.y) * (1.0 - smoothstep(0.74, 0.86, winFrac.y));
                    float mullionMask = smoothstep(0.10, 0.20, winFrac.x) * (1.0 - smoothstep(0.80, 0.90, winFrac.x));
                    float paneShape = slabMask * mullionMask;

                    // Subtle interior ceiling-light gradient inside each lit pane (brighter near top/center)
                    float interiorGrad = lerp(0.55, 1.05, winFrac.y) * lerp(0.78, 1.0, 1.0 - abs(winFrac.x - 0.5) * 1.4);

                    // Building-level, floor-level, and room-level occupancy hashes
                    float2 bldgId = floor(posWS.xz * 0.0085);
                    float bldgActivity = lerp(0.45, 1.35, Hash21(bldgId + 3.17));

                    // Occasional lit office floor strips (wide horizontal suites working late)
                    float floorSeed = Hash21(float2(winCell.y, bldgId.x * 13.7 + bldgId.y * 29.3));
                    float suiteGroup = floor(winCell.x * 0.22);
                    float suiteSeed = Hash21(float2(suiteGroup + winCell.y * 7.1, bldgId.x * 5.3 + bldgId.y * 11.9));
                    float officeStrip = step(0.86, floorSeed) * step(0.32, suiteSeed) * (1.0 - midnightWeight * 0.72);

                    // Sparse individual room lights
                    float roomSeed = Hash21(winCell + bldgId * 23.17);
                    float effectiveRatio = saturate(_WindowLitRatio * bldgActivity * lerp(1.0, 0.48, midnightWeight));
                    float singleRoom = step(1.0 - effectiveRatio, roomSeed);

                    float isLit = saturate(max(singleRoom, officeStrip));

                    // Soft natural room brightness variation (dim cozy lamps vs brighter offices)
                    float lumRand = Hash21(winCell * 1.37 + bldgId * 7.91 + 19.4);
                    float roomLum = lerp(0.28, 1.05, lumRand * lumRand);
                    // Office strips are slightly brighter and more uniform
                    roomLum = lerp(roomLum, lerp(0.70, 1.10, lumRand), officeStrip * 0.7);

                    // Refined desaturated architectural light color palette (champagne, ivory, cool office)
                    float colRand = Hash21(winCell * 2.13 + bldgId * 17.3 + 5.7);
                    half3 winCol = (half3)_WarmLightColor.rgb;
                    if (colRand > 0.55)
                        winCol = (half3)_NeutralLightColor.rgb;
                    if (colRand > 0.84)
                        winCol = (half3)_CoolLightColor.rgb;
                    // Office strips lean slightly cleaner/neutral-cool
                    winCol = lerp(winCol, lerp((half3)_NeutralLightColor.rgb, (half3)_CoolLightColor.rgb, 0.35h), (half)(officeStrip * 0.65));

                    // Very subtle warm urban glow near street level on lower stories
                    float streetBounce = (1.0 - smoothstep(0.0, 0.16, heightFrac)) * wallMask * duskNightOn * _StreetGlowIntensity * 0.18;
                    half3 streetBounceCol = (half3)_WarmLightColor.rgb * (half)streetBounce * nightAlbedo;

                    float finalWindowMask = texWindowMask * paneShape * isLit;
                    emission = winCol * (half)(finalWindowMask * interiorGrad * roomLum * duskNightOn * _NightEmissionIntensity) + streetBounceCol;
                    lightPunchMask = saturate(finalWindowMask * roomLum * duskNightOn);
                }
                else
                {
                    // ---------------- AERIAL CITY GROUND ----------------
                    // Deep dark nocturnal city floor at night (no bright washed-out daytime satellite map)
                    half3 groundAlbedo = albedo * (half)lerp(0.07, 0.90, dayWeight);
                    half3 ambTerm = ambientCol * (half)lerp(0.60, 1.0, canyonAO);
                    litColor = groundAlbedo * (directCol + sunsetGrazing * 0.55h + ambTerm);

                    // Subtle, realistic pinpoint streetlamp glints along dark road corridors (NO blocky squares!)
                    float duskNightOn = 1.0 - smoothstep(-0.05, 0.25, sunDir.y);
                    float luma = dot(albedo, half3(0.299h, 0.587h, 0.114h));
                    float roadMask = 1.0 - smoothstep(0.12, 0.34, luma);

                    // Fine circular streetlamp points in world space
                    float2 lampCoord = posWS.xz * 0.045;
                    float2 lampCell = floor(lampCoord);
                    float2 lampLocal = frac(lampCoord) - 0.5;
                    float2 jitter = float2(Hash21(lampCell + 1.3), Hash21(lampCell + 9.7)) - 0.5;
                    float distToLamp = length(lampLocal - jitter * 0.45);
                    float lampDot = exp(-distToLamp * distToLamp * 42.0);
                    float lampOn = step(0.58, Hash21(lampCell + 27.1));

                    float nightDim = lerp(1.0, 0.72, midnightWeight);
                    // Faint soft avenue glow + tiny pinpoint lamps
                    float avenueHaze = roadMask * 0.12;
                    float pinpointLamps = roadMask * lampDot * lampOn * 1.15;
                    float groundGlow = (avenueHaze + pinpointLamps) * duskNightOn * nightDim * _StreetGlowIntensity;

                    half3 lampCol = lerp((half3)_WarmLightColor.rgb, (half3)_NeutralLightColor.rgb, (half)step(0.82, Hash21(lampCell + 41.2)));
                    emission = lampCol * (half)groundGlow;
                    lightPunchMask = saturate(pinpointLamps * duskNightOn * 0.5);
                }

                half3 finalCol = litColor + emission;

                // Controlled atmospheric perspective (aerial haze)
                float hazeRaw = 1.0 - exp(-camDist * _AtmosphereDensity);
                float maxHaze = lerp(_MaxNightHaze, _MaxDayHaze, dayWeight);
                float hazeFactor = min(hazeRaw, maxHaze);
                hazeFactor *= lerp(1.0, 0.30, lightPunchMask);

                finalCol = lerp(finalCol, horizonCol, (half)hazeFactor);
                return half4(finalCol, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings ShadowVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(IN.normalOS);
                float4 posCS = TransformWorldToHClip(ApplyShadowBias(posWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    posCS.z = min(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    posCS.z = max(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                OUT.positionCS = posCS;
                return OUT;
            }
            half4 ShadowFrag(Varyings IN) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings DepthVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }
            half4 DepthFrag(Varyings IN) : SV_Target { return 0; }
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
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings DepthNormVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }
            half4 DepthNormFrag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                return half4(NormalizeNormalPerPixel(IN.normalWS), 0.0);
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

    FallBack "Universal Render Pipeline/Lit"
}
