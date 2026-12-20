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
    [Tooltip("World Z of the reference sphere in the original size-calibration scene. Both sphere sizes are normalized to this fixed depth, NOT the current reference Z. Set to the original experiment's reference Z.")]
    [SerializeField] private float sizeCalibrationWorldZ = -0.707f;

    // Capture the reference's Inspector scale once, before any compensation.
    // Every subsequent scale is calculated from this baseline, never from the last trial.
    private Transform capturedReference;
    private Vector3 uncompensatedReferenceScale;
    public float SizeCalibrationWorldZ => sizeCalibrationWorldZ;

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
                ApplyReferenceApparentSize();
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
        // Validate before moving the reference; an invalid size anchor cannot
        // be used to present angular stimuli.
        float anchorDepth = SizeCalibrationDepth(position);
        if (!IsPositiveFinite(anchorDepth))
            throw new InvalidOperationException("Size Calibration World Z is behind the camera or invalid.");
        EnsureReferenceBaseScale();
        sizeReferenceSphere.position = position;
        ApplyReferenceApparentSize();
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
            throw new ArgumentException("Static reference-relative disparity must be finite.");
        // Keep the original fixed-reference experiment's serialized start Z values.
        float startZ = useDirectionSpecificReferenceZ
            ? (away ? directionalNearToFarStartZ : directionalFarToNearStartZ)
            : (away ? nearStartZ : farStartZ);
        if (float.IsNaN(startZ) || float.IsInfinity(startZ))
            throw new InvalidOperationException("Comparison sphere start Z must be finite.");
        start = new Vector3(comparisonX, comparisonY, startZ);
        // Balanced Static ZDP is independent of the reference. The JSON angle
        // is the comparison endpoint's relative disparity, not its absolute angle.
        double referenceRaw = disparityCalculator.AngularRawDisparityPixels(referencePosition);
        double referenceAngle = disparityCalculator.AngularDisparityDeg(referenceRaw, staticShiftPx);
        end = disparityCalculator.CalculatePositionFromStaticDisparity(
            new Vector3(comparisonX, comparisonY, referencePosition.z),
            referenceAngle + staticAngleDeg, staticShiftPx);
        double actualRelative = disparityCalculator.AngularDisparityDeg(
            disparityCalculator.AngularRawDisparityPixels(end), staticShiftPx) - referenceAngle;
        if (Math.Abs(actualRelative - staticAngleDeg) > 0.00001 ||
            (staticAngleDeg != 0 && Math.Sign(actualRelative) != Math.Sign(staticAngleDeg)))
            throw new InvalidOperationException(
                $"Requested relative angle {staticAngleDeg:F8} deg cannot be resolved. " +
                $"Static reference={referenceAngle:F8} deg, relative={actualRelative:F8} deg.");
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
        IsPositiveFinite(SizeCalibrationDepth(sizeReferenceSphere != null ? sizeReferenceSphere.position : startPoint.position)) &&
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
    // Only experiment playback opts into timed motion. The original manual
    // playback and fixed-speed MoveTowards branch remain unchanged.
    private float timedMovementDuration;
    private double timedMovementStartedAt;
    private Vector3 timedMovementStart, timedMovementEnd;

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

        if (timedMovementDuration > 0f)
        {
            // Use absolute frame time, not accumulated delta time. Every trial
            // has the same planned duration, with only display-frame rounding.
            double elapsed = Time.unscaledTimeAsDouble - timedMovementStartedAt;
            float t = Mathf.Clamp01((float)(elapsed / timedMovementDuration));
            transform.position = Vector3.Lerp(timedMovementStart, timedMovementEnd, t);
            ApplyApparentSize();
            if (elapsed < timedMovementDuration) return;
            transform.position = timedMovementEnd;
            ActualMovementSeconds = (float)elapsed;
        }
        else
        {
            transform.position = Vector3.MoveTowards(transform.position, endPoint.position, moveSpeed * Time.deltaTime);
            ApplyApparentSize();
            if ((transform.position - endPoint.position).sqrMagnitude > 1e-12f) return;
            transform.position = endPoint.position;
            ActualMovementSeconds = Time.realtimeSinceStartup - moveStartedAt;
        }
        ApplyApparentSize();
        IsMoving = false;
        timedMovementDuration = 0f;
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

    private static bool IsPositiveFinite(float value) =>
        value > 0f && !float.IsNaN(value) && !float.IsInfinity(value);

    private float SizeCalibrationDepth(Vector3 referencePosition)
    {
        // With no reference assigned, keep the original start-point fallback.
        if (sizeReferenceSphere != null)
            referencePosition.z = sizeCalibrationWorldZ;
        return CameraDepth(referencePosition);
    }

    private void EnsureReferenceBaseScale()
    {
        if (sizeReferenceSphere == null || capturedReference == sizeReferenceSphere) return;
        capturedReference = sizeReferenceSphere;
        uncompensatedReferenceScale = sizeReferenceSphere.localScale;
    }

    private void ApplyReferenceApparentSize()
    {
        if (sizeReferenceSphere == null || sizeReferenceSphere == transform ||
            sizeReferenceSphere.IsChildOf(transform) || transform.IsChildOf(sizeReferenceSphere))
            return;
        EnsureReferenceBaseScale();
        float anchorDepth = SizeCalibrationDepth(sizeReferenceSphere.position);
        float actualDepth = CameraDepth(sizeReferenceSphere.position);
        if (IsPositiveFinite(anchorDepth) && IsPositiveFinite(actualDepth))
            sizeReferenceSphere.localScale = uncompensatedReferenceScale * (actualDepth / anchorDepth);
    }

    private void CaptureSizeReference()
    {
        // Stop()/ResetSphere() restore the comparison's base Inspector scale
        // before reaching here; this prevents cumulative scale drift.
        SizeReferenceScale = transform.localScale;
        Transform reference = sizeReferenceSphere != null ? sizeReferenceSphere : startPoint;
        SizeReferenceDepth = reference != null ? SizeCalibrationDepth(reference.position) : 0f;
        ApplyReferenceApparentSize();
    }

    private void RestoreUncompensatedScale()
    {
        if (!scaleCompensationActive) return;
        transform.localScale = SizeReferenceScale;
        scaleCompensationActive = false;
    }

    private void ApplyApparentSize()
    {
        if (!scaleCompensationActive || stereoCamera == null || !IsPositiveFinite(SizeReferenceDepth)) return;
        float depth = CameraDepth(transform.position);
        if (IsPositiveFinite(depth)) transform.localScale = SizeReferenceScale * (depth / SizeReferenceDepth);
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
    public bool StartPreparedPlayback() => StartPreparedPlayback(0f);

    public bool StartPreparedPlayback(float fixedDurationSeconds)
    {
        if (!prepared || !IsReady || IsMoving ||
            float.IsNaN(fixedDurationSeconds) || float.IsInfinity(fixedDurationSeconds) ||
            fixedDurationSeconds < 0f) return false;
        timedMovementDuration = fixedDurationSeconds;
        timedMovementStartedAt = Time.unscaledTimeAsDouble;
        timedMovementStart = startPoint.position;
        timedMovementEnd = endPoint.position;
        if (fixedDurationSeconds > 0f)
            moveSpeed = Vector3.Distance(timedMovementStart, timedMovementEnd) / fixedDurationSeconds;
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
        timedMovementDuration = 0f;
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
