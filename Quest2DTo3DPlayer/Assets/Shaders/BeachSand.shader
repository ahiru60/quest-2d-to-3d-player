Shader "Quest2DTo3D/BeachSand"
{
    Properties
    {
        _DryAlbedo ("Dry Sand Albedo", 2D) = "white" {}
        _DryNormal ("Dry Sand Normal", 2D) = "bump" {}
        _DryAO ("Dry Sand AO", 2D) = "white" {}
        _DryRough ("Dry Sand Roughness", 2D) = "white" {}
        _WetAlbedo ("Wet Sand Albedo", 2D) = "white" {}
        _WetNormal ("Wet Sand Normal", 2D) = "bump" {}
        _WetAO ("Wet Sand AO", 2D) = "white" {}
        _WetRough ("Wet Sand Roughness", 2D) = "gray" {}
        _DryTint ("Dry Sand Tint", Color) = (0.98, 0.89, 0.77, 1)
        _WetTint ("Wet Sand Tint", Color) = (0.44, 0.39, 0.34, 1)
        _HorizonFogColor ("Horizon Atmospheric Blend", Color) = (0.56, 0.64, 0.72, 1)
        _ShoreBaseZ ("Shoreline Base Z", Float) = 7.73
        _CoveCurvature ("Cove Bay Curvature", Float) = 0.004
        _TileScale ("Primary UV Scale", Float) = 0.38
        _NormalStrength ("Sand Normal Strength", Range(0.1, 2.0)) = 0.92
        _WetGloss ("Wet Shoreline Sky Reflection", Range(0.0, 2.0)) = 0.78
        _AtmosphereDensity ("Atmosphere Haze Density", Range(0.0, 1.0)) = 0.18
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
            Name "BeachSandPass"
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

            TEXTURE2D(_DryAlbedo);   SAMPLER(sampler_DryAlbedo);
            TEXTURE2D(_DryNormal);   SAMPLER(sampler_DryNormal);
            TEXTURE2D(_DryAO);       SAMPLER(sampler_DryAO);
            TEXTURE2D(_DryRough);    SAMPLER(sampler_DryRough);
            TEXTURE2D(_WetAlbedo);   SAMPLER(sampler_WetAlbedo);
            TEXTURE2D(_WetNormal);   SAMPLER(sampler_WetNormal);
            TEXTURE2D(_WetAO);       SAMPLER(sampler_WetAO);
            TEXTURE2D(_WetRough);    SAMPLER(sampler_WetRough);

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
                return OUT;
            }

            // Ultra-fast algebraic Qualitative Oren-Nayar (zero acos/sin/tan transcendentals!)
            inline half FastOrenNayarDiffuse(half3 N, half3 L, half3 V, half roughness)
            {
                half ndl = saturate(dot(N, L));
                half ndv = saturate(dot(N, V));
                half s2 = roughness * roughness;
                half A = 1.0h - 0.5h * (s2 / (s2 + 0.33h));
                half B = 0.45h * (s2 / (s2 + 0.09h));
                half s = dot(L, V) - ndl * ndv;
                half t = s > 0.0h ? rcp(max(max(ndl, ndv), 0.05h)) : 1.0h;
                return ndl * saturate(A + B * max(0.0h, s * t));
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 posWS = IN.worldPos;
                float3 geomN = normalize(IN.worldNormal);
                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - posWS);
                float camDist = length(_WorldSpaceCameraPos.xyz - posWS);

                // Compute shoreline wet mask FIRST so dry beach skips 5 unnecessary wet texture/cubemap fetches!
                float shoreZ = _ShoreBaseZ + min(10.0, (posWS.x * posWS.x) * _CoveCurvature);
                float waveWashOffset = 0.55 * sin(_Time.y * 1.15 + posWS.x * 0.22);
                float distToWater = shoreZ - posWS.z;
                // Tight, physically natural wet shoreline transition so dry beach stays 100% dry & matte,
                // while the damp tidal zone & thin seawater mirror film cleanly reflect sky, clouds & sun!
                half wetMask = (half)(1.0 - smoothstep(-0.35, 2.85 + waveWashOffset * 0.50, distToWater));
                half mirrorFilm = (half)(1.0 - smoothstep(-0.20, 1.65 + waveWashOffset * 0.65, distToWater));

                // Anti-tiling dual-scale world-space UVs
                float2 uvPrimary = posWS.xz * _TileScale;
                float2 uvMacro = float2(posWS.x * 0.068 + posWS.z * 0.042, -posWS.x * 0.042 + posWS.z * 0.068);

                half3 dryA = SAMPLE_TEXTURE2D(_DryAlbedo, sampler_DryAlbedo, uvPrimary).rgb;
                half3 dryMacro = SAMPLE_TEXTURE2D(_DryAlbedo, sampler_DryAlbedo, uvMacro).rgb;
                half3 dryCol = lerp(dryA, dryA * (dryMacro * 1.45h + 0.28h), 0.52h) * (half3)_DryTint.rgb;
                half dryAO = SAMPLE_TEXTURE2D(_DryAO, sampler_DryAO, uvPrimary).r;

                half3 nDry1 = UnpackNormal(SAMPLE_TEXTURE2D(_DryNormal, sampler_DryNormal, uvPrimary));
                half2 dryXY = nDry1.xy * 0.78h;
                UNITY_BRANCH
                if (camDist < 28.0)
                {
                    half detailFade = (half)(1.0 - smoothstep(8.0, 28.0, camDist));
                    half3 nDry3 = UnpackNormal(SAMPLE_TEXTURE2D(_DryNormal, sampler_DryNormal, uvPrimary * 2.65));
                    dryXY += nDry3.xy * (0.24h * detailFade);
                }
                half3 nDry = normalize(half3(dryXY * (half)_NormalStrength, 1.0h));

                half3 albedo = dryCol;
                half texAO = dryAO;
                half3 tsNormal = nDry;
                half wetSmoothness = 0.0h;

                // Branch-skip all wet sand texture fetches on the 85% dry beach!
                UNITY_BRANCH
                if (wetMask > 0.01h)
                {
                    float2 uvWet = uvPrimary * 1.15;
                    half3 wetCol = SAMPLE_TEXTURE2D(_WetAlbedo, sampler_WetAlbedo, uvWet).rgb * (half3)_WetTint.rgb;
                    half wetAO = SAMPLE_TEXTURE2D(_WetAO, sampler_WetAO, uvWet).r;
                    half wetRough = saturate(SAMPLE_TEXTURE2D(_WetRough, sampler_WetRough, uvWet).r);
                    half3 nWet = UnpackNormal(SAMPLE_TEXTURE2D(_WetNormal, sampler_WetNormal, uvWet));
                    nWet = normalize(half3(nWet.xy * (half)(_NormalStrength * 0.52), 1.0h));

                    albedo = lerp(dryCol, wetCol, wetMask);
                    texAO = lerp(dryAO, wetAO, wetMask);
                    tsNormal = normalize(lerp(nDry, nWet, wetMask));
                    wetSmoothness = saturate(1.0h - wetRough * 0.72h);
                }

                // World tangent basis on sand terrain
                float3 tWS = normalize(cross(geomN, float3(0, 0, 1)));
                float3 bWS = normalize(cross(geomN, tWS));
                half3 normalWS = (half3)normalize(tWS * tsNormal.x + bWS * tsNormal.y + geomN * tsNormal.z);

                // Compute normal derivatives outside any branch for artifact-free Geometric Specular AA
                float3 nDdx = ddx((float3)normalWS);
                float3 nDdy = ddy((float3)normalWS);
                float sandNormVar = saturate(max(dot(nDdx, nDdx), dot(nDdy, nDdy)) * 10.0);

                // URP Main Directional Light WITH real-time soft shadow reception
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight(shadowCoord);
                half shadowAtten = (half)lerp(0.10, 1.0, mainLight.shadowAttenuation);

                half3 lDir = (half3)mainLight.direction;
                half3 vDir = (half3)viewDir;

                half dryDiff = FastOrenNayarDiffuse(normalWS, lDir, vDir, 0.90h);
                half wetDiff = saturate(dot(normalWS, lDir));
                half ndl = lerp(dryDiff, wetDiff, wetMask);
                half3 diffuse = albedo * ((half3)mainLight.color * ndl * shadowAtten);

                half3 specular = half3(0.0h, 0.0h, 0.0h);
                half3 skyRefl = half3(0.0h, 0.0h, 0.0h);
                half wetReflWeight = 0.0h;

                // Specular & crisp sky/sun reflection STRICTLY on wet tidal shoreline!
                UNITY_BRANCH
                if (wetMask > 0.01h)
                {
                    // Thin seawater sheet over wet sand flattens micro-ripples into a realistic glossy mirror film
                    half3 wetFilmNormal = normalize(lerp(normalWS, (half3)geomN, mirrorFilm * 0.68h));

                    // Geometric Specular Anti-Aliasing on wet shoreline prevents grazing-angle sparkle aliasing
                    float wetAA = saturate(sandNormVar * (1.0 - (float)mirrorFilm * 0.5) + smoothstep(18.0, 90.0, camDist) * 0.45);

                    float3 halfVec = normalize((float3)lDir + (float3)vDir);
                    float ndh = saturate(dot((float3)wetFilmNormal, halfVec));
                    float wetSpecPower = lerp(lerp(42.0, 180.0, (float)(wetSmoothness * mirrorFilm)), 18.0, wetAA);
                    float wetSpecTight = pow(ndh, wetSpecPower) * lerp(0.45 + 1.15 * (float)mirrorFilm, 0.30, wetAA);
                    float wetSpecBroad = pow(ndh, 24.0) * 0.28;
                    half wetSpec = (half)((wetSpecTight + wetSpecBroad) * (float)(wetMask * wetMask * max(wetSmoothness, 0.45h))) * (half)mainLight.shadowAttenuation;
                    specular = (half3)mainLight.color * wetSpec;

                    float3 reflDir = reflect(-viewDir, (float3)wetFilmNormal);
                    reflDir.y = max(0.015, reflDir.y);
                    float reflMip = lerp(2.4, 0.15, mirrorFilm * max(wetSmoothness, 0.55h));
                    half4 envSample = SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflDir, reflMip);
                    skyRefl = (half3)DecodeHDREnvironment(envSample, unity_SpecCube0_HDR);

                    // Physical water-film Schlick Fresnel (grazing angles reflect bright sky, clouds & sunset!)
                    half ndvWet = saturate(dot(wetFilmNormal, vDir));
                    half fresnel = 0.045h + 0.955h * pow(1.0h - ndvWet, 3.8h);
                    wetReflWeight = saturate(wetMask * (0.14h + 0.86h * fresnel) * (0.42h + 0.58h * mirrorFilm) * max(wetSmoothness, 0.55h) * (half)_WetGloss);
                }

                // Real-time Surface Cache GI (SCGI) with SH fallback
                half ao = lerp(0.80h, 1.0h, saturate(IN.color.g)) * lerp(0.62h, 1.0h, texAO);
                #if defined(_SCREEN_SPACE_IRRADIANCE)
                    half3 scgi = (half3)SampleScreenSpaceGI(IN.positionHCS.xy);
                    half3 skyBounce = scgi * 0.78h;
                #else
                    half3 shUp = (half3)SampleSH(float3(0, 1, 0));
                    half dayLift = saturate(dot(shUp, half3(0.3h, 0.6h, 0.1h)) * 2.2h);
                    half3 skyBounce = (half3)SampleSH((float3)normalWS) * 1.38h + half3(0.055h, 0.060h, 0.070h) * dayLift;
                #endif
                half3 ambient = albedo * skyBounce * ao;

                half3 addLights = half3(0.0h, 0.0h, 0.0h);
                uint pixelLightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < pixelLightCount; ++li)
                {
                    Light light = GetAdditionalLight(li, posWS);
                    half aNdl = saturate(dot(normalWS, (half3)light.direction));
                    half aSpec = 0.0h;
                    if (wetMask > 0.01h)
                    {
                        half3 aHalf = normalize((half3)light.direction + vDir);
                        aSpec = pow(saturate(dot(normalWS, aHalf)), 64.0h) * 0.45h * (wetMask * wetMask);
                    }
                    addLights += (albedo * aNdl + aSpec) * (half3)light.color * (half)light.distanceAttenuation;
                }

                half3 col = ambient + diffuse + specular + addLights;
                if (wetReflWeight > 0.002h)
                    col = lerp(col, skyRefl * half3(0.98h, 0.98h, 1.00h), saturate(wetReflWeight * 0.85h));

                half hazeF = (half)(smoothstep(75.0, 210.0, camDist) * _AtmosphereDensity);
                col = lerp(col, (half3)_HorizonFogColor.rgb * 0.86h, hazeF);
                col = (half3)MixFog((float3)col, IN.fogFactor);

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
    }
}
