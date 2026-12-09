Shader "Quest2DTo3D/VisionOsAdaptiveTMP_SDF"
{
    Properties
    {
        _FaceColor          ("Face Color", Color) = (1,1,1,1)
        _FaceDilate         ("Face Dilate", Range(-1,1)) = 0
        _OutlineWidth       ("Outline Thickness", Range(0, 1)) = 0
        _OutlineSoftness    ("Outline Softness", Range(0, 1)) = 0

        _WeightNormal       ("Weight Normal", Float) = 0
        _WeightBold         ("Weight Bold", Float) = 0.5

        _ShaderFlags        ("Flags", Float) = 0
        _ScaleRatioA        ("Scale RatioA", Float) = 1
        _ScaleRatioB        ("Scale RatioB", Float) = 1
        _ScaleRatioC        ("Scale RatioC", Float) = 1

        _MainTex            ("Font Atlas", 2D) = "white" {}
        _TextureWidth       ("Texture Width", Float) = 1024
        _TextureHeight      ("Texture Height", Float) = 1024
        _GradientScale      ("Gradient Scale", Float) = 10
        _ScaleX             ("Scale X", Float) = 1
        _ScaleY             ("Scale Y", Float) = 1
        _PerspectiveFilter  ("Perspective Correction", Range(0, 1)) = 0.875
        _Sharpness          ("Sharpness", Range(-1,1)) = 0

        _VertexOffsetX      ("Vertex OffsetX", Float) = 0
        _VertexOffsetY      ("Vertex OffsetY", Float) = 0

        _ClipRect           ("Clip Rect", Vector) = (-32767, -32767, 32767, 32767)
        _MaskSoftnessX      ("Mask SoftnessX", Float) = 0
        _MaskSoftnessY      ("Mask SoftnessY", Float) = 0

        _AdaptiveBgThreshold ("Bright BG Threshold (Low, High)", Vector) = (0.64, 0.74, 0, 0)
        _DarkInkColor       ("High-Contrast Dark Ink", Color) = (0.03, 0.035, 0.05, 1.0)

        _StencilComp        ("Stencil Comparison", Float) = 8
        _Stencil            ("Stencil ID", Float) = 0
        _StencilOp          ("Stencil Operation", Float) = 0
        _StencilWriteMask   ("Stencil Write Mask", Float) = 255
        _StencilReadMask    ("Stencil Read Mask", Float) = 255

        _CullMode           ("Cull Mode", Float) = 0
        _ColorMask          ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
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

        Cull [_CullMode]
        ZWrite Off
        Lighting Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "VisionOsAdaptiveTMP_SDF"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile __ UNITY_UI_CLIP_RECT
            #pragma multi_compile __ UNITY_UI_ALPHACLIP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                float4 texcoord0  : TEXCOORD0;
                float2 texcoord1  : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half4  faceColor   : COLOR;
                float2 uv          : TEXCOORD0;
                float2 sdfParam    : TEXCOORD1;   // x = scale, y = bias
                float4 screenPos   : TEXCOORD2;
                half4  mask        : TEXCOORD3;
                half3  viewDirWS   : TEXCOORD4;
                float3 worldPos    : TEXCOORD5;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            TEXTURECUBE(_VisionOsEnvCube);
            SAMPLER(sampler_VisionOsEnvCube);
            float4 _VisionOsEnvCube_HDR;
            float4 _VisionOsEnvOrigin;
            float  _VisionOsHasEnvCube;

            TEXTURE2D(_VisionOsScreenTex);
            SAMPLER(sampler_VisionOsScreenTex);
            float4 _VisionOsScreenCenter;
            float4 _VisionOsScreenRight;
            float4 _VisionOsScreenUp;
            float4 _VisionOsScreenNormal;
            float4 _VisionOsScreenParams;

            float _UIMaskSoftnessX;
            float _UIMaskSoftnessY;
            int   _UIVertexColorAlwaysGammaSpace;
            float _VisionOsHasOpaqueTex;

            CBUFFER_START(UnityPerMaterial)
                float4 _FaceColor;
                float  _FaceDilate;
                float  _WeightNormal;
                float  _WeightBold;
                float  _ScaleRatioA;
                float  _TextureWidth;
                float  _TextureHeight;
                float  _GradientScale;
                float  _ScaleX;
                float  _ScaleY;
                float  _PerspectiveFilter;
                float  _Sharpness;
                float  _VertexOffsetX;
                float  _VertexOffsetY;
                float4 _ClipRect;
                float  _MaskSoftnessX;
                float  _MaskSoftnessY;
                float4 _AdaptiveBgThreshold;
                float4 _DarkInkColor;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float bold = step(IN.texcoord0.w, 0.0);

                float4 vert = IN.positionOS;
                vert.x += _VertexOffsetX;
                vert.y += _VertexOffsetY;

                float3 worldPos = TransformObjectToWorld(vert.xyz);
                float4 vPosition = TransformWorldToHClip(worldPos);

                float2 pixelSize = vPosition.w;
                pixelSize /= float2(_ScaleX, _ScaleY) * abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));

                float scale = rsqrt(max(dot(pixelSize, pixelSize), 1e-8));
                scale *= abs(IN.texcoord0.w) * _GradientScale * (_Sharpness + 1.0);
                float3 viewDirWS = normalize(_WorldSpaceCameraPos.xyz - worldPos);
                if (UNITY_MATRIX_P[3][3] == 0.0)
                {
                    float3 normalWS = TransformObjectToWorldNormal(IN.normalOS);
                    scale = lerp(abs(scale) * (1.0 - _PerspectiveFilter), scale, abs(dot(normalWS, viewDirWS)));
                }

                float weight = lerp(_WeightNormal, _WeightBold, bold) * 0.25;
                weight = (weight + _FaceDilate) * _ScaleRatioA * 0.5;
                float bias = (0.5 - weight) * scale - 0.5;

                half4 vertColor = IN.color;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                if (_UIVertexColorAlwaysGammaSpace != 0)
                    vertColor.rgb = (half3)SRGBToLinear((real3)vertColor.rgb);
                #endif

                float4 clampedRect = clamp(_ClipRect, -2e10, 2e10);
                half2 maskSoftness = half2((half)max(_UIMaskSoftnessX, _MaskSoftnessX), (half)max(_UIMaskSoftnessY, _MaskSoftnessY));

                OUT.positionHCS = vPosition;
                OUT.faceColor = vertColor * (half4)_FaceColor;
                OUT.uv = IN.texcoord0.xy;
                OUT.sdfParam = float2(scale, bias);
                OUT.screenPos = ComputeScreenPos(vPosition);
                OUT.mask = half4((half2)(vert.xy * 2.0 - clampedRect.xy - clampedRect.zw),
                                 (half2)(0.25 / (0.25 * (float2)maskSoftness + pixelSize.xy)));
                OUT.viewDirWS = (half3)viewDirWS;
                OUT.worldPos = worldPos;
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float d = (float)SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).a * IN.sdfParam.x;
                half sdfAlpha = (half)saturate(d - IN.sdfParam.y);
                if (sdfAlpha <= 0.002h)
                    discard;

                half3 finalRgb = IN.faceColor.rgb;

                // Automatically switch white/light text to crisp black over high-white-contrast areas
                // (e.g., bright sunlit sky, white clouds, sun glare, or bright cinema video frames).
                // Uses _CameraOpaqueTexture on PC/Editor, or zero-GMEM Dual-Ray (_VisionOsScreenTex + _VisionOsEnvCube) on Quest!
                half3 sceneBg = half3(0.0h, 0.0h, 0.0h);
                if (_VisionOsHasOpaqueTex > 0.5)
                {
                    float2 screenUV = clamp(IN.screenPos.xy / max(IN.screenPos.w, 1e-5), 0.002, 0.998);
                    sceneBg = (half3)SampleSceneColor(screenUV);
                }
                else
                {
                    float3 rayDir = -normalize((float3)IN.viewDirWS);
                    bool hitScreen = false;
                    if (_VisionOsScreenParams.x > 0.5)
                    {
                        float3 scNormal = _VisionOsScreenNormal.xyz;
                        float denom = dot(rayDir, scNormal);
                        if (denom < -0.05)
                        {
                            float t = dot(_VisionOsScreenCenter.xyz - IN.worldPos, scNormal) / denom;
                            if (t > 0.01)
                            {
                                float3 rel = (IN.worldPos + rayDir * t) - _VisionOsScreenCenter.xyz;
                                float lx = dot(rel, _VisionOsScreenRight.xyz) / _VisionOsScreenCenter.w;
                                float ly = dot(rel, _VisionOsScreenUp.xyz) / _VisionOsScreenRight.w;
                                if (abs(lx) <= 1.0 && abs(ly) <= 1.0)
                                {
                                    float2 uvS = float2(0.5 + 0.5 * lx, 0.5 + 0.5 * ly);
                                    sceneBg = (half3)SAMPLE_TEXTURE2D_LOD(_VisionOsScreenTex, sampler_VisionOsScreenTex, uvS, 2.0).rgb;
                                    hitScreen = true;
                                }
                            }
                        }
                    }

                    if (!hitScreen)
                    {
                        if (_VisionOsHasEnvCube > 0.5)
                        {
                            // Sharp local mip (0.8) + post-exposure compensation so bright sunlit clouds
                            // reliably trigger crisp dark-ink contrast matching the post-processed camera view
                            half4 encodedEnv = SAMPLE_TEXTURECUBE_LOD(_VisionOsEnvCube, sampler_VisionOsEnvCube, rayDir, 0.8);
                            sceneBg = max((half3)DecodeHDREnvironment(encodedEnv, _VisionOsEnvCube_HDR), half3(0.0h, 0.0h, 0.0h)) * 1.38h;
                        }
                        else
                        {
                            half4 encodedEnv = SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, rayDir, 2.5);
                            sceneBg = max((half3)DecodeHDREnvironment(encodedEnv, unity_SpecCube0_HDR), half3(0.0h, 0.0h, 0.0h)) * 1.25h;
                        }
                    }
                }

                half bgLum = dot(sceneBg, half3(0.2126h, 0.7152h, 0.0722h));
                half perceptualLum = sqrt(max(bgLum, 0.0h));

                half textLum = dot(finalRgb, half3(0.2126h, 0.7152h, 0.0722h));
                half textSat = max(finalRgb.r, max(finalRgb.g, finalRgb.b)) - min(finalRgb.r, min(finalRgb.g, finalRgb.b));
                half isLightText = smoothstep(0.55h, 0.75h, textLum);

                half highWhiteBg = smoothstep((half)_AdaptiveBgThreshold.x, (half)_AdaptiveBgThreshold.y, perceptualLum);

                // Pure white/silver text turns crisp black; pale cyan/gold accents turn deep dark ink
                half3 darkTarget = lerp((half3)_DarkInkColor.rgb, finalRgb * 0.14h, saturate(textSat * 1.25h));
                finalRgb = lerp(finalRgb, darkTarget, highWhiteBg * isLightText);

                half finalAlpha = IN.faceColor.a * sdfAlpha;

                #if UNITY_UI_CLIP_RECT
                half2 m = saturate((half2)(_ClipRect.zw - _ClipRect.xy - abs((float2)IN.mask.xy)) * IN.mask.zw);
                finalAlpha *= m.x * m.y;
                #endif

                #if UNITY_UI_ALPHACLIP
                clip(finalAlpha - 0.001h);
                #endif

                // Premultiplied alpha output matching TMP_SDF-Mobile Blend One OneMinusSrcAlpha
                return half4(finalRgb * finalAlpha, finalAlpha);
            }
            ENDHLSL
        }
    }
}
