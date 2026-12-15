
Shader "Custom/ImageController"
{
    Properties
    {
        [MainTexture]
        _MainTex ("Texture", 2D) = "white" {}
        [HideInInspector] _StaticBackgroundTex ("Static background", 2D) = "black" {}
        [HideInInspector] _UseStaticComposite ("Use Static Composite", Float) = 0

        _ShiftPixels (
            "Horizontal Shift Pixels", Float
        ) = 0

        [Toggle]
        _PreviewMode (
            "Preview Mode", Float
        ) = 0

        // RawImage output orientation. Preserve legacy mirror by default.
        [Toggle] _MirrorX ("Mirror X (Eye Output Only)", Float) = 1
        [Toggle] _FlipY ("Flip Y (Source Image)", Float) = 0

        [HideInInspector] _SupersamplingScale ("Internal Resolution Scale", Float) = 1
        [HideInInspector] _SupersampleOutput ("Filter Output Pixel Footprint", Float) = 1
        [HideInInspector] _UseCurvedUvLut ("Use Curved UV LUT", Float) = 0
        [HideInInspector] _CurvedUvLut ("Curved UV Coefficients", 2D) = "white" {}
        [HideInInspector] _CurvedUvLutSize ("Curved UV LUT Width", Float) = 1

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
            "CanUseSpriteAtlas" = "False"
        }

        Cull Off
        ZWrite Off
        // Full-screen RawImage must not be occluded by scene depth.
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
            sampler2D _StaticBackgroundTex;
            float _UseStaticComposite;

            float _ShiftPixels;
            float _PreviewMode;
            float _MirrorX;
            float _FlipY;

            float _SupersamplingScale;
            float _SupersampleOutput;
            float _UseCurvedUvLut;
            sampler2D _CurvedUvLut;
            float _CurvedUvLutSize;
            float _GuardBandPixels;
            float _GuardBandPixelsY;

            float4 _OutOfRangeColor;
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
                float4 color : COLOR;
            };


            // =========================================
            // Vertex -> Fragment
            // =========================================

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;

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

            float4 ApplyExperimentFade(
                float4 inputColor
            )
            {
                float amount =
                    saturate(_FadeAmount);

                inputColor.rgb = lerp(
                    inputColor.rgb,
                    float3(0.0, 0.0, 0.0),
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

            float4 GetOutOfRangeColor(
                float4 vertexColor,
                float previewEnabled
            )
            {
                float4 outColor =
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


            // Opaque dynamic stimuli on a transparent-black target. Composite at
            // texel centers before interpolation at edges (avoids background halos).
            // No static-vs-dynamic depth comparison: pilot for non-occluding stimuli.
            float4 CompositeAtCenter(float2 uv)
            {
                float4 d = tex2Dlod(_MainTex, float4(uv, 0, 0));
                float4 bg = tex2Dlod(_StaticBackgroundTex, float4(uv, 0, 0));
                return float4(d.rgb + bg.rgb * (1.0 - d.a), d.a + bg.a * (1.0 - d.a));
            }

            float4 SampleOutputTap(float2 uv, float2 uvMin, float2 uvMax)
            {
                uv = clamp(uv, uvMin, uvMax);
                float4 d = tex2Dlod(_MainTex, float4(uv, 0, 0));
                [branch] if (_UseStaticComposite < 0.5) return d;
                [branch] if (d.a <= 0.0) return tex2Dlod(_StaticBackgroundTex, float4(uv, 0, 0));
                [branch] if (d.a >= 1.0) return d;
                float2 size = _MainTex_TexelSize.zw;
                float2 pix = uv * size - 0.5;
                float2 cell = floor(pix);
                float2 f = frac(pix);
                float2 p00 = (cell + 0.5) / size;
                float2 stepUV = 1.0 / size;
                float4 c00 = CompositeAtCenter(clamp(p00, uvMin, uvMax));
                float4 c10 = CompositeAtCenter(clamp(p00 + float2(stepUV.x, 0), uvMin, uvMax));
                float4 c01 = CompositeAtCenter(clamp(p00 + float2(0, stepUV.y), uvMin, uvMax));
                float4 c11 = CompositeAtCenter(clamp(p00 + stepUV, uvMin, uvMax));
                return lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);
            }

            float4 SampleGrid2(float2 uv, float2 dx, float2 dy, float2 uvMin, float2 uvMax)
            {
                float4 sum = float4(0.0, 0.0, 0.0, 0.0);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 2.0 - 0.5) + dy * ((0.0 + 0.5) / 2.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 2.0 - 0.5) + dy * ((0.0 + 0.5) / 2.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 2.0 - 0.5) + dy * ((1.0 + 0.5) / 2.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 2.0 - 0.5) + dy * ((1.0 + 0.5) / 2.0 - 0.5), uvMin, uvMax);
                return sum * (1.0 / 4.0);
            }

            float4 SampleGrid3(float2 uv, float2 dx, float2 dy, float2 uvMin, float2 uvMax)
            {
                float4 sum = float4(0.0, 0.0, 0.0, 0.0);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 3.0 - 0.5) + dy * ((0.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 3.0 - 0.5) + dy * ((0.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 3.0 - 0.5) + dy * ((0.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 3.0 - 0.5) + dy * ((1.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 3.0 - 0.5) + dy * ((1.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 3.0 - 0.5) + dy * ((1.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 3.0 - 0.5) + dy * ((2.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 3.0 - 0.5) + dy * ((2.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 3.0 - 0.5) + dy * ((2.0 + 0.5) / 3.0 - 0.5), uvMin, uvMax);
                return sum * (1.0 / 9.0);
            }

            float4 SampleGrid4(float2 uv, float2 dx, float2 dy, float2 uvMin, float2 uvMax)
            {
                float4 sum = float4(0.0, 0.0, 0.0, 0.0);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 4.0 - 0.5) + dy * ((0.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 4.0 - 0.5) + dy * ((0.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 4.0 - 0.5) + dy * ((0.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((3.0 + 0.5) / 4.0 - 0.5) + dy * ((0.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 4.0 - 0.5) + dy * ((1.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 4.0 - 0.5) + dy * ((1.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 4.0 - 0.5) + dy * ((1.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((3.0 + 0.5) / 4.0 - 0.5) + dy * ((1.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 4.0 - 0.5) + dy * ((2.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 4.0 - 0.5) + dy * ((2.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 4.0 - 0.5) + dy * ((2.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((3.0 + 0.5) / 4.0 - 0.5) + dy * ((2.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((0.0 + 0.5) / 4.0 - 0.5) + dy * ((3.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((1.0 + 0.5) / 4.0 - 0.5) + dy * ((3.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((2.0 + 0.5) / 4.0 - 0.5) + dy * ((3.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                sum += SampleOutputTap(uv + dx * ((3.0 + 0.5) / 4.0 - 0.5) + dy * ((3.0 + 0.5) / 4.0 - 0.5), uvMin, uvMax);
                return sum * (1.0 / 16.0);
            }

            // =========================================
            // Fragment Shader
            // =========================================

            float4 frag(v2f input) : SV_Target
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

                // All script parameters are in native display pixels.
                float ssaa = clamp(_SupersamplingScale, 1.0, 4.0);
                float guardX =
                    max(_GuardBandPixels, 0.0) * ssaa;

                float guardY =
                    max(_GuardBandPixelsY, 0.0) * ssaa;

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
                    if (_UseCurvedUvLut > 0.5)
                    {
                        // Cylindrical mapping is separable: x = a(u), y = b(u)*v+c(u).
                        // LUT includes both endpoints; sample at texel centres.
                        float lutU = (input.uv.x * (_CurvedUvLutSize - 1.0) + 0.5)
                                     / _CurvedUvLutSize;
                        float3 coeff = tex2Dlod(_CurvedUvLut, float4(lutU, 0.5, 0.0, 0.0)).rgb;
                        logicalUV = float2(coeff.x, coeff.y * input.uv.y + coeff.z);
                    }
                    else
                    {
                        logicalUV = CurvedToPlaneUV(input.uv, input.curveParams, input.planeParams);
                    }
                }


                // -------------------------------------
                // 2. Output orientation (legacy mirror by default)
                // -------------------------------------

                if (previewEnabled <= 0.5 && _MirrorX > 0.5)
                {
                    logicalUV.x = 1.0 - logicalUV.x;
                }

                // Optional source orientation correction, per material.
                if (_FlipY > 0.5)
                {
                    logicalUV.y = 1.0 - logicalUV.y;
                }


                // -------------------------------------
                // 3. Horizontal shift on virtual plane
                // -------------------------------------

                float sourcePixelX =
                    guardX +
                    logicalUV.x * visibleWidth +
                    _ShiftPixels * ssaa;

                float sourcePixelY =
                    guardY +
                    logicalUV.y * visibleHeight;


                // -------------------------------------
                // 4-5. Sample the footprint of one output pixel.
                // Derivatives are taken BEFORE edge clamping, so curvature,
                // mirror, and viewport scaling are included in the footprint.
                // All taps are averaged in Unity's working color space.
                // Set Project Color Space = Linear for linear-light averaging.
                // -------------------------------------
                float2 sourceSize = float2(sourceWidth, sourceHeight);
                float2 sampleUV = float2(sourcePixelX, sourcePixelY) / sourceSize;
                float2 dx = ddx(sampleUV);
                float2 dy = ddy(sampleUV);
                float2 uvMin = 0.5 / sourceSize;
                float2 uvMax = 1.0 - uvMin;
                float4 color;
                // Uniform material settings. Each mode has a fixed sample count.
                [branch] if (_SupersampleOutput < 0.5 || ssaa < 1.5)
                    color = SampleOutputTap(sampleUV, uvMin, uvMax);
                else if (ssaa < 2.5)
                    color = SampleGrid2(sampleUV, dx, dy, uvMin, uvMax);
                else if (ssaa < 3.5)
                    color = SampleGrid3(sampleUV, dx, dy, uvMin, uvMax);
                else
                    color = SampleGrid4(sampleUV, dx, dy, uvMin, uvMax);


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
