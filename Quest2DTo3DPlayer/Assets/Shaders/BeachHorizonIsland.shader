Shader "Quest2DTo3D/BeachHorizonIsland"
{
    Properties
    {
        _BaseColor ("Volcanic Rock Foliage Base", Color) = (0.11, 0.12, 0.16, 1)
        _RimColor ("Sunset Horizon Rim Glow", Color) = (0.86, 0.56, 0.42, 1)
        _HorizonFogColor ("Horizon Mist Color", Color) = (0.56, 0.65, 0.74, 1)
        _SunDir ("Sun Direction", Vector) = (0.10, 0.08, 0.99, 0)
        _HazeAmount ("Atmospheric Haze Blend", Range(0, 1)) = 0.16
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
            Name "BeachHorizonIslandPass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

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
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _RimColor;
                float4 _HorizonFogColor;
                float4 _SunDir;
                float _HazeAmount;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldNormal = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionHCS = TransformWorldToHClip(OUT.worldPos);
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float3 n = normalize(IN.worldNormal);
                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - IN.worldPos);
                float3 sunDir = normalize(_SunDir.xyz);

                float ndl = saturate(dot(n, sunDir));
                float rim = pow(1.0 - saturate(dot(n, viewDir)), 2.6) * saturate(dot(n, sunDir) * 0.5 + 0.65);

                // Subtle tropical jungle tint on upper slopes vs darker volcanic cliffs near water
                float elev = saturate((IN.worldPos.y + 0.5) / 10.0);
                float3 slopeCol = lerp(_BaseColor.rgb * 0.78, _BaseColor.rgb * float3(0.95, 1.15, 0.90), elev);
                slopeCol += _RimColor.rgb * (ndl * 0.28 + rim * 0.42);

                // Lower mist hugs the water line + overall atmospheric perspective haze
                float baseMist = 1.0 - smoothstep(-0.4, 4.2, IN.worldPos.y);
                float haze = saturate(_HazeAmount + baseMist * 0.35);
                float3 col = lerp(slopeCol, _HorizonFogColor.rgb, haze);

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
