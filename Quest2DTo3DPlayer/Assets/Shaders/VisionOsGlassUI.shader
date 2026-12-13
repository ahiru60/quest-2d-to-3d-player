Shader "Quest2DTo3D/VisionOsGlassUI"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _RectParams ("Rect Size (X=W, Y=H, Z=CornerRadius, W=BorderPx)", Vector) = (200, 60, 20, 1.35)
        _GlassParams ("X=RimIntensity, Y=SheenIntensity, Z=FrostAmount, W=InnerGlow", Vector) = (0.72, 0.16, 0.010, 0.14)
        _RimColor ("Specular Rim Color", Color) = (0.94, 0.97, 1.0, 1.0)
        _RefractParams ("X=RefractThickness, Y=BevelSlope, Z=BlurRadius, W=ChromaticDispersion", Vector) = (0.22, 1.65, 0.0030, 0.10)
        _GlassOptics ("X=IOR, Y=EnvReflect, Z=Vibrancy, W=BackdropRefractBlend", Vector) = (1.50, 0.28, 1.08, 0.80)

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
        // True Porter-Duff Over alpha accumulation prevents un-refracted Quest OpenXR Underlay bleed-through
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "VisionOsLiquidRefractiveGlass"
            HLSLPROGRAM
            #pragma target 3.0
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
                half4  color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                nointerpolation half3 rightWS : TEXCOORD3;
                nointerpolation half3 upWS    : TEXCOORD4;
                nointerpolation half3 faceN   : TEXCOORD5;
                half4  viewAndMainLight : TEXCOORD6;   // xy = viewTangent, zw = mainLightTangent (sun/moon)
                half4  cinemaAndExtra   : TEXCOORD7;   // xy = cinemaTangent, z = mainLightStrength, w = invAspect
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            // Global Zero-GMEM Dual-Ray Backdrop Uniforms (driven by VisionOsGlassBackdropProvider)
            TEXTURECUBE(_VisionOsEnvCube);
            SAMPLER(sampler_VisionOsEnvCube);
            float4 _VisionOsEnvCube_HDR;
            float4 _VisionOsEnvOrigin;
            float  _VisionOsHasEnvCube;

            TEXTURE2D(_VisionOsScreenTex);
            SAMPLER(sampler_VisionOsScreenTex);
            float4 _VisionOsScreenCenter;     // xyz = world center, w = halfWidth
            float4 _VisionOsScreenRight;      // xyz = world right,  w = halfHeight
            float4 _VisionOsScreenUp;         // xyz = world up,     w = cornerRadiusNorm
            float4 _VisionOsScreenNormal;     // xyz = front normal toward viewer, w = curvatureSagDepth
            float4 _VisionOsScreenParams;     // x = active (0/1), y = screenAspect

            // Global Cinema Screen Ambient Light Uniforms (driven by CinemaScreenLightEmitter)
            float4 _CinemaScreenLightPos;     // xyz = cinema screen center world pos
            float4 _CinemaScreenLightColor;   // rgb = live smoothed movie color, a = brightness
            float  _VisionOsHasOpaqueTex;     // 1 on PC/Editor opaque-tex path, 0 on Zero-GMEM Quest Dual-Ray path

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

                float3 worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionHCS = TransformWorldToHClip(worldPos);
                OUT.screenPos = ComputeScreenPos(OUT.positionHCS);
                OUT.worldPos = worldPos;

                // Full 3D orthonormal panel basis (works cleanly at any head angle or 180-deg lounge turn)
                float3 rightWS = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                float3 upWS = normalize(TransformObjectToWorldDir(float3(0.0, 1.0, 0.0)));
                float3 faceN = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, -1.0)));

                float3 viewDirWS = normalize(_WorldSpaceCameraPos.xyz - worldPos);
                if (dot(faceN, viewDirWS) < 0.0)
                    faceN = -faceN;

                OUT.rightWS = (half3)rightWS;
                OUT.upWS = (half3)upWS;
                OUT.faceN = (half3)faceN;

                half2 viewTangent = half2((half)dot(viewDirWS, rightWS), (half)dot(viewDirWS, upWS));

                // Project URP live Sun / Moon directional light into panel tangent space for physical caustics
                float3 mainLightDir = normalize(_MainLightPosition.xyz + float3(0.0, 1e-4, 0.0));
                half2 rawSunT = half2((half)dot(mainLightDir, rightWS), (half)dot(mainLightDir, upWS));
                half sunTLenSq = dot(rawSunT, rawSunT);
                half2 mainLightTangent = sunTLenSq > 1e-4h ? rawSunT * rsqrt(sunTLenSq) : half2(-0.35h, 0.93h);
                half mainLightLum = dot((half3)_MainLightColor.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half mainLightStrength = saturate(mainLightLum * 0.75h);
                OUT.viewAndMainLight = half4(viewTangent, mainLightTangent);

                half2 screenTangent = half2(0.0h, 1.0h);
                if (_CinemaScreenLightColor.a > 0.01)
                {
                    float3 toScreen = normalize(_CinemaScreenLightPos.xyz - worldPos);
                    half2 rawScreenT = half2((half)dot(toScreen, rightWS), (half)dot(toScreen, upWS));
                    screenTangent = normalize(rawScreenT + half2(1e-4h, 1e-4h));
                }

                half invAspect = (half)(_ScreenParams.y / max(_ScreenParams.x, 1.0));
                OUT.cinemaAndExtra = half4(screenTangent, mainLightStrength, invAspect);

                OUT.uv = IN.uv;
                OUT.color = (half4)(IN.color * _Color);
                return OUT;
            }

            // Sample our dedicated 360-degree HDR environment cubemap (or fallback to unity_SpecCube0)
            inline half3 SampleEnvBackdrop(half3 dirWS, float mipLod)
            {
                if (_VisionOsHasEnvCube > 0.5)
                {
                    half4 enc = SAMPLE_TEXTURECUBE_LOD(_VisionOsEnvCube, sampler_VisionOsEnvCube, (float3)dirWS, mipLod);
                    return clamp((half3)DecodeHDREnvironment(enc, _VisionOsEnvCube_HDR), half3(0.0h, 0.0h, 0.0h), half3(1.45h, 1.45h, 1.45h));
                }
                else
                {
                    half4 enc = SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, (float3)dirWS, mipLod);
                    return clamp((half3)DecodeHDREnvironment(enc, unity_SpecCube0_HDR), half3(0.0h, 0.0h, 0.0h), half3(1.35h, 1.35h, 1.35h));
                }
            }

            // Analytical rounded-corner SDF matching UnderlayPunchHole.shader for crisp refracted screen borders
            inline half ComputeCinemaScreenMask(float2 screenUV, float aspect, float cornerR)
            {
                float2 halfExt = float2(aspect * 0.5, 0.5);
                float2 p = (screenUV - 0.5) * float2(aspect, 1.0);
                float r = clamp(cornerR, 0.0, min(halfExt.x, halfExt.y) * 0.95);
                float2 q = abs(p) - (halfExt - r);
                float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
                // Smooth 1.2% screen-space feather prevents aliasing across refracted bezel transitions
                return (half)(1.0 - smoothstep(-0.012, 0.012, d));
            }

            // Analytical 3D ray intersection with flat or curved CurvedCinemaScreen + mipmapped RGB dispersion
            inline half SampleRefractedCinemaScreen(
                float3 ro,
                half3 rayDirG,
                half3 deflectVec,
                half chromaStrength,
                half rimSteepness,
                float screenMip,
                out half3 outScreenCol)
            {
                outScreenCol = half3(0.0h, 0.0h, 0.0h);
                if (_VisionOsScreenParams.x < 0.5)
                    return 0.0h;

                float3 scNormal = _VisionOsScreenNormal.xyz;
                float denom = dot((float3)rayDirG, scNormal);
                // Screen front normal points toward the viewer; forward ray into screen has denom < 0
                if (denom > -0.05)
                    return 0.0h;

                float3 scCenter = _VisionOsScreenCenter.xyz;
                float halfW = _VisionOsScreenCenter.w;
                float halfH = _VisionOsScreenRight.w;
                float3 scRight = _VisionOsScreenRight.xyz;
                float3 scUp = _VisionOsScreenUp.xyz;

                float t = dot(scCenter - ro, scNormal) / denom;
                if (t <= 0.01)
                    return 0.0h;

                float3 hitPos = ro + (float3)rayDirG * t;
                float3 rel = hitPos - scCenter;
                float lx = dot(rel, scRight) / halfW;

                // 1-step parabolic cylinder refinement when CurvedCinemaScreen is curved
                float sagDepth = _VisionOsScreenNormal.w;
                if (sagDepth > 0.002 && abs(lx) < 1.35)
                {
                    float sag = sagDepth * saturate(lx * lx);
                    float3 curvedCenter = scCenter + scNormal * sag;
                    t = dot(curvedCenter - ro, scNormal) / denom;
                    if (t <= 0.01)
                        return 0.0h;
                    hitPos = ro + (float3)rayDirG * t;
                    rel = hitPos - scCenter;
                    lx = dot(rel, scRight) / halfW;
                }

                float ly = dot(rel, scUp) / halfH;
                if (abs(lx) > 1.06 || abs(ly) > 1.06)
                    return 0.0h;

                float2 uvG = float2(0.5 + 0.5 * lx, 0.5 + 0.5 * ly);
                half hitMask = ComputeCinemaScreenMask(uvG, _VisionOsScreenParams.y, _VisionOsScreenUp.w);
                if (hitMask <= 0.002h)
                    return 0.0h;

                if (rimSteepness > 0.03h && chromaStrength > 0.015h)
                {
                    // Differential RGB Cauchy dispersion projected directly onto cinema screen UVs (zero extra intersections!)
                    float dispDist = min(t, 6.0) * (float)chromaStrength * 0.55;
                    float2 dUV = float2(
                        dot((float3)deflectVec, scRight) / halfW,
                        dot((float3)deflectVec, scUp) / halfH) * dispDist;
                    dUV = clamp(dUV, float2(-0.045, -0.045), float2(0.045, 0.045));

                    half r = (half)SAMPLE_TEXTURE2D_LOD(_VisionOsScreenTex, sampler_VisionOsScreenTex, clamp(uvG - dUV, 0.002, 0.998), screenMip).r;
                    half g = (half)SAMPLE_TEXTURE2D_LOD(_VisionOsScreenTex, sampler_VisionOsScreenTex, clamp(uvG, 0.002, 0.998), screenMip).g;
                    half b = (half)SAMPLE_TEXTURE2D_LOD(_VisionOsScreenTex, sampler_VisionOsScreenTex, clamp(uvG + dUV, 0.002, 0.998), screenMip).b;
                    outScreenCol = half3(r, g, b);
                }
                else
                {
                    // Single hardware-trilinear mipmapped fetch in flat frosted center (stays inside Adreno L2 cache)
                    outScreenCol = (half3)SAMPLE_TEXTURE2D_LOD(_VisionOsScreenTex, sampler_VisionOsScreenTex, clamp(uvG, 0.002, 0.998), screenMip).rgb;
                }

                return hitMask;
            }

            inline half3 SafeNormalize3(half3 v, half3 fallbackDir)
            {
                half lenSq = dot(v, v);
                return lenSq > 1e-4h ? v * rsqrt(lenSq) : fallbackDir;
            }

            // Sanitized scene-color fetch (blocks HDR FP16 negative/Inf/NaN leakage from _CameraOpaqueTexture)
            inline half3 SafeSampleSceneColor(float2 uv)
            {
                float3 raw = SampleSceneColor(clamp(uv, 0.002, 0.998));
                raw = isfinite(raw) ? raw : float3(0.0, 0.0, 0.0);
                return (half3)clamp(raw, 0.0, 2.0);
            }

            // PC / Editor 3-tap isotropic frosted blur + vivid Cauchy RGB chromatic dispersion on _CameraOpaqueTexture
            inline half3 SampleBlurredRefractedOpaque3(float2 uv, float2 blurStep, float2 dispShift, half dispWeight)
            {
                float2 uvR = clamp(uv + float2(0.0, blurStep.y) - dispShift, 0.002, 0.998);
                float2 uvG = clamp(uv + float2( blurStep.x * 0.866025, -blurStep.y * 0.5), 0.002, 0.998);
                float2 uvB = clamp(uv + float2(-blurStep.x * 0.866025, -blurStep.y * 0.5) + dispShift, 0.002, 0.998);

                half3 cR = SafeSampleSceneColor(uvR);
                half3 cG = SafeSampleSceneColor(uvG);
                half3 cB = SafeSampleSceneColor(uvB);

                half3 blurred = (cR + cG + cB) * 0.333333h;
                blurred.r = lerp(blurred.r, cR.r, dispWeight);
                blurred.b = lerp(blurred.b, cB.b, dispWeight);
                return blurred;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                if (IN.color.a <= 0.002h)
                    discard;

                float2 rectSize = max(_RectParams.xy, float2(2.0, 2.0));
                float2 halfExtents = rectSize * 0.5;
                float maxRadius = min(halfExtents.x, halfExtents.y);
                float cornerRadius = clamp(_RectParams.z, 0.0, maxRadius);
                float borderPx = max(_RectParams.w, 0.5);

                // 1. Single-pass FP32 Rounded-Box SDF + Toroidal Corner Curvature
                float2 localPos = (IN.uv - 0.5) * rectSize;
                float2 q = abs(localPos) - (halfExtents - cornerRadius);
                float2 m = max(q, 0.0);
                float mSq = dot(m, m);
                float sdf = sqrt(mSq) + min(max(q.x, q.y), 0.0) - cornerRadius;

                float aa = max(fwidth(sdf), 0.42);
                half shapeMask = (half)(1.0 - smoothstep(-aa * 0.75, aa * 0.75, sdf));
                if (shapeMask <= 0.002h)
                    discard;

                float edgeDistF = max(-sdf, 0.0);
                float bevelWidth = clamp(max(cornerRadius * 0.52, borderPx * 8.0), 4.5, maxRadius * 0.56);
                half bevelT = (half)(1.0 - saturate(edgeDistF / max(bevelWidth, 1.0)));
                half rimSteepness = bevelT * bevelT;
                half outerLip = rimSteepness * rimSteepness;
                // Rounded corners act as toroidal focusing lenses (0 along straight edges, 1 in corners)
                half cornerFocus = (half)saturate(mSq / max(cornerRadius * cornerRadius, 1.0));

                float2 signP = float2(localPos.x >= 0.0 ? 1.0 : -1.0, localPos.y >= 0.0 ? 1.0 : -1.0);
                float2 cornerN = m * rsqrt(max(mSq, 1e-6));
                float edgeBlend = smoothstep(-6.0, 6.0, q.x - q.y);
                float2 edgeG = float2(edgeBlend, 1.0 - edgeBlend);
                float2 edgeN = edgeG * rsqrt(max(dot(edgeG, edgeG), 1e-6));
                half2 sdfOutward = (half2)((mSq > 1e-5 ? cornerN : edgeN) * signP);

                // 2. True 3D Sculpted Liquid-Glass Surface Normal (Gentle Dome + Steep Rounded Optical Bevel)
                float3 viewDirWSF = normalize(_WorldSpaceCameraPos.xyz - IN.worldPos);
                half3 viewDirWS = (half3)viewDirWSF;
                half3 incidentWS = -viewDirWS;

                half2 centeredUv = (half2)(IN.uv - 0.5);
                half2 viewTangent = IN.viewAndMainLight.xy;
                half2 mainLightTangent = IN.viewAndMainLight.zw;
                half mainLightStrength = IN.cinemaAndExtra.z;
                half invAspect = IN.cinemaAndExtra.w;

                half bevelSlopeScale = min((rimSteepness * 0.55h + outerLip * 1.10h) * (half)_RefractParams.y, 1.85h);
                half2 domeSlope = centeredUv * saturate((half)_RefractParams.x * 0.65h);
                half2 lensTilt = sdfOutward * bevelSlopeScale + domeSlope;
                half3 glassNormalWS = SafeNormalize3(IN.faceN + IN.rightWS * lensTilt.x + IN.upWS * lensTilt.y, IN.faceN);

                // Ensure grazing curved-bevel normals never tilt past the viewer horizon (prevents refract() flip/NaN on thin grips)
                half ndvRaw = dot(glassNormalWS, viewDirWS);
                if (ndvRaw < 0.18h)
                    glassNormalWS = SafeNormalize3(lerp(IN.faceN, glassNormalWS, 0.45h), IN.faceN);

                // 3. True 3D Snell's Law Refraction + Cauchy Chromatic Aberration (RGB Prism Split)
                half invIor = rcp(max((half)_GlassOptics.x, 1.05h));
                half3 refractRaw = refract(incidentWS, glassNormalWS, invIor);
                // Guard against total internal reflection collapse at extreme grazing corners
                if (dot(refractRaw, refractRaw) < 0.001h)
                    refractRaw = incidentWS;

                half thicknessGain = min(saturate((half)_RefractParams.x * 4.2h) * (0.55h + rimSteepness * 1.05h + cornerFocus * 0.22h), 1.45h);
                half3 deflectVec = (refractRaw - incidentWS) * thicknessGain;
                half3 rayDirG = SafeNormalize3(incidentWS + deflectVec, incidentWS);

                // Zero chromatic blur in flat center (crisp text); very slight optical RGB dispersion strictly on curved bevel & corners
                half chromaStrength = min((half)_RefractParams.w * (0.08h + rimSteepness * 0.42h + outerLip * 0.30h + cornerFocus * 0.14h), 0.18h);
                half3 rayDirR = SafeNormalize3(incidentWS + deflectVec * (1.0h - chromaStrength), rayDirG);
                half3 rayDirB = SafeNormalize3(incidentWS + deflectVec * (1.0h + chromaStrength), rayDirG);

                // 4. Dual-Mode Optical Backdrop Sampling
                half3 refractedBg;
                half bgLum;
                half hasOpaque = (half)_VisionOsHasOpaqueTex;
                half hasValidBackdrop;
                half screenHitMask = 0.0h;

                if (_VisionOsHasOpaqueTex > 0.5)
                {
                    // PC / Editor live _CameraOpaqueTexture path driven by the same 3D Snell deflection vector
                    float2 screenUV = IN.screenPos.xy / max(IN.screenPos.w, 1e-5);
                    half2 tangentDeflect = half2(dot(deflectVec, IN.rightWS), dot(deflectVec, IN.upWS));
                    half2 refractOffset = clamp(tangentDeflect * 0.22h, half2(-0.048h, -0.048h), half2(0.048h, 0.048h));
                    float2 aspectOffset = float2((float)(refractOffset.x * invAspect), (float)refractOffset.y);
                    float2 refractedUv = clamp(screenUV + aspectOffset, 0.002, 0.998);

                    if (_RefractParams.z > 0.0005)
                    {
                        // Polished crystal-clear rim (small blur) + silky frosted center
                        half blurScale = min((half)_RefractParams.z, 0.0032h) * lerp(1.18h, 0.28h, rimSteepness);
                        float2 blurStep = float2((float)(blurScale * invAspect), (float)blurScale);
                        float2 dispShift = aspectOffset * (float)clamp(chromaStrength * 0.55h, 0.0h, 0.25h);
                        half dispWeight = saturate(rimSteepness * (half)_RefractParams.w * 0.95h + outerLip * 0.14h);
                        refractedBg = SampleBlurredRefractedOpaque3(refractedUv, blurStep, dispShift, dispWeight);
                    }
                    else
                    {
                        refractedBg = SafeSampleSceneColor(refractedUv);
                    }

                    bgLum = dot(refractedBg, half3(0.2126h, 0.7152h, 0.0722h));
                    hasValidBackdrop = saturate(hasOpaque + step(0.002h, bgLum))
                                     * step(0.0005h, bgLum + 0.0001h * hasOpaque);
                }
                else
                {
                    // ZERO-GMEM-FLUSH QUEST DUAL-RAY LIQUID GLASS PATH:
                    //   A) Analytical ray-traced LIVE Cinema Screen refraction (works even over Quest OpenXR Underlay!)
                    //   B) 360-degree HDR Parallax Environment Cubemap with hardware GGX frost & 3D RGB Cauchy dispersion
                    bool isFrosted = _RefractParams.z > 0.0005;
                    // Polished optical bevel (sharp low mip -> visible world/movie bending & RGB dispersion!)
                    // transitioning smoothly to silky frosted glass center (recognizable silhouettes, not flat mud)
                    float centerEnvMip = isFrosted ? lerp(1.35, 2.25, saturate(_RefractParams.z * 260.0)) : 0.75;
                    float envMip = lerp(centerEnvMip, 0.15, saturate((float)rimSteepness * 1.25 + (float)outerLip * 0.40));

                    float centerScreenMip = isFrosted ? lerp(1.6, 2.7, saturate(_RefractParams.z * 260.0)) : 0.8;
                    float screenMip = lerp(centerScreenMip, 0.35, saturate((float)rimSteepness * 1.20 + (float)outerLip * 0.35));

                    half3 screenCol;
                    screenHitMask = SampleRefractedCinemaScreen(
                        IN.worldPos, rayDirG, deflectVec, chromaStrength, rimSteepness, screenMip, screenCol);

                    half3 envCol = half3(0.0h, 0.0h, 0.0h);
                    if (screenHitMask < 0.998h)
                    {
                        // Spatial parallax offset + amplified bevel angular refraction for infinite-distance cubemap
                        half3 parallaxShift = (half3)((IN.worldPos - _VisionOsEnvOrigin.xyz) * 0.085 * _VisionOsHasEnvCube);
                        half envRefractGain = lerp(1.15h, 1.85h, rimSteepness);
                        half3 envDeflect = deflectVec * envRefractGain;
                        half3 envRayG = SafeNormalize3(incidentWS + envDeflect + parallaxShift, incidentWS);

                        if (rimSteepness > 0.03h && _RefractParams.w > 0.01)
                        {
                            // True 3D RGB Cauchy Chromatic Aberration on curved bevel & rounded corners (L1-cached cubemap)
                            half envChroma = min(chromaStrength * 1.35h, 0.24h);
                            half3 envRayR = SafeNormalize3(incidentWS + envDeflect * (1.0h - envChroma) + parallaxShift, envRayG);
                            half3 envRayB = SafeNormalize3(incidentWS + envDeflect * (1.0h + envChroma) + parallaxShift, envRayG);
                            half rEnv = SampleEnvBackdrop(envRayR, envMip).r;
                            half gEnv = SampleEnvBackdrop(envRayG, envMip).g;
                            half bEnv = SampleEnvBackdrop(envRayB, envMip).b;
                            envCol = half3(rEnv, gEnv, bEnv);
                        }
                        else
                        {
                            // Single hardware-prefiltered GGX cubemap fetch in flat center
                            envCol = SampleEnvBackdrop(envRayG, envMip);
                        }
                    }

                    refractedBg = lerp(envCol, screenCol, screenHitMask);
                    bgLum = dot(refractedBg, half3(0.2126h, 0.7152h, 0.0722h));
                    hasValidBackdrop = saturate(max((half)_VisionOsHasEnvCube, screenHitMask) + step(0.002h, bgLum));
                }

                // 5. Airy Translucent visionOS Liquid Glass Body (Preserves Crisp Legibility Even Over Bright Clouds)
                half topCatch = (half)IN.uv.y;
                half3 tintCol = IN.color.rgb * lerp(0.95h, 1.12h, topCatch);
                half colorSat = max(IN.color.r, max(IN.color.g, IN.color.b)) - min(IN.color.r, min(IN.color.g, IN.color.b));

                // Gentle HDR highlight knee compression keeps bright white clouds from washing out the glass silhouette,
                // while curved magnifying bevels concentrate transmitted light cleanly
                half bevelMagnify = 1.0h + rimSteepness * 0.16h + outerLip * 0.14h;
                half brightSkyKnee = smoothstep(0.55h, 1.25h, bgLum);
                half3 frostedBg = lerp(bgLum.xxx, refractedBg, (half)_GlassOptics.z) * (bevelMagnify / (1.0h + bgLum * lerp(0.14h, 0.36h, brightSkyKnee)));
                frostedBg += half3(0.036h, 0.046h, 0.060h) * (0.50h + topCatch * 0.42h) * (1.0h - brightSkyKnee * 0.65h);

                // Slightly less tint in the curved optical bevel so refracted distortion & chromatic dispersion pop cleanly,
                // with gentle contrast boost in flat center over glaring sunlit clouds
                half bevelClarity = lerp(1.0h, 0.56h, rimSteepness);
                half tintWeight = saturate((IN.color.a * lerp(0.28h, 0.58h, saturate(colorSat * 2.4h)) + brightSkyKnee * 0.14h) * bevelClarity);
                half3 glassWithBackdrop = lerp(frostedBg, tintCol, tintWeight);
                half3 glassFallback = tintCol + half3(0.08h, 0.10h, 0.13h) * (0.40h + topCatch * 0.35h);
                half3 glassBody = lerp(glassFallback, glassWithBackdrop, hasValidBackdrop);

                // 6. Physical Fresnel Reflection (Hemisphere Base + Live World Specular Glint on Curved Bevel)
                half ndv = saturate(dot(glassNormalWS, viewDirWS));
                half om = 1.0h - ndv;
                half fresnel = 0.045h + 0.955h * (om * om * om);
                half viewTiltMag = saturate((abs(viewTangent.x) + abs(viewTangent.y)) * 1.45h);

                half3 reflDirWS = reflect(incidentWS, glassNormalWS);
                half reflY = saturate(reflDirWS.y * 0.5h + 0.5h);
                half3 skyRefl = min((half3)unity_AmbientSky.rgb, half3(0.85h, 0.85h, 0.85h));
                half3 gndRefl = min((half3)unity_AmbientGround.rgb, half3(0.60h, 0.60h, 0.60h));
                half3 envRefl = lerp(gndRefl, skyRefl, reflY);

                // Add crisp live cubemap specular reflection strictly on steep bevels / grazing Fresnel angles
                if (_VisionOsHasEnvCube > 0.5 && (rimSteepness > 0.10h || fresnel > 0.24h))
                {
                    half3 cubeRefl = min(SampleEnvBackdrop(reflDirWS, 1.6), half3(1.05h, 1.05h, 1.05h));
                    envRefl = lerp(envRefl, cubeRefl, saturate(rimSteepness * 0.72h + fresnel * 0.45h));
                }
                glassBody += envRefl * (fresnel * 0.28h + rimSteepness * (0.18h + viewTiltMag * 0.16h)) * (half)_GlassOptics.y;

                // 7. Dynamic Cinema Screen Ambient Bounce (Zero extra taps)
                half cinemaIntensity = saturate((half)_CinemaScreenLightColor.a * 0.50h);
                half cinemaEdgeBoost = 0.0h;
                half3 cinemaTint = half3(0.0h, 0.0h, 0.0h);
                if (cinemaIntensity > 0.005h)
                {
                    half screenEdgeAlign = saturate(dot(sdfOutward, IN.cinemaAndExtra.xy) * 0.5h + 0.5h);
                    // Opposite-bevel focused cinema caustic + direct facing rim
                    half screenFocusAlign = saturate(-dot(sdfOutward, IN.cinemaAndExtra.xy) * 0.65h + 0.35h);
                    cinemaEdgeBoost = (screenEdgeAlign * 0.65h + (screenFocusAlign * screenFocusAlign) * 0.75h) * rimSteepness * cinemaIntensity;
                    cinemaTint = min((half3)_CinemaScreenLightColor.rgb, half3(1.0h, 1.0h, 1.0h));
                    glassBody += cinemaTint * (0.022h * cinemaIntensity + cinemaEdgeBoost * 0.18h);
                }

                // Head-tracked parallax satin sheen across the domed face (zero exp/pow)
                half2 shiftedUv = (half2)IN.uv + viewTangent * 0.18h;
                half diagCoord = shiftedUv.x * 0.52h + (1.0h - shiftedUv.y) * 0.85h;
                half sheenD = saturate(1.0h - abs(diagCoord - 0.36h) * 2.5h);
                half sheenBand = sheenD * sheenD * (3.0h - 2.0h * sheenD) * 0.22h;
                glassBody += (half3)_RimColor.rgb * (sheenBand * (half)_GlassParams.y);

                // 8. Multi-Layered Physical Optical Caustics + 3-Band Spectral Prism Dispersion (Pure FP16 ALU!)
                // Combine 6DOF view parallax + real Sun/Moon directional light for living optical caustics
                half2 dynViewDir = normalize(viewTangent + half2(-0.20h, 0.38h));
                half viewAlign = dot(sdfOutward, dynViewDir);
                half sunAlign = dot(sdfOutward, mainLightTangent);

                // A) 6DOF Head-tracked grazing & opposite-bevel focused transmission caustic
                half v1 = saturate(viewAlign * 0.68h + 0.32h);
                half v2 = saturate(-viewAlign * 0.76h + 0.24h);
                half viewCaustic = (v1 * v1) * 0.82h + (v2 * v2 * v2) * 0.78h;

                // B) Real Sun / Moon focused caustic crescent on opposite curved bevel + grazing TIR edge
                half s1 = saturate(sunAlign * 0.70h + 0.30h);
                half s2 = saturate(-sunAlign * 0.82h + 0.18h);
                half sunCaustic = ((s1 * s1 * s1) * 0.65h + (s2 * s2 * s2) * 0.95h) * mainLightStrength;

                // C) Toroidal rounded-corner lens focusing boosts caustic concentration in corners!
                half cornerBoost = 1.0h + cornerFocus * 0.62h;
                half dynamicCaustic = saturate((viewCaustic * 0.62h + sunCaustic * 0.58h + cinemaEdgeBoost * 0.65h) * cornerBoost);

                // D) Focused internal caustic ribbon (tight crisp crystal caustic with very slight optical RGB edge dispersion)
                half causticShift = (half)(borderPx * 0.36) * saturate((half)_RefractParams.w * 1.4h) * (0.45h + cornerFocus * 0.55h);
                half causticCenter = (half)(borderPx * 2.1);
                half causticHalfW = max((half)(borderPx * 1.75), 2.4h);

                half dR = saturate(1.0h - abs((half)edgeDistF - (causticCenter - causticShift)) / causticHalfW);
                half dG = saturate(1.0h - abs((half)edgeDistF - causticCenter) / causticHalfW);
                half dB = saturate(1.0h - abs((half)edgeDistF - (causticCenter + causticShift)) / causticHalfW);
                half3 causticBandRGB = half3(dR * dR, dG * dG, dB * dB);

                // Subtle head-angle caustic interference shimmer inside the bevel (trig-free FP16 polynomial)
                half phaseArg = frac((viewAlign * 1.35h + sunAlign * 0.85h + cornerFocus * 0.50h) * 0.5h + 0.5h) * 2.0h - 1.0h;
                half causticRipple = 0.78h + 0.22h * (1.0h - phaseArg * phaseArg);

                half3 sunTint = lerp(half3(1.0h, 1.0h, 1.0h), min((half3)_MainLightColor.rgb, half3(1.15h, 1.10h, 1.05h)), mainLightStrength * 0.35h);
                half3 causticColor = (half3)_RimColor.rgb * sunTint + cinemaTint * (cinemaEdgeBoost * 0.45h);
                half innerBevel = (1.0h - (half)smoothstep(0.0, max(borderPx * 4.2, 6.0), edgeDistF)) * (half)_GlassParams.w;

                // Inject spectral internal bevel caustics + focused crescent rib
                glassBody += causticColor * causticBandRGB * (dynamicCaustic * causticRipple * (half)_GlassParams.w * 1.65h);
                glassBody += causticColor * (innerBevel * (0.20h + dynamicCaustic * 0.72h));

                // E) Subtle optical specular rim (crisp crystal edge with very slight R/G/B dispersion hint)
                half prismShift = (viewAlign * 0.65h + sunAlign * 0.35h) * (half)_RefractParams.w * (0.65h + cornerFocus * 0.35h);
                half3 prismTint = half3(
                    1.00h + 0.055h * prismShift,
                    0.995h + 0.015h * (1.0h - abs(prismShift)),
                    1.00h - 0.060h * prismShift);
                half3 dynamicEdgeColor = causticColor * lerp(half3(1.0h, 1.0h, 1.0h), prismTint, saturate(rimSteepness * (0.45h + viewTiltMag * 0.30h)));

                half rimMask = (1.0h - (half)smoothstep(0.0, borderPx * 0.88 + aa, abs(sdf + borderPx * 0.42))) * shapeMask;
                half rimStrength = rimMask * (half)_GlassParams.x * lerp(0.30h, 1.18h, dynamicCaustic);

                half3 finalRgb = lerp(glassBody, dynamicEdgeColor * 0.96h, saturate(rimStrength * 0.88h));
                // Keep UI strictly non-negative & below HDR bloom threshold so Bloom/FP16 never produces magenta artifacts
                finalRgb = clamp(finalRgb, half3(0.0h, 0.0h, 0.0h), half3(0.96h, 0.97h, 0.99h));

                // 9. Clean Translucent Alpha Profile (Zero Un-Refracted Double-Vision Over OpenXR Underlay!)
                half groupFade = saturate(IN.color.a * 4.0h);
                half fallbackAlpha = saturate(IN.color.a * 0.84h + rimStrength * 0.58h * groupFade + innerBevel * 0.18h * groupFade);
                half liveBackdropAlpha = saturate(lerp(0.72h, 0.92h, saturate(rimSteepness * 0.85h + colorSat * 0.55h)) * groupFade + rimStrength * 0.30h * groupFade);
                // On Zero-GMEM Dual-Ray path:
                //   - Over the 3D environment: 0.955 center -> 0.992 curved optical bevel (blocks sharp un-blurred scene bleed-through!)
                //   - Over the LIVE Cinema Screen: 0.985..1.00 (blocks un-refracted OpenXR Underlay so 100% pure refracted movie shows!)
                half envDualRayAlpha = saturate(lerp(0.955h, 0.992h, saturate(rimSteepness * 0.85h + colorSat * 0.35h)) * groupFade + rimStrength * 0.20h * groupFade);
                half screenDualRayAlpha = saturate(0.985h * groupFade);
                half dualRayAlpha = lerp(envDualRayAlpha, screenDualRayAlpha, screenHitMask);

                half backdropAlpha = lerp(dualRayAlpha, liveBackdropAlpha, hasOpaque);
                half finalAlpha = saturate(lerp(fallbackAlpha, backdropAlpha, hasValidBackdrop) * shapeMask);

                return half4(finalRgb, finalAlpha);
            }
            ENDHLSL
        }
    }
}
