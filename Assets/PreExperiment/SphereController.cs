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

    // Kept for compatibility with existing StimulusController calls only.
    [HideInInspector] [SerializeField] private float fadeDuration = 0.10f;

    public event Action PlaybackStarted;
    public event Action EndpointReached;
    public event Action PlaybackFinished;
    public event Action PlaybackCancelled;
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

    private bool prepared;
    private bool scaleCompensationActive;
    private float moveStartedAt;

    private void Awake() => ResetSphere();

    private void Update()
    {
        if (ManualKeyboardEnabled && Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame)
        {
            Restart();
            return;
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
