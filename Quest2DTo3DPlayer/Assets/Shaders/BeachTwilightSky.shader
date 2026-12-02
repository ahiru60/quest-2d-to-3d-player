Shader "Quest2DTo3D/BeachTwilightSky"
{
    Properties
    {
        _ZenithColor ("Zenith Night Color", Color) = (0.03, 0.05, 0.14, 1)
        _MidSkyColor ("Mid Twilight Color", Color) = (0.14, 0.13, 0.28, 1)
        _HorizonColor ("Sunset Horizon Color", Color) = (0.86, 0.42, 0.26, 1)
        _GlowColor ("Sun Horizon Glow", Color) = (1.0, 0.68, 0.40, 1)
        _SunDir ("Sun Direction", Vector) = (0.12, 0.065, 0.99, 0)
        _StarIntensity ("Star Brightness", Range(0, 1.5)) = 0.85
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Background"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Background"
        }

        Pass
        {
            Name "BeachTwilightSkyPass"
            Cull Front
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 dirOS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _ZenithColor;
                float4 _MidSkyColor;
                float4 _HorizonColor;
                float4 _GlowColor;
                float4 _SunDir;
                float _StarIntensity;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.dirOS = IN.positionOS.xyz;
                return OUT;
            }

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 d = normalize(IN.dirOS);
                float h = saturate(d.y);

                // Smooth twilight gradient: coral-gold horizon -> violet dusk -> deep starry indigo
                float3 lowToMid = lerp(_HorizonColor.rgb, _MidSkyColor.rgb, pow(saturate(h * 3.2), 0.72));
                float3 skyCol = lerp(lowToMid, _ZenithColor.rgb, smoothstep(0.16, 0.78, h));

                // Below horizon fade into deep ocean night tone
                if (d.y < 0.0)
                    skyCol = lerp(_HorizonColor.rgb * 0.45, float3(0.02, 0.04, 0.09), saturate(-d.y * 5.0));

                // Soft setting sun disc & warm horizon scatter bloom
                float3 sunDir = normalize(_SunDir.xyz);
                float sunCos = saturate(dot(d, sunDir));
                float wideBloom = pow(sunCos, 6.0) * 0.42 * (1.0 - smoothstep(0.0, 0.45, h));
                float tightHalo = pow(sunCos, 48.0) * 0.75;
                float sunDisc = smoothstep(0.9982, 0.9994, sunCos) * 1.45;
                skyCol += _GlowColor.rgb * (wideBloom + tightHalo + sunDisc);

                // Subtle high-altitude pastel dusk cloud wisps
                if (d.y > 0.02)
                {
                    float2 cloudUv = d.xz / (d.y + 0.22);
                    float wisp = sin(cloudUv.x * 1.4 + _Time.y * 0.015) * cos(cloudUv.y * 1.1 - _Time.y * 0.01);
                    float wisp2 = sin(cloudUv.x * 3.1 - cloudUv.y * 2.3 + 1.2) * 0.5;
                    float cloudMask = smoothstep(0.28, 0.85, wisp * 0.65 + wisp2 * 0.35 + 0.35) *
                                      smoothstep(0.02, 0.16, d.y) * (1.0 - smoothstep(0.32, 0.72, d.y));
                    float3 cloudTint = lerp(_MidSkyColor.rgb * 1.35, _GlowColor.rgb * 0.85, pow(sunCos, 2.0));
                    skyCol = lerp(skyCol, cloudTint, cloudMask * 0.28);
                }

                // Subtle twinkling stars high in the twilight sky
                if (d.y > 0.14 && _StarIntensity > 0.01)
                {
                    float2 starGrid = floor(float2(atan2(d.x, d.z) * 58.0, asin(clamp(d.y, -1.0, 1.0)) * 58.0));
                    float rnd = Hash21(starGrid);
                    if (rnd > 0.986)
                    {
                        float twinkle = 0.65 + 0.35 * sin(_Time.y * (1.5 + rnd * 4.0) + rnd * 60.0);
                        float starVis = smoothstep(0.14, 0.48, d.y) * (1.0 - wideBloom);
                        float brightness = saturate((rnd - 0.986) / 0.014) * twinkle * starVis * _StarIntensity;
                        skyCol += float3(0.88, 0.93, 1.0) * brightness;
                    }
                }

                return half4(skyCol, 1.0);
            }
            ENDHLSL
        }
    }
}
