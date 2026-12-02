Shader "Quest2DTo3D/BeachCampfireFlame"
{
    Properties
    {
        _InnerColor ("Flame Core Color", Color) = (1.0, 0.92, 0.58, 1)
        _OuterColor ("Flame Outer Color", Color) = (1.0, 0.34, 0.04, 1)
        _Intensity ("Glow Intensity", Range(0.5, 3.0)) = 1.65
        _Speed ("Flicker Speed", Float) = 4.2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+5"
        }

        Pass
        {
            Name "BeachCampfireFlamePass"
            Cull Off
            ZWrite Off
            Blend SrcAlpha One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _InnerColor;
                float4 _OuterColor;
                float _Intensity;
                float _Speed;
            CBUFFER_END

            inline float Hash21(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.5);
                return frac(p.x * p.y);
            }

            inline float Noise2D(float2 p)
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

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float3 pos = IN.positionOS.xyz;
                float sway = sin(_Time.y * _Speed * 1.15 + pos.y * 5.0) * 0.045 * IN.uv.y;
                pos.x += sway;
                OUT.uv = IN.uv;
                OUT.positionHCS = TransformObjectToHClip(pos);
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 uv = IN.uv;
                float t = _Time.y * _Speed;

                float n1 = Noise2D(float2(uv.x * 4.5, uv.y * 3.8 - t));
                float n2 = Noise2D(float2(uv.x * 9.0 + 3.1, uv.y * 7.5 - t * 1.55)) * 0.5;
                float turb = (n1 + n2) / 1.5;

                // Teardrop flame silhouette tapering organically at top
                float dx = (uv.x - 0.5) * 2.0;
                float widthEnv = lerp(0.85, 0.12, pow(uv.y, 0.75));
                float shape = 1.0 - abs(dx + (turb - 0.5) * 0.55 * uv.y) / max(widthEnv, 0.05);
                shape *= smoothstep(0.0, 0.16, uv.y) * (1.0 - smoothstep(0.45, 0.98, uv.y + (turb - 0.5) * 0.35));
                shape = saturate(shape);

                float core = smoothstep(0.42, 0.85, shape) * (1.0 - uv.y * 0.7);
                float3 col = lerp(_OuterColor.rgb, _InnerColor.rgb, core) * _Intensity;
                float alpha = smoothstep(0.08, 0.65, shape) * 0.92;

                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
