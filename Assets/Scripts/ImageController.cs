using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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

    [Header("Main Output RawImages (optional, recommended)")]
    [SerializeField] private RawImage leftOutputRawImage;
    [SerializeField] private RawImage rightOutputRawImage;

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
        "最終的に描画へ適用する片眼Shift量 [native display pixel]。\n" +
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

    // All public shift/disparity values remain in native display pixels.
    // Quality settings are applied once at startup (change outside Play Mode).
    public enum SupersamplingMode { Off = 1, X2 = 2, X3 = 3, X4 = 4 }
    public enum MsaaMode { Off = 1, X2 = 2, X4 = 4, X8 = 8 }

    [Header("Rendering Quality (applied at startup)")]
    [Tooltip("Linear resolution multiplier for both stereo render textures.")]
    [SerializeField] private SupersamplingMode supersampling = SupersamplingMode.X2;
    [Tooltip("MSAA samples per internal pixel. Start with Off when using SSAA.")]
    [SerializeField] private MsaaMode msaa = MsaaMode.Off;
    [Tooltip("Use the SSAA output filter in experimenter previews as well.")]
    [SerializeField] private bool supersamplePreview = false;

    [Tooltip("Precompute fixed curved-display UV coefficients at startup. Disable to compare against the original analytic mapping. Restart Play Mode after changing display geometry.")]
    [SerializeField] private bool useCurvedUvLut = true;
    private const int CurvedUvLutResolution = 8192;
    private readonly System.Collections.Generic.Dictionary<Material, Texture2D> curvedUvLuts =
        new System.Collections.Generic.Dictionary<Material, Texture2D>();

    private int activeGuardBandPixels;
    public int EffectiveSupersamplingScale { get; private set; } = 1;
    public int EffectiveMsaaSamples { get; private set; } = 1;
    public bool RenderingQualityReady { get; private set; }

    // Width for f_px = width/2 * |m00|, including guard band but NOT SSAA.
    // Divide only our runtime textures, not unrelated cameras or original RTs.
    public double GetDisplayEquivalentImageWidth(Camera camera)
    {
        if (camera == null) return 0.0;
        RenderTexture target = camera.targetTexture;
        if (target == null) return camera.pixelWidth;
        bool isOurTexture = target == leftGuardTexture || target == rightGuardTexture;
        return (double)target.width / (isOurTexture ? EffectiveSupersamplingScale : 1);
    }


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

    private static readonly int SupersamplingScaleProperty =
        Shader.PropertyToID("_SupersamplingScale");
    private static readonly int OutputFilterProperty =
        Shader.PropertyToID("_SupersampleOutput");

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
    private bool originalLeftAllowMsaa, originalRightAllowMsaa;
    private bool originalLeftAllowDynamicResolution, originalRightAllowDynamicResolution;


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
        StopStaticBackgroundCache();

        // ApplyMaterialModes();

        ValidateMaterials();
        BuildCurvedUvLuts();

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

    private void LateUpdate()
    {
        UpdateStaticBackgroundCache();
    }

    private void OnDisable()
    {
        StopStaticBackgroundCache();
    }

    private void OnDestroy()
    {
        StopStaticBackgroundCache();
        StopFadeCoroutine();

        RestoreOriginalCameraSettings();

        ReleaseGuardBandTextures();
        ReleaseCurvedUvLuts();
    }


    // =========================================================
    // URP fixed-background cache (opaque, non-occluding pilot)
    // =========================================================
    [Header("Static Background Optimization")]
    [Tooltip("URP: cache static color once; render dynamic opaque stimuli separately. No cross-layer depth test.")]
    [SerializeField] private bool cacheStaticBackground = false;
    [Tooltip("Explicit opt-in: the dynamic objects must not be occluded by static objects. For validation only until image equivalence is verified.")]
    [SerializeField] private bool allowUnoccludedComposite = false;
    [Tooltip("Moving or visibility-changing renderers. If Nothing, use DynamicStimulus.")]
    [SerializeField] private LayerMask dynamicStimulusLayers;

    public bool StaticBackgroundCacheActive => cachedLeft != null && cachedRight != null;
    private bool staticBackgroundDirty = true;
    private int cachedDynamicMask;
    private CachedEye cachedLeft, cachedRight;

    private sealed class CachedEye
    {
        public Camera camera;
        public RenderTexture output, color;
        public bool originallyEnabled, captured;
        public Matrix4x4 view, projection;
        public Color clearColor;
        public CameraClearFlags clearFlags;
        public int cullingMask;
        public readonly UniversalRenderPipeline.SingleCameraRequest request = new UniversalRenderPipeline.SingleCameraRequest();
    }

    [ContextMenu("Rebuild Static Background")]
    public void InvalidateStaticBackground() => staticBackgroundDirty = true;

    private int ResolveDynamicStimulusMask()
    {
        int mask = dynamicStimulusLayers.value;
        if (mask == 0) mask = LayerMask.GetMask("DynamicStimulus");
        if (mask == 0) throw new System.InvalidOperationException("Assign the DynamicStimulus layer.");
        return mask;
    }

    private static void ValidateCacheCamera(Camera camera, RenderTexture output, int dynamicMask)
    {
        if (camera == null || output == null || !output.IsCreated() || !camera.gameObject.activeInHierarchy)
            throw new System.InvalidOperationException("Missing active stereo camera or runtime RT.");
        var data = camera.GetUniversalAdditionalCameraData();
        if (data.renderType != CameraRenderType.Base || (data.cameraStack != null && data.cameraStack.Count != 0))
            throw new System.InvalidOperationException(camera.name + ": use Base camera without camera stacking.");
        if (camera.allowHDR || data.renderPostProcessing || data.antialiasing != AntialiasingMode.None)
            throw new System.InvalidOperationException(camera.name + ": disable HDR, post-processing and camera AA.");
        if (camera.rect != new Rect(0f, 0f, 1f, 1f) || camera.allowDynamicResolution)
            throw new System.InvalidOperationException(camera.name + ": use full viewport and no dynamic resolution.");
        if (camera.clearFlags != CameraClearFlags.Skybox && camera.clearFlags != CameraClearFlags.SolidColor)
            throw new System.InvalidOperationException(camera.name + ": use Skybox or Solid Color.");
        if (output.antiAliasing != 1 || output.depth < 16 ||
            !UnityEngine.Experimental.Rendering.GraphicsFormatUtility.HasAlphaChannel(output.graphicsFormat))
            throw new System.InvalidOperationException(camera.name + ": use MSAA Off, a depth buffer, and an RGBA color format with alpha.");
        if ((camera.cullingMask & dynamicMask) == 0 || (camera.cullingMask & ~dynamicMask) == 0)
            throw new System.InvalidOperationException(camera.name + ": Culling Mask must include static and dynamic layers.");
    }

    private CachedEye CreateCachedEye(Camera camera, RenderTexture output)
    {
        var eye = new CachedEye { camera = camera, output = output, originallyEnabled = camera.enabled };
        try
        {
            eye.color = CreateGuardTexture(output.descriptor, camera.name + "_URP_StaticColor");
            eye.request.destination = eye.color;
            if (!RenderPipeline.SupportsRenderRequest(camera, eye.request))
                throw new System.InvalidOperationException(camera.name + ": URP SingleCameraRequest unsupported.");
            return eye;
        }
        catch { ReleaseCachedEye(eye); throw; }
    }

    private static void BindCacheMaterial(Material material, RenderTexture background)
    {
        if (material == null) return;
        if (!material.HasProperty("_UseStaticComposite") || !material.HasProperty("_StaticBackgroundTex"))
        {
            if (background != null) throw new System.InvalidOperationException("Replace ImageController.shader with the URP cache version.");
            return;
        }
        material.SetTexture("_StaticBackgroundTex", background);
        material.SetFloat("_UseStaticComposite", background != null ? 1f : 0f);
    }

    private void StartStaticBackgroundCache(int dynamicMask)
    {
        if (!allowUnoccludedComposite)
            throw new System.InvalidOperationException("Enable Allow Unoccluded Composite only if the dynamic stimuli never need static-scene occlusion.");
        if (!RenderingQualityReady || EffectiveMsaaSamples != 1)
            throw new System.InvalidOperationException("Rendering quality must be ready and MSAA Off.");
        var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (asset == null || Mathf.Abs(asset.renderScale - 1f) > 0.00001f)
            throw new System.InvalidOperationException("URP asset with Render Scale = 1 is required.");
        if (leftCamera == null || rightCamera == null || !leftCamera.enabled || !rightCamera.enabled)
            throw new System.InvalidOperationException("Enable both cameras before starting cache mode.");
        ValidateCacheCamera(leftCamera, leftGuardTexture, dynamicMask);
        ValidateCacheCamera(rightCamera, rightGuardTexture, dynamicMask);
        var mats = new System.Collections.Generic.HashSet<Material>();
        foreach (Material m in new[] { leftMaterial, rightMaterial, leftPreviewMaterial, rightPreviewMaterial })
            if (m != null && !mats.Add(m)) throw new System.InvalidOperationException("Use separate materials for all output/preview images.");
        if (leftMaterial == null || rightMaterial == null)
            throw new System.InvalidOperationException("Assign both output materials.");
        cachedLeft = CreateCachedEye(leftCamera, leftGuardTexture);
        cachedRight = CreateCachedEye(rightCamera, rightGuardTexture);
        cachedDynamicMask = dynamicMask;
        leftCamera.enabled = rightCamera.enabled = false;
        staticBackgroundDirty = true;
        Debug.Log("[ImageController] URP background cache enabled. Opaque, non-occluding pilot; validate before data collection.", this);
    }

    private static bool NeedsStaticCapture(CachedEye eye)
    {
        Camera cam = eye.camera;
        return !eye.captured || !eye.view.Equals(cam.worldToCameraMatrix) ||
            !eye.projection.Equals(cam.projectionMatrix) || !eye.clearColor.Equals(cam.backgroundColor) ||
            eye.clearFlags != cam.clearFlags || eye.cullingMask != cam.cullingMask || !eye.color.IsCreated();
    }

    private static void RenderCachedPass(CachedEye eye, RenderTexture target, int mask, bool dynamicPass)
    {
        Camera cam = eye.camera;
        var data = cam.GetUniversalAdditionalCameraData();
        int oldMask = cam.cullingMask;
        CameraClearFlags oldFlags = cam.clearFlags;
        Color oldColor = cam.backgroundColor;
        bool oldShadows = data.renderShadows;
        RenderTexture oldTarget = cam.targetTexture;
        Matrix4x4 originalProjection = cam.projectionMatrix;
        try
        {
            cam.targetTexture = target;
            Matrix4x4 projection = cam.projectionMatrix;
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(projection[i] - originalProjection[i]) > 0.000001f)
                    throw new System.InvalidOperationException(cam.name + ": projection changed when binding cache target.");
            cam.cullingMask = mask;
            if (dynamicPass)
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.clear;
                data.renderShadows = false;
            }
            eye.request.destination = target;
            RenderPipeline.SubmitRenderRequest(cam, eye.request);
        }
        finally
        {
            cam.targetTexture = oldTarget;
            cam.cullingMask = oldMask;
            cam.clearFlags = oldFlags;
            cam.backgroundColor = oldColor;
            data.renderShadows = oldShadows;
        }
    }

    private static void CaptureStaticEye(CachedEye eye, int dynamicMask)
    {
        Camera cam = eye.camera;
        if (!eye.color.IsCreated() && !eye.color.Create()) throw new System.InvalidOperationException("Static RT creation failed.");
        RenderCachedPass(eye, eye.color, cam.cullingMask & ~dynamicMask, false);
        eye.view = cam.worldToCameraMatrix;
        eye.projection = cam.projectionMatrix;
        eye.clearColor = cam.backgroundColor;
        eye.clearFlags = cam.clearFlags;
        eye.cullingMask = cam.cullingMask;
        eye.captured = true;
    }

    private static void RenderDynamicEye(CachedEye eye, int dynamicMask)
    {
        // Reuse original runtime output RT: no full-frame background copy.
        RenderCachedPass(eye, eye.output, eye.camera.cullingMask & dynamicMask, true);
    }

    private void UpdateStaticBackgroundCache()
    {
        if (!cacheStaticBackground)
        {
            if (cachedLeft != null || cachedRight != null) StopStaticBackgroundCache();
            return;
        }
        try
        {
            if (!allowUnoccludedComposite) throw new System.InvalidOperationException("Unoccluded pilot not authorized.");
            int mask = ResolveDynamicStimulusMask();
            if (StaticBackgroundCacheActive && (mask != cachedDynamicMask || cachedLeft.camera != leftCamera ||
                cachedRight.camera != rightCamera || cachedLeft.output != leftGuardTexture || cachedRight.output != rightGuardTexture))
                StopStaticBackgroundCache();
            if (!StaticBackgroundCacheActive) StartStaticBackgroundCache(mask);
            ValidateCacheCamera(leftCamera, leftGuardTexture, mask);
            ValidateCacheCamera(rightCamera, rightGuardTexture, mask);
            leftCamera.enabled = rightCamera.enabled = false;
            if (staticBackgroundDirty || NeedsStaticCapture(cachedLeft) || NeedsStaticCapture(cachedRight))
            {
                CaptureStaticEye(cachedLeft, mask);
                CaptureStaticEye(cachedRight, mask);
                BindCacheMaterial(leftMaterial, cachedLeft.color);
                BindCacheMaterial(leftPreviewMaterial, cachedLeft.color);
                BindCacheMaterial(rightMaterial, cachedRight.color);
                BindCacheMaterial(rightPreviewMaterial, cachedRight.color);
                staticBackgroundDirty = false;
                Debug.Log("[ImageController] URP static color captured for both eyes.", this);
            }
            RenderDynamicEye(cachedLeft, mask);
            RenderDynamicEye(cachedRight, mask);
        }
        catch (System.Exception ex)
        {
            StopStaticBackgroundCache();
            cacheStaticBackground = false;
            Debug.LogError("[ImageController] URP cache FAILED; normal rendering restored. Do not collect data. " + ex.Message, this);
        }
    }

    private void StopStaticBackgroundCache()
    {
        BindCacheMaterial(leftMaterial, null);
        BindCacheMaterial(rightMaterial, null);
        BindCacheMaterial(leftPreviewMaterial, null);
        BindCacheMaterial(rightPreviewMaterial, null);
        ReleaseCachedEye(cachedLeft);
        ReleaseCachedEye(cachedRight);
        cachedLeft = cachedRight = null;
        staticBackgroundDirty = true;
    }

    private void ReleaseCachedEye(CachedEye eye)
    {
        if (eye == null) return;
        if (eye.camera != null)
        {
            eye.camera.targetTexture = eye.output;
            eye.camera.enabled = eye.originallyEnabled;
        }
        if (eye.color != null) { eye.color.Release(); Destroy(eye.color); }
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
            originalLeftAllowMsaa = leftCamera.allowMSAA;
            originalLeftAllowDynamicResolution = leftCamera.allowDynamicResolution;
        }

        if (rightCamera != null)
        {
            originalRightTexture =
                rightCamera.targetTexture;

            originalRightSensorSize =
                rightCamera.sensorSize;
            originalRightAllowMsaa = rightCamera.allowMSAA;
            originalRightAllowDynamicResolution = rightCamera.allowDynamicResolution;
        }
    }


    // =========================================================
    // Guard Band RenderTexture
    // =========================================================

    private void CreateGuardBandRenderTextures()
    {
        RenderingQualityReady = false;
        EffectiveSupersamplingScale = 1;
        EffectiveMsaaSamples = 1;
        activeGuardBandPixels = 0;

        try
        {
            if (leftCamera == null || rightCamera == null ||
                originalLeftTexture == null || originalRightTexture == null)
                throw new System.InvalidOperationException("Assign both stereo cameras and their original RenderTextures.");
            if (originalLeftTexture.width != originalRightTexture.width ||
                originalLeftTexture.height != originalRightTexture.height)
                throw new System.InvalidOperationException("Left/right native RenderTexture sizes must match.");

            int scale = Mathf.Clamp((int)supersampling, 1, 4);
            int requestedMsaa = (int)msaa;
            if (requestedMsaa != 1 && requestedMsaa != 2 && requestedMsaa != 4 && requestedMsaa != 8)
                throw new System.InvalidOperationException("Invalid MSAA sample count.");
            int guard = Mathf.Max(0, guardBandPixels);
            RenderTextureDescriptor leftDesc = MakeGuardDescriptor(originalLeftTexture, scale, guard, requestedMsaa);
            RenderTextureDescriptor rightDesc = MakeGuardDescriptor(originalRightTexture, scale, guard, requestedMsaa);

            // Do not silently change an experimental condition on unsupported hardware.
            int leftSupported = SystemInfo.GetRenderTextureSupportedMSAASampleCount(leftDesc);
            int rightSupported = SystemInfo.GetRenderTextureSupportedMSAASampleCount(rightDesc);
            if (requestedMsaa > 1 && (leftSupported < requestedMsaa || rightSupported < requestedMsaa))
                throw new System.InvalidOperationException($"MSAA {requestedMsaa}x unsupported (L={leftSupported}, R={rightSupported}). Select a lower value.");

            leftGuardTexture = CreateGuardTexture(leftDesc, "LeftEye_GuardBand_SSAA");
            rightGuardTexture = CreateGuardTexture(rightDesc, "RightEye_GuardBand_SSAA");
            if (leftGuardTexture.antiAliasing != requestedMsaa || rightGuardTexture.antiAliasing != requestedMsaa)
                throw new System.InvalidOperationException("Actual MSAA does not match requested MSAA.");

            EffectiveSupersamplingScale = scale;
            EffectiveMsaaSamples = requestedMsaa;
            activeGuardBandPixels = guard;
            leftCamera.allowMSAA = requestedMsaa > 1;
            rightCamera.allowMSAA = requestedMsaa > 1;
            leftCamera.allowDynamicResolution = false;
            rightCamera.allowDynamicResolution = false;
            leftCamera.targetTexture = leftGuardTexture;
            rightCamera.targetTexture = rightGuardTexture;
            ApplyGuardBandSensorSize();
            RenderingQualityReady = true;

            Debug.Log($"[ImageController] Native={originalLeftTexture.width}x{originalLeftTexture.height}, " +
                $"Render={leftDesc.width}x{leftDesc.height}, SSAA={scale}x, MSAA={requestedMsaa}x, " +
                $"Guard={guard}px/side, ColorSpace={QualitySettings.activeColorSpace}, " +
                $"RT format L={leftGuardTexture.graphicsFormat}, R={rightGuardTexture.graphicsFormat}.", this);
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
                Debug.LogWarning("[ImageController] Use Linear Color Space for linear-light interpolation. Current output averages in the working color space.", this);
        }
        catch (System.Exception ex)
        {
            // Restore the original pipeline for troubleshooting only. Never use this run for data collection.
            RestoreOriginalCameraSettings();
            ReleaseGuardBandTextures();
            EffectiveSupersamplingScale = 1;
            EffectiveMsaaSamples = 1;
            activeGuardBandPixels = 0;
            RenderingQualityReady = false;
            Debug.LogError("[ImageController] Rendering quality setup FAILED. Original textures restored; DO NOT run an experiment. " + ex.Message, this);
        }
    }

    private static RenderTextureDescriptor MakeGuardDescriptor(RenderTexture source, int scale, int guard, int samples)
    {
        long width = ((long)source.width + 2L * guard) * scale;
        long height = (long)source.height * scale;
        if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
            throw new System.InvalidOperationException($"Requested texture {width}x{height} exceeds GPU maxTextureSize={SystemInfo.maxTextureSize}. Reduce SSAA or guard band.");
        RenderTextureDescriptor descriptor = source.descriptor;
        descriptor.width = (int)width;
        descriptor.height = (int)height;
        descriptor.msaaSamples = samples;
        descriptor.bindMS = false; // resolve before sampling in the display shader
        descriptor.useMipMap = false;
        descriptor.autoGenerateMips = false;
        descriptor.mipCount = 1;
        descriptor.useDynamicScale = false;
        descriptor.enableRandomWrite = false;
        descriptor.memoryless = RenderTextureMemoryless.None;
        return descriptor;
    }

    private RenderTexture CreateGuardTexture(RenderTextureDescriptor descriptor, string textureName)
    {
        RenderTexture texture = new RenderTexture(descriptor);
        texture.name = textureName;
        texture.filterMode = FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        try
        {
            if (!texture.Create() || !texture.IsCreated())
                throw new System.InvalidOperationException("RenderTexture.Create failed: " + textureName);
            return texture;
        }
        catch
        {
            texture.Release();
            Destroy(texture);
            throw;
        }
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
            activeGuardBandPixels * 2.0f;

        return
            guardWidth /
            visibleWidth;
    }


    // =========================================================
    // Texture Assignment
    // =========================================================

    private void ApplyTexturesToMaterials()
    {
        RenderTexture left = leftGuardTexture != null ? leftGuardTexture : originalLeftTexture;
        RenderTexture right = rightGuardTexture != null ? rightGuardTexture : originalRightTexture;
        BindOutput(leftMaterial, leftOutputRawImage, left, true);
        BindOutput(rightMaterial, rightOutputRawImage, right, true);
        BindOutput(leftPreviewMaterial, leftPreviewRawImage, left, supersamplePreview);
        BindOutput(rightPreviewMaterial, rightPreviewRawImage, right, supersamplePreview);
    }

    // The geometry is static during each experiment. Only the horizontal UV
    // determines the cylindrical ray/plane scale, so three float coefficients
    // per horizontal sample are sufficient. Shift and fade remain live.
    private void BuildCurvedUvLuts()
    {
        ReleaseCurvedUvLuts();
        BuildCurvedUvLut(leftMaterial);
        BuildCurvedUvLut(rightMaterial);
        BuildCurvedUvLut(leftPreviewMaterial);
        BuildCurvedUvLut(rightPreviewMaterial);
    }

    private void BuildCurvedUvLut(Material material)
    {
        if (material == null || !material.HasProperty("_UseCurvedUvLut") ||
            curvedUvLuts.ContainsKey(material)) return;
        material.SetFloat("_UseCurvedUvLut", 0f);
        if (!useCurvedUvLut || !material.HasProperty("_CurvedCorrection") ||
            material.GetFloat("_CurvedCorrection") <= 0.5f) return;
        if (!SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) || SystemInfo.maxTextureSize < 2)
        {
            Debug.LogWarning("[ImageController] Float LUT unavailable; using analytic curved correction.", this);
            return;
        }
        int width = Mathf.Min(CurvedUvLutResolution, SystemInfo.maxTextureSize);
        double radius = System.Math.Max(material.GetFloat("_CurveRadius"), 0.001);
        double distance = System.Math.Max(material.GetFloat("_ViewingDistance"), 0.001);
        double halfAngle = System.Math.Asin(System.Math.Max(0.0, System.Math.Min(0.999999,
            material.GetFloat("_ChordWidth") / (2.0 * radius))));
        double arcWidth = System.Math.Max(2.0 * radius * halfAngle, 0.001);
        double h = material.GetFloat("_DisplayHeight");
        if (h <= 0.0) h = arcWidth * (1440.0 / 3440.0);
        double wp = material.GetFloat("_VirtualPlaneWidth");
        if (wp <= 0.0) wp = arcWidth;
        double hp = material.GetFloat("_VirtualPlaneHeight");
        if (hp <= 0.0) hp = h;
        double invWp = 1.0 / System.Math.Max(wp, 0.001);
        double invHp = 1.0 / System.Math.Max(hp, 0.001);
        double eyeX = material.GetFloat("_EyeOffsetX");
        double eyeY = material.GetFloat("_EyeOffsetY");
        Vector4 display = material.GetVector("_DisplayUVRect");
        Vector4 plane = material.GetVector("_PlaneUVRect");
        double denomX = System.Math.Max(plane.z, 0.000001);
        double denomY = System.Math.Max(plane.w, 0.000001);
        var pixels = new Color[width];
        for (int i = 0; i < width; i++)
        {
            double u = (double)i / (width - 1);
            double theta = (2.0 * (display.x + u * display.z) - 1.0) * halfAngle;
            double xc = radius * System.Math.Sin(theta);
            double zc = distance - radius + radius * System.Math.Cos(theta);
            double t = distance / System.Math.Max(zc, 0.001);
            double xp = eyeX + t * (xc - eyeX);
            double x = (xp * invWp + 0.5 - plane.x) / denomX;
            double ySlope = t * display.w * h * invHp / denomY;
            double yIntercept = ((eyeY + t * ((display.y - 0.5) * h - eyeY)) * invHp + 0.5 - plane.y) / denomY;
            pixels[i] = new Color((float)x, (float)ySlope, (float)yIntercept, 1f);
        }
        Texture2D lut = null;
        try
        {
            lut = new Texture2D(width, 1, TextureFormat.RGBAFloat, false, true);
            lut.name = material.name + "_CurvedUvLut";
            lut.filterMode = FilterMode.Bilinear;
            lut.wrapMode = TextureWrapMode.Clamp;
            lut.SetPixels(pixels);
            lut.Apply(false, true);
            material.SetTexture("_CurvedUvLut", lut);
            material.SetFloat("_CurvedUvLutSize", width);
            material.SetFloat("_UseCurvedUvLut", 1f);
            curvedUvLuts.Add(material, lut);
        }
        catch (System.Exception ex)
        {
            material.SetFloat("_UseCurvedUvLut", 0f);
            material.SetTexture("_CurvedUvLut", null);
            if (lut != null) Destroy(lut);
            Debug.LogWarning("[ImageController] UV LUT failed; using analytic curved correction: " + ex.Message, this);
        }
    }

    private void ReleaseCurvedUvLuts()
    {
        foreach (var entry in curvedUvLuts)
        {
            if (entry.Key != null && entry.Key.HasProperty("_UseCurvedUvLut"))
            {
                entry.Key.SetFloat("_UseCurvedUvLut", 0f);
                entry.Key.SetTexture("_CurvedUvLut", null);
            }
            if (entry.Value != null) Destroy(entry.Value);
        }
        curvedUvLuts.Clear();
    }

    private void BindOutput(Material material, RawImage rawImage, RenderTexture texture, bool useOutputFilter)
    {
        if (material != null)
        {
            if (texture != null) material.SetTexture(MainTextureProperty, texture);
            if (material.HasProperty(SupersamplingScaleProperty) && material.HasProperty(OutputFilterProperty))
            {
                material.SetFloat(SupersamplingScaleProperty, EffectiveSupersamplingScale);
                material.SetFloat(OutputFilterProperty, useOutputFilter ? 1f : 0f);
            }
            else
            {
                RenderingQualityReady = false;
                Debug.LogError("[ImageController] Assign the matching SSAA ImageController.shader to " + material.name + ". DO NOT run an experiment.", this);
            }
        }
        // Explicit assignment prevents CanvasRenderer from sampling an old native RT.
        if (rawImage != null)
        {
            if (material != null) rawImage.material = material;
            rawImage.texture = texture;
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
            activeGuardBandPixels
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
        bool guardChanged = !shiftApplied || appliedGuardBand != activeGuardBandPixels;
        if (!shiftChanged && !guardChanged) return;

        ApplyShiftToMaterial(leftMaterial, shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(rightMaterial, -shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(leftPreviewMaterial, shiftPixels, shiftChanged, guardChanged);
        ApplyShiftToMaterial(rightPreviewMaterial, -shiftPixels, shiftChanged, guardChanged);

        appliedShift = shiftPixels;
        appliedGuardBand = activeGuardBandPixels;
        shiftApplied = true;
    }

    private void ApplyShiftToMaterial(Material material, float shift, bool shiftChanged, bool guardChanged)
    {
        if (material == null) return;
        if (shiftChanged) material.SetFloat(ShiftPixelsProperty, shift);
        if (guardChanged) material.SetInt(GuardBandPixelsProperty, activeGuardBandPixels);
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
            appliedFocalGuardBand == activeGuardBandPixels) return;
        focalApplied = true;
        appliedFocal = focalLength;
        appliedFocalGuardBand = activeGuardBandPixels;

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
            leftCamera.allowMSAA = originalLeftAllowMsaa;
            leftCamera.allowDynamicResolution = originalLeftAllowDynamicResolution;
        }

        if (rightCamera != null)
        {
            rightCamera.targetTexture =
                originalRightTexture;

            rightCamera.sensorSize =
                originalRightSensorSize;
            rightCamera.allowMSAA = originalRightAllowMsaa;
            rightCamera.allowDynamicResolution = originalRightAllowDynamicResolution;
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