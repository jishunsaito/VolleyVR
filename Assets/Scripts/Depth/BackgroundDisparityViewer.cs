using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Temporary diagnostic only. It never changes ImageController, its camera
/// targets, materials, layer masks, or input bindings. Disable before trials.
/// Unity 6 / URP Render Graph.
/// </summary>
[DefaultExecutionOrder(1000)]
public sealed class BackgroundDisparityViewer : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private ImageController imageController;
    [SerializeField] private Camera leftCamera;
    [SerializeField] private Camera rightCamera;

    [Header("Background analysis")]
    [Tooltip("Width of the ORIGINAL per-eye display RenderTexture, without guard band or SSAA.")]
    [Min(1)] [SerializeField] private int nativeImageWidth = 3440;
    [Tooltip("0 = native display resolution. Smaller values trade spatial sampling accuracy for speed.")]
    [Min(0)] [SerializeField] private int analysisWidth = 0;
    [Tooltip("Extra layers to exclude. DynamicStimulus is always excluded when that layer exists.")]
    [SerializeField] private LayerMask extraExcludedLayers;
    [Tooltip("-1 = default URP Renderer. Add TemporaryDisparityDepthFeature to that renderer.")]
    [SerializeField] private int captureRendererIndex = -1;

    [Header("Display calibration")]
    [Min(0.000001f)] [SerializeField] private float pixelPitchMm = 0.23734f;
    [Min(0.001f)] [SerializeField] private float viewingDistanceMm = 1000f;
    [Min(0.001f)] [SerializeField] private float ipdMm = 63f;
    [Tooltip("Fixed symmetric heatmap color range. Red=near, blue=far.")]
    [Min(0.1f)] [SerializeField] private float heatmapRangeDeg = 1f;
    [Tooltip("Visible histogram range. P90 is still calculated over all valid samples outside the plotted range.")]
    [Min(0.1f)] [SerializeField] private float histogramRangeDeg = 2f;

    [Header("Diagnostic window")]
    [Tooltip("Scale of the whole window including text and histogram. Automatically fits inside the Game view.")]
    [Range(0.75f, 3.0f)] [SerializeField] private float windowScale = 1.8f;

    private const float BaseWindowWidth = 540f;
    private const float BaseWindowHeight = 540f;
    private float appliedWindowScale = 1f;
    private float styleScale = -1f;

    private Camera captureCamera;
    private Material previewMaterial;
    private RenderTexture inverseDepth, preview;
    private float[] sortedInverseDepth;
    private Geometry capturedGeometry;
    private DisparityPercentile.Result stats;
    private bool hasStats, recaptureRequested;
    private bool windowPositioned, geometryStale;
    private float lastBaseline, lastShift, lastPitch, lastDistance, lastIpd, lastHeatmapRange, lastHistogramRange;
    private float nextCheck;
    private string status = "Waiting for capture";
    private Rect windowRect = new Rect(20, 20, BaseWindowWidth, BaseWindowHeight);
    private GUIStyle smallLabel, headerLabel, regularLabel, buttonStyle;

    /// <summary>First 0.1 degree upper boundary containing >=90% of valid background samples.</summary>
    public double MaximumDisparityAngleDeg => hasStats && !geometryStale ? stats.p90UpperDeg : double.NaN;
    public bool HasValidMap => hasStats && !geometryStale;

    private struct Geometry
    {
        public Vector3 center;
        public Quaternion rotation;
        public Matrix4x4 projection;
        public int mask, width, height;
        public float focalPx;
    }

    private void OnEnable()
    {
        recaptureRequested = true;
        nextCheck = 0f;
        hasStats = false;
        geometryStale = false;
        status = "Waiting for camera geometry";
    }

    private void OnDisable()
    {
        if (captureCamera != null)
            Destroy(captureCamera.gameObject);
        captureCamera = null;
        ReleaseMap();
        CoreUtils.Destroy(previewMaterial);
        previewMaterial = null;
    }

    private void ReleaseMap()
    {
        ReleaseRT(ref inverseDepth);
        ReleaseRT(ref preview);
        sortedInverseDepth = null;
        hasStats = false;
    }

    private static void ReleaseRT(ref RenderTexture texture)
    {
        if (texture == null) return;
        texture.Release();
        CoreUtils.Destroy(texture);
        texture = null;
    }

    private void LateUpdate()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 0.1f;
        if (imageController == null || leftCamera == null || rightCamera == null)
        {
            geometryStale = true;
            status = "Assign ImageController, Left Camera and Right Camera.";
            return;
        }

        // The guard-band setup and pose must be applied before we copy geometry.
        if (!imageController.RenderingQualityReady)
        {
            geometryStale = true;
            status = "Waiting for ImageController rendering quality setup.";
            return;
        }

        Geometry current;
        try { current = ReadGeometry(); }
        catch (Exception e)
        {
            geometryStale = true;
            status = e.Message;
            return;
        }

        if (recaptureRequested)
        {
            recaptureRequested = false;
            try { Capture(current); }
            catch (Exception e)
            {
                ReleaseMap();
                geometryStale = true;
                status = "Capture failed: " + e.Message;
                Debug.LogError("[BackgroundDisparityViewer] " + status, this);
                return;
            }
        }

        if (sortedInverseDepth == null) return;
        geometryStale = GeometryChanged(current, capturedGeometry);
        if (geometryStale)
        {
            status = "Camera pose, focal length, crop or layer mask changed. Press Recapture.";
            return; // Do not present a stale P90 as current.
        }

        if (!hasStats || lastBaseline != imageController.baseline || lastShift != imageController.ShiftPixels ||
            lastPitch != pixelPitchMm || lastDistance != viewingDistanceMm || lastIpd != ipdMm ||
            lastHeatmapRange != heatmapRangeDeg || lastHistogramRange != histogramRangeDeg)
        {
            try { UpdateResults(); }
            catch (Exception e)
            {
                hasStats = false;
                status = "Invalid disparity calibration: " + e.Message;
                return;
            }
        }
        status = "Ready — changing baseline/shift needs no depth recapture.";
    }

    private Geometry ReadGeometry()
    {
        if (leftCamera.orthographic || rightCamera.orthographic)
            throw new InvalidOperationException("Parallel perspective stereo cameras are required.");
        if (Quaternion.Angle(leftCamera.transform.rotation, rightCamera.transform.rotation) > 0.05f)
            throw new InvalidOperationException("Cameras are not parallel.");
        if (leftCamera.targetTexture == null)
            throw new InvalidOperationException("Left Camera needs its existing runtime RenderTexture.");

        int ssaa = Mathf.Max(1, imageController.EffectiveSupersamplingScale);
        double fullWidth = imageController.GetDisplayEquivalentImageWidth(leftCamera);
        int nativeHeight = Mathf.RoundToInt((float)leftCamera.targetTexture.height / ssaa);
        if (nativeImageWidth <= 0 || nativeImageWidth > fullWidth + 0.001 || nativeHeight <= 0)
            throw new InvalidOperationException("Native Image Width must match the original eye RenderTexture (before guard band and SSAA).");

        int requested = analysisWidth > 0 ? analysisWidth : nativeImageWidth;
        if (requested > nativeImageWidth)
            throw new InvalidOperationException("Analysis Width cannot exceed Native Image Width.");
        int height = Mathf.Max(1, Mathf.RoundToInt((float)nativeHeight * requested / nativeImageWidth));
        if (requested > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
            throw new InvalidOperationException("Analysis image exceeds the GPU maximum texture size.");

        Matrix4x4 p = leftCamera.projectionMatrix;
        Matrix4x4 rightP = rightCamera.projectionMatrix;
        if (Mathf.Abs(p.m00 - rightP.m00) > 0.001f ||
            Mathf.Abs(p.m02 - rightP.m02) > 0.001f ||
            Mathf.Abs(p.m11 - rightP.m11) > 0.001f)
            throw new InvalidOperationException("Left/right projections differ. Only symmetric parallel stereo is supported.");

        float fpx = (float)(0.5 * fullWidth * Math.Abs(p.m00));
        // Remove the guard band from the centre camera's projection, not from
        // its physical focal length. Its raster then covers the visible plane.
        float crop = (float)(fullWidth / nativeImageWidth);
        for (int column = 0; column < 4; column++) p[0, column] *= crop;

        int exclude = extraExcludedLayers.value | LayerMask.GetMask("DynamicStimulus");
        if (exclude == 0)
            throw new InvalidOperationException("Assign Extra Excluded Layers to exclude the moving comparison ball (DynamicStimulus).");

        return new Geometry
        {
            center = (leftCamera.transform.position + rightCamera.transform.position) * 0.5f,
            rotation = leftCamera.transform.rotation,
            projection = p,
            focalPx = fpx,
            width = requested,
            height = height,
            mask = leftCamera.cullingMask & ~exclude
        };
    }

    private static bool GeometryChanged(Geometry a, Geometry b)
    {
        if ((a.center - b.center).sqrMagnitude > 1e-8f || Quaternion.Angle(a.rotation, b.rotation) > 0.001f ||
            a.width != b.width || a.height != b.height || a.mask != b.mask ||
            Mathf.Abs(a.focalPx - b.focalPx) > 0.001f)
            return true;
        for (int i = 0; i < 16; i++)
            if (Mathf.Abs(a.projection[i] - b.projection[i]) > 0.00001f) return true;
        return false;
    }

    private void Capture(Geometry geometry)
    {
        ReleaseMap();
        if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) ||
            !SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
            throw new InvalidOperationException("RFloat render textures are not supported.");

        var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (pipeline == null || Mathf.Abs(pipeline.renderScale - 1f) > 0.00001f)
            throw new InvalidOperationException("Use URP with Render Scale=1.");

        if (previewMaterial == null)
        {
            Shader shader = Shader.Find("Hidden/VolleyVR/BackgroundDisparityViewer");
            if (shader == null) throw new InvalidOperationException("Import BackgroundDisparityViewer.shader and assign it to the Renderer Feature.");
            previewMaterial = CoreUtils.CreateEngineMaterial(shader);
        }
        if (captureCamera == null)
        {
            var obj = new GameObject("Temporary Background Disparity Camera") { hideFlags = HideFlags.HideAndDontSave };
            captureCamera = obj.AddComponent<Camera>();
            captureCamera.enabled = false;
        }

        inverseDepth = CreateRT(geometry.width, geometry.height, 0, RenderTextureFormat.RFloat, "Cached background inverse depth");
        int previewWidth = Mathf.Min(geometry.width, 1024);
        int previewHeight = Mathf.Max(1, Mathf.RoundToInt((float)geometry.height * previewWidth / geometry.width));
        preview = CreateRT(previewWidth, previewHeight, 0, RenderTextureFormat.ARGB32, "Background disparity preview");

        RenderTexture cameraTarget = null;
        try
        {
            cameraTarget = CreateRT(geometry.width, geometry.height, 24, RenderTextureFormat.ARGB32, "Temporary diagnostic camera colour");
            captureCamera.CopyFrom(leftCamera);
            captureCamera.enabled = false;
            captureCamera.targetTexture = cameraTarget;
            captureCamera.rect = new Rect(0, 0, 1, 1);
            captureCamera.aspect = (float)geometry.width / geometry.height;
            captureCamera.allowHDR = false;
            captureCamera.allowMSAA = false;
            captureCamera.allowDynamicResolution = false;
            captureCamera.stereoTargetEye = StereoTargetEyeMask.None;
            captureCamera.cullingMask = geometry.mask;
            captureCamera.clearFlags = CameraClearFlags.SolidColor;
            captureCamera.backgroundColor = Color.black;
            captureCamera.transform.SetPositionAndRotation(geometry.center, geometry.rotation);
            captureCamera.ResetWorldToCameraMatrix();
            captureCamera.ResetCullingMatrix();
            captureCamera.projectionMatrix = geometry.projection;

            var data = captureCamera.GetUniversalAdditionalCameraData();
            data.renderType = CameraRenderType.Base;
            data.SetRenderer(captureRendererIndex);
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
            data.renderShadows = false;
            data.requiresDepthTexture = true;
            data.requiresColorTexture = false;

            var render = new UniversalRenderPipeline.SingleCameraRequest { destination = cameraTarget };
            if (!RenderPipeline.SupportsRenderRequest(captureCamera, render))
                throw new InvalidOperationException("URP SingleCameraRequest is not supported.");

            using (var request = TemporaryDisparityDepthFeature.Begin(captureCamera, inverseDepth))
            {
                RenderPipeline.SubmitRenderRequest(captureCamera, render);
                if (!request.executed)
                    throw new InvalidOperationException("Add TemporaryDisparityDepthFeature to the selected URP Renderer, assign the shader, and enable Render Graph.");
            }

            // Single readback and sort only during capture, never on baseline edits.
            sortedInverseDepth = ReadValidAndSort(inverseDepth);
            capturedGeometry = geometry;
            geometryStale = false;
            hasStats = false;
            Debug.Log($"[BackgroundDisparityViewer] Captured {sortedInverseDepth.Length:N0} valid background samples of {geometry.width * geometry.height:N0}.", this);
        }
        finally
        {
            captureCamera.targetTexture = null;
            ReleaseRT(ref cameraTarget);
        }
    }

    private static RenderTexture CreateRT(int width, int height, int depth, RenderTextureFormat format, string label)
    {
        var texture = new RenderTexture(width, height, depth, format, RenderTextureReadWrite.Linear)
        {
            name = label,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
            antiAliasing = 1,
            useMipMap = false,
            autoGenerateMips = false
        };
        if (texture.Create()) return texture;
        CoreUtils.Destroy(texture);
        throw new InvalidOperationException("Cannot create " + label);
    }

    private static float[] ReadValidAndSort(RenderTexture source)
    {
        RenderTexture previous = RenderTexture.active;
        Texture2D samples = null;
        try
        {
            samples = new Texture2D(source.width, source.height, TextureFormat.RFloat, false, true);
            RenderTexture.active = source;
            samples.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            samples.Apply(false, false);
            var native = samples.GetPixelData<float>(0);
            var sorted = new float[native.Length];
            int n = 0;
            for (int i = 0; i < native.Length; i++)
            {
                float v = native[i];
                if (v > 0f && !float.IsNaN(v) && !float.IsInfinity(v)) sorted[n++] = v;
            }
            if (n == 0) throw new InvalidOperationException("No valid background depth; check layer mask and Renderer Feature.");
            Array.Resize(ref sorted, n);
            Array.Sort(sorted);
            return sorted;
        }
        finally
        {
            RenderTexture.active = previous;
            CoreUtils.Destroy(samples);
        }
    }

    private void UpdateResults()
    {
        float baseline = imageController.baseline;
        float shift = imageController.ShiftPixels;
        if (float.IsNaN(histogramRangeDeg) || float.IsInfinity(histogramRangeDeg) ||
            histogramRangeDeg <= 0 || histogramRangeDeg > 180f ||
            float.IsNaN(heatmapRangeDeg) || float.IsInfinity(heatmapRangeDeg) || heatmapRangeDeg <= 0)
            throw new ArgumentException("Invalid map or histogram range.");

        int count = Mathf.Max(1, Mathf.CeilToInt(histogramRangeDeg * 10f));
        // Count all valid pixels, even those outside the plotted horizontal range.
        stats = DisparityPercentile.Evaluate(sortedInverseDepth, capturedGeometry.focalPx,
            baseline, shift, pixelPitchMm, viewingDistanceMm, ipdMm, count);

        previewMaterial.SetFloat("_FocalBaseline", capturedGeometry.focalPx * baseline * 0.001f);
        previewMaterial.SetFloat("_PerEyeShift", shift);
        previewMaterial.SetFloat("_PixelPitch", pixelPitchMm);
        previewMaterial.SetFloat("_ViewingDistance", viewingDistanceMm);
        previewMaterial.SetFloat("_IPD", ipdMm);
        previewMaterial.SetFloat("_AngleRange", heatmapRangeDeg);
        Graphics.Blit(inverseDepth, preview, previewMaterial, 1);

        lastBaseline = baseline;
        lastShift = shift;
        lastPitch = pixelPitchMm;
        lastDistance = viewingDistanceMm;
        lastIpd = ipdMm;
        lastHeatmapRange = heatmapRangeDeg;
        lastHistogramRange = histogramRangeDeg;
        hasStats = true;
    }

    [ContextMenu("Recapture Background Depth")]
    public void RequestRecapture() { recaptureRequested = true; }

    private void OnGUI()
    {
        // Resize in real Game View pixels; do not change depth/preview RTs.
        // All controls still use their original logical layout coordinates.
        float requested = Mathf.Clamp(windowScale, 0.75f, 3f);
        float fit = Mathf.Min((Screen.width - 16f) / BaseWindowWidth,
                              (Screen.height - 16f) / BaseWindowHeight);
        appliedWindowScale = Mathf.Max(0.05f, Mathf.Min(requested, fit));

        windowRect.width = BaseWindowWidth * appliedWindowScale;
        windowRect.height = BaseWindowHeight * appliedWindowScale;

        if (!windowPositioned)
        {
            windowRect.x = Mathf.Max(0, Screen.width - windowRect.width - 8f);
            windowRect.y = 8f;
            windowPositioned = true;
        }

        windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, Screen.width - windowRect.width));
        windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, Screen.height - windowRect.height));

        if (smallLabel == null || Mathf.Abs(styleScale - appliedWindowScale) > 0.001f)
        {
            styleScale = appliedWindowScale;
            smallLabel = new GUIStyle(GUI.skin.label)
                { wordWrap = true, fontSize = ScaledFont(12) };
            headerLabel = new GUIStyle(GUI.skin.label)
                { fontSize = ScaledFont(16), fontStyle = FontStyle.Bold };
            regularLabel = new GUIStyle(GUI.skin.label) { fontSize = ScaledFont(13) };
            buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = ScaledFont(12) };
        }

        windowRect = GUI.Window(GetInstanceID(), windowRect, DrawWindow, "");
    }

    private int ScaledFont(float size)
    {
        return Mathf.Max(1, Mathf.RoundToInt(size * appliedWindowScale));
    }

    private Rect R(float x, float y, float width, float height)
    {
        return new Rect(x * appliedWindowScale, y * appliedWindowScale,
            width * appliedWindowScale, height * appliedWindowScale);
    }

    private void DrawWindow(int id)
    {
        float w = BaseWindowWidth;
        // Own title and scale controls, so font size scales with the window.
        GUI.Label(R(10, 0, 415, 24), "Background Disparity — diagnostic only", headerLabel);
        if (GUI.Button(R(465, 2, 30, 20), "-", buttonStyle))
            windowScale = Mathf.Max(0.75f, windowScale - 0.2f);
        if (GUI.Button(R(500, 2, 30, 20), "+", buttonStyle))
            windowScale = Mathf.Min(3f, windowScale + 0.2f);

        if (preview != null)
            GUI.DrawTexture(R(10, 26, w - 20, 202), preview, ScaleMode.ScaleToFit);
        GUI.Label(R(12, 228, w - 24, 20),
            $"Blue: -{heatmapRangeDeg:F1}° (far)    White: 0°    Red: +{heatmapRangeDeg:F1}° (near)", regularLabel);

        if (HasValidMap)
        {
            GUI.Label(R(12, 250, w - 24, 24),
                $"P90 maximum disparity: {stats.p90UpperDeg:F1}°", headerLabel);
            GUI.Label(R(12, 275, w - 24, 20),
                $"Baseline: {lastBaseline:F1} mm    Total shift: {2f * lastShift:F3} px", regularLabel);
            GUI.Label(R(12, 295, w - 24, 20),
                $"Signed range: {stats.minSignedDeg:F3}° to {stats.maxSignedDeg:F3}°   |max|: {stats.actualMaxAbsDeg:F3}°", regularLabel);
            GUI.Label(R(12, 315, w - 24, 20),
                $"Within ±1°: {stats.withinOneDegreeFraction * 100:F1}%   Within P90 bin: {stats.p90CoverageFraction * 100:F1}%", regularLabel);
            GUI.Label(R(12, 335, w - 24, 20),
                $"Valid: {stats.sampleCount:N0} / {capturedGeometry.width * capturedGeometry.height:N0} pixels", regularLabel);
            DrawHistogram(R(14, 365, w - 28, 94));
        }
        else
        {
            GUI.Label(R(12, 252, w - 24, 52),
                geometryStale ? "P90 unavailable — recapture required." : "P90 unavailable", headerLabel);
        }

        GUI.Label(R(12, 466, w - 24, 34), status, smallLabel);
        if (GUI.Button(R(12, 505, 165, 25), "Recapture depth", buttonStyle)) RequestRecapture();
        bool wasEnabled = GUI.enabled;
        GUI.enabled = wasEnabled && HasValidMap;
        if (GUI.Button(R(185, 505, 160, 25), "Save histogram CSV", buttonStyle)) SaveHistogram();
        GUI.enabled = wasEnabled;
        if (GUI.Button(R(353, 505, 172, 25), "Disable diagnostic", buttonStyle)) enabled = false;
        GUI.DragWindow(R(0, 0, 460, 23));
    }

    private void DrawHistogram(Rect area)
    {
        if (stats.bins == null || stats.bins.Length == 0) return;
        int max = 1;
        foreach (int v in stats.bins) max = Math.Max(max, v);
        int n = stats.bins.Length;
        float stride = area.width / n;
        float scale = appliedWindowScale;
        float baseY = area.y + area.height - 20f * scale;

        if (Event.current.type == EventType.Repaint)
        {
            Color original = GUI.color;
            GUI.color = new Color(0.15f, 0.15f, 0.15f, 0.9f);
            GUI.DrawTexture(new Rect(area.x, area.y, area.width, baseY - area.y), Texture2D.whiteTexture);
            int p90Bin = (int)Math.Round(stats.p90UpperDeg * 10.0) - 1;
            for (int i = 0; i < n; i++)
            {
                float h = (baseY - area.y) * stats.bins[i] / max;
                if (h <= 0) continue;
                GUI.color = i == p90Bin ? new Color(1f, 0.57f, 0.12f) : new Color(0.42f, 0.72f, 0.88f);
                GUI.DrawTexture(new Rect(area.x + i * stride, baseY - h, Mathf.Max(0.25f, stride - scale), h), Texture2D.whiteTexture);
            }
            GUI.color = original;
        }
        GUI.Label(new Rect(area.x, baseY, 45f * scale, 20f * scale), "0°", regularLabel);
        GUI.Label(new Rect(area.x + area.width - 70f * scale, baseY, 70f * scale, 20f * scale), $"{n / 10.0:F1}°", regularLabel);
        GUI.Label(new Rect(area.x + 48f * scale, baseY, area.width - 120f * scale, 20f * scale),
            $"|angle| bins 0.1°    overflow {100.0 * stats.overflow / stats.sampleCount:F1}%", smallLabel);
    }

    private void SaveHistogram()
    {
        if (!HasValidMap) return;
        try
        {
            // Output every bin including high outliers, not only those displayed.
            int allBins = Math.Max(1, (int)Math.Ceiling(stats.actualMaxAbsDeg * 10.0));
            while (allBins / 10.0 < stats.actualMaxAbsDeg) allBins++;
            var full = DisparityPercentile.Evaluate(sortedInverseDepth, capturedGeometry.focalPx,
                lastBaseline, lastShift, lastPitch, lastDistance, lastIpd, allBins);
            string root = Application.isEditor
                ? Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                : Application.persistentDataPath;
            string dir = Path.Combine(root, "BackgroundDisparity");
            Directory.CreateDirectory(dir);
            var culture = CultureInfo.InvariantCulture;
            string path = Path.Combine(dir, "Histogram_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".csv");
            var sb = new StringBuilder("lower_deg,upper_deg,count,fraction,cumulative_fraction,baseline_mm,total_shift_px,p90_upper_deg,actual_max_abs_deg,focal_px,pixel_pitch_mm,distance_mm,ipd_mm,map_width,map_height,valid_pixels\n");
            int cumulative = 0;
            for (int i = 0; i < full.bins.Length; i++)
            {
                int count = full.bins[i];
                cumulative += count;
                sb.AppendFormat(culture, "{0:F1},{1:F1},{2},{3:R},{4:R},{5:R},{6:R},{7:F1},{8:R},{9:R},{10:R},{11:R},{12:R},{13},{14},{15}\n",
                    i / 10.0, (i + 1) / 10.0, count, (double)count / full.sampleCount,
                    (double)cumulative / full.sampleCount, lastBaseline, 2.0 * lastShift, full.p90UpperDeg,
                    full.actualMaxAbsDeg, capturedGeometry.focalPx, lastPitch, lastDistance, lastIpd,
                    capturedGeometry.width, capturedGeometry.height, full.sampleCount);
            }
            File.WriteAllText(path, sb.ToString());
            status = "Saved: " + path;
            Debug.Log("[BackgroundDisparityViewer] " + status, this);
        }
        catch (Exception e) { Debug.LogError("[BackgroundDisparityViewer] CSV save failed: " + e.Message, this); }
    }
}
