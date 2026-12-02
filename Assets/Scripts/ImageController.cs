using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class ImageController : MonoBehaviour
{
    // =========================================================
    // Initial Stereo Parameters JSON
    // =========================================================

    [Header("Initial Stereo Parameters")]
    [Tooltip("起動時に読み込む撮影条件JSON。未設定ならInspectorの値を使用します。")]
    [SerializeField] private TextAsset initialParameterJson;

    // Reads camera parameters only; shiftPixels in existing JSON is ignored.
    [System.Serializable]
    private class InitialParameterPreset
    {
        public int formatVersion;
        public float focalLength;
        public float baseline;
        public Vector3 stereoCameraPosition;
        public float stereoCameraRotationX;
        // Optional: older presets do not contain yaw.
        public float stereoCameraRotationY;
    }

    private void LoadInitialParameters()
    {
        if (initialParameterJson == null)
            return;

        try
        {
            // Preserve yaw if it is absent in an older preset.
            // Required values use NaN sentinels to reject unrelated JSON.
            var preset = new InitialParameterPreset
            {
                focalLength = float.NaN,
                baseline = float.NaN,
                stereoCameraPosition = new Vector3(float.NaN, float.NaN, float.NaN),
                stereoCameraRotationX = float.NaN,
                stereoCameraRotationY = stereoCameraRotationY
            };
            JsonUtility.FromJsonOverwrite(initialParameterJson.text, preset);

            Vector3 pos = preset.stereoCameraPosition;
            if (preset.formatVersion <= 0 ||
                !IsFiniteParameter(preset.focalLength) || preset.focalLength <= 0f ||
                !IsFiniteParameter(preset.baseline) || preset.baseline < 0f ||
                !IsFiniteParameter(pos.x) || !IsFiniteParameter(pos.y) ||
                !IsFiniteParameter(pos.z) ||
                !IsFiniteParameter(preset.stereoCameraRotationX) ||
                !IsFiniteParameter(preset.stereoCameraRotationY))
            {
                Debug.LogError("[ImageController] Invalid stereo parameter JSON: " +
                    initialParameterJson.name, this);
                return;
            }

            focalLength = preset.focalLength;
            baseline = preset.baseline;
            stereoCameraPosition = pos;
            stereoCameraRotationX = preset.stereoCameraRotationX;
            stereoCameraRotationY = preset.stereoCameraRotationY;

            // Shift is managed independently of the initial camera JSON.

            Debug.Log("[ImageController] Initial stereo parameters loaded: " +
                initialParameterJson.name, this);
        }
        catch (System.Exception ex)
        {
            Debug.LogError("[ImageController] Initial parameter load failed: " + ex.Message, this);
        }
    }

    private static bool IsFiniteParameter(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    // =========================================================
    // Materials
    // =========================================================

    [Header("Main Display Materials")]
    [SerializeField]
    private Material leftMaterial;

    [SerializeField]
    private Material rightMaterial;


    [Header("Preview Materials")]
    [SerializeField]
    private Material leftPreviewMaterial;

    [SerializeField]
    private Material rightPreviewMaterial;


    // =========================================================
    // Preview RawImages
    // =========================================================

    [Header("Preview RawImages")]
    [SerializeField]
    private RawImage leftPreviewRawImage;

    [SerializeField]
    private RawImage rightPreviewRawImage;


    // =========================================================
    // Experiment Fade
    // =========================================================

    [Header("Experiment Fade")]

    [Tooltip(
        "0 = 通常表示、1 = 完全に黒。\n" +
        "通常はRallyControllerから制御します。"
    )]
    [Range(0.0f, 1.0f)]
    [SerializeField]
    private float fadeAmount =
        0.0f;

    private Coroutine fadeCoroutine;

    public float FadeAmount =>
        fadeAmount;


    // =========================================================
    // Image Shift
    // =========================================================

    [Header("Image Shift")]

    [Tooltip(
        "最終的に描画へ適用するShift量 [pixel]。\n" +
        "Static / Dynamicの管理はDHITController側で行い、" +
        "ImageControllerは最終Shiftを受け取って描画へ反映する。"
    )]
    public float shiftPixels = 0.0f;

    /// <summary>
    /// 現在、実際の描画へ適用されている最終Shift [pixel]。
    /// 既存コード互換のためshiftPixels自体もpublicのまま残している。
    /// </summary>
    public float ShiftPixels =>
        shiftPixels;

    /// <summary>
    /// 最終Shiftを設定し、即座にMaterialへ反映する。
    /// 通常はDHITControllerから呼ぶ。
    /// </summary>
    public void SetShiftPixels(
        float value
    )
    {
        shiftPixels =
            value;

        ApplyImageShift();
    }


    // =========================================================
    // Guard Band
    // =========================================================

    [Header("Guard Band")]

    [Tooltip(
        "最終表示領域の左右に追加でレンダリングする幅[pixel]。\n" +
        "最大Shift以上にしてください。"
    )]
    [Min(0)]
    [SerializeField]
    private int guardBandPixels = 500;


    // =========================================================
    // Stereo Camera
    // =========================================================

    [Header("Stereo Camera Objects")]

    [Tooltip("左右Cameraを子に持つ親Transform")]
    [SerializeField]
    private Transform stereoCameraRoot;

    [SerializeField]
    private Camera leftCamera;

    [SerializeField]
    private Camera rightCamera;


    // =========================================================
    // Polar / Orbit Camera
    // =========================================================

    [Header("Polar / Orbit Camera")]

    [Tooltip(
        "極座標の中心。\n" +
        "ネット中心に配置したTransformを指定してください。"
    )]
    [SerializeField]
    private Transform orbitCenter;

    [Tooltip(
        "ネット中心からStereoCameraまでの距離 r [Unity Unit]"
    )]
    [Min(0.001f)]
    public float orbitRadius = 10.0f;

    [Tooltip(
        "ネット中心から見た仰角 Theta [deg]\n" +
        "0° = ネット中心と同じ高さ\n" +
        "正 = ネット中心より上"
    )]
    public float orbitThetaDeg = 0.0f;

    private float orbitAzimuthDeg =
        180.0f;

    private bool orbitInitialized;


    // =========================================================
    // Baseline
    // =========================================================

    [Header("Baseline [mm]")]

    [Min(0.0f)]
    public float baseline =
        100.0f;


    // =========================================================
    // Focal Length
    // =========================================================

    [Header("Focal Length [mm]")]

    [Min(0.1f)]
    public float focalLength =
        90.0f;


    // =========================================================
    // Stereo Camera Transform
    // =========================================================

    [Header("Stereo Camera Root Transform")]

    public Vector3 stereoCameraPosition =
        Vector3.zero;

    [Tooltip("StereoCamera親のPitch [deg]")]
    public float stereoCameraRotationX =
        0.0f;

    [Tooltip("StereoCamera親のYaw [deg]")]
    public float stereoCameraRotationY =
        0.0f;


    // =========================================================
    // Shader Property IDs
    // =========================================================

    private static readonly int ShiftPixelsProperty =
        Shader.PropertyToID("_ShiftPixels");

    private static readonly int GuardBandPixelsProperty =
        Shader.PropertyToID("_GuardBandPixels");

    private static readonly int PreviewModeProperty =
        Shader.PropertyToID("_PreviewMode");

    private static readonly int MainTextureProperty =
        Shader.PropertyToID("_MainTex");

    private static readonly int FadeAmountProperty =
        Shader.PropertyToID("_FadeAmount");


    // =========================================================
    // Original Camera Settings
    // =========================================================

    private RenderTexture originalLeftTexture;
    private RenderTexture originalRightTexture;

    private Vector2 originalLeftSensorSize;
    private Vector2 originalRightSensorSize;


    // =========================================================
    // Runtime Guard Band RenderTextures
    // =========================================================

    private RenderTexture leftGuardTexture;
    private RenderTexture rightGuardTexture;


    // =========================================================
    // Unity
    // =========================================================

    private void Reset()
    {
        stereoCameraRoot =
            transform;

        stereoCameraPosition =
            transform.localPosition;

        stereoCameraRotationX =
            NormalizeAngle(
                transform.localEulerAngles.x
            );

        stereoCameraRotationY =
            NormalizeAngle(
                transform.localEulerAngles.y
            );
    }

    private void Awake()
    {
        CacheOriginalCameraSettings();

        LoadInitialParameters();

        ApplyStereoCameraTransform();

        SynchronizePolarFromCartesian();
    }

    private void Start()
    {
        CreateGuardBandRenderTextures();

        ApplyTexturesToMaterials();

        // ApplyMaterialModes();

        ValidateMaterials();

        InvalidateAppliedParameters();
        ApplyAllParameters();

        ResetFade();
    }

    // Last applied values: exact comparisons preserve subpixel shift precision.
    private bool shiftApplied, fadeApplied, baselineApplied, focalApplied, poseApplied;
    private float appliedShift, appliedFade, appliedBaseline, appliedFocal;
    private int appliedGuardBand, appliedFocalGuardBand;
    private Vector3 appliedPosition;
    private float appliedPitch, appliedYaw;

    private void InvalidateAppliedParameters()
    {
        shiftApplied = fadeApplied = baselineApplied = focalApplied = poseApplied = false;
    }

    private void OnEnable()
    {
        InvalidateAppliedParameters();
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        // Inspector changes (including reference changes) are applied next Update.
        InvalidateAppliedParameters();
    }
#endif

    private void Update()
    {
        // ApplyMaterialModes();

        ApplyImageShift();

        ApplyBaseline();

        ApplyFocalLength();

        ApplyStereoCameraTransform();

        ApplyFade();
    }

    private void OnDestroy()
    {
        StopFadeCoroutine();

        RestoreOriginalCameraSettings();

        ReleaseGuardBandTextures();
    }


    // =========================================================
    // Experiment Fade
    // =========================================================

    public void SetFadeAmount(
        float amount
    )
    {
        fadeAmount =
            Mathf.Clamp01(
                amount
            );

        ApplyFade();
    }

    public void FadeOut(
        float duration
    )
    {
        StopFadeCoroutine();

        duration =
            Mathf.Max(
                0.0f,
                duration
            );

        if (duration <= 0.0f)
        {
            SetFadeAmount(
                1.0f
            );

            return;
        }

        fadeCoroutine =
            StartCoroutine(
                FadeRoutine(
                    fadeAmount,
                    1.0f,
                    duration
                )
            );
    }

    public void FadeIn(
        float duration
    )
    {
        StopFadeCoroutine();

        duration =
            Mathf.Max(
                0.0f,
                duration
            );

        if (duration <= 0.0f)
        {
            SetFadeAmount(
                0.0f
            );

            return;
        }

        fadeCoroutine =
            StartCoroutine(
                FadeRoutine(
                    fadeAmount,
                    0.0f,
                    duration
                )
            );
    }

    public void ResetFade()
    {
        StopFadeCoroutine();

        fadeAmount =
            0.0f;

        ApplyFade();
    }

    private IEnumerator FadeRoutine(
        float startAmount,
        float targetAmount,
        float duration
    )
    {
        float elapsed =
            0.0f;

        while (elapsed < duration)
        {
            elapsed +=
                Time.unscaledDeltaTime;

            float t =
                Mathf.Clamp01(
                    elapsed /
                    duration
                );

            fadeAmount =
                Mathf.Lerp(
                    startAmount,
                    targetAmount,
                    t
                );

            ApplyFade();

            yield return null;
        }

        fadeAmount =
            targetAmount;

        ApplyFade();

        fadeCoroutine =
            null;
    }

    private void StopFadeCoroutine()
    {
        if (fadeCoroutine == null)
        {
            return;
        }

        StopCoroutine(
            fadeCoroutine
        );

        fadeCoroutine =
            null;
    }

    private void ApplyFade()
    {
        if (fadeApplied && appliedFade.Equals(fadeAmount)) return;
        fadeApplied = true;
        appliedFade = fadeAmount;

        ApplyFadeToMaterial(
            leftMaterial
        );

        ApplyFadeToMaterial(
            rightMaterial
        );

        ApplyFadeToMaterial(
            leftPreviewMaterial
        );

        ApplyFadeToMaterial(
            rightPreviewMaterial
        );
    }

    private void ApplyFadeToMaterial(
        Material material
    )
    {
        if (material == null)
        {
            return;
        }

        if (
            !material.HasProperty(
                FadeAmountProperty
            )
        )
        {
            return;
        }

        material.SetFloat(
            FadeAmountProperty,
            fadeAmount
        );
    }


    // =========================================================
    // Initial Cache
    // =========================================================

    private void CacheOriginalCameraSettings()
    {
        if (leftCamera != null)
        {
            originalLeftTexture =
                leftCamera.targetTexture;

            originalLeftSensorSize =
                leftCamera.sensorSize;
        }

        if (rightCamera != null)
        {
            originalRightTexture =
                rightCamera.targetTexture;

            originalRightSensorSize =
                rightCamera.sensorSize;
        }
    }


    // =========================================================
    // Guard Band RenderTexture
    // =========================================================

    private void CreateGuardBandRenderTextures()
    {
        if (leftCamera == null ||
            rightCamera == null)
        {
            Debug.LogError(
                "LeftCamera / RightCamera が設定されていません。",
                this
            );

            return;
        }

        if (originalLeftTexture == null ||
            originalRightTexture == null)
        {
            Debug.LogError(
                "LeftCamera / RightCamera に" +
                "元のRenderTextureを設定してください。",
                this
            );

            return;
        }

        leftGuardTexture =
            CreateGuardTexture(
                originalLeftTexture,
                "LeftEye_GuardBand"
            );

        rightGuardTexture =
            CreateGuardTexture(
                originalRightTexture,
                "RightEye_GuardBand"
            );

        leftCamera.targetTexture =
            leftGuardTexture;

        rightCamera.targetTexture =
            rightGuardTexture;

        ApplyGuardBandSensorSize();
    }

    private RenderTexture CreateGuardTexture(
        RenderTexture source,
        string textureName
    )
    {
        RenderTextureDescriptor descriptor =
            source.descriptor;

        int visibleWidth =
            source.width;

        descriptor.width =
            visibleWidth +
            guardBandPixels * 2;

        descriptor.height =
            source.height;

        RenderTexture texture =
            new RenderTexture(
                descriptor
            );

        texture.name =
            textureName;

        texture.filterMode =
            FilterMode.Bilinear;

        texture.wrapMode =
            TextureWrapMode.Clamp;

        texture.Create();

        return texture;
    }


    // =========================================================
    // Sensor Size
    // =========================================================

    private void ApplyGuardBandSensorSize()
    {
        if (leftCamera != null &&
            originalLeftTexture != null)
        {
            float scale =
                GetOverscanScale(
                    originalLeftTexture.width
                );

            leftCamera.sensorSize =
                new Vector2(
                    originalLeftSensorSize.x *
                    scale,
                    originalLeftSensorSize.y
                );
        }

        if (rightCamera != null &&
            originalRightTexture != null)
        {
            float scale =
                GetOverscanScale(
                    originalRightTexture.width
                );

            rightCamera.sensorSize =
                new Vector2(
                    originalRightSensorSize.x *
                    scale,
                    originalRightSensorSize.y
                );
        }
    }

    private float GetOverscanScale(
        int visibleWidth
    )
    {
        if (visibleWidth <= 0)
        {
            return 1.0f;
        }

        float guardWidth =
            visibleWidth +
            guardBandPixels * 2.0f;

        return
            guardWidth /
            visibleWidth;
    }


    // =========================================================
    // Texture Assignment
    // =========================================================

    private void ApplyTexturesToMaterials()
    {
        if (leftMaterial != null &&
            leftGuardTexture != null)
        {
            leftMaterial.SetTexture(
                MainTextureProperty,
                leftGuardTexture
            );
        }

        if (rightMaterial != null &&
            rightGuardTexture != null)
        {
            rightMaterial.SetTexture(
                MainTextureProperty,
                rightGuardTexture
            );
        }

        if (leftPreviewMaterial != null &&
            leftGuardTexture != null)
        {
            leftPreviewMaterial.SetTexture(
                MainTextureProperty,
                leftGuardTexture
            );
        }

        if (rightPreviewMaterial != null &&
            rightGuardTexture != null)
        {
            rightPreviewMaterial.SetTexture(
                MainTextureProperty,
                rightGuardTexture
            );
        }

        if (leftPreviewRawImage != null &&
            leftGuardTexture != null)
        {
            leftPreviewRawImage.texture =
                leftGuardTexture;
        }

        if (rightPreviewRawImage != null &&
            rightGuardTexture != null)
        {
            rightPreviewRawImage.texture =
                rightGuardTexture;
        }
    }


    // =========================================================
    // Preview / Wheatstone Mode
    // =========================================================

    private void ApplyMaterialModes()
    {
        SetMaterialMode(
            leftMaterial,
            false
        );

        SetMaterialMode(
            rightMaterial,
            false
        );

        SetMaterialMode(
            leftPreviewMaterial,
            true
        );

        SetMaterialMode(
            rightPreviewMaterial,
            true
        );
    }

    private void SetMaterialMode(
        Material material,
        bool previewMode
    )
    {
        if (material == null)
        {
            return;
        }

        material.SetFloat(
            PreviewModeProperty,
            previewMode
                ? 1.0f
                : 0.0f
        );

        material.SetInt(
            GuardBandPixelsProperty,
            guardBandPixels
        );
    }


    // =========================================================
    // Material Validation
    // =========================================================

    private void ValidateMaterials()
    {
        if (leftMaterial != null &&
            leftPreviewMaterial != null &&
            leftMaterial == leftPreviewMaterial)
        {
            Debug.LogError(
                "Left Material と Left Preview Material に" +
                "同じMaterialが設定されています。\n" +
                "Main用とPreview用は別Materialにしてください。",
                this
            );
        }

        if (rightMaterial != null &&
            rightPreviewMaterial != null &&
            rightMaterial == rightPreviewMaterial)
        {
            Debug.LogError(
                "Right Material と Right Preview Material に" +
                "同じMaterialが設定されています。\n" +
                "Main用とPreview用は別Materialにしてください。",
                this
            );
        }
    }


    // =========================================================
    // Image Shift
    // =========================================================

    private void ApplyImageShift()
    {
        bool shiftChanged = !shiftApplied || !appliedShift.Equals(shiftPixels);
        bool guardChanged = !shiftApplied || appliedGuardBand != guardBandPixels;
        if (!shiftChanged && !guardChanged) return;

        ApplyShiftToMaterial(leftMaterial, shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(rightMaterial, -shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(leftPreviewMaterial, shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(rightPreviewMaterial, -shiftPixels, shiftChanged, guardChanged);

        appliedShift = shiftPixels;
        appliedGuardBand = guardBandPixels;
        shiftApplied = true;
    }

    private void ApplyShiftToMaterial(Material material, float shift, bool shiftChanged, bool guardChanged)
    {
        if (material == null) return;
        if (shiftChanged) material.SetFloat(ShiftPixelsProperty, shift);
        if (guardChanged) material.SetInt(GuardBandPixelsProperty, guardBandPixels);
    }


    // =========================================================
    // Baseline
    // =========================================================

    private void ApplyBaseline()
    {
        if (leftCamera == null ||
            rightCamera == null)
        {
            return;
        }

        if (baselineApplied && appliedBaseline.Equals(baseline)) return;
        baselineApplied = true;
        appliedBaseline = baseline;

        float halfBaseline =
            baseline *
            0.5f *
            0.001f;

        Vector3 leftPosition =
            leftCamera
                .transform
                .localPosition;

        leftPosition.x =
            -halfBaseline;

        leftCamera
            .transform
            .localPosition =
                leftPosition;

        Vector3 rightPosition =
            rightCamera
                .transform
                .localPosition;

        rightPosition.x =
            halfBaseline;

        rightCamera
            .transform
            .localPosition =
                rightPosition;
    }


    // =========================================================
    // Focal Length
    // =========================================================

    private void ApplyFocalLength()
    {
        if (focalApplied && appliedFocal.Equals(focalLength) &&
            appliedFocalGuardBand == guardBandPixels) return;
        focalApplied = true;
        appliedFocal = focalLength;
        appliedFocalGuardBand = guardBandPixels;

        if (leftCamera != null)
        {
            leftCamera.usePhysicalProperties =
                true;

            leftCamera.focalLength =
                focalLength;
        }

        if (rightCamera != null)
        {
            rightCamera.usePhysicalProperties =
                true;

            rightCamera.focalLength =
                focalLength;
        }

        ApplyGuardBandSensorSize();
    }


    // =========================================================
    // Stereo Camera Transform
    // =========================================================

    private void ApplyStereoCameraTransform()
    {
        if (stereoCameraRoot == null)
        {
            return;
        }

        if (poseApplied && appliedPosition.Equals(stereoCameraPosition) &&
            appliedPitch.Equals(stereoCameraRotationX) &&
            appliedYaw.Equals(stereoCameraRotationY)) return;

        poseApplied = true;
        appliedPosition = stereoCameraPosition;
        appliedPitch = stereoCameraRotationX;
        appliedYaw = stereoCameraRotationY;

        stereoCameraRoot.localPosition =
            stereoCameraPosition;

        Vector3 currentEulerAngles =
            stereoCameraRoot
                .localEulerAngles;

        currentEulerAngles.x =
            stereoCameraRotationX;

        currentEulerAngles.y =
            stereoCameraRotationY;

        stereoCameraRoot.localEulerAngles =
            currentEulerAngles;
    }


    // =========================================================
    // Cartesian Position Control
    // =========================================================

    public void SetStereoCameraPosition(
        Vector3 localPosition
    )
    {
        stereoCameraPosition =
            localPosition;

        ApplyStereoCameraTransform();

        SynchronizePolarFromCartesian();
    }

    public void SetStereoCameraPitch(
        float pitchDeg
    )
    {
        stereoCameraRotationX =
            pitchDeg;

        ApplyStereoCameraTransform();
    }


    // =========================================================
    // Polar Coordinate Control
    // =========================================================

    public void SetOrbitRadius(
        float radius
    )
    {
        if (!EnsureOrbitInitialized())
        {
            return;
        }

        orbitRadius =
            Mathf.Max(
                0.001f,
                radius
            );

        ApplyPolarToStereoCamera();
    }

    public void SetOrbitTheta(
        float thetaDeg
    )
    {
        if (!EnsureOrbitInitialized())
        {
            return;
        }

        orbitThetaDeg =
            NormalizeAngle(
                thetaDeg
            );

        ApplyPolarToStereoCamera();
    }

    public void SynchronizePolarFromCartesian()
    {
        if (stereoCameraRoot == null ||
            orbitCenter == null)
        {
            orbitInitialized =
                false;

            return;
        }

        Vector3 cameraWorldPosition =
            stereoCameraRoot.position;

        Vector3 offset =
            cameraWorldPosition -
            orbitCenter.position;

        float radius =
            offset.magnitude;

        if (radius <= 0.000001f)
        {
            orbitRadius =
                0.001f;

            orbitThetaDeg =
                0.0f;

            orbitInitialized =
                true;

            return;
        }

        orbitRadius =
            radius;

        float horizontalDistance =
            new Vector2(
                offset.x,
                offset.z
            ).magnitude;

        orbitThetaDeg =
            Mathf.Atan2(
                offset.y,
                horizontalDistance
            ) *
            Mathf.Rad2Deg;

        if (horizontalDistance >
            0.000001f)
        {
            orbitAzimuthDeg =
                Mathf.Atan2(
                    offset.x,
                    offset.z
                ) *
                Mathf.Rad2Deg;
        }

        orbitInitialized =
            true;
    }

    private void ApplyPolarToStereoCamera()
    {
        if (stereoCameraRoot == null ||
            orbitCenter == null)
        {
            return;
        }

        float radius =
            Mathf.Max(
                orbitRadius,
                0.001f
            );

        float thetaRad =
            orbitThetaDeg *
            Mathf.Deg2Rad;

        float azimuthRad =
            orbitAzimuthDeg *
            Mathf.Deg2Rad;

        float horizontalRadius =
            radius *
            Mathf.Cos(
                thetaRad
            );

        float verticalOffset =
            radius *
            Mathf.Sin(
                thetaRad
            );

        Vector3 offset =
            new Vector3(
                horizontalRadius *
                Mathf.Sin(
                    azimuthRad
                ),
                verticalOffset,
                horizontalRadius *
                Mathf.Cos(
                    azimuthRad
                )
            );

        Vector3 targetWorldPosition =
            orbitCenter.position +
            offset;

        stereoCameraRoot.position =
            targetWorldPosition;

        stereoCameraPosition =
            stereoCameraRoot.localPosition;

        LookAtOrbitCenter();
        poseApplied = false;

        orbitInitialized =
            true;
    }


    // =========================================================
    // Look At Net Center
    // =========================================================

    private void LookAtOrbitCenter()
    {
        if (stereoCameraRoot == null ||
            orbitCenter == null)
        {
            return;
        }

        Vector3 direction =
            orbitCenter.position -
            stereoCameraRoot.position;

        if (
            direction.sqrMagnitude <=
            0.00000001f
        )
        {
            return;
        }

        Vector3 forward =
            direction.normalized;

        Vector3 up =
            Vector3.up;

        if (
            Mathf.Abs(
                Vector3.Dot(
                    forward,
                    up
                )
            ) >
            0.999f
        )
        {
            up =
                Vector3.forward;
        }

        stereoCameraRoot.rotation =
            Quaternion.LookRotation(
                forward,
                up
            );

        Vector3 localEuler =
            stereoCameraRoot.localEulerAngles;

        stereoCameraRotationX =
            NormalizeAngle(
                localEuler.x
            );

        stereoCameraRotationY =
            NormalizeAngle(
                localEuler.y
            );
    }


    // =========================================================
    // Orbit initialization
    // =========================================================

    private bool EnsureOrbitInitialized()
    {
        if (stereoCameraRoot == null)
        {
            Debug.LogWarning(
                "Stereo Camera Root が設定されていません。",
                this
            );

            return false;
        }

        if (orbitCenter == null)
        {
            Debug.LogWarning(
                "Polar / Orbit Camera の Orbit Center に" +
                "ネット中心Transformを設定してください。",
                this
            );

            return false;
        }

        if (!orbitInitialized)
        {
            SynchronizePolarFromCartesian();
        }

        return orbitInitialized;
    }


    // =========================================================
    // Court Change
    // =========================================================

    public void ToggleCourt()
    {
        Vector3 position =
            stereoCameraPosition;

        position.z =
            -position.z;

        stereoCameraPosition =
            position;

        stereoCameraRotationY =
            NormalizeAngle(
                stereoCameraRotationY +
                180.0f
            );

        ApplyStereoCameraTransform();

        SynchronizePolarFromCartesian();

        Debug.Log(
            "[ImageController] Court Changed\n" +
            $"Position Z = {stereoCameraPosition.z:F3}\n" +
            $"Rotation Y = {stereoCameraRotationY:F1} deg",
            this
        );
    }


    // =========================================================
    // Apply All
    // =========================================================

    private void ApplyAllParameters()
    {
        // ApplyMaterialModes();

        ApplyImageShift();

        ApplyBaseline();

        ApplyFocalLength();

        ApplyStereoCameraTransform();

        ApplyFade();
    }


    // =========================================================
    // Restore
    // =========================================================

    private void RestoreOriginalCameraSettings()
    {
        if (leftCamera != null)
        {
            leftCamera.targetTexture =
                originalLeftTexture;

            leftCamera.sensorSize =
                originalLeftSensorSize;
        }

        if (rightCamera != null)
        {
            rightCamera.targetTexture =
                originalRightTexture;

            rightCamera.sensorSize =
                originalRightSensorSize;
        }
    }


    // =========================================================
    // Release Runtime Textures
    // =========================================================

    private void ReleaseGuardBandTextures()
    {
        if (leftGuardTexture != null)
        {
            leftGuardTexture.Release();

            Destroy(
                leftGuardTexture
            );

            leftGuardTexture =
                null;
        }

        if (rightGuardTexture != null)
        {
            rightGuardTexture.Release();

            Destroy(
                rightGuardTexture
            );

            rightGuardTexture =
                null;
        }
    }


    // =========================================================
    // Utility
    // =========================================================

    private static float NormalizeAngle(
        float angle
    )
    {
        angle %=
            360.0f;

        if (angle > 180.0f)
        {
            angle -=
                360.0f;
        }

        if (angle <= -180.0f)
        {
            angle +=
                360.0f;
        }

        return angle;
    }
}