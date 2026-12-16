Shader "Hidden/VolleyVR/BackgroundDisparityViewer"
{
    Properties
    {
        [HideInInspector] _MainTex ("Inverse depth", 2D) = "black" {}
        [HideInInspector] _FocalBaseline ("f_px * B_m", Float) = 0
        [HideInInspector] _PerEyeShift ("Per eye shift px", Float) = 0
        [HideInInspector] _PixelPitch ("Display mm/px", Float) = 0.23734
        [HideInInspector] _ViewingDistance ("Viewing distance mm", Float) = 1000
        [HideInInspector] _IPD ("IPD mm", Float) = 63
        [HideInInspector] _AngleRange ("Heatmap half range deg", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZTest Always ZWrite Off

        // Pass 0: only the dedicated diagnostic camera calls this.
        Pass
        {
            Name "InverseDepth"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float raw = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord, 0).r;
                #if UNITY_REVERSED_Z
                    if (raw <= 0.0) return float4(-1, 0, 0, 1);
                #else
                    if (raw >= 1.0) return float4(-1, 0, 0, 1);
                #endif
                float z = LinearEyeDepth(raw, _ZBufferParams);
                return float4(z > 0.0 ? rcp(z) : -1.0, 0, 0, 1);
            }
            ENDHLSL
        }

        // Pass 1: ordinary Graphics.Blit from the cached inverse-depth RT.
        Pass
        {
            Name "DisparityAngleHeatmap"
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment FragPreview
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _FocalBaseline, _PerEyeShift, _PixelPitch, _ViewingDistance, _IPD, _AngleRange;

            float4 FragPreview(v2f_img i) : SV_Target
            {
                float invZ = tex2D(_MainTex, i.uv).r;
                if (invZ < 0) return float4(0.055, 0.055, 0.055, 1);

                float d = _FocalBaseline * invZ - 2.0 * _PerEyeShift;
                float angle = 114.591559026f * (
                    atan((_IPD + d * _PixelPitch) / (2.0 * _ViewingDistance)) -
                    atan(_IPD / (2.0 * _ViewingDistance)));
                float a = saturate(abs(angle) / max(_AngleRange, 0.001));
                float3 white = float3(0.95, 0.95, 0.95);
                float3 blue = float3(0.035, 0.20, 0.78);
                float3 red = float3(0.91, 0.055, 0.05);
                return float4(lerp(white, angle >= 0.0 ? red : blue, a), 1);
            }
            ENDHLSL
        }
    }
}
