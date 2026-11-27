
Shader "Custom/ImageController"
{
    Properties
    {
        [MainTexture]
        _MainTex ("Texture", 2D) = "white" {}

        _ShiftPixels (
            "Horizontal Shift Pixels", Float
        ) = 0

        [Toggle]
        _PreviewMode (
            "Preview Mode", Float
        ) = 0

        _GuardBandPixels (
            "Guard Band Pixels Per Side", Float
        ) = 0

        _GuardBandPixelsY (
            "Vertical Guard Band Pixels Per Side", Float
        ) = 0

        _OutOfRangeColor (
            "Out Of Range Color", Color
        ) = (0, 0, 0, 1)

        _FadeAmount (
            "Experiment Fade Amount", Range(0, 1)
        ) = 0


        // =============================================
        // Curved Display
        // =============================================

        [Toggle]
        _CurvedCorrection (
            "Curved Correction", Float
        ) = 1

        _CurveRadius (
            "Curve Radius (mm)", Float
        ) = 1000

        _ChordWidth (
            "Display Chord Width (mm)", Float
        ) = 794

        _ViewingDistance (
            "Viewing Distance (mm)", Float
        ) = 1000

        _DisplayHeight (
            "Display Height (mm, 0 = Auto)", Float
        ) = 0


        // =============================================
        // Virtual Plane
        // =============================================

        _VirtualPlaneWidth (
            "Virtual Plane Width (mm, 0 = Auto)", Float
        ) = 0

        _VirtualPlaneHeight (
            "Virtual Plane Height (mm, 0 = Auto)", Float
        ) = 0


        // =============================================
        // Eye Position
        // =============================================

        _EyeOffsetX (
            "Eye Offset X (mm)", Float
        ) = 0

        _EyeOffsetY (
            "Eye Offset Y (mm)", Float
        ) = 0


        // =============================================
        // Display Region
        // (Offset X, Offset Y, Width, Height)
        // =============================================

        _DisplayUVRect (
            "Physical Display UV Rect", Vector
        ) = (0, 0, 1, 1)

        _PlaneUVRect (
            "Virtual Plane UV Rect", Vector
        ) = (0, 0, 1, 1)
    }


    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        ZTest Always

        Blend SrcAlpha OneMinusSrcAlpha


        Pass
        {
            CGPROGRAM

            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"


            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            float _ShiftPixels;
            float _PreviewMode;

            float _GuardBandPixels;
            float _GuardBandPixelsY;

            fixed4 _OutOfRangeColor;
            float _FadeAmount;

            float _CurvedCorrection;
            float _CurveRadius;
            float _ChordWidth;
            float _ViewingDistance;
            float _DisplayHeight;

            float _VirtualPlaneWidth;
            float _VirtualPlaneHeight;

            float _EyeOffsetX;
            float _EyeOffsetY;

            float4 _DisplayUVRect;
            float4 _PlaneUVRect;


            // =========================================
            // Vertex Input
            // =========================================

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };


            // =========================================
            // Vertex -> Fragment
            // =========================================

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;

                // x: Curve radius
                // y: Viewing distance
                // z: Half angle
                // w: Display height
                float4 curveParams : TEXCOORD1;

                // x: 1 / Virtual plane width
                // y: 1 / Virtual plane height
                // z: Eye offset X
                // w: Eye offset Y
                float4 planeParams : TEXCOORD2;
            };


            // =========================================
            // Vertex Shader
            // =========================================

            v2f vert(appdata input)
            {
                v2f output;

                output.vertex =
                    UnityObjectToClipPos(input.vertex);

                output.uv = input.uv;
                output.color = input.color;


                // -------------------------------------
                // Display geometry
                // -------------------------------------

                float R = max(_CurveRadius, 0.001);
                float D = max(_ViewingDistance, 0.001);

                float halfAngle = asin(
                    clamp(
                        _ChordWidth / (2.0 * R),
                        0.0,
                        0.999999
                    )
                );

                float arcWidth = max(
                    2.0 * R * halfAngle,
                    0.001
                );


                // -------------------------------------
                // Physical display height
                //
                // Auto: assume square pixels.
                // Resolution: 3440 x 1440
                // -------------------------------------

                float H =
                    _DisplayHeight > 0.0
                    ? _DisplayHeight
                    : arcWidth * (1440.0 / 3440.0);


                // -------------------------------------
                // Virtual plane dimensions
                //
                // Auto: same dimensions as the
                // unrolled cylindrical display.
                // -------------------------------------

                float Wp =
                    _VirtualPlaneWidth > 0.0
                    ? _VirtualPlaneWidth
                    : arcWidth;

                float Hp =
                    _VirtualPlaneHeight > 0.0
                    ? _VirtualPlaneHeight
                    : H;


                // -------------------------------------
                // Pass precomputed parameters
                // -------------------------------------

                output.curveParams = float4(
                    R,
                    D,
                    halfAngle,
                    H
                );

                output.planeParams = float4(
                    1.0 / max(Wp, 0.001),
                    1.0 / max(Hp, 0.001),
                    _EyeOffsetX,
                    _EyeOffsetY
                );

                return output;
            }


            // =========================================
            // Curved Display -> Virtual Plane
            //
            // X: Horizontal
            // Y: Vertical
            // Z: Depth
            //
            // Eye center:     (0, 0, 0)
            // Display center: (0, 0, D)
            // Virtual plane:  Z = D
            // =========================================

            float2 CurvedToPlaneUV(
                float2 uv,
                float4 curveParams,
                float4 planeParams
            )
            {
                float R = curveParams.x;
                float D = curveParams.y;

                float halfAngle = curveParams.z;
                float H = curveParams.w;

                float invWp = planeParams.x;
                float invHp = planeParams.y;

                float eyeX = planeParams.z;
                float eyeY = planeParams.w;


                // -------------------------------------
                // Local UV -> physical display UV
                // -------------------------------------

                float2 physicalUV =
                    _DisplayUVRect.xy +
                    uv * _DisplayUVRect.zw;


                // -------------------------------------
                // 1. Horizontal angle
                // -------------------------------------

                float theta =
                    (2.0 * physicalUV.x - 1.0)
                    * halfAngle;

                float sinTheta;
                float cosTheta;

                sincos(
                    theta,
                    sinTheta,
                    cosTheta
                );


                // -------------------------------------
                // 2. Cylindrical surface position
                // -------------------------------------

                float Xc =
                    R * sinTheta;

                float Yc =
                    (physicalUV.y - 0.5) * H;

                float Zc =
                    D - R + R * cosTheta;


                // -------------------------------------
                // 3. Ray-plane intersection
                //
                // E = (eyeX, eyeY, 0)
                // C = (Xc, Yc, Zc)
                //
                // P = E + t(C - E)
                // t = D / Zc
                // -------------------------------------

                float t =
                    D / max(Zc, 0.001);

                float Xp =
                    eyeX + t * (Xc - eyeX);

                float Yp =
                    eyeY + t * (Yc - eyeY);


                // -------------------------------------
                // 4. Virtual plane position -> UV
                // -------------------------------------

                float2 globalPlaneUV = float2(
                    Xp * invWp + 0.5,
                    Yp * invHp + 0.5
                );


                // -------------------------------------
                // 5. Global UV -> local image UV
                // -------------------------------------

                float2 planeUV =
                    (globalPlaneUV - _PlaneUVRect.xy)
                    / max(
                        _PlaneUVRect.zw,
                        float2(0.000001, 0.000001)
                    );

                return planeUV;
            }


            // =========================================
            // Experiment Fade
            // =========================================

            fixed4 ApplyExperimentFade(
                fixed4 inputColor
            )
            {
                float amount =
                    saturate(_FadeAmount);

                inputColor.rgb = lerp(
                    inputColor.rgb,
                    fixed3(0.0, 0.0, 0.0),
                    amount
                );

                inputColor.a = lerp(
                    inputColor.a,
                    1.0,
                    amount
                );

                return inputColor;
            }


            // =========================================
            // Invalid Image Settings
            // =========================================

            fixed4 GetOutOfRangeColor(
                fixed4 vertexColor,
                float previewEnabled
            )
            {
                fixed4 outColor =
                    _OutOfRangeColor;

                if (previewEnabled > 0.5)
                {
                    outColor.a *= vertexColor.a;
                }
                else
                {
                    outColor.a = 1.0;
                }

                return ApplyExperimentFade(outColor);
            }


            // =========================================
            // Fragment Shader
            // =========================================

            fixed4 frag(v2f input) : SV_Target
            {
                // -------------------------------------
                // Source image dimensions
                // -------------------------------------

                float sourceWidth =
                    _MainTex_TexelSize.z;

                float sourceHeight =
                    _MainTex_TexelSize.w;


                // -------------------------------------
                // Guard band
                // -------------------------------------

                float guardX =
                    max(_GuardBandPixels, 0.0);

                float guardY =
                    max(_GuardBandPixelsY, 0.0);

                float visibleWidth =
                    sourceWidth - 2.0 * guardX;

                float visibleHeight =
                    sourceHeight - 2.0 * guardY;


                float previewEnabled =
                    step(0.5, _PreviewMode);


                // Invalid image settings

                if (
                    visibleWidth <= 1.0 ||
                    visibleHeight <= 1.0
                )
                {
                    return GetOutOfRangeColor(
                        input.color,
                        previewEnabled
                    );
                }


                // -------------------------------------
                // 1. Curved display inverse mapping
                // -------------------------------------

                float2 logicalUV = input.uv;

                if (_CurvedCorrection > 0.5)
                {
                    logicalUV = CurvedToPlaneUV(
                        input.uv,
                        input.curveParams,
                        input.planeParams
                    );
                }


                // -------------------------------------
                // 2. Existing horizontal flip
                // -------------------------------------

                if (previewEnabled <= 0.5)
                {
                    logicalUV.x =
                        1.0 - logicalUV.x;
                }


                // -------------------------------------
                // 3. Horizontal shift on virtual plane
                // -------------------------------------

                float sourcePixelX =
                    guardX +
                    logicalUV.x * visibleWidth +
                    _ShiftPixels;

                float sourcePixelY =
                    guardY +
                    logicalUV.y * visibleHeight;


                // -------------------------------------
                // 4. Clamp to nearest edge pixel
                //
                // Extend the boundary color instead
                // of filling outside regions with black.
                // -------------------------------------

                sourcePixelX = clamp(
                    sourcePixelX,
                    0.5,
                    sourceWidth - 0.5
                );

                sourcePixelY = clamp(
                    sourcePixelY,
                    0.5,
                    sourceHeight - 0.5
                );


                // -------------------------------------
                // 5. Texture sampling
                // -------------------------------------

                float2 sampleUV = float2(
                    sourcePixelX / sourceWidth,
                    sourcePixelY / sourceHeight
                );

                fixed4 color = tex2D(
                    _MainTex,
                    sampleUV
                );


                // -------------------------------------
                // 6. Vertex color and alpha
                // -------------------------------------

                color.rgb *= input.color.rgb;

                if (previewEnabled > 0.5)
                {
                    color.a *= input.color.a;
                }
                else
                {
                    color.a = 1.0;
                }


                // -------------------------------------
                // 7. Experiment fade
                // -------------------------------------

                return ApplyExperimentFade(color);
            }

            ENDCG
        }
    }

    FallBack Off
}
