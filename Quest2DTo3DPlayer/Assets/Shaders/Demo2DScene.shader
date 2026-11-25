Shader "Quest2DTo3D/Demo2DScene"
{
    Properties
    {
        _DemoTime ("Demo Time", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "Demo2DScenePass"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                float _DemoTime;
            CBUFFER_END

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float t = _DemoTime;
                float aspect = 16.0 / 9.0;

                float3 col;

                // Crisp 1080p sunset sky + distant mountain silhouettes + perspective road
                if (uv.y > 0.42)
                {
                    float skyT = saturate((uv.y - 0.42) / 0.58);
                    col = lerp(float3(0.95, 0.46, 0.24), float3(0.08, 0.15, 0.38), pow(skyT, 0.75));

                    // Glowing sun
                    float2 sunDelta = (uv - float2(0.5, 0.63)) * float2(aspect, 1.0);
                    float sunDist = length(sunDelta);
                    col = lerp(col, float3(1.0, 0.94, 0.72), smoothstep(0.11, 0.085, sunDist));
                    col += float3(0.35, 0.20, 0.08) * exp(-sunDist * 7.0);

                    // Distant mountain ridge
                    float mtn = 0.42 + 0.09 * sin(uv.x * 7.0 + 0.4) * sin(uv.x * 3.1) + 0.03 * cos(uv.x * 19.0);
                    if (uv.y < mtn)
                        col = lerp(float3(0.14, 0.12, 0.22), float3(0.24, 0.18, 0.30), saturate((mtn - uv.y) * 10.0));
                }
                else
                {
                    // Perspective ground grid (strong depth cues for monocular depth estimation)
                    float z = 0.16 / max(0.015, 0.425 - uv.y);
                    float gx = (uv.x - 0.5) * z * 1.4;
                    float gz = z + t * 2.4;

                    float2 cell = frac(float2(gx, gz));
                    float checker = fmod(floor(gx) + floor(gz), 2.0);
                    float3 tileCol = lerp(float3(0.14, 0.17, 0.23), float3(0.24, 0.29, 0.37), abs(checker));

                    // Crisp perspective lane lines
                    float roadEdge = smoothstep(0.08, 0.0, abs(abs(gx) - 1.2));
                    float centerLine = smoothstep(0.05, 0.0, abs(gx)) * step(0.45, frac(gz * 0.5));
                    tileCol = lerp(tileCol, float3(0.92, 0.78, 0.32), centerLine * 0.85);
                    tileCol = lerp(tileCol, float3(0.85, 0.90, 0.96), roadEdge * 0.65);

                    // Horizon atmospheric fog
                    float fog = saturate(1.0 - exp(-z * 0.09));
                    col = lerp(tileCol, float3(0.75, 0.42, 0.32), fog * 0.75);
                }

                // Midground coral sphere with analytical 3D Phong lighting
                float2 p2 = float2(0.5 + cos(t * 0.55) * 0.30, 0.44 + sin(t * 0.85) * 0.12);
                float2 d2 = (uv - p2) * float2(aspect, 1.0);
                float r2 = length(d2);
                if (r2 < 0.125)
                {
                    float2 nxy = d2 / 0.125;
                    float nz = sqrt(max(0.0, 1.0 - dot(nxy, nxy)));
                    float3 n = normalize(float3(nxy, nz));
                    float3 l = normalize(float3(-0.4, 0.6, 0.7));
                    float diff = saturate(dot(n, l));
                    float spec = pow(saturate(dot(reflect(-l, n), float3(0, 0, 1))), 28.0);
                    col = float3(0.92, 0.30, 0.22) * (0.22 + 0.85 * diff) + spec * 0.75;
                }

                // Foreground cyan-blue sphere (closest to viewer)
                float2 p1 = float2(0.5 + sin(t * 0.75) * 0.26, 0.52 + cos(t * 1.05) * 0.11);
                float2 d1 = (uv - p1) * float2(aspect, 1.0);
                float r1 = length(d1);
                if (r1 < 0.175)
                {
                    float2 nxy = d1 / 0.175;
                    float nz = sqrt(max(0.0, 1.0 - dot(nxy, nxy)));
                    float3 n = normalize(float3(nxy, nz));
                    float3 l = normalize(float3(-0.45, 0.65, 0.65));
                    float diff = saturate(dot(n, l));
                    float spec = pow(saturate(dot(reflect(-l, n), float3(0, 0, 1))), 36.0);
                    float rim = pow(1.0 - nz, 3.0);
                    col = float3(0.12, 0.58, 0.96) * (0.20 + 0.85 * diff) + spec * 0.85 + float3(0.35, 0.85, 1.0) * rim * 0.4;
                }

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
