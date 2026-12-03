Shader "Quest2DTo3D/UnderlayPunchHole"
{
    Properties
    {
        _CornerRadius ("Rounded Corner Radius", Range(0.0, 0.25)) = 0.052
        _ScreenAspect ("Screen Aspect Ratio (W/H)", Float) = 1.7778
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry+50"
        }

        // Analytical rounded-corner underlay punch-hole:
        // Blend Zero OneMinusSrcAlpha multiplies eye-buffer RGB & A by (1 - cornerMask).
        //   - Screen interior (cornerMask = 1): writes (0,0,0,0) -> Quest compositor reveals 100% Underlay video.
        //   - Anti-aliased 1px rounded corner: smoothly cross-fades eye-buffer Beach RGB/A with Underlay video!
        //   - Outside corners (cornerMask = 0): clipped (no depth write, Beach untouched).
        Pass
        {
            Name "UnderlayPunchHolePass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask RGBA
            Blend Zero OneMinusSrcAlpha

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
                float _CornerRadius;
                float _ScreenAspect;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            inline float ComputeRoundedScreenSDF(float2 uv)
            {
                float aspect = max(_ScreenAspect, 0.25);
                float2 halfExtents = float2(aspect * 0.5, 0.5);
                float2 p = (uv - 0.5) * float2(aspect, 1.0);
                float r = clamp(_CornerRadius, 0.0, min(halfExtents.x, halfExtents.y) * 0.95);
                float2 q = abs(p) - (halfExtents - r);
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float sdf = ComputeRoundedScreenSDF(IN.uv);
                float aa = max(fwidth(sdf), 0.0004);
                float cornerMask = 1.0 - smoothstep(-0.75 * aa, 0.75 * aa, sdf);
                clip(cornerMask - 0.002);

                return half4(0.0h, 0.0h, 0.0h, (half)cornerMask);
            }
            ENDHLSL
        }
    }
}
