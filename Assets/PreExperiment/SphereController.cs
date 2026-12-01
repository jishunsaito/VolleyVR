using System;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Move the comparison sphere; always compensate apparent size.</summary>
[DefaultExecutionOrder(-100)]
public class SphereController : MonoBehaviour
{
    [Header("Trajectory")]
    [SerializeField] private Transform startPoint;
    [SerializeField] private Transform endPoint;
    [Min(0.001f)] [SerializeField] private float moveSpeed = 2f;
    [SerializeField] private bool playOnStart = false;
    [Header("Size compensation")]
    [SerializeField] private Transform stereoCamera;
    [Header("Endpoint fade")]
    [Min(0f)] [SerializeField] private float fadeDuration = 0.10f;
    [SerializeField] private Renderer[] fadeRenderers;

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
    public bool IsFading { get; private set; }
    public float ActualMovementSeconds { get; private set; }
    public float ActualFadeSeconds { get; private set; }
    public float SizeReferenceDepth { get; private set; }
    public Vector3 SizeReferenceScale { get; private set; }
    public bool IsReady => startPoint != null && endPoint != null && startPoint != endPoint &&
        !startPoint.IsChildOf(transform) && !endPoint.IsChildOf(transform) && stereoCamera != null &&
        SizeReferenceDepth > 0f && moveSpeed > 0f &&
        CameraDepth(startPoint.position) > 0f && CameraDepth(endPoint.position) > 0f &&
        Vector3.Distance(startPoint.position, endPoint.position) > 0.000001f;

    private struct FadeSlot
    {
        public Renderer renderer;
        public int index;
        public int colorId;
        public Color originalColor;
        public MaterialPropertyBlock originalBlock;
        public MaterialPropertyBlock workingBlock;
    }
    private readonly System.Collections.Generic.List<FadeSlot> slots = new System.Collections.Generic.List<FadeSlot>();
    private bool[] initialRendererEnabled;
    private float moveStartedAt;
    private float fadeStartedAt;
    private bool pendingAutoPlay;

    private void Awake()
    {
        SizeReferenceScale = transform.localScale;
        // A single calibration for all stimuli: never recalculate on replay/load.
        SizeReferenceDepth = stereoCamera != null ? CameraDepth(transform.position) : 0f;
        if (SizeReferenceDepth <= 0f && startPoint != null && stereoCamera != null)
            SizeReferenceDepth = CameraDepth(startPoint.position);
        if (fadeRenderers == null || fadeRenderers.Length == 0)
            fadeRenderers = GetComponentsInChildren<Renderer>(true);
        CacheFadeMaterials();
        ResetSphere();
        pendingAutoPlay = playOnStart;
    }

    private void Update()
    {
        // Delay autoplay until all other components have completed Start().
        if (pendingAutoPlay || (Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame))
        {
            pendingAutoPlay = false;
            Restart();
            return;
        }
        if (Time.deltaTime <= 0f) return;
        if (IsMoving)
        {
            transform.position = Vector3.MoveTowards(transform.position, endPoint.position,
                moveSpeed * Time.deltaTime);
            ApplyApparentSize();
            if ((transform.position - endPoint.position).sqrMagnitude <= 1e-12f)
            {
                transform.position = endPoint.position;
                ApplyApparentSize();
                IsMoving = false;
                ActualMovementSeconds = Time.time - moveStartedAt;
                IsFading = true;
                fadeStartedAt = Time.time;
                EndpointReached?.Invoke();
                if (fadeDuration <= 0f) FinishPlayback();
            }
        }
        else if (IsFading)
        {
            float t = Mathf.Clamp01((Time.time - fadeStartedAt) / fadeDuration);
            SetOpacity(1f - t);
            if (t >= 1f) FinishPlayback();
        }
    }

    private void LateUpdate() => ApplyApparentSize();

    public float CameraDepth(Vector3 worldPosition)
    {
        return stereoCamera == null ? 0f : Vector3.Dot(worldPosition - stereoCamera.position, stereoCamera.forward);
    }

    private void ApplyApparentSize()
    {
        if (stereoCamera == null || SizeReferenceDepth <= 0f) return;
        float depth = CameraDepth(transform.position);
        if (depth > 0f) transform.localScale = SizeReferenceScale * (depth / SizeReferenceDepth);
    }

    // Called by StimulusController when loading JSON. Markers are world positions.
    public void ConfigureTrajectory(Vector3 start, Vector3 end, float speed, float fadeSeconds)
    {
        if (startPoint == null || endPoint == null || startPoint == endPoint ||
            startPoint == transform || endPoint == transform ||
            startPoint.IsChildOf(transform) || endPoint.IsChildOf(transform))
            throw new InvalidOperationException("Assign separate StartPoint and EndPoint markers.");
        if (speed <= 0f || fadeSeconds < 0f) throw new ArgumentOutOfRangeException("speed/fadeSeconds");
        Stop();
        pendingAutoPlay = false;
        startPoint.position = start;
        endPoint.position = end;
        moveSpeed = speed;
        fadeDuration = fadeSeconds;
        ResetSphere();
    }

    public void SetMoveSpeed(float speed)
    {
        if (IsMoving || IsFading) return;
        moveSpeed = Mathf.Max(0.001f, speed);
    }

    public void Play() => Restart();
    public void Restart()
    {
        pendingAutoPlay = false;
        if (!IsReady) { Debug.LogError("SphereController: invalid trajectory, camera or calibration.", this); return; }
        ResetSphere();
        IsMoving = true;
        moveStartedAt = Time.time;
        PlaybackStarted?.Invoke();
    }

    public void Stop()
    {
        bool active = IsMoving || IsFading;
        IsMoving = false;
        IsFading = false;
        pendingAutoPlay = false;
        if (active) PlaybackCancelled?.Invoke();
    }

    public void ResetSphere()
    {
        Stop();
        ActualMovementSeconds = 0f;
        ActualFadeSeconds = 0f;
        if (startPoint != null) transform.position = startPoint.position;
        RestoreAppearance();
        ApplyApparentSize();
    }

    private void FinishPlayback()
    {
        ActualFadeSeconds = Time.time - fadeStartedAt;
        IsFading = false;
        SetOpacity(0f);
        // Do not deactivate the GameObject: P-key replay must still work.
        foreach (Renderer r in fadeRenderers) if (r != null) r.enabled = false;
        PlaybackFinished?.Invoke();
    }

    private void OnDisable() => Stop();

    private void CacheFadeMaterials()
    {
        initialRendererEnabled = new bool[fadeRenderers.Length];
        int baseId = Shader.PropertyToID("_BaseColor");
        int colorId = Shader.PropertyToID("_Color");
        for (int n = 0; n < fadeRenderers.Length; n++)
        {
            Renderer r = fadeRenderers[n];
            if (r == null) continue;
            initialRendererEnabled[n] = r.enabled;
            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                int id = m.HasProperty(baseId) ? baseId : m.HasProperty(colorId) ? colorId : -1;
                if (id < 0) { Debug.LogWarning("Fade shader has no _BaseColor or _Color: " + m.name, this); continue; }
                var original = new MaterialPropertyBlock();
                var working = new MaterialPropertyBlock();
                r.GetPropertyBlock(original, i);
                r.GetPropertyBlock(working, i);
                slots.Add(new FadeSlot { renderer = r, index = i, colorId = id,
                    originalColor = m.GetColor(id), originalBlock = original, workingBlock = working });
                // An alpha-capable transparent shader/material must already be configured.
                if (m.renderQueue < 3000)
                    Debug.LogWarning("Set material Surface Type / Rendering Mode to Transparent or Fade: " + m.name, this);
            }
        }
    }

    private void SetOpacity(float opacity)
    {
        foreach (FadeSlot s in slots)
        {
            if (s.renderer == null) continue;
            Color c = s.originalColor;
            c.a *= opacity;
            s.workingBlock.SetColor(s.colorId, c);
            s.renderer.SetPropertyBlock(s.workingBlock, s.index);
        }
    }

    private void RestoreAppearance()
    {
        if (initialRendererEnabled == null) return;
        for (int i = 0; i < fadeRenderers.Length; i++)
            if (fadeRenderers[i] != null) fadeRenderers[i].enabled = initialRendererEnabled[i];
        foreach (FadeSlot s in slots)
            if (s.renderer != null) s.renderer.SetPropertyBlock(s.originalBlock, s.index);
    }
}
