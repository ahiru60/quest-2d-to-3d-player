Shader "Quest2DTo3D/BeachMountainPBR"
{
    Properties
    {
        _RockAlbedo ("Seamless Cliff Rock Albedo", 2D) = "gray" {}
        _RockNormal ("Seamless Cliff Rock Normal", 2D) = "bump" {}
        _RockRough ("Seamless Cliff Rock Roughness", 2D) = "white" {}
        _RockAO ("Seamless Cliff Rock AO", 2D) = "white" {}

        _LichenAlbedo ("Weathered Lichen Rock Albedo", 2D) = "gray" {}
        _LichenNormal ("Weathered Lichen Rock Normal", 2D) = "bump" {}

        _MossAlbedo ("Moss & Grass Albedo", 2D) = "green" {}
        _MossNormal ("Moss & Grass Normal", 2D) = "bump" {}
        _MossRough ("Moss & Grass Roughness", 2D) = "white" {}
        _MossAO ("Moss & Grass AO", 2D) = "white" {}

        _RockTint ("Rock Color Tint", Color) = (1.05, 1.00, 0.94, 1)
        _LichenTint ("Lichen Cliff Tint", Color) = (0.86, 0.85, 0.78, 1)
        _MossTint ("Moss / Cliff Grass Tint", Color) = (0.58, 0.74, 0.44, 1)
        _DeepMossTint ("Crevice Deep Moss Tint", Color) = (0.30, 0.46, 0.25, 1)

        _RockScale ("Triplanar Rock Scale", Float) = 0.055
        _DetailScale ("Rock Macro Breakup Scale", Float) = 0.021
        _MossScale ("Triplanar Moss Scale", Float) = 0.095
        _RockNormalStrength ("Rock Normal Strength", Range(0.1, 2.5)) = 1.20
        _MossNormalStrength ("Moss Normal Strength", Range(0.1, 2.5)) = 1.05

        _MossCoverage ("Moss & Grass Coverage", Range(0.0, 1.5)) = 1.02
        _MossSlopeMin ("Moss Min Upward Slope", Range(0.0, 0.95)) = 0.28
        _MossSlopeSharpness ("Moss Edge Sharpness", Range(0.02, 0.6)) = 0.20
        _MossMinHeight ("Moss Start Height Y", Float) = 0.8

        _HorizonFogColor ("Horizon Atmospheric Tint", Color) = (0.56, 0.65, 0.74, 1)
        _AtmosphereDensity ("Atmosphere Perspective Density", Range(0.0, 1.0)) = 0.12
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
            Name "BeachMountainPBRPass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_RockAlbedo);   SAMPLER(sampler_RockAlbedo);
            TEXTURE2D(_RockNormal);   SAMPLER(sampler_RockNormal);
            TEXTURE2D(_RockRough);    SAMPLER(sampler_RockRough);
            TEXTURE2D(_RockAO);       SAMPLER(sampler_RockAO);

            TEXTURE2D(_LichenAlbedo); SAMPLER(sampler_LichenAlbedo);
            TEXTURE2D(_LichenNormal); SAMPLER(sampler_LichenNormal);

            TEXTURE2D(_MossAlbedo);   SAMPLER(sampler_MossAlbedo);
            TEXTURE2D(_MossNormal);   SAMPLER(sampler_MossNormal);
            TEXTURE2D(_MossRough);    SAMPLER(sampler_MossRough);
            TEXTURE2D(_MossAO);       SAMPLER(sampler_MossAO);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                nointerpolation half dayLift : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _RockTint;
                float4 _LichenTint;
                float4 _MossTint;
                float4 _DeepMossTint;
                float4 _HorizonFogColor;
                float _RockScale;
                float _DetailScale;
                float _MossScale;
                float _RockNormalStrength;
                float _MossNormalStrength;
                float _MossCoverage;
                float _MossSlopeMin;
                float _MossSlopeSharpness;
                float _MossMinHeight;
                float _AtmosphereDensity;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldNormal = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionHCS = TransformWorldToHClip(OUT.worldPos);
                OUT.fogFactor = ComputeFogFactor(OUT.positionHCS.z);
                half3 shUp = (half3)SampleSH(float3(0.0, 1.0, 0.0));
                OUT.dayLift = saturate(dot(shUp, half3(0.3h, 0.6h, 0.1h)) * 2.2h);
                return OUT;
            }

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            inline float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            inline float FastFbm2(float2 p)
            {
                return ValueNoise(p) * 0.65 + ValueNoise(p * 2.17 + 7.1) * 0.35;
            }

            // Ultra-fast 2-axis Biplanar coordinate picker (cuts 30 triplanar fetches down to ~7!)
            inline void ComputeBiplanarUVs(float3 posWS, float3 geomN, float scale, out float2 uvA, out float2 uvB, out float blendB)
            {
                float3 an = abs(geomN);
                // Side projection picks dominant horizontal axis (X or Z), blended cleanly with top (Y)
                float2 sideUV = an.x > an.z ? posWS.zy : posWS.xy;
                float2 topUV = posWS.xz;
                uvA = sideUV * scale;
                uvB = topUV * scale;
                blendB = smoothstep(0.35, 0.78, an.y);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 geomN = normalize(IN.worldNormal);
                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - posWS);
                float camDist = length(_WorldSpaceCameraPos.xyz - posWS);

                // Fast geological strata & organic weathering noise
                float macroNoise = FastFbm2(posWS.xz * 0.018 + posWS.y * 0.025);
                float strata = sin(posWS.y * 0.38 + macroNoise * 6.2) * 0.5 + 0.5;

                // 1. Fast Cliff Rock (1 dominant-axis tap on Quest mobile, biplanar + lichen on PC)
                float2 rockUvSide, rockUvTop;
                float topWeight;
                ComputeBiplanarUVs(posWS, geomN, _RockScale, rockUvSide, rockUvTop, topWeight);

                #if defined(SHADER_API_MOBILE)
                    float2 domRockUvMobile = topWeight > 0.5 ? rockUvTop : rockUvSide;
                    half3 rockAlbedo = SAMPLE_TEXTURE2D(_RockAlbedo, sampler_RockAlbedo, domRockUvMobile).rgb * (half3)_RockTint.rgb;
                #else
                    half3 rockSide = SAMPLE_TEXTURE2D(_RockAlbedo, sampler_RockAlbedo, rockUvSide).rgb;
                    half3 rockTop = SAMPLE_TEXTURE2D(_RockAlbedo, sampler_RockAlbedo, rockUvTop).rgb;
                    half3 baseStone = lerp(rockSide, rockTop, (half)topWeight) * (half3)_RockTint.rgb;

                    // Subtle macro breakup + weathered lichen patches
                    float2 rotLichenUv = float2(rockUvSide.x * 0.55 - rockUvSide.y * 0.41, rockUvSide.x * 0.41 + rockUvSide.y * 0.55) + 0.37;
                    half3 lichenCol = SAMPLE_TEXTURE2D(_LichenAlbedo, sampler_LichenAlbedo, rotLichenUv).rgb * (half3)_LichenTint.rgb;
                    half lichenMask = (half)(smoothstep(0.36, 0.74, macroNoise) * smoothstep(-0.5, 4.0, posWS.y));
                    half3 rockAlbedo = lerp(baseStone, lichenCol, lichenMask * 0.55h);
                #endif

                // Geological sandstone/basalt color strata
                half3 warmBand = half3(1.10h, 1.02h, 0.92h);
                half3 coolBand = half3(0.78h, 0.82h, 0.87h);
                rockAlbedo *= lerp(coolBand, warmBand, (half)strata);

                // Distance-scaled rock normal (skip extra normal blend far away to eliminate shimmer & save bandwidth)
                #if defined(SHADER_API_MOBILE)
                    const float rockNormMaxDist = 95.0;
                    const float mossNormMaxDist = 75.0;
                #else
                    const float rockNormMaxDist = 175.0;
                    const float mossNormMaxDist = 130.0;
                #endif

                half3 rockN = (half3)geomN;
                UNITY_BRANCH
                if (camDist < rockNormMaxDist)
                {
                    float2 domRockUv = topWeight > 0.5 ? rockUvTop : rockUvSide;
                    half3 rn = UnpackNormal(SAMPLE_TEXTURE2D(_RockNormal, sampler_RockNormal, domRockUv));
                    rn.xy *= (half)(_RockNormalStrength * (1.0 - smoothstep(rockNormMaxDist * 0.55, rockNormMaxDist, camDist) * 0.55));
                    rockN = normalize((half3)geomN + half3(rn.x, rn.y * 0.35h, rn.y));
                }

                half rockLum = dot(rockAlbedo, half3(0.3h, 0.6h, 0.1h));
                half rockRough = clamp(0.88h - rockLum * 0.22h, 0.68h, 0.95h);
                half rockAO = clamp(0.62h + rockLum * 0.50h, 0.58h, 1.0h);

                // 2. Organic Coastal Moss & Mountain Grass Mask (evaluate BEFORE fetching moss textures!)
                float slopeUp = saturate(dot((float3)rockN, float3(0, 1, 0)) * 0.55 + geomN.y * 0.45);
                float heightMask = smoothstep(_MossMinHeight - 1.5, _MossMinHeight + 4.0, posWS.y);
                float rawMoss = slopeUp + (macroNoise - 0.46) * 0.48;
                half mossMask = (half)(smoothstep(_MossSlopeMin, _MossSlopeMin + _MossSlopeSharpness, rawMoss * _MossCoverage) * heightMask);

                half3 albedo = rockAlbedo;
                half3 normalWS = rockN;
                half roughness = rockRough;
                half ao = rockAO;

                // Branch-skip moss texture fetches on steep bare rock cliffs!
                UNITY_BRANCH
                if (mossMask > 0.02h)
                {
                    float2 mossUv = posWS.xz * _MossScale;
                    half3 mossTex = SAMPLE_TEXTURE2D(_MossAlbedo, sampler_MossAlbedo, mossUv).rgb;
                    half3 mossAlbedo = mossTex * lerp((half3)_DeepMossTint.rgb, (half3)_MossTint.rgb, (half)macroNoise);
                    albedo = lerp(rockAlbedo, mossAlbedo, mossMask);

                    #if !defined(SHADER_API_MOBILE)
                    if (camDist < mossNormMaxDist)
                    {
                        half3 mn = UnpackNormal(SAMPLE_TEXTURE2D(_MossNormal, sampler_MossNormal, mossUv));
                        mn.xy *= (half)_MossNormalStrength;
                        half3 mossN = normalize((half3)geomN + half3(mn.x, 0.0h, mn.y));
                        normalWS = normalize(lerp(rockN, mossN, mossMask));
                    }
                    #endif

                    roughness = lerp(rockRough, 0.90h, mossMask);
                    ao = lerp(rockAO, 0.86h, mossMask);
                }

                // Subtle damp base darkening near sand/waves
                albedo *= (half)lerp(0.75, 1.0, smoothstep(-1.0, 2.2, posWS.y));

                // 3. Fast URP PBR Lighting (Blinn/GGX Specular + Surface Cache GI + Soft Shadows)
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight(shadowCoord);
                half shadowAtten = (half)lerp(0.12, 1.0, mainLight.shadowAttenuation);

                half3 nWS = normalWS;
                half3 lDir = (half3)mainLight.direction;
                half3 vDir = (half3)viewDir;
                half wrapNdl = saturate((dot(nWS, lDir) + 0.22h) / 1.22h);
                half3 halfVec = normalize(lDir + vDir);
                half ndh = saturate(dot(nWS, halfVec));
                half ndv = saturate(dot(nWS, vDir));

                // Geometric Specular Anti-Aliasing (screen-space normal variance) on both Quest mobile and PC
                float3 nDdx = ddx((float3)nWS);
                float3 nDdy = ddy((float3)nWS);
                half rockNormVar = (half)saturate(max(dot(nDdx, nDdx), dot(nDdy, nDdy)) * 8.0 + smoothstep(45.0, 160.0, camDist) * 0.45);
                half aaSpecDamp = lerp(1.0h, 0.35h, rockNormVar);
                #if defined(SHADER_API_MOBILE)
                    half h2 = ndh * ndh;
                    half h4 = h2 * h2;
                    half h8 = h4 * h4;
                    half specLobe = lerp(h8, h4, rockNormVar);
                    half specScalar = specLobe * (1.0h - roughness) * lerp(0.32h, 0.10h, mossMask) * aaSpecDamp;
                #else
                    half specPower = lerp(24.0h, 8.0h, roughness);
                    half aaSpecPower = lerp(specPower, 6.0h, rockNormVar);
                    half specScalar = pow(ndh, aaSpecPower) * (1.0h - roughness) * lerp(0.45h, 0.14h, mossMask) * aaSpecDamp;
                #endif
                half3 specular = (half3)mainLight.color * (specScalar * (half)mainLight.shadowAttenuation);
                half3 diffuse = albedo * ((half3)mainLight.color * wrapNdl * shadowAtten);

                #if defined(_SCREEN_SPACE_IRRADIANCE)
                    half3 scgi = (half3)SampleScreenSpaceGI(IN.positionHCS.xy);
                    half3 ambient = albedo * (scgi * 0.88h) * ao;
                #else
                    half3 hemiFill = lerp(half3(0.085h, 0.092h, 0.105h), half3(0.20h, 0.24h, 0.30h), nWS.y * 0.5h + 0.5h) * IN.dayLift;
                    half3 ambient = albedo * ((half3)SampleSH((float3)nWS) * 1.55h + hemiFill) * ao;
                #endif

                half3 col = ambient + diffuse + specular;

                #if defined(_ADDITIONAL_LIGHTS) && !defined(SHADER_API_MOBILE)
                    uint lightCount = GetAdditionalLightsCount();
                    for (uint li = 0u; li < lightCount; ++li)
                    {
                        Light l = GetAdditionalLight(li, posWS);
                        half aNdl = saturate(dot(nWS, (half3)l.direction));
                        col += albedo * (half3)l.color * (aNdl * (half)l.distanceAttenuation);
                    }
                #endif

                // Crisp aerial perspective + URP fog
                half hazeF = (half)(smoothstep(95.0, 320.0, camDist) * _AtmosphereDensity);
                col = lerp(col, (half3)_HorizonFogColor.rgb * 0.86h, hazeF);
                col = (half3)MixFog((float3)col, IN.fogFactor);

                return half4(col, 1.0h);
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
}
