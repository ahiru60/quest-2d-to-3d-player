Shader "Quest2DTo3D/BeachFoliageWind"
{
    Properties
    {
        _BaseMap ("Albedo (RGB) Alpha (A)", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _BaseColor ("Color Tint", Color) = (1, 1, 1, 1)
        _VariationTint ("Organic World Color Variation", Color) = (0.86, 0.94, 0.76, 1)
        _SSSColor ("Backlit Leaf Translucency", Color) = (0.65, 0.76, 0.28, 1)
        _SSSStrength ("Translucency Strength", Range(0, 2)) = 0.62
        _SpecStrength ("Waxy Leaf Specular", Range(0, 1)) = 0.14
        _WindSpeed ("Wind Speed", Float) = 1.65
        _WindStrength ("Wind Sway Strength", Float) = 0.16
        _FlutterStrength ("Leaflet Flutter", Float) = 0.035
        _AlphaClip ("Enable Alpha Clip", Float) = 0.0
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.40
        _HorizonFogColor ("Horizon Fog Tint", Color) = (0.56, 0.65, 0.74, 1)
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
        }

        Pass
        {
            Name "BeachFoliagePass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            AlphaToMask [_AlphaClip]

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

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap);
            SAMPLER(sampler_BumpMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                half3 worldNormal : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half4 color : TEXCOORD3;
                float fogFactor : TEXCOORD4;
                half varWave : TEXCOORD5;
                nointerpolation half dayLift : TEXCOORD6;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _VariationTint;
                float4 _SSSColor;
                float4 _HorizonFogColor;
                float _SSSStrength;
                float _SpecStrength;
                float _WindSpeed;
                float _WindStrength;
                float _FlutterStrength;
                float _AlphaClip;
                float _Cutoff;
                float _AtmosphereDensity;
            CBUFFER_END

            inline float3 ApplyWind(float3 posWS, float3 posOS, float4 vColor)
            {
                float windWeight = (vColor.r < 0.99 && vColor.r > 0.001) ? vColor.r : saturate(posOS.y * 1.15);
                float t = _Time.y * _WindSpeed;
                float phase = posWS.x * 0.25 + posWS.z * 0.22;
                float primaryGust = sin(t + phase) * 0.65 + sin(t * 0.47 - phase * 0.6) * 0.35;
                float flutter = sin(t * 2.8 + posWS.x * 1.9 + posWS.y * 1.5) * _FlutterStrength;

                posWS.x += (primaryGust * _WindStrength + flutter) * windWeight;
                posWS.z += (cos(t * 0.82 + phase) * _WindStrength * 0.65) * windWeight;
                posWS.y -= abs(primaryGust) * _WindStrength * 0.20 * windWeight;
                return posWS;
            }

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                // Foliage wind animation disabled for maximum 72-90 FPS VR performance
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);

                OUT.worldPos = posWS;
                OUT.worldNormal = (half3)TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = IN.uv;
                OUT.color = (half4)IN.color;
                OUT.positionHCS = TransformWorldToHClip(posWS);
                OUT.fogFactor = ComputeFogFactor(OUT.positionHCS.z);
                OUT.varWave = (half)(sin(posWS.x * 0.55 + posWS.z * 0.47) * cos(posWS.z * 0.39 - posWS.y * 0.31) * 0.5 + 0.5);
                half3 shUp = (half3)SampleSH(float3(0.0, 1.0, 0.0));
                OUT.dayLift = saturate(dot(shUp, half3(0.3h, 0.6h, 0.1h)) * 2.2h);
                return OUT;
            }

            half4 Frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                half4 texSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
                half outAlpha = 1.0h;

                // Smooth Alpha-To-Coverage (4x MSAA subpixel leaf edges) on Quest & PC!
                // Eliminates 1-bit binary clip() foliage edge crawl/flicker at 1.1x eye scale.
                if (_AlphaClip > 0.5)
                {
                    float alphaGrad = max(fwidth(texSample.a), 0.001);
                    outAlpha = (half)saturate((texSample.a - _Cutoff) / alphaGrad + 0.5);
                    clip(outAlpha - 0.02h);
                }

                float3 camDelta = _WorldSpaceCameraPos.xyz - IN.worldPos;
                float camDist = length(camDelta);
                half3 viewDir = (half3)(camDelta * rcp(max(camDist, 1e-4)));

                half3 tint = lerp((half3)_BaseColor.rgb, (half3)_BaseColor.rgb * (half3)_VariationTint.rgb, IN.varWave);
                half3 albedo = texSample.rgb * tint;

                half3 normalWS = normalize(IN.worldNormal) * (facing >= 0 ? 1.0h : -1.0h);

                // Skip foliage normal map on Quest mobile (most foliage uses vertex normals; saves 1 texture tap + normalize per pixel!)
                #if !defined(SHADER_API_MOBILE)
                const float bumpMaxDist = 42.0;
                UNITY_BRANCH
                if (camDist < bumpMaxDist)
                {
                    half3 nDetail = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv));
                    normalWS = normalize(normalWS + half3(nDetail.x, 0.0h, nDetail.y) * 0.30h);
                }
                #endif

                float4 shadowCoord = TransformWorldToShadowCoord(IN.worldPos);
                Light mainLight = GetMainLight(shadowCoord);
                half shadowAtten = (half)lerp(0.10, 1.0, mainLight.shadowAttenuation);

                half3 lDir = (half3)mainLight.direction;
                half wrapNdl = saturate((dot(normalWS, lDir) + 0.35h) / 1.35h);

                half bv = saturate(dot(viewDir, -lDir));
                half backView = bv * bv * bv;
                half sssMask = saturate(IN.color.g * 0.70h + 0.30h);
                half3 sss = (half3)_SSSColor.rgb * (half3)mainLight.color * ((backView * 0.75h + 0.05h) * (half)_SSSStrength * sssMask * (half)mainLight.shadowAttenuation);

                half3 halfVec = normalize(lDir + viewDir);
                half ndh = saturate(dot(normalWS, halfVec));
                // Geometric Specular Anti-Aliasing on both Quest mobile and PC (ddx/ddy is 1-2 cycles on 2x2 quads)
                float3 nDdx = ddx((float3)normalWS);
                float3 nDdy = ddy((float3)normalWS);
                half normalVariance = (half)saturate(max(dot(nDdx, nDdx), dot(nDdy, nDdy)) * 3.5);
                #if defined(SHADER_API_MOBILE)
                    half h2 = ndh * ndh;
                    half h4 = h2 * h2;
                    half h8 = h4 * h4;
                    half h16 = h8 * h8;
                    half specLobe = lerp(h16, h4, normalVariance);
                    half specDamp = lerp(1.0h, 0.25h, normalVariance);
                    half spec = specLobe * (half)_SpecStrength * (0.75h * specDamp) * (half)mainLight.shadowAttenuation;
                #else
                    half specPower = lerp(32.0h, 6.0h, normalVariance);
                    half specDamp = lerp(1.0h, 0.25h, normalVariance);
                    half spec = pow(ndh, specPower) * (half)_SpecStrength * specDamp * (half)mainLight.shadowAttenuation;
                #endif

                #if defined(_SCREEN_SPACE_IRRADIANCE)
                    half3 indirectGI = (half3)SampleScreenSpaceGI(IN.positionHCS.xy) * 1.15h;
                #else
                    half3 hemiFill = lerp(half3(0.05h, 0.06h, 0.06h), half3(0.14h, 0.17h, 0.21h), normalWS.y * 0.5h + 0.5h) * IN.dayLift;
                    half3 indirectGI = (half3)SampleSH((float3)normalWS) * 1.25h + hemiFill;
                #endif
                half3 col = albedo * (indirectGI + (half3)mainLight.color * wrapNdl * shadowAtten) + sss + (half3)mainLight.color * spec;

                // Additional point lights (only affect close foliage within 26m of deck/campfire!)
                #if defined(_ADDITIONAL_LIGHTS)
                UNITY_BRANCH
                if (camDist < 26.0)
                {
                    uint lightCount = GetAdditionalLightsCount();
                    for (uint li = 0u; li < lightCount; ++li)
                    {
                        Light l = GetAdditionalLight(li, IN.worldPos);
                        half aNdl = saturate((dot(normalWS, (half3)l.direction) + 0.35h) / 1.35h);
                        col += albedo * (half3)l.color * (aNdl * (half)l.distanceAttenuation);
                    }
                }
                #endif

                half ao = lerp(0.62h, 1.0h, saturate(IN.color.b));
                col *= ao;

                half hazeF = (half)(smoothstep(80.0, 230.0, camDist) * _AtmosphereDensity);
                col = lerp(col, (half3)_HorizonFogColor.rgb * 0.82h, hazeF);
                col = (half3)MixFog((float3)col, IN.fogFactor);

                return half4(col, outAlpha);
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
            Cull Off

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _VariationTint;
                float4 _SSSColor;
                float4 _HorizonFogColor;
                float _SSSStrength;
                float _SpecStrength;
                float _WindSpeed;
                float _WindStrength;
                float _FlutterStrength;
                float _AlphaClip;
                float _Cutoff;
                float _AtmosphereDensity;
            CBUFFER_END

            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ShadowVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                // Foliage wind animation disabled for maximum 72-90 FPS VR performance
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);

                float3 normalWS = TransformObjectToWorldNormal(IN.normalOS);
                float4 posCS = TransformWorldToHClip(ApplyShadowBias(posWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    posCS.z = min(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    posCS.z = max(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif

                OUT.positionCS = posCS;
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 ShadowFrag(Varyings IN) : SV_Target
            {
                if (_AlphaClip > 0.5)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).a;
                    clip(a - _Cutoff);
                }
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex DepthNormVert
            #pragma fragment DepthNormFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _VariationTint;
                float4 _SSSColor;
                float4 _HorizonFogColor;
                float _SSSStrength;
                float _SpecStrength;
                float _WindSpeed;
                float _WindStrength;
                float _FlutterStrength;
                float _AlphaClip;
                float _Cutoff;
                float _AtmosphereDensity;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float2 uv : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings DepthNormVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = IN.uv;
                return OUT;
            }
            half4 DepthNormFrag(Varyings IN, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                if (_AlphaClip > 0.5)
                    clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).a - _Cutoff);
                float3 n = NormalizeNormalPerPixel(IN.normalWS) * (facing >= 0 ? 1.0 : -1.0);
                return half4(n, 0.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "XRMotionVectors"
            Tags { "LightMode" = "XRMotionVectors" }
            Cull Off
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
