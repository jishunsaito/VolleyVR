using UnityEngine;

/// <summary>
/// Perception experiment HIT controller. Use instead of DHITController.
/// Static: initialise from the Inspector, then allow manual UI changes.
/// Dynamic: move the ZDP opposite to the ball's depth motion at a fixed
/// binocular disparity-angle rate, stopping at the selected pole.
/// </summary>
public class Perception_DHITController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private BallDisparityCalculator ballDisparityCalculator;
    [SerializeField] private ImageController imageController;

    [Header("HIT Mode")]
    [Tooltip("OFF = Static HIT, ON = Dynamic HIT")]
    [SerializeField] private bool dhitEnabled = false;

    [Tooltip("初期の片眼シフト量 [px]。Static中のUI操作で更新されます。")]
    [SerializeField] private float baseShiftPixels = 0f;

    [Header("Dynamic HIT")]
    [Tooltip("左右合計の追加視差角の変化速度 [deg/s]。目標Poleの残留視差角を基準に制御します。")]
    [Min(0f)] [SerializeField] private float disparityAngleSpeedDegPerSec = 0.28f;

    [Tooltip("奥行き速度の符号判定用デッドゾーン [m/s]")]
    [Min(0f)] [SerializeField] private float depthVelocityDeadZoneMps = 0.0001f;

    [Header("Display / Viewer Geometry")]
    [Tooltip("BallDisparityCalculatorのDisplay Pixel Pitchと同じ値を設定 [mm/px]")]
    [Min(0.000001f)] [SerializeField] private float displayPixelPitchMm = 0.23734f;
    // Match the original BallDisparityCalculator constants.
    private const double ViewingDistanceMm = 1000.0;
    private const double IpdMm = 63.0;

    private enum TargetPole { None, Near, Far }

    [Header("Runtime Monitor")]
    [SerializeField] private TargetPole currentTargetPole = TargetPole.None;
    [SerializeField] private float currentShiftPixels;
    [SerializeField] private float targetShiftPixels;
    [SerializeField] private float currentBallDepthMeters;
    [SerializeField] private float currentDepthVelocityMps;
    [SerializeField] private float currentDhitVelocityPxPerSec;
    [SerializeField] private float currentFrameRateFps;
    [SerializeField] private float currentAdditionalDisparityAngleVelocityDegPerSec;
    [SerializeField] private float targetPoleDisparityAngleDeg;
    [SerializeField] private string status = "Not initialized";
    [Tooltip("初期値が目標Poleの外側にあり、意図した視差方向と逆に移動する場合はON")]
    [SerializeField] private bool shiftDirectionOpposesIntended;
    [SerializeField] private float remainingShiftPixels;
    [SerializeField] private float remainingShiftTimeSec;
    [SerializeField] private bool externalShiftChanged;

    private bool initialized;
    private bool observedDynamicMode;
    private bool depthInitialized;
    private float previousBallDepthMeters;
    private bool trialActive = true;

    public bool DHITEnabled => dhitEnabled;
    public bool IsDynamic => dhitEnabled;
    public float BaseShiftPixels => baseShiftPixels;
    public float CurrentShiftPixels => currentShiftPixels;
    public float CurrentFinalShiftPixels => currentShiftPixels;
    public float CurrentDynamicShiftPixels => currentShiftPixels - baseShiftPixels;
    public float CurrentAdditionalDisparityPx => -2f * CurrentDynamicShiftPixels;
    public float TargetShiftPixels => targetShiftPixels;
    public float CurrentBallDepthMeters => currentBallDepthMeters;
    public float CurrentDepthVelocityMps => currentDepthVelocityMps;
    public float CurrentDhitVelocityPxPerSec => currentDhitVelocityPxPerSec;
    public float CurrentFrameRateFps => currentFrameRateFps;
    public float CurrentAdditionalDisparityAngleVelocityDegPerSec =>
        currentAdditionalDisparityAngleVelocityDegPerSec;
    public float TargetPoleDisparityAngleDeg => targetPoleDisparityAngleDeg;
    public string CurrentTargetPole => currentTargetPole.ToString();
    public string Status => status;
    public float NearPoleTargetShiftPixels =>
        ballDisparityCalculator != null && ballDisparityCalculator.HasNearPole
            ? ballDisparityCalculator.NearPoleDisparityPixels * 0.5f : 0f;
    public float FarPoleTargetShiftPixels =>
        ballDisparityCalculator != null && ballDisparityCalculator.HasFarPole
            ? ballDisparityCalculator.FarPoleDisparityPixels * 0.5f : 0f;

    // Pure preflight calculation using exactly the pole, units, angular
    // conversion and speed used by LateUpdate. Does not move the ZDP.
    // away=true (Near_To_Far) targets Near; approach targets Far.
    public bool TryGetTrialTargetTiming(bool away, float initialShiftPixels,
        out float targetShift, out float requiredSeconds, out string reason)
    {
        targetShift = 0f;
        requiredSeconds = 0f;
        reason = "";
        if (imageController == null || ballDisparityCalculator == null ||
            (away ? !ballDisparityCalculator.HasNearPole : !ballDisparityCalculator.HasFarPole))
        {
            reason = "Target pole / DHIT references unavailable.";
            return false;
        }
        float rawPole = away ? ballDisparityCalculator.NearPoleDisparityPixels
                            : ballDisparityCalculator.FarPoleDisparityPixels;
        targetShift = rawPole * 0.5f;
        float residual = rawPole - 2f * initialShiftPixels;
        if (!IsValidDisparityGeometry(residual) ||
            float.IsNaN(disparityAngleSpeedDegPerSec) ||
            float.IsInfinity(disparityAngleSpeedDegPerSec) ||
            disparityAngleSpeedDegPerSec <= 0f)
        {
            reason = "Invalid DHIT geometry or non-positive angular shift speed.";
            return false;
        }
        requiredSeconds = Mathf.Abs(DispPxToAngleDeg(residual)) / disparityAngleSpeedDegPerSec;
        if (float.IsNaN(requiredSeconds) || float.IsInfinity(requiredSeconds))
        {
            reason = "Invalid target shift duration.";
            return false;
        }
        return true;
    }

    private void Awake()
    {
        observedDynamicMode = dhitEnabled;
        initialized = true;
        ResetMotionState();
        ApplyShift(baseShiftPixels);
        targetShiftPixels = currentShiftPixels;
        status = dhitEnabled ? "Dynamic: waiting for motion" : "Static: manual UI enabled";
    }

    private void Start()
    {
        // Apply the Inspector's initial value again after Awake initialization.
        ApplyShift(baseShiftPixels);
        targetShiftPixels = currentShiftPixels;
    }

    // The existing calculator updates its results in Update().
    private void LateUpdate()
    {
        if (imageController == null)
        {
            status = "ImageController not assigned";
            return;
        }

        SyncMode();
        ZeroVelocityReadouts();

        // Actual frame interval: no fixed FPS or targetFrameRate assumption.
        // Use unscaled time to keep the angular rate in real seconds.
        float dt = Time.unscaledDeltaTime;
        currentFrameRateFps = dt > 0f ? 1f / dt : 0f;

        if (!dhitEnabled)
        {
            // DO NOT call SetShiftPixels every frame in Static mode.
            // Existing UI can write directly to ImageController.
            CaptureCurrentShiftAsBase();
            status = "Static: manual UI enabled";
            return;
        }

        externalShiftChanged = Mathf.Abs(imageController.shiftPixels - currentShiftPixels) > 0.0001f;
        currentShiftPixels = imageController.shiftPixels;
        if (!trialActive)
        {
            status = "Dynamic: trial ended";
            return;
        }

        if (ballDisparityCalculator == null || !ballDisparityCalculator.HasBall)
        {
            ResetMotionState();
            status = "Dynamic: ball/calculator unavailable";
            return;
        }

        // Do not advance the experiment while Unity's game time is paused.
        if (dt <= 0f || Time.deltaTime <= 0f) return;

        currentBallDepthMeters = ballDisparityCalculator.DepthMeters;
        if (!depthInitialized)
        {
            previousBallDepthMeters = currentBallDepthMeters;
            depthInitialized = true;
            status = "Dynamic: waiting for motion";
            return;
        }

        currentDepthVelocityMps = (currentBallDepthMeters - previousBallDepthMeters) / dt;
        previousBallDepthMeters = currentBallDepthMeters;

        // Approach => Far (reduce shiftPixels, increase crossed disparity).
        // Recede   => Near (increase shiftPixels, increase uncrossed disparity).
        if (currentDepthVelocityMps < -depthVelocityDeadZoneMps)
            currentTargetPole = TargetPole.Far;
        else if (currentDepthVelocityMps > depthVelocityDeadZoneMps)
            currentTargetPole = TargetPole.Near;
        // Once a direction has been detected, keep moving toward its pole
        // even on frames with zero depth velocity. Stop at zero disparity.
        // If the ball reverses direction, select the opposite pole.
        if (currentTargetPole == TargetPole.None)
        {
            status = "Dynamic: waiting for motion";
            return;
        }

        float rawPoleDisparity;
        if (currentTargetPole == TargetPole.Far && ballDisparityCalculator.HasFarPole)
            rawPoleDisparity = ballDisparityCalculator.FarPoleDisparityPixels;
        else if (currentTargetPole == TargetPole.Near && ballDisparityCalculator.HasNearPole)
            rawPoleDisparity = ballDisparityCalculator.NearPoleDisparityPixels;
        else
        {
            status = "Dynamic: target pole unavailable";
            return;
        }

        // Existing sign convention: shifted disparity = raw disparity - 2 * shift.
        targetShiftPixels = rawPoleDisparity * 0.5f;
        float residualPx = rawPoleDisparity - 2f * currentShiftPixels;
        if (!IsValidDisparityGeometry(residualPx))
        {
            status = "Dynamic: invalid disparity geometry";
            return;
        }
        targetPoleDisparityAngleDeg = DispPxToAngleDeg(residualPx);

        // The target's zero disparity takes priority over the initial shift.
        // If the starting shift is outside the pole interval, these two
        // requirements (target zero, intended sign) can conflict. Report it
        // in the Inspector instead of silently blocking all movement.
        shiftDirectionOpposesIntended =
            (currentTargetPole == TargetPole.Far && currentShiftPixels < targetShiftPixels) ||
            (currentTargetPole == TargetPole.Near && currentShiftPixels > targetShiftPixels);
        remainingShiftPixels = targetShiftPixels - currentShiftPixels;
        remainingShiftTimeSec = disparityAngleSpeedDegPerSec > 0f
            ? Mathf.Abs(targetPoleDisparityAngleDeg) / disparityAngleSpeedDegPerSec : 0f;

        if (currentShiftPixels == targetShiftPixels)
        {
            status = "Dynamic: target reached";
            return;
        }

        float maxAngleStep = disparityAngleSpeedDegPerSec * dt;
        if (maxAngleStep <= 0f)
        {
            status = "Dynamic: zero shift speed";
            return;
        }

        // Use the same centered geometry as the unmodified calculator.
        // Move the selected pole's residual angle toward zero.
        if (!TryMoveDisparityTowardsZeroByAngle(
            residualPx, maxAngleStep, out float nextResidualPx))
        {
            status = "Dynamic: invalid disparity geometry";
            return;
        }

        float beforeShift = currentShiftPixels;
        float beforeAngle = targetPoleDisparityAngleDeg;
        float nextShift = (rawPoleDisparity - nextResidualPx) * 0.5f;
        // Avoid crossing the pole or moving in the wrong direction due to rounding.
        nextShift = Mathf.Clamp(nextShift, Mathf.Min(beforeShift, targetShiftPixels),
            Mathf.Max(beforeShift, targetShiftPixels));
        ApplyShift(nextShift);

        targetPoleDisparityAngleDeg = DispPxToAngleDeg(
            rawPoleDisparity - 2f * currentShiftPixels);
        currentDhitVelocityPxPerSec = (currentShiftPixels - beforeShift) / dt;
        currentAdditionalDisparityAngleVelocityDegPerSec =
            (targetPoleDisparityAngleDeg - beforeAngle) / dt;
        remainingShiftPixels = targetShiftPixels - currentShiftPixels;
        remainingShiftTimeSec = Mathf.Abs(targetPoleDisparityAngleDeg) / disparityAngleSpeedDegPerSec;
        status = currentShiftPixels == targetShiftPixels
            ? "Dynamic: target reached"
            : Mathf.Abs(currentShiftPixels - beforeShift) < 0.000001f
                ? "Dynamic: shift not applied (check ImageController)"
                : shiftDirectionOpposesIntended
                    ? "Dynamic: shifting toward " + currentTargetPole + " (start outside target interval)"
                    : "Dynamic: shifting toward " + currentTargetPole;
    }

    // UI Toggle.onValueChanged(bool)
    public void SetDHITEnabled(bool enabled) => SetDynamicEnabled(enabled);

    public void SetDynamicEnabled(bool enabled)
    {
        dhitEnabled = enabled;
        if (initialized) SyncMode();
    }

    private void SyncMode()
    {
        if (observedDynamicMode == dhitEnabled || imageController == null) return;

        if (dhitEnabled)
        {
            // Start Dynamic from the most recent manual Static value.
            CaptureCurrentShiftAsBase();
            trialActive = true;
        }
        else
        {
            // Restore the last Static value once, then release control to UI.
            ApplyShift(baseShiftPixels);
        }

        observedDynamicMode = dhitEnabled;
        ResetMotionState();
    }

    // UI Slider.onValueChanged(float), or an existing UI can call
    // ImageController.SetShiftPixels directly while Static.
    public void SetBaseShiftPixels(float shiftPixels)
    {
        baseShiftPixels = shiftPixels;
        if (!dhitEnabled)
        {
            ApplyShift(baseShiftPixels);
            baseShiftPixels = currentShiftPixels;
            targetShiftPixels = currentShiftPixels;
        }
    }

    public void CaptureCurrentShiftAsBase()
    {
        if (imageController == null) return;
        currentShiftPixels = imageController.shiftPixels;
        baseShiftPixels = currentShiftPixels;
        targetShiftPixels = currentShiftPixels;
    }

    // Call when replaying a ball trajectory, ideally before moving the ball.
    public void BeginTrial() => BeginTrial(dhitEnabled);

    public void BeginTrial(bool dynamicCondition)
    {
        if (imageController != null && !observedDynamicMode)
            CaptureCurrentShiftAsBase();
        dhitEnabled = dynamicCondition;
        observedDynamicMode = dynamicCondition;
        trialActive = true;
        ResetMotionState();
        ApplyShift(baseShiftPixels);
        targetShiftPixels = currentShiftPixels;
        status = "Trial started";
    }

    // Manual reset / angular calibration: restore the base shift without changing
    // the selected Static/Dynamic mode and without starting motion.
    public void RestoreBaseShiftForPreview()
    {
        if (imageController == null)
            throw new System.InvalidOperationException("ImageController is not assigned.");
        trialActive = false;
        ApplyShift(baseShiftPixels);
        ResetMotionState();
        status = "Preview: base shift restored";
    }

    // Freeze the final shift. The next BeginTrial restores the starting shift.
    public void EndTrial()
    {
        trialActive = false;
        ResetMotionState();
        status = "Trial ended";
    }

    public void NotifyTrajectoryDiscontinuity() => ResetMotionState();

    // The original BallDisparityCalculator keeps its conversion private.
    // Reuse its raw pole disparity, but perform the control-only inverse here.
    private bool IsValidDisparityGeometry(float disparityPixels)
    {
        return displayPixelPitchMm > 0f && !float.IsInfinity(displayPixelPitchMm)
            && !float.IsNaN(disparityPixels) && !float.IsInfinity(disparityPixels)
            && IpdMm + (double)disparityPixels * displayPixelPitchMm > 0.0;
    }

    private float DispPxToAngleDeg(float disparityPixels)
    {
        double beta = 2.0 * System.Math.Atan(IpdMm / (2.0 * ViewingDistanceMm));
        double alpha = 2.0 * System.Math.Atan(
            (IpdMm + (double)disparityPixels * displayPixelPitchMm) /
            (2.0 * ViewingDistanceMm));
        return (float)((alpha - beta) * 180.0 / System.Math.PI);
    }

    private bool TryMoveDisparityTowardsZeroByAngle(
        float disparityPixels, float maxAngleStepDeg, out float nextDisparityPixels)
    {
        nextDisparityPixels = disparityPixels;
        if (!IsValidDisparityGeometry(disparityPixels) ||
            float.IsNaN(maxAngleStepDeg) || float.IsInfinity(maxAngleStepDeg) ||
            maxAngleStepDeg < 0f)
            return false;

        float angle = DispPxToAngleDeg(disparityPixels);
        float nextAngle = Mathf.MoveTowards(angle, 0f, maxAngleStepDeg);
        if (nextAngle == 0f)
        {
            nextDisparityPixels = 0f;
            return true;
        }

        double beta = 2.0 * System.Math.Atan(IpdMm / (2.0 * ViewingDistanceMm));
        double alpha = beta + nextAngle * System.Math.PI / 180.0;
        double disparityMm = 2.0 * ViewingDistanceMm * System.Math.Tan(alpha / 2.0) - IpdMm;
        nextDisparityPixels = (float)(disparityMm / displayPixelPitchMm);
        return true;
    }

    private void ApplyShift(float shiftPixels)
    {
        currentShiftPixels = shiftPixels;
        if (imageController == null) return;
        imageController.SetShiftPixels(shiftPixels);
        currentShiftPixels = imageController.shiftPixels;
    }

    private void ZeroVelocityReadouts()
    {
        currentDhitVelocityPxPerSec = 0f;
        currentAdditionalDisparityAngleVelocityDegPerSec = 0f;
    }

    private void ResetMotionState()
    {
        depthInitialized = false;
        previousBallDepthMeters = 0f;
        currentBallDepthMeters = 0f;
        currentDepthVelocityMps = 0f;
        currentTargetPole = TargetPole.None;
        targetShiftPixels = currentShiftPixels;
        targetPoleDisparityAngleDeg = 0f;
        remainingShiftPixels = 0f;
        remainingShiftTimeSec = 0f;
        shiftDirectionOpposesIntended = false;
        externalShiftChanged = false;
        ZeroVelocityReadouts();
    }
}
