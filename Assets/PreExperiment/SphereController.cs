using System;
using UnityEngine;
using UnityEngine.InputSystem;

// The sphere remains visible at its endpoint. Screen fading is external.
[DefaultExecutionOrder(-100)]
public class SphereController : MonoBehaviour
{
    [Header("Trajectory")]
    [SerializeField] private Transform startPoint;
    [SerializeField] private Transform endPoint;
    [Min(0.001f)] [SerializeField] private float moveSpeed = 2f;

    [Header("Size compensation")]
    [SerializeField] private Transform stereoCamera;
    [Tooltip("Assign the stationary reference sphere for a common apparent size across trials.")]
    [SerializeField] private Transform sizeReferenceSphere;

    [Header("Angular Stimulus Settings (world coordinates)")]
    [SerializeField] private BallDisparityCalculator disparityCalculator;
    [SerializeField] private float comparisonX = -0.5f;
    [SerializeField] private float comparisonY = 2f;
    [SerializeField] private float nearStartZ = -4.5f;
    [SerializeField] private float farStartZ = 4.5f;

    [Header("Direction-specific reference (optional)")]
    // The experiment mode is selected only on PreExperimentalController.
    private bool useDirectionSpecificReferenceZ;
    private float? fixedReferenceZBeforeMode;
    [SerializeField] private float nearToFarReferenceZ = 4.5f;
    [SerializeField] private float farToNearReferenceZ = -4.5f;
    [Tooltip("Comparison sphere start Z in direction-specific mode (near to far).")]
    [SerializeField] private float directionalNearToFarStartZ = -2f;
    [Tooltip("Comparison sphere start Z in direction-specific mode (far to near).")]
    [SerializeField] private float directionalFarToNearStartZ = 2f;
    public bool UseDirectionSpecificReferenceZ => useDirectionSpecificReferenceZ;

    public void SetDirectionSpecificReferenceMode(bool enabled)
    {
        if (useDirectionSpecificReferenceZ == enabled) return;
        if (enabled)
        {
            fixedReferenceZBeforeMode = sizeReferenceSphere != null
                ? (float?)sizeReferenceSphere.position.z : null;
        }
        else
        {
            if (sizeReferenceSphere != null && fixedReferenceZBeforeMode.HasValue)
            {
                Vector3 position = sizeReferenceSphere.position;
                position.z = fixedReferenceZBeforeMode.Value;
                sizeReferenceSphere.position = position;
            }
            fixedReferenceZBeforeMode = null;
        }
        useDirectionSpecificReferenceZ = enabled;
        // Existing markers belong to the previous mode; require a fresh load.
        BlockManualPlayback();
    }

    public Vector3 GetReferencePositionForDirection(string direction)
    {
        if (sizeReferenceSphere == null || sizeReferenceSphere == transform ||
            sizeReferenceSphere.IsChildOf(transform) || transform.IsChildOf(sizeReferenceSphere))
            throw new InvalidOperationException("Assign a separate stationary Size Reference Sphere.");
        bool away = direction == "Near_To_Far";
        if (!away && direction != "Far_To_Near")
            throw new ArgumentException("Direction must be Near_To_Far or Far_To_Near.");
        Vector3 position = sizeReferenceSphere.position;
        if (useDirectionSpecificReferenceZ)
            position.z = away ? nearToFarReferenceZ : farToNearReferenceZ;
        ValidateReferencePosition(position);
        return position;
    }

    public void SetReferencePosition(Vector3 position)
    {
        if (sizeReferenceSphere == null || sizeReferenceSphere == transform ||
            sizeReferenceSphere.IsChildOf(transform) || transform.IsChildOf(sizeReferenceSphere))
            throw new InvalidOperationException("Assign a separate stationary Size Reference Sphere.");
        ValidateReferencePosition(position);
        if (useDirectionSpecificReferenceZ && !fixedReferenceZBeforeMode.HasValue)
            fixedReferenceZBeforeMode = sizeReferenceSphere.position.z;
        sizeReferenceSphere.position = position;
    }

    private void ValidateReferencePosition(Vector3 position)
    {
        float depth = CameraDepth(position);
        if (float.IsNaN(position.x) || float.IsInfinity(position.x) ||
            float.IsNaN(position.y) || float.IsInfinity(position.y) ||
            float.IsNaN(position.z) || float.IsInfinity(position.z) ||
            float.IsNaN(depth) || float.IsInfinity(depth) || depth <= 0f)
            throw new InvalidOperationException("Reference position is invalid or behind camera.");
    }

    private const float MinimumReferenceZeroToleranceDeg = 0.0005f;
    [Tooltip("Static reference zero tolerance [deg]. Minimum 0.0005 deg; larger errors produce a warning. Near/Far sign validation remains active.")]
    [SerializeField, Min(MinimumReferenceZeroToleranceDeg)]
    private float referenceZeroToleranceDeg = MinimumReferenceZeroToleranceDeg;

    public BallDisparityCalculator DisparityCalculator => disparityCalculator;
    public Transform ReferenceSphere => sizeReferenceSphere;

    // Resolve once, before playback. The same result is used for Static and Dynamic.
    // No Transform is moved by this method; safe while generating an entire trial list.
    public void ResolveAngularTrajectory(string direction, double staticAngleDeg,
        double staticShiftPx, out Vector3 start, out Vector3 end)
    {
        if (sizeReferenceSphere == null)
            throw new InvalidOperationException("Assign Size Reference Sphere.");
        ResolveAngularTrajectory(direction, staticAngleDeg, staticShiftPx,
            sizeReferenceSphere.position, out start, out end);
    }

    public void ResolveAngularTrajectory(string direction, double staticAngleDeg,
        double staticShiftPx, Vector3 referencePosition, out Vector3 start, out Vector3 end)
    {
        if (disparityCalculator == null || sizeReferenceSphere == null || stereoCamera == null)
            throw new InvalidOperationException("Assign Disparity Calculator, Size Reference Sphere and Stereo Camera.");
        if (sizeReferenceSphere == transform || sizeReferenceSphere.IsChildOf(transform))
            throw new InvalidOperationException("Reference Sphere must be stationary and separate from the moving sphere.");
        bool away = string.Equals(direction, "Near_To_Far", StringComparison.Ordinal);
        if (!away && !string.Equals(direction, "Far_To_Near", StringComparison.Ordinal))
            throw new ArgumentException("Direction must be Near_To_Far or Far_To_Near.");
        if (double.IsNaN(staticAngleDeg) || double.IsInfinity(staticAngleDeg))
            throw new ArgumentException("Static disparity must be finite.");
        // Keep the original fixed-reference experiment's serialized start Z values.
        float startZ = useDirectionSpecificReferenceZ
            ? (away ? directionalNearToFarStartZ : directionalFarToNearStartZ)
            : (away ? nearStartZ : farStartZ);
        if (float.IsNaN(startZ) || float.IsInfinity(startZ))
            throw new InvalidOperationException("Comparison sphere start Z must be finite.");
        start = new Vector3(comparisonX, comparisonY, startZ);
        // The reference is calibrated to the Static ZDP. Never use the live Dynamic shift.
        double referenceRaw = disparityCalculator.AngularRawDisparityPixels(referencePosition);
        double referenceAngle = disparityCalculator.AngularDisparityDeg(referenceRaw, staticShiftPx);
        if (float.IsNaN(referenceZeroToleranceDeg) || float.IsInfinity(referenceZeroToleranceDeg) ||
            referenceZeroToleranceDeg < 0f)
            throw new InvalidOperationException("Reference Zero Tolerance must be finite and nonnegative.");
        // Existing Unity scenes/prefabs may still hold the old serialized value (0.0001).
        // Enforce the new minimum at runtime without rounding any disparity or position.
        double effectiveZeroToleranceDeg = Math.Max(
            (double)referenceZeroToleranceDeg, MinimumReferenceZeroToleranceDeg);
        if (Math.Abs(referenceAngle) > effectiveZeroToleranceDeg)
            Debug.LogWarning($"Reference Sphere is not exactly at Static ZDP: {referenceAngle:F8} deg " +
                $"(tolerance: {effectiveZeroToleranceDeg:F8} deg). " +
                $"Recommended Base Shift: {referenceRaw * 0.5:F8} px. " +
                "Continuing with the requested Static absolute angle and the existing Base Shift.", this);
        end = disparityCalculator.CalculatePositionFromStaticDisparity(
            new Vector3(comparisonX, comparisonY, referencePosition.z), staticAngleDeg, staticShiftPx);
        // Preserve the meaning of the sign as the correct Near/Far answer.
        double actualRelative = disparityCalculator.AngularDisparityDeg(
            disparityCalculator.AngularRawDisparityPixels(end), staticShiftPx) - referenceAngle;
        if (staticAngleDeg != 0 && Math.Sign(actualRelative) != Math.Sign(staticAngleDeg))
            throw new InvalidOperationException(
                $"Requested absolute angle {staticAngleDeg:F8} deg does not match actual Near/Far relation. " +
                $"Static reference={referenceAngle:F8} deg, relative={actualRelative:F8} deg, " +
                $"current base (per eye)={staticShiftPx:F8} px, recommended UI total={referenceRaw:F8} px. " +
                "Recalibrate the Static ZDP.");
        double startRaw = disparityCalculator.AngularRawDisparityPixels(start);
        double endRaw = disparityCalculator.AngularRawDisparityPixels(end);
        if (CameraDepth(start) <= 0 || CameraDepth(end) <= 0 ||
            (away ? endRaw >= startRaw : endRaw <= startRaw) || Vector3.Distance(start, end) <= 0.000001f)
            throw new InvalidOperationException("Start/end positions do not match the requested camera-space motion direction.");
    }

    // Kept for compatibility with existing StimulusController calls only.
    [HideInInspector] [SerializeField] private float fadeDuration = 0.10f;

    public event Action PlaybackStarted;
    public event Action EndpointReached;
    public event Action PlaybackFinished;
    public event Action PlaybackCancelled;
    public event Action ManualResetRequested;
    public Transform StartPoint => startPoint;
    public Transform EndPoint => endPoint;
    public Transform StereoCamera => stereoCamera;
    public float MoveSpeed => moveSpeed;
    public float FadeDuration => fadeDuration;
    public bool IsMoving { get; private set; }
    public bool IsFading => false;
    public float ActualMovementSeconds { get; private set; }
    public float ActualFadeSeconds => 0f;
    public float SizeReferenceDepth { get; private set; }
    public Vector3 SizeReferenceScale { get; private set; }
    public bool ManualKeyboardEnabled { get; private set; } = true;
    public bool IsReady => startPoint != null && endPoint != null && startPoint != endPoint &&
        startPoint != transform && endPoint != transform &&
        !startPoint.IsChildOf(transform) && !endPoint.IsChildOf(transform) &&
        stereoCamera != null && moveSpeed > 0f &&
        CameraDepth(sizeReferenceSphere != null ? sizeReferenceSphere.position : startPoint.position) > 0f &&
        CameraDepth(startPoint.position) > 0f && CameraDepth(endPoint.position) > 0f &&
        Vector3.Distance(startPoint.position, endPoint.position) > 0.000001f;

    // Prevent P/Play from accidentally replaying stale markers after a failed manual load.
    private bool manualTrajectoryBlocked;
    public void BlockManualPlayback()
    {
        manualTrajectoryBlocked = true;
    }

    private bool prepared;
    private bool scaleCompensationActive;
    private float moveStartedAt;

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (!float.IsNaN(referenceZeroToleranceDeg) &&
            !float.IsInfinity(referenceZeroToleranceDeg) &&
            referenceZeroToleranceDeg < MinimumReferenceZeroToleranceDeg)
            referenceZeroToleranceDeg = MinimumReferenceZeroToleranceDeg;
    }
#endif

    private void Awake() => ResetSphere();

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (ManualKeyboardEnabled && keyboard != null && !IsEditingInputField())
        {
            if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
            {
                // Enter is exclusively the manual reset key outside text editing.
                // Clear selected UI buttons before EventSystem processes Submit.
                var eventSystem = UnityEngine.EventSystems.EventSystem.current;
                if (eventSystem != null) eventSystem.SetSelectedGameObject(null);
                ResetManualPreview();
                return;
            }
            if (keyboard.pKey.wasPressedThisFrame)
            {
                Restart();
                return;
            }
        }
        if (!IsMoving || Time.deltaTime <= 0f) return;

        transform.position = Vector3.MoveTowards(transform.position, endPoint.position, moveSpeed * Time.deltaTime);
        ApplyApparentSize();
        if ((transform.position - endPoint.position).sqrMagnitude > 1e-12f) return;

        transform.position = endPoint.position;
        ApplyApparentSize();
        IsMoving = false;
        ActualMovementSeconds = Time.realtimeSinceStartup - moveStartedAt;
        // Keep position, visibility and the compensated endpoint scale.
        EndpointReached?.Invoke();
        PlaybackFinished?.Invoke();
    }

    private static bool IsEditingInputField()
    {
        var system = UnityEngine.EventSystems.EventSystem.current;
        var selected = system != null ? system.currentSelectedGameObject : null;
        if (selected == null) return false;
        var tmp = selected.GetComponentInParent<TMPro.TMP_InputField>();
        if (tmp != null && tmp.isFocused) return true;
        var legacy = selected.GetComponentInParent<UnityEngine.UI.InputField>();
        return legacy != null && legacy.isFocused;
    }

    // Do not clear manualTrajectoryBlocked: a failed JSON still requires a valid load.
    public void ResetManualPreview()
    {
        if (!ManualKeyboardEnabled) return;
        ResetSphere();
        scaleCompensationActive = true;
        ApplyApparentSize();
        ManualResetRequested?.Invoke();
    }

    private void LateUpdate()
    {
        if (prepared || IsMoving) ApplyApparentSize();
    }

    public void SetManualKeyboardEnabled(bool enabled) => ManualKeyboardEnabled = enabled;

    public float CameraDepth(Vector3 worldPosition) => stereoCamera == null ? 0f :
        Vector3.Dot(worldPosition - stereoCamera.position, stereoCamera.forward);

    private void CaptureSizeReference()
    {
        SizeReferenceScale = transform.localScale;
        Transform reference = sizeReferenceSphere != null ? sizeReferenceSphere : startPoint;
        SizeReferenceDepth = reference != null ? CameraDepth(reference.position) : 0f;
    }

    private void RestoreUncompensatedScale()
    {
        if (!scaleCompensationActive) return;
        transform.localScale = SizeReferenceScale;
        scaleCompensationActive = false;
    }

    private void ApplyApparentSize()
    {
        if (!scaleCompensationActive || stereoCamera == null || SizeReferenceDepth <= 0f) return;
        float depth = CameraDepth(transform.position);
        if (depth > 0f) transform.localScale = SizeReferenceScale * (depth / SizeReferenceDepth);
    }

    public void ConfigureTrajectory(Vector3 start, Vector3 end, float speed, float fadeSeconds)
    {
        if (startPoint == null || endPoint == null || startPoint == endPoint ||
            startPoint == transform || endPoint == transform ||
            startPoint.IsChildOf(transform) || endPoint.IsChildOf(transform))
            throw new InvalidOperationException("Assign separate StartPoint and EndPoint markers.");
        if (speed <= 0f || fadeSeconds < 0f) throw new ArgumentOutOfRangeException("speed/fadeSeconds");
        Stop();
        startPoint.position = start;
        endPoint.position = end;
        moveSpeed = speed;
        fadeDuration = fadeSeconds; // legacy API, no sphere fade is performed
        ResetSphere();

        // Preview the same apparent size immediately after loading a stimulus.
        // ResetSphere has already restored and captured the uncompensated scale.
        scaleCompensationActive = true;
        ApplyApparentSize();

        manualTrajectoryBlocked = false;
    }

    public void SetMoveSpeed(float speed)
    {
        if (!IsMoving && !prepared) moveSpeed = Mathf.Max(0.001f, speed);
    }

    // Call while the screen is black, BEFORE fade-in, to prevent a size jump.
    public bool PrepareForPlayback()
    {
        if (!IsReady)
        {
            Debug.LogError("SphereController: invalid trajectory, camera or calibration.", this);
            return false;
        }
        ResetSphere();
        CaptureSizeReference();
        scaleCompensationActive = true;
        prepared = true;
        ApplyApparentSize();
        return true;
    }

    // Start without changing position or scale after the preview interval.
    public bool StartPreparedPlayback()
    {
        if (!prepared || !IsReady || IsMoving) return false;
        prepared = false;
        IsMoving = true;
        moveStartedAt = Time.realtimeSinceStartup;
        PlaybackStarted?.Invoke();
        return true;
    }

    public void Play() => Restart();
    public void Restart()
    {
        if (manualTrajectoryBlocked)
        {
            Debug.LogWarning("Manual playback blocked: load or apply a valid stimulus first.", this);
            return;
        }
        if (PrepareForPlayback()) StartPreparedPlayback();
    }

    public void Stop()
    {
        bool active = IsMoving || prepared;
        IsMoving = false;
        prepared = false;
        RestoreUncompensatedScale();
        if (active) PlaybackCancelled?.Invoke();
    }

    public void ResetSphere()
    {
        Stop();
        ActualMovementSeconds = 0f;
        if (startPoint != null) transform.position = startPoint.position;
        CaptureSizeReference();
    }

    private void OnDisable() => Stop();
}
