Shader "Quest2DTo3D/VisionOsGlassUI"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _RectParams ("Rect Size (X=W, Y=H, Z=CornerRadius, W=BorderPx)", Vector) = (200, 60, 20, 1.35)
        _GlassParams ("X=RimIntensity, Y=SheenIntensity, Z=FrostAmount, W=InnerGlow", Vector) = (0.58, 0.10, 0.008, 0.08)
        _RimColor ("Specular Rim Color", Color) = (0.86, 0.92, 1.0, 1.0)
        _RefractParams ("X=RefractThickness, Y=BevelSlope, Z=BlurRadius, W=ChromaticDispersion", Vector) = (0.24, 1.65, 0.0052, 0.24)
        _GlassOptics ("X=IOR, Y=EnvReflect, Z=Vibrancy, W=BackdropRefractBlend", Vector) = (1.50, 0.16, 1.08, 0.88)

        // Standard Unity UI masking / stencil support
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
            "RenderPipeline" = "UniversalPipeline"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "VisionOsSmokedDarkGlass"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float3 worldNormal : TEXCOORD3;
                float3 worldRight : TEXCOORD4;
                float3 worldUp : TEXCOORD5;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _RectParams;
                float4 _GlassParams;
                float4 _RimColor;
                float4 _RefractParams;
                float4 _GlassOptics;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionHCS = TransformWorldToHClip(OUT.worldPos);
                OUT.screenPos = ComputeScreenPos(OUT.positionHCS);

                OUT.worldRight = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                OUT.worldUp = normalize(TransformObjectToWorldDir(float3(0.0, 1.0, 0.0)));
                OUT.worldNormal = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, -1.0)));

                OUT.uv = IN.uv;
                OUT.color = IN.color * _Color;
                return OUT;
            }

            inline float SdRoundedBox(float2 p, float2 halfExtents, float radius)
            {
                float2 q = abs(p) - (halfExtents - radius);
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
            }

            inline float2 SdRoundedBoxNormal(float2 p, float2 halfExtents, float radius)
            {
                float2 b = halfExtents - radius;
                float2 s = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
                float2 q = abs(p) - b;

                float2 m = max(q, 0.0);
                float mLen = length(m);
                if (mLen > 1e-4)
                    return (m / mLen) * s;

                float edgeBlend = smoothstep(-6.0, 6.0, q.x - q.y);
                float2 g = float2(s.x * edgeBlend, s.y * (1.0 - edgeBlend));
                return normalize(g + float2(1e-5, 1e-5));
            }

            // Ultra-fast 5-tap frosted backdrop blur (pairs cleanly with URP downsampled OpaqueTexture for 72+ FPS!)
            inline half3 SampleFrostedBackdrop5(float2 uv, float radius, float aspect)
            {
                if (radius <= 0.0002)
                    return (half3)SampleSceneColor(uv);

                float2 r = float2(radius / max(aspect, 0.5), radius) * 0.72;
                half3 sum = (half3)SampleSceneColor(uv) * 0.36h;
                sum += (half3)SampleSceneColor(saturate(uv + float2( r.x,  r.y))) * 0.16h;
                sum += (half3)SampleSceneColor(saturate(uv + float2(-r.x,  r.y))) * 0.16h;
                sum += (half3)SampleSceneColor(saturate(uv + float2( r.x, -r.y))) * 0.16h;
                sum += (half3)SampleSceneColor(saturate(uv + float2(-r.x, -r.y))) * 0.16h;
                return sum;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 rectSize = max(_RectParams.xy, float2(2.0, 2.0));
                float2 halfExtents = rectSize * 0.5;
                float maxRadius = min(halfExtents.x, halfExtents.y);
                float cornerRadius = clamp(_RectParams.z, 0.0, maxRadius);
                float borderPx = max(_RectParams.w, 0.5);

                float2 localPos = (IN.uv - 0.5) * rectSize;
                float sdf = SdRoundedBox(localPos, halfExtents, cornerRadius);

                // Razor-sharp fwidth() anti-aliased rounded glass silhouette (zero blurry fringe!)
                float aa = max(fwidth(sdf), 0.42);
                float shapeMask = 1.0 - smoothstep(-aa * 0.75, aa * 0.75, sdf);
                if (shapeMask <= 0.002)
                    discard;

                float3 viewDirWS = normalize(_WorldSpaceCameraPos.xyz - IN.worldPos);
                float3 faceN = normalize(IN.worldNormal);
                if (dot(faceN, viewDirWS) < 0.0)
                    faceN = -faceN;
                float3 rightWS = normalize(IN.worldRight);
                float3 upWS = normalize(IN.worldUp);

                // 1. Refined optical curved edge bevel normal
                float edgeDist = max(-sdf, 0.0);
                float bevelWidth = clamp(max(cornerRadius * 0.90, borderPx * 12.0), 6.0, maxRadius * 0.85);
                float bevelT = 1.0 - saturate(edgeDist / max(bevelWidth, 1.0));
                float rimSteepness = pow(bevelT, 1.45);

                float2 sdfOutward = SdRoundedBoxNormal(localPos, halfExtents, cornerRadius);
                float2 domeSlope = (IN.uv - 0.5) * 0.22;
                float2 lensTilt = sdfOutward * (rimSteepness * _RefractParams.y) + domeSlope;
                float3 glassNormalWS = normalize(faceN + rightWS * lensTilt.x + upWS * lensTilt.y);

                // 2. Optical Glass Backdrop:
                // On mobile Quest, skip _CameraOpaqueTexture sampling (avoids full-res stereo framebuffer resolve/copy!)
                // and blend sleek translucent smoked obsidian glass directly via hardware alpha blending!
                float3 glassBody;
                float topCatch = smoothstep(0.0, 1.0, IN.uv.y);
                float3 tintCol = IN.color.rgb * lerp(0.88, 1.10, topCatch);
                #if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
                {
                    glassBody = tintCol;
                }
                #else
                {
                    float2 screenUV = IN.screenPos.xy / max(IN.screenPos.w, 1e-5);
                    float ior = max(_GlassOptics.x, 1.05);
                    float3 incidentWS = -viewDirWS;
                    float3 refractedWS = refract(incidentWS, glassNormalWS, 1.0 / ior);

                    float thickness = _RefractParams.x * lerp(0.50, 1.05, bevelT);
                    float3 refractedPosWS = IN.worldPos + (refractedWS - incidentWS) * thickness;
                    float4 refractedHCS = TransformWorldToHClip(refractedPosWS);
                    float4 refractedSP = ComputeScreenPos(refractedHCS);
                    float2 refractUV = refractedSP.xy / max(refractedSP.w, 1e-5);

                    float2 uvOffset = clamp(refractUV - screenUV, float2(-0.08, -0.08), float2(0.08, 0.08));
                    float aspect = max(_ScreenParams.x / max(_ScreenParams.y, 1.0), 0.5);
                    float blurRadius = _RefractParams.z * lerp(0.22, 1.0, smoothstep(0.0, 0.55, 1.0 - bevelT));

                    float2 uvCenter = saturate(screenUV + uvOffset);
                    half3 refractedBg = SampleFrostedBackdrop5(uvCenter, blurRadius, aspect);

                    float dispStrength = _RefractParams.w * rimSteepness;
                    if (dispStrength > 0.015)
                    {
                        half rSplit = (half)SampleSceneColor(saturate(screenUV + uvOffset * (1.0 + dispStrength))).r;
                        half bSplit = (half)SampleSceneColor(saturate(screenUV + uvOffset * (1.0 - dispStrength))).b;
                        half dispBlend = (half)saturate(rimSteepness * 0.65);
                        refractedBg.r = lerp(refractedBg.r, rSplit, dispBlend);
                        refractedBg.b = lerp(refractedBg.b, bSplit, dispBlend);
                    }

                    float bgLum = dot((float3)refractedBg, float3(0.2126, 0.7152, 0.0722));
                    float3 vibrantBg = lerp(float3(bgLum, bgLum, bgLum), (float3)refractedBg, _GlassOptics.z);
                    float smokedAtten = 0.34 / (1.0 + bgLum * 1.35);
                    vibrantBg *= lerp(smokedAtten, smokedAtten * 1.45, rimSteepness * 0.55);

                    float colorSat = max(IN.color.r, max(IN.color.g, IN.color.b)) - min(IN.color.r, min(IN.color.g, IN.color.b));
                    float baseTintWeight = lerp(0.68, 0.84, saturate(colorSat * 2.2));
                    float tintOpacity = saturate(IN.color.a * lerp(0.92, baseTintWeight, _GlassOptics.w));
                    glassBody = lerp(vibrantBg, tintCol, tintOpacity);
                }
                #endif

                // Subtle controlled Fresnel reflection (kept dark & clean so UI never washes white!)
                float ndv = saturate(dot(glassNormalWS, viewDirWS));
                float fresnel = 0.03 + 0.97 * pow(1.0 - ndv, 3.8);
                float3 reflDir = reflect(-viewDirWS, glassNormalWS);
                half4 envSample = SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflDir, 2.6);
                float3 envRefl = min(DecodeHDREnvironment(envSample, unity_SpecCube0_HDR), float3(0.75, 0.75, 0.75));
                glassBody += envRefl * (fresnel * 0.32 + rimSteepness * 0.22) * _GlassOptics.y;

                // Refined subtle diagonal satin sheen (low-intensity, crisp dark-glass polish)
                float diagCoord = IN.uv.x * 0.55 + (1.0 - IN.uv.y) * 0.86;
                float sheenBand = exp(-pow((diagCoord - 0.32) * 5.2, 2.0)) * 0.42;
                float topEdgeSheen = smoothstep(0.76, 1.0, IN.uv.y) * 0.22;
                glassBody += _RimColor.rgb * ((sheenBand + topEdgeSheen) * _GlassParams.y);

                // Subtle internal bevel depth + dark inner-edge crisp contrast hairline
                float innerBevel = (1.0 - smoothstep(0.0, max(borderPx * 5.0, 7.0), edgeDist)) * _GlassParams.w;
                float topLeftBias = saturate(dot(sdfOutward, normalize(float2(-0.50, 0.86))) * 0.5 + 0.5);
                glassBody += _RimColor.rgb * (innerBevel * lerp(0.18, 0.72, topLeftBias));

                float darkEdgeLine = (1.0 - smoothstep(0.0, borderPx * 1.15, abs(edgeDist - borderPx * 2.1))) * 0.35 * shapeMask;
                glassBody *= (1.0 - darkEdgeLine);

                // Razor-sharp 1px anti-aliased outer specular rim
                float rimMask = (1.0 - smoothstep(0.0, borderPx * 0.78 + aa, abs(sdf + borderPx * 0.40))) * shapeMask;
                float rimLightDir = lerp(0.30, 0.95, smoothstep(-0.35, 0.85, dot(sdfOutward, normalize(float2(-0.45, 0.90)))));
                float rimCounter = pow(saturate(dot(sdfOutward, normalize(float2(0.45, -0.90)))), 2.8) * 0.42;
                float rimStrength = rimMask * _GlassParams.x * saturate(rimLightDir + rimCounter);

                float3 finalRgb = lerp(glassBody, _RimColor.rgb * 0.92, saturate(rimStrength * 0.78));

                // Keep UI below HDR bloom threshold (~1.05) so Bloom NEVER hazes UI edges or washes out white text!
                finalRgb = min(finalRgb, float3(0.96, 0.97, 0.99));

                if (IN.color.a <= 0.002)
                    discard;

                float groupFade = smoothstep(0.0, 0.25, IN.color.a);
                float fallbackAlpha = saturate(IN.color.a * shapeMask + rimStrength * 0.55 * groupFade);
                float finalAlpha = lerp(fallbackAlpha, saturate(IN.color.a + 0.16 * groupFade), saturate(_GlassOptics.w)) * shapeMask;

                return half4(finalRgb, finalAlpha);
            }
            ENDHLSL
        }
    }
}
