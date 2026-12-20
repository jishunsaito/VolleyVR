using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;

public class PreExperimentalController : MonoBehaviour
{
    [Header("Controllers")]
    [SerializeField] private SphereController sphereController;
    [SerializeField] private Perception_DHITController dhitController;
    [SerializeField] private ImageController imageController;
    [Tooltip("Optional: disable the manual stimulus controller during the experiment to avoid duplicate HIT events.")]
    [SerializeField] private StimulusController manualStimulusController;

    [Header("Experiment Mode")]
    [Tooltip("OFF: fixed reference (original experiment). ON: reference and comparison start Z depend on motion direction. Changes apply before a new session or manual preview load.")]
    [SerializeField] private bool useDirectionSpecificReferenceZ = false;

    public void ApplyReferenceModeForPreview()
    {
        if (IsRunning || sphereController == null || sphereController.IsMoving || sphereController.IsFading)
            return;
        sphereController.SetDirectionSpecificReferenceMode(useDirectionSpecificReferenceZ);
    }

    [Header("Stimuli")]
#if UNITY_EDITOR
    [Tooltip("Drag a stimulus JSON folder anywhere under Assets.")]
    [SerializeField] private UnityEditor.DefaultAsset stimulusFolder;
#endif
    [SerializeField, HideInInspector] private List<TextAsset> packedStimulusJsons = new List<TextAsset>();
    [Min(1)] [SerializeField] private int repeatCount = 1;

    [Header("Fixed Movement Duration")]
    [Tooltip("ON: randomize start Z and speed together at a fixed motion duration. OFF: use the original resolved start position and the SphereController Move Speed, without any randomization.")]
    [SerializeField] private bool useFixedMovementTime = false;
    [Min(0.001f)]
    [Tooltip("Seconds from movement onset to ball endpoint; excludes fade-in, pre-motion, hold and fade-out.")]
    [SerializeField] private float fixedMovementTimeSec = 1.7f;
    [Tooltip("X = minimum offset, Y = maximum offset in meters, relative to the original start Z of each direction. Used only in fixed-duration mode.")]
    [SerializeField] private Vector2 startZOffsetRangeM = new Vector2(-1f, 1f);
    [Tooltip("X = minimum, Y = maximum allowed speed in m/s. Used only in fixed-duration mode. Actual speeds come from the common feasible interval across ALL stimuli.")]
    [SerializeField] private Vector2 moveSpeedRangeMps = new Vector2(3.5f, 4.5f);
    [Min(0f)]
    [Tooltip("Extra time beyond the longest calculated DHIT shift, to cover direction detection and frame rounding. A too-short duration rejects the session before trials.")]
    [SerializeField] private float dhitTimeMarginSec = 0.2f;

    [Header("Result Save Folder")]
    [Tooltip("Completed CSVs only: one Result_<ParticipantID>.csv per participant. If blank, use Result Directory or persistentDataPath/Results. In-progress data is stored separately.")]
    [SerializeField] private string resultDirectoryPath = "";
#if UNITY_EDITOR
    [Tooltip("Optional: drag a folder from the Project window. Result Directory Path takes priority.")]
    [SerializeField] private UnityEditor.DefaultAsset resultDirectory;
#endif
    [SerializeField, HideInInspector] private string packedResultDirectoryPath = "";

    [Header("Timing [sec]")]
    [Min(0f)] [SerializeField] private float fadeInDuration = 0.2f;
    [Min(0f)] [SerializeField] private float preMotionDelay = 0.5f;
    [Min(0f)] [SerializeField] private float postMotionDelay = 0.2f;
    [Min(0f)] [SerializeField] private float fadeOutDuration = 0.2f;

    [Header("Panel Navigation")]
    [SerializeField] private GameObject mainPanel;
    [SerializeField] private GameObject experimentPanel;
    [SerializeField] private Button experimentButton;
    [SerializeField] private Button startButton;
    [SerializeField] private Button backButton;

    [Header("Participant UI")]
    [SerializeField] private TMP_InputField participantIdInput;
    [SerializeField] private TMP_InputField ageInput;
    [SerializeField] private Toggle maleToggle;
    [SerializeField] private Toggle femaleToggle;
    [Tooltip("Optional: participant chooses not to disclose gender.")]
    [SerializeField] private Toggle undisclosedToggle;
    [Tooltip("Optional extra panels to hide during trials. Do not include Experiment Panel, Output Text or Finish Texts.")]
    [SerializeField] private GameObject[] panelsToHide;
    [Tooltip("Operator-only progress and previous response. Never show this on the participant displays.")]
    [UnityEngine.Serialization.FormerlySerializedAs("statusText")]
    [SerializeField] private TMP_Text outputText;
    [Tooltip("Assign one or both participant-display texts for Rest / Finish. Keep outside panels to hide.")]
    [SerializeField] private TMP_Text[] finishTexts;

    public bool IsRunning { get; private set; }
    public bool IsResting { get; private set; }
    public string ResultPath { get; private set; }
    // These two paths identify the planned final CSV, which does not exist
    // until the entire session has completed successfully.
    public string CsvResultPath { get; private set; }
    public string InProgressPath { get; private set; }
    public static string InProgressDirectory => Path.Combine(Application.persistentDataPath, "PreExperiment_InProgress");
    private int csvSavedCount;
    private int sessionTrialCount;
    private bool finalCsvPublished;
    private readonly List<string> sessionJournalPaths = new List<string>();

    private class Trial
    {
        public string fileName;
        public StimulusController.ResolvedStimulus data;
        // Resolved JSON stays immutable and shared with the paired HIT trial.
        // Only these per-pair motion parameters are changed by randomization.
        public Vector3 startPosition;
        public float moveSpeed;
        public float fixedDurationSeconds;
        public float MovementDistance => Vector3.Distance(startPosition, data.endPosition);
        public float PlannedMovementSeconds => fixedDurationSeconds > 0f ? fixedDurationSeconds : MovementDistance / moveSpeed;
        public double? legacyOffsetCm;
        public string CorrectAnswer => (data.targetStaticDisparityDeg ?? legacyOffsetCm ?? 0.0) > 0 ? "Near" : "Far";
        public bool dynamicCondition;
        public int repeat;
        public int block; // Presentation order (1..4), assigned after randomization.
        public int conditionBlock; // 1: away/static, 2: away/dynamic, 3: approach/static, 4: approach/dynamic.
        public string motionDirection => conditionBlock <= 2 ? "Near_To_Far" : "Far_To_Near";
    }

    private sealed class TrialTemplate
    {
        public string fileName;
        public StimulusController.ResolvedStimulus data;
        public bool away;
        public double? legacyOffsetCm;
    }

    private const float DhitTargetTolerancePx = 0.001f;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly List<object[]> rows = new List<object[]>();
    private Coroutine experimentRoutine;
    private bool endpointReached;
    private bool cancelled;
    private bool manualWasEnabled;
    private bool keyboardWasEnabled;
    private bool controlsLocked;
    private bool[] panelStates;
    private float baseShift;
    private Vector3? initialReferencePosition;
    private bool sessionDirectionSpecificReference;
    private float endpointShift;
    private float endpointTime;
    private float sessionMoveSpeed;
    private bool sessionFixedMovementTime;
    private float sessionMovementTimeSec, sessionDhitMarginSec, sessionMinDhitMotionSec;
    private Vector2? sessionEffectiveSpeedRange;
    private float? trialDhitTargetShift, trialDhitRequiredSeconds;
    private Vector2 sessionStartZOffsetRangeM, sessionMoveSpeedRangeMps;
    private Vector3 initialStartPosition, initialEndPosition;
    private bool initialDynamic;
    private string participantId, gender, sessionDate;
    private int age, seed, sessionRepeats;
    private string progressText = "";
    private string completedText = "";
    private string lastAnswerText = "";
    private bool experimentPanelOpen;
    private bool sessionFinished;
    private bool[] uiInteractableStates;

    private Toggle[] GenderToggles => new[] { maleToggle, femaleToggle, undisclosedToggle };
    private void SelectGender(Toggle selected, bool value)
    {
        if (!value) return;
        foreach (Toggle toggle in GenderToggles)
            if (toggle != null && toggle != selected) toggle.SetIsOnWithoutNotify(false);
    }
    private void OnMaleChanged(bool value) => SelectGender(maleToggle, value);
    private void OnFemaleChanged(bool value) => SelectGender(femaleToggle, value);
    private void OnUndisclosedChanged(bool value) => SelectGender(undisclosedToggle, value);

    private static bool Inside(Transform child, GameObject parent) =>
        parent != null && child != null && (child == parent.transform || child.IsChildOf(parent.transform));

    private void ValidatePanels()
    {
        if (mainPanel == null || experimentPanel == null || mainPanel == experimentPanel ||
            Inside(mainPanel.transform, experimentPanel) || Inside(experimentPanel.transform, mainPanel))
            throw new InvalidOperationException("Assign separate Main Panel and Experiment Panel.");
        foreach (GameObject panel in new[] { mainPanel, experimentPanel })
        {
            if (Inside(transform, panel) ||
                (sphereController != null && Inside(sphereController.transform, panel)) ||
                (dhitController != null && Inside(dhitController.transform, panel)) ||
                (imageController != null && Inside(imageController.transform, panel)) ||
                (manualStimulusController != null && Inside(manualStimulusController.transform, panel)))
                throw new InvalidOperationException("Controllers must be outside both panels.");
            if (finishTexts != null && finishTexts.Any(t => t != null && Inside(t.transform, panel)))
                throw new InvalidOperationException("Participant Rest/Finish Texts must be outside both panels.");
        }
        if (experimentButton != null && !Inside(experimentButton.transform, mainPanel))
            throw new InvalidOperationException("Experiment Button must be inside Main Panel.");
        foreach (Selectable control in new Selectable[] { startButton, backButton, participantIdInput,
            ageInput, maleToggle, femaleToggle, undisclosedToggle })
            if (control != null && !Inside(control.transform, experimentPanel))
                throw new InvalidOperationException("Start, Back and participant inputs must be inside Experiment Panel.");
        if (outputText == null || !Inside(outputText.transform, experimentPanel))
            throw new InvalidOperationException("Assign Output Text inside Experiment Panel (operator monitor only).");
    }

    public void OpenExperimentPanel()
    {
        if (IsRunning) return;
        try { ValidatePanels(); }
        catch (Exception e) { SetStatus(e.Message); Debug.LogError(e.Message, this); return; }
        mainPanel.SetActive(false);
        experimentPanel.SetActive(true);
        experimentPanelOpen = true;
        sessionFinished = false;
        progressText = completedText = lastAnswerText = "";
        SetFinishVisible(false);
        SetStatus("Ready - enter participant information and press Start.");
    }

    public void BackToMainPanel()
    {
        if (IsRunning || !experimentPanelOpen) return;
        SetFinishVisible(false);
        if (sessionFinished && imageController != null) imageController.ResetFade();
        experimentPanelOpen = false;
        sessionFinished = false;
        experimentPanel.SetActive(false);
        mainPanel.SetActive(true);
    }

    private void OnEnable()
    {
        ApplyReferenceModeForPreview();
        if (experimentButton != null) experimentButton.onClick.AddListener(OpenExperimentPanel);
        if (startButton != null) startButton.onClick.AddListener(StartExperiment);
        if (backButton != null) backButton.onClick.AddListener(BackToMainPanel);
        if (maleToggle != null) maleToggle.onValueChanged.AddListener(OnMaleChanged);
        if (femaleToggle != null) femaleToggle.onValueChanged.AddListener(OnFemaleChanged);
        if (undisclosedToggle != null) undisclosedToggle.onValueChanged.AddListener(OnUndisclosedChanged);
        if (sphereController != null)
        {
            sphereController.EndpointReached += OnEndpointReached;
            sphereController.PlaybackCancelled += OnPlaybackCancelled;
        }
    }

    private void Start()
    {
        SetFinishVisible(false);
        try { ValidatePanels(); }
        catch (Exception e) { Debug.LogError(e.Message, this); return; }
        experimentPanel.SetActive(false);
        mainPanel.SetActive(true);
        if (ageInput != null) ageInput.contentType = TMP_InputField.ContentType.IntegerNumber;
        if (outputText != null) outputText.richText = true;
    }

    private void OnDisable()
    {
        if (experimentButton != null) experimentButton.onClick.RemoveListener(OpenExperimentPanel);
        if (startButton != null) startButton.onClick.RemoveListener(StartExperiment);
        if (backButton != null) backButton.onClick.RemoveListener(BackToMainPanel);
        if (maleToggle != null) maleToggle.onValueChanged.RemoveListener(OnMaleChanged);
        if (femaleToggle != null) femaleToggle.onValueChanged.RemoveListener(OnFemaleChanged);
        if (undisclosedToggle != null) undisclosedToggle.onValueChanged.RemoveListener(OnUndisclosedChanged);
        if (sphereController != null)
        {
            sphereController.EndpointReached -= OnEndpointReached;
            sphereController.PlaybackCancelled -= OnPlaybackCancelled;
        }
        if (experimentRoutine != null) StopCoroutine(experimentRoutine);
        experimentRoutine = null;
        if (IsRunning) FinishSession(false, "Experiment interrupted.");
    }

    public void StartExperiment()
    {
        if (IsRunning || !experimentPanelOpen) return;
        progressText = completedText = lastAnswerText = "";
        try
        {
            ValidateSetup();
#if UNITY_EDITOR
            RefreshPackedStimulusJsonsEditor();
            RefreshResultDirectoryEditor();
#endif
            // Freeze the selected mode for this complete session.
            sphereController.SetDirectionSpecificReferenceMode(useDirectionSpecificReferenceZ);
            // Direction-specific trials are resolved from their own reference
            // position and the same Balanced ZDP shift, without moving the scene during preflight.
            initialDynamic = dhitController.IsDynamic;
            sessionDirectionSpecificReference = sphereController.UseDirectionSpecificReferenceZ;
            initialReferencePosition = sphereController.ReferenceSphere != null
                ? (Vector3?)sphereController.ReferenceSphere.position : null;
            bool hasAngular = packedStimulusJsons != null &&
                packedStimulusJsons.Any(a => a != null && StimulusController.IsAngularJson(a.text));
            baseShift = hasAngular
                ? StimulusController.CalculateBalancedStaticShift(sphereController)
                : (initialDynamic ? dhitController.BaseShiftPixels : imageController.ShiftPixels);
            // Snapshot Inspector settings and original markers before generating trials.
            // Changes during a running session cannot change any scheduled trial.
            sessionMoveSpeed = sphereController.MoveSpeed;
            sessionFixedMovementTime = useFixedMovementTime;
            sessionMovementTimeSec = fixedMovementTimeSec;
            sessionDhitMarginSec = dhitTimeMarginSec;
            sessionEffectiveSpeedRange = null;
            sessionMinDhitMotionSec = 0f;
            sessionStartZOffsetRangeM = startZOffsetRangeM;
            sessionMoveSpeedRangeMps = moveSpeedRangeMps;
            initialStartPosition = sphereController.StartPoint.position;
            initialEndPosition = sphereController.EndPoint.position;
            List<Trial> trials = CreateTrials();
            rows.Clear();
            DateTime now = DateTime.Now;
            sessionDate = now.ToString("yyyy-MM-dd HH:mm:ss zzz", Invariant);
            ResultPath = null;
            CsvResultPath = null;
            InProgressPath = null;
            sessionJournalPaths.Clear(); // never delete journals of older/interrupted sessions
            csvSavedCount = 0;
            finalCsvPublished = false;
            sessionTrialCount = trials.Count;
            ResultPath = CreateResultPath();
            CsvResultPath = ResultPath;
            // The header is durably written OUTSIDE the completed-result folder
            // before presenting any trial. No final CSV is created yet.
            InProgressPath = CreateJournal(now, rows, "running");
            Debug.Log("[PreExperiment] In-progress CSV journal: " + InProgressPath, this);

            sessionRepeats = repeatCount;
            SetFinishVisible(false);
            sessionFinished = false;
            IsRunning = true;
            LockManualControls();
            dhitController.EndTrial();
            imageController.ResetFade();
            imageController.SetFadeAmount(1f);
            experimentRoutine = StartCoroutine(RunExperimentSafely(trials));
        }
        catch (Exception e)
        {
            if (IsRunning) FinishSession(false, e.Message);
            else SetStatus("Start failed: " + e.Message);
            Debug.LogException(e, this);
        }
    }

    private void ValidateSetup()
    {
        ValidatePanels();
        if (sphereController == null || dhitController == null || imageController == null ||
            participantIdInput == null || ageInput == null || maleToggle == null || femaleToggle == null ||
            experimentButton == null || startButton == null)
            throw new InvalidOperationException("Assign Controllers, ID/Age, Male/Female Toggles, Experiment and Start Buttons.");
        if (GenderToggles.Where(t => t != null).Distinct().Count() != GenderToggles.Count(t => t != null))
            throw new InvalidOperationException("Assign different gender Toggles.");
        if (!sphereController.isActiveAndEnabled || !dhitController.isActiveAndEnabled || !imageController.isActiveAndEnabled)
            throw new InvalidOperationException("Sphere, DHIT and ImageController must be enabled.");
        if (sphereController.IsMoving || sphereController.IsFading)
            throw new InvalidOperationException("Stop manual playback before starting.");
        if (sphereController.StartPoint == null || sphereController.EndPoint == null || sphereController.StereoCamera == null)
            throw new InvalidOperationException("Assign the sphere trajectory markers and camera.");
        if (repeatCount < 1 || !Finite(sphereController.MoveSpeed) || sphereController.MoveSpeed <= 0f || Time.timeScale != 1f)
            throw new InvalidOperationException("Repeat Count and Move Speed must be finite and positive; Time Scale must be 1.");
        ValidateRandomizationSettings();
        if (panelsToHide != null)
            foreach (GameObject panel in panelsToHide)
                if (panel != null && (transform.IsChildOf(panel.transform) ||
                    sphereController.transform.IsChildOf(panel.transform) ||
                    dhitController.transform.IsChildOf(panel.transform) ||
                    imageController.transform.IsChildOf(panel.transform) ||
                    Inside(experimentPanel.transform, panel) || Inside(outputText.transform, panel) ||
                    Inside(panel.transform, experimentPanel) ||
                    (finishTexts != null && finishTexts.Any(t => t != null && Inside(t.transform, panel)))))
                    throw new InvalidOperationException("Panels To Hide must not contain controllers, Experiment Panel, Output Text or Rest/Finish Texts.");
        participantId = participantIdInput.text.Trim();
        int selectedCount = GenderToggles.Count(t => t != null && t.isOn);
        if (selectedCount != 1)
            throw new InvalidOperationException("Select exactly one gender option.");
        gender = maleToggle.isOn ? "Male" : femaleToggle.isOn ? "Female" : "Undisclosed";
        if (participantId.Length == 0 ||
            !int.TryParse(ageInput.text.Trim(), NumberStyles.None, Invariant, out age) || age < 1 || age > 120)
            throw new InvalidOperationException("Enter participant ID and age (1–120).");
    }

    private void ValidateRandomizationSettings()
    {
        // OFF is the untouched constant-speed/original-start mode. Ignore
        // even invalid randomization settings when the switch is OFF.
        if (!useFixedMovementTime) return;
        if (!Finite(fixedMovementTimeSec) || fixedMovementTimeSec < 0.001f ||
            !Finite(dhitTimeMarginSec) || dhitTimeMarginSec < 0f)
            throw new InvalidOperationException("Fixed Movement Time Sec must be positive; DHIT Time Margin Sec must be finite and non-negative.");
        if (!Finite(startZOffsetRangeM.x) || !Finite(startZOffsetRangeM.y) ||
            startZOffsetRangeM.x >= startZOffsetRangeM.y)
            throw new InvalidOperationException("Start Z Offset Range M: X (minimum) must be finite and < Y (maximum).");
        if (!Finite(moveSpeedRangeMps.x) || !Finite(moveSpeedRangeMps.y) ||
            moveSpeedRangeMps.x < 0.001f || moveSpeedRangeMps.x >= moveSpeedRangeMps.y)
            throw new InvalidOperationException("Move Speed Range Mps: require 0.001 <= X (minimum) < Y (maximum), both finite.");
    }

    private static float DrawUniform(System.Random random, Vector2 range) =>
        (float)((double)range.x + ((double)range.y - range.x) * random.NextDouble());

    private void ValidateTrialMotion(string fileName, bool away, Vector3 start, Vector3 end, float speed)
    {
        float startDepth = sphereController.CameraDepth(start);
        float endDepth = sphereController.CameraDepth(end);
        float distance = Vector3.Distance(start, end);
        if (!ValidVector(start) || !ValidVector(end) || !Finite(startDepth) || !Finite(endDepth) ||
            startDepth <= 0f || endDepth <= 0f ||
            (away ? endDepth <= startDepth : endDepth >= startDepth) ||
            !Finite(distance) || distance <= 0.000001f || !Finite(speed) || speed <= 0f ||
            !Finite(distance / speed))
            throw new InvalidDataException(
                $"Invalid motion for {fileName}: start Z={start.z:F4}, end Z={end.z:F4}, speed={speed:F4} m/s. " +
                "Check the Start Z Offset Range, Move Speed Range and camera-space motion direction.");
    }

    // Returns the speed interval attainable by varying start Z across the
    // monotonic part of one trajectory. The intersection across all stimuli
    // is sampled, so positive/negative endpoints never get distinct priors.
    private Vector2 FixedTimeFeasibleSpeedRange(TrialTemplate template)
    {
        Vector3 a = template.data.startPosition, b = a, end = template.data.endPosition;
        a.z += sessionStartZOffsetRangeM.x;
        b.z += sessionStartZOffsetRangeM.y;
        // The inverse for z must have one unambiguous branch.
        if (((double)a.z - end.z) * ((double)b.z - end.z) <= 0.0)
            throw new InvalidDataException("Start Z range crosses the endpoint in " + template.fileName +
                ". Narrow Start Z Offset Range M.");
        float va = Vector3.Distance(a, end) / sessionMovementTimeSec;
        float vb = Vector3.Distance(b, end) / sessionMovementTimeSec;
        ValidateTrialMotion(template.fileName, template.away, a, end, va);
        ValidateTrialMotion(template.fileName, template.away, b, end, vb);
        return new Vector2(Mathf.Min(va, vb), Mathf.Max(va, vb));
    }

    private Vector2 GetCommonFixedTimeSpeedRange(List<TrialTemplate> templates)
    {
        float low = sessionMoveSpeedRangeMps.x;
        float high = sessionMoveSpeedRangeMps.y;
        foreach (TrialTemplate template in templates)
        {
            Vector2 bounds = FixedTimeFeasibleSpeedRange(template);
            low = Mathf.Max(low, bounds.x);
            high = Mathf.Min(high, bounds.y);
        }
        if (!Finite(low) || !Finite(high) || high - low <= 0.00001f)
            throw new InvalidOperationException(
                $"No nonzero common speed interval for ALL stimuli at {sessionMovementTimeSec:F3} s " +
                $"(intersection {low:F4} to {high:F4} m/s). Widen the Start Z Offset / Move Speed range, " +
                "or adjust Fixed Movement Time Sec.");
        return new Vector2(low, high);
    }

    private Vector3 StartForFixedTimeSpeed(TrialTemplate template, float speed)
    {
        Vector3 start = template.data.startPosition, end = template.data.endPosition;
        double distance = (double)speed * sessionMovementTimeSec;
        double dx = (double)start.x - end.x, dy = (double)start.y - end.y;
        double zSquared = distance * distance - dx * dx - dy * dy;
        if (zSquared < 0.0 || double.IsNaN(zSquared) || double.IsInfinity(zSquared))
            throw new InvalidDataException("Invalid fixed-time distance for " + template.fileName);
        // Use the validated range's side, not the nominal marker if
        // the operator specified an asymmetric offset range.
        float minimumStartZ = template.data.startPosition.z + sessionStartZOffsetRangeM.x;
        start.z = (float)(end.z + Math.Sign((double)minimumStartZ - end.z) * Math.Sqrt(zSquared));
        float offset = start.z - template.data.startPosition.z;
        // Only guard float rounding, not clipping or per-stimulus resampling.
        if (offset < sessionStartZOffsetRangeM.x - 0.0001f ||
            offset > sessionStartZOffsetRangeM.y + 0.0001f)
            throw new InvalidDataException("Computed fixed-time start outside the configured range: " + template.fileName);
        return start;
    }

    private void GetDhitTiming(bool away, float initialShift, string label,
        out float targetShift, out float requiredSeconds)
    {
        if (!dhitController.TryGetTrialTargetTiming(away, initialShift,
            out targetShift, out requiredSeconds, out string reason))
            throw new InvalidOperationException("Cannot validate Dynamic ZDP for " + label + ": " + reason);
    }

    private void RequireDhitTime(float requiredSeconds, string label)
    {
        float minimum = requiredSeconds + sessionDhitMarginSec;
        if (!Finite(minimum) || sessionMovementTimeSec < minimum)
            throw new InvalidOperationException(
                $"Fixed Movement Time Sec ({sessionMovementTimeSec:F3} s) is too short for {label}. " +
                $"DHIT needs {requiredSeconds:F3} s + {sessionDhitMarginSec:F3} s margin = {minimum:F3} s. " +
                "Increase Fixed Movement Time Sec. This trial cannot be accepted.");
    }

    private List<Trial> CreateTrials()
    {
        TextAsset[] assets = packedStimulusJsons == null
            ? new TextAsset[0] : packedStimulusJsons.Where(a => a != null).ToArray();
        if (assets.Length == 0) throw new InvalidOperationException("No packed stimulus JSONs. Assign the stimulus folder in the Inspector and rebuild.");
        var blocks = new List<Trial>[] { new List<Trial>(), new List<Trial>(), new List<Trial>(), new List<Trial>() };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var templates = new List<TrialTemplate>();
        seed = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0) & int.MaxValue;
        // Separate stream keeps motion draws independent of block/trial shuffling.
        var speedRandom = new System.Random(seed ^ 0x2F7916C3);
        // Stable pre-shuffle order makes the automatically recorded seed meaningful.
        foreach (TextAsset asset in assets.OrderBy(a => a.name, StringComparer.Ordinal))
        {
            string fileName = asset.name + ".json";
            if (!names.Add(fileName)) throw new InvalidDataException("Duplicate stimulus filename: " + fileName);
            StimulusController.ResolvedStimulus data;
            try { data = StimulusController.ResolveJson(asset.text, sphereController, baseShift); }
            catch (Exception e) { throw new InvalidDataException("Invalid stimulus " + fileName + ": " + e.Message, e); }
            bool angular = data.targetStaticDisparityDeg.HasValue;
            bool away = angular ? data.direction == "Near_To_Far" : fileName.StartsWith("Near_To_Far_", StringComparison.OrdinalIgnoreCase);
            bool approach = angular ? data.direction == "Far_To_Near" : fileName.StartsWith("Far_To_Near_", StringComparison.OrdinalIgnoreCase);
            if (!away && !approach)
                throw new InvalidDataException("Expected Near_To_Far or Far_To_Near: " + fileName);
            if (!sessionFixedMovementTime)
                ValidateTrialMotion(fileName, away, data.startPosition, data.endPosition, sessionMoveSpeed);
            double? legacyOffsetCm = null;
            if (angular)
            {
                if (data.targetStaticDisparityDeg.Value == 0)
                    throw new InvalidDataException("Zero Static disparity has no correct Near/Far answer: " + fileName);
            }
            else
            {
                if (!TryGetOffset(fileName, out double cm))
                    throw new InvalidDataException("Expected signed nonzero offset for legacy JSON: " + fileName);
                legacyOffsetCm = cm;
            }
            templates.Add(new TrialTemplate { fileName = fileName, data = data, away = away,
                legacyOffsetCm = legacyOffsetCm });
        }
        if (sessionFixedMovementTime)
        {
            // Validate DHIT before creating any files or presenting any trial.
            float maxRequired = 0f;
            string limitingStimulus = "Dynamic ZDP";
            foreach (TrialTemplate template in templates)
            {
                GetDhitTiming(template.away, template.data.staticBaseShiftPx ?? baseShift,
                    template.fileName, out _, out float required);
                if (required > maxRequired)
                {
                    maxRequired = required;
                    limitingStimulus = template.fileName;
                }
            }
            RequireDhitTime(maxRequired, limitingStimulus);
            sessionMinDhitMotionSec = maxRequired + sessionDhitMarginSec;
            sessionEffectiveSpeedRange = GetCommonFixedTimeSpeedRange(templates);
        }

        // In the fixed-time mode match speed for opposite signs of each
        // magnitude and direction (as well as Static/Dynamic below).
        var pairedSpeeds = new Dictionary<string, float>();
        foreach (TrialTemplate template in templates)
        {
            string fileName = template.fileName;
            var data = template.data;
            bool away = template.away;
            int firstBlock = away ? 0 : 2;
            for (int rep = 1; rep <= repeatCount; rep++)
            {
                Vector3 trialStart = data.startPosition;
                float trialSpeed;
                if (sessionFixedMovementTime)
                {
                    string pairKey = (away ? "Away|" : "Approach|") +
                        (data.targetStaticDisparityDeg.HasValue ? "Deg|" : "Cm|") +
                        Math.Abs(data.targetStaticDisparityDeg ?? template.legacyOffsetCm.Value).ToString("R", Invariant) +
                        "|" + rep.ToString(Invariant);
                    if (!pairedSpeeds.TryGetValue(pairKey, out trialSpeed))
                    {
                        trialSpeed = DrawUniform(speedRandom, sessionEffectiveSpeedRange.Value);
                        pairedSpeeds.Add(pairKey, trialSpeed);
                    }
                    trialStart = StartForFixedTimeSpeed(template, trialSpeed);
                    // Recalculate with the actual float world coordinates so
                    // the logged speed matches the timed playback exactly.
                    trialSpeed = Vector3.Distance(trialStart, data.endPosition) / sessionMovementTimeSec;
                }
                else
                {
                    // Original mode: nominal JSON/scene start and one fixed speed.
                    // No independent randomization remains.
                    trialSpeed = sessionMoveSpeed;
                }
                ValidateTrialMotion(fileName, away, trialStart, data.endPosition, trialSpeed);

                // Yoke the same draw for Static and Dynamic within each JSON/repeat.
                blocks[firstBlock].Add(new Trial { fileName = fileName, data = data, legacyOffsetCm = template.legacyOffsetCm,
                    startPosition = trialStart, moveSpeed = trialSpeed,
                    fixedDurationSeconds = sessionFixedMovementTime ? sessionMovementTimeSec : 0f,
                    dynamicCondition = false, repeat = rep, conditionBlock = firstBlock + 1 });
                blocks[firstBlock + 1].Add(new Trial { fileName = fileName, data = data, legacyOffsetCm = template.legacyOffsetCm,
                    startPosition = trialStart, moveSpeed = trialSpeed,
                    fixedDurationSeconds = sessionFixedMovementTime ? sessionMovementTimeSec : 0f,
                    dynamicCondition = true, repeat = rep, conditionBlock = firstBlock + 2 });
            }
        }
        if (blocks.Any(b => b.Count == 0))
            throw new InvalidDataException("Both motion directions require at least one stimulus JSON.");
        var random = new System.Random(seed);
        var trials = new List<Trial>();
        // Shuffle the four conditions independently of the trials inside each block.
        int[] blockOrder = { 0, 1, 2, 3 };
        for (int i = blockOrder.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            int swap = blockOrder[i]; blockOrder[i] = blockOrder[j]; blockOrder[j] = swap;
        }
        string[] descriptions = new string[blockOrder.Length];
        for (int position = 0; position < blockOrder.Length; position++)
        {
            List<Trial> block = blocks[blockOrder[position]];
            for (int i = block.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                Trial swap = block[i]; block[i] = block[j]; block[j] = swap;
            }
            foreach (Trial trial in block) trial.block = position + 1;
            descriptions[position] = $"{position + 1}: {block[0].motionDirection} / {(block[0].dynamicCondition ? "Dynamic" : "Static")}";
            trials.AddRange(block);
        }
        Debug.Log("[PreExperiment] Block order (seed " + seed + "): " + string.Join(" | ", descriptions), this);
        Debug.Log("[PreExperiment] Packed JSONs (" + assets.Length + "): " +
            string.Join(", ", assets.Select(a => a.name + ".json").OrderBy(n => n, StringComparer.Ordinal)), this);
        Debug.Log($"[PreExperiment] Fixed movement + randomization: {sessionFixedMovementTime}. " +
            $"Scheduled movement time: {trials.Min(t => t.PlannedMovementSeconds):F3}–{trials.Max(t => t.PlannedMovementSeconds):F3} s.", this);
        if (sessionFixedMovementTime)
            Debug.Log($"[PreExperiment] Fixed movement: {sessionMovementTimeSec:F3} s; " +
                $"DHIT minimum including margin: {sessionMinDhitMotionSec:F3} s. " +
                $"Common speed range: {sessionEffectiveSpeedRange.Value.x:F4}–{sessionEffectiveSpeedRange.Value.y:F4} m/s.", this);
        else
            Debug.Log($"[PreExperiment] Original mode: nominal starting positions; constant speed {sessionMoveSpeed:F3} m/s. " +
                "Verify Dynamic ZDP can reach its target in the shortest trial.", this);
        return trials;
    }

    private static bool ValidVector(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
    private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

    // Wrap iterator advancement so validation, disk and playback errors fail visibly.
    private IEnumerator RunExperimentSafely(List<Trial> trials)
    {
        // StartCoroutine returns only after its first yield; defer work one frame.
        yield return null;
        IEnumerator main = RunExperiment(trials);
        while (true)
        {
            bool more = false;
            object current = null;
            Exception failure = null;
            try { more = main.MoveNext(); if (more) current = main.Current; }
            catch (Exception e) { failure = e; }
            if (failure != null)
            {
                Debug.LogException(failure, this);
                FinishSession(false, failure.Message);
                yield break;
            }
            if (!more) break;
            yield return current;
        }
        FinishSession(true, "Finish — " + trials.Count + " trials completed.");
    }

    private IEnumerator RunExperiment(List<Trial> trials)
    {
        for (int i = 0; i < trials.Count; i++)
        {
            Trial trial = trials[i];
            int blockTotal = trials.Count(t => t.block == trial.block);
            int blockIndex = trials.Take(i + 1).Count(t => t.block == trial.block);
            progressText = $"<b>Block {trial.block} / 4</b>\n" +
                $"Direction : {(trial.motionDirection == "Near_To_Far" ? "Near To Far (Away)" : "Far To Near (Approach)")}\n" +
                $"HIT : {(trial.dynamicCondition ? "Dynamic" : "Static")}\n" +
                (trial.data.referencePosition.HasValue ? $"Reference Z : {trial.data.referencePosition.Value.z:F3} m\n" : "") +
                $"Start Z : {trial.startPosition.z:F3} m | Speed : {trial.moveSpeed:F3} m/s\n" +
                $"Planned Motion : {trial.PlannedMovementSeconds:F3} s\n" +
                $"Block Trial : {blockIndex} / {blockTotal}\n" +
                $"Total Trial : {i + 1} / {trials.Count}";
            completedText = $"Completed : {i} / {trials.Count}";
            SetStatus("Preparing");
            imageController.SetFadeAmount(1f);
            // Re-establish exactly the same base shift for both modes before visible preview.
            dhitController.SetDynamicEnabled(false);
            dhitController.EndTrial();
            if (trial.data.staticBaseShiftPx.HasValue && trial.data.referencePosition.HasValue)
                StimulusController.ApplyBalancedStaticCalibration(sphereController, dhitController,
                    trial.data.referencePosition.Value, trial.data.staticBaseShiftPx.Value);
            else
                dhitController.SetBaseShiftPixels(trial.data.staticBaseShiftPx ?? baseShift);
            sphereController.ConfigureTrajectory(trial.startPosition, trial.data.endPosition,
                trial.moveSpeed, sphereController.FadeDuration);
            if (!sphereController.PrepareForPlayback()) throw new InvalidOperationException("Cannot prepare " + trial.fileName);
            endpointReached = false;
            cancelled = false;
            // Allow camera transforms / rendered images to update under black.
            yield return null;

            // Inline the fade enumerator: no nested coroutine can silently fail.
            IEnumerator fade = FadeTo(0f, fadeInDuration);
            while (fade.MoveNext()) yield return fade.Current;
            if (preMotionDelay > 0f) yield return new WaitForSecondsRealtime(preMotionDelay);
            if (cancelled) throw new InvalidOperationException("Stimulus preparation was cancelled.");

            trialDhitTargetShift = null;
            trialDhitRequiredSeconds = null;
            dhitController.BeginTrial(trial.dynamicCondition);
            float initialShift = dhitController.CurrentShiftPixels;
            if (sessionFixedMovementTime && trial.dynamicCondition)
            {
                // Recheck against the actual starting shift and current pole
                // geometry; never rely solely on the session preflight.
                GetDhitTiming(trial.motionDirection == "Near_To_Far", initialShift, trial.fileName,
                    out float target, out float required);
                RequireDhitTime(required, trial.fileName);
                trialDhitTargetShift = target;
                trialDhitRequiredSeconds = required;
            }
            if (!sphereController.StartPreparedPlayback(trial.fixedDurationSeconds))
                throw new InvalidOperationException("Cannot start " + trial.fileName);
            SetStatus("Playing");
            float timeout = Time.realtimeSinceStartup + trial.PlannedMovementSeconds + 5f;
            while (!endpointReached)
            {
                if (cancelled || !sphereController.IsMoving || Time.realtimeSinceStartup > timeout)
                    throw new InvalidOperationException("Playback interrupted or timed out: " + trial.fileName);
                yield return null;
            }
            // OnEndpointReached freezes the HIT shift. Never silently collect
            // a fixed-time Dynamic trial if the actual ZDP missed its target.
            if (trialDhitTargetShift.HasValue &&
                (!Finite(endpointShift) || Mathf.Abs(endpointShift - trialDhitTargetShift.Value) > DhitTargetTolerancePx))
                throw new InvalidOperationException(
                    $"Dynamic ZDP did not reach its target: {trial.fileName}, " +
                    $"actual={endpointShift:F5} px, target={trialDhitTargetShift.Value:F5} px. " +
                    "Increase movement time/margin or check DHIT geometry and shift application. " +
                    "This trial is not saved as a valid response; previous responses are retained.");
            // Keep the sphere visible and motionless for the existing hold.
            while (Time.realtimeSinceStartup - endpointTime < postMotionDelay) yield return null;
            fade = FadeTo(1f, fadeOutDuration);
            while (fade.MoveNext()) yield return fade.Current;

            // Response begins only after full black has been presented for a frame.
            yield return null;
            SetStatus("Awaiting response (Up: Far / Down: Near)");
            float answerStart = Time.realtimeSinceStartup;
            string answer = null, device = null;
            // Ignore only individual controls held before response begins.
            // A stuck or held direction on one device must not block another device.
            var heldAtEntry = new HashSet<ButtonControl>();
            foreach (bool far in new[] { true, false })
                foreach (ButtonControl button in AnswerButtons(far))
                    if (button.isPressed) heldAtEntry.Add(button);
            Debug.Log($"[PreExperiment] Trial {i + 1}: response ready. " +
                "Entry-held controls: " + DescribeControls(heldAtEntry), this);
            bool warned = false;
            while (!TryReadAnswer(heldAtEntry, out answer, out device))
            {
                if (!warned && Time.realtimeSinceStartup - answerStart >= 15f)
                {
                    warned = true;
                    Debug.LogWarning($"[PreExperiment] Trial {i + 1}: still waiting for a response. " +
                        "Entry-held controls: " + DescribeControls(heldAtEntry) +
                        ". Connected devices: " + string.Join(", ", InputSystem.devices.Select(d => d.displayName)), this);
                }
                yield return null;
            }
            float reactionTime = Time.realtimeSinceStartup - answerStart;
            SetStatus($"Trial {i + 1}/{trials.Count}: saving");
            AddResult(i + 1, trials.Count, trial, answer, device, reactionTime, initialShift);
            // Append and flush outside the final result folder after every response.
            SaveResponseJournal();
            string correctAnswer = trial.CorrectAnswer;
            lastAnswerText = $"<b>Last Response - Trial {i + 1}</b>\n" +
                $"Block : {trial.block}\n" +
                $"Stimulus : {trial.fileName}\n" +
                (trial.data.targetStaticDisparityDeg.HasValue ? $"Target Relative Angle : {trial.data.targetStaticDisparityDeg.Value:F6} deg\n" : "") +
                $"Answer : {answer}\n" +
                $"Correct Answer : {correctAnswer}\n" +
                $"Result : {(answer == correctAnswer ? "Correct" : "Incorrect")}\n" +
                $"RT : {reactionTime:F3} s";
            completedText = $"Completed : {i + 1} / {trials.Count}";
            SetStatus("Response saved to in-progress journal");

            // Rest after blocks 1–3 only. The fourth block ends with Finish.
            if (i + 1 < trials.Count && trials[i + 1].block != trial.block)
            {
                // The completed block is already durable in the journal.
                // Do not produce any per-block result file.
                IEnumerator rest = WaitForBlockResume(trial.block);
                while (rest.MoveNext()) yield return rest.Current;
            }
        }
    }

    private IEnumerator WaitForBlockResume(int completedBlock)
    {
        IsResting = true;
        imageController.SetFadeAmount(1f);
        SetParticipantMessage("Rest", true);
        SetStatus($"Rest | Block {completedBlock}/4 complete | Enter / A / B / Start to continue" +
            $"\nIn-progress journal: {csvSavedCount}/{sessionTrialCount} responses saved. " +
            "Final CSV will be created only after all trials.");

        // Ignore only controls already down when rest begins, not every other
        // control. No extra blind frame after a button has been released.
        var heldAtEntry = new HashSet<ButtonControl>();
        foreach (ButtonControl button in ResumeButtons())
            if (button.isPressed) heldAtEntry.Add(button);

        var deviceLabels = new List<string>();
        foreach (InputDevice device in InputSystem.devices)
            deviceLabels.Add(device.displayName + " (" + device.layout + ")");
        Debug.Log("[PreExperiment] Rest ready. Input devices: " + string.Join(", ", deviceLabels), this);

        // Ensure the Rest screen is actually presented before accepting input.
        yield return null;
        ButtonControl resume = null;
        while (resume == null)
        {
            foreach (ButtonControl button in ResumeButtons())
            {
                if (heldAtEntry.Contains(button))
                {
                    if (!button.isPressed) heldAtEntry.Remove(button);
                    else continue;
                    // Released an entry-held button: wait for the next press.
                    continue;
                }
                // A held state is also accepted here if it started AFTER Rest
                // began. This covers missed wasPressedThisFrame transitions.
                if (button.wasPressedThisFrame || button.isPressed)
                {
                    resume = button;
                    break;
                }
            }
            if (resume == null) yield return null;
        }

        Debug.Log($"[PreExperiment] Rest resumed: {resume.device.displayName} / {resume.name}", this);
        SetParticipantMessage("Rest", false);
        IsResting = false;
        // Keep the screen black while the next trial is prepared.
        yield return null;
    }

    private static IEnumerable<ButtonControl> ResumeButtons()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            yield return keyboard.enterKey;
            yield return keyboard.numpadEnterKey;
        }
        foreach (Gamepad pad in Gamepad.all)
        {
            yield return pad.buttonSouth; // Xbox A / PlayStation Cross
            yield return pad.buttonEast;  // Nintendo A / Xbox B (fallback)
            yield return pad.startButton; // Additional fallback
        }
        // Some generic HID controllers are reported as Joystick, not Gamepad.
        foreach (InputDevice device in InputSystem.devices)
            if (device is Joystick joystick && joystick.trigger != null)
                yield return joystick.trigger;
    }

    private IEnumerator FadeTo(float target, float duration)
    {
        float from = imageController.FadeAmount;
        float started = Time.realtimeSinceStartup;
        if (duration > 0f)
        {
            while (Time.realtimeSinceStartup - started < duration)
            {
                imageController.SetFadeAmount(Mathf.Lerp(from, target, (Time.realtimeSinceStartup - started) / duration));
                yield return null;
            }
        }
        imageController.SetFadeAmount(target);
        yield return null;
    }

    private void OnEndpointReached()
    {
        if (!IsRunning) return;
        dhitController.EndTrial();
        endpointShift = imageController.shiftPixels;
        endpointTime = Time.realtimeSinceStartup;
        endpointReached = true;
    }

    private void OnPlaybackCancelled() { if (IsRunning) cancelled = true; }

    private static IEnumerable<ButtonControl> AnswerButtons(bool far)
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
            yield return far ? keyboard.upArrowKey : keyboard.downArrowKey;
        foreach (Gamepad pad in Gamepad.all)
            yield return far ? pad.dpad.up : pad.dpad.down;
    }

    private static string DescribeControls(IEnumerable<ButtonControl> controls)
    {
        return string.Join(", ", controls.Select(b => b.device.displayName + "/" + b.name));
    }

    private static bool IsNewAnswerPress(ButtonControl button, HashSet<ButtonControl> heldAtEntry)
    {
        if (heldAtEntry.Contains(button))
        {
            // The original held press is never counted. Re-arm on release.
            if (!button.isPressed) heldAtEntry.Remove(button);
            return false;
        }
        // Held-state fallback covers missed single-frame press transitions.
        return button.wasPressedThisFrame || button.isPressed;
    }

    private static bool TryReadAnswer(HashSet<ButtonControl> heldAtEntry,
        out string answer, out string device)
    {
        ButtonControl up = null, down = null;
        foreach (ButtonControl button in AnswerButtons(true))
            if (IsNewAnswerPress(button, heldAtEntry) && up == null) up = button;
        foreach (ButtonControl button in AnswerButtons(false))
            if (IsNewAnswerPress(button, heldAtEntry) && down == null) down = button;

        answer = null; device = null;
        if ((up != null) == (down != null))
        {
            // Ambiguous simultaneous answers: require a fresh press.
            if (up != null)
            {
                foreach (bool far in new[] { true, false })
                    foreach (ButtonControl button in AnswerButtons(far))
                        if (button.isPressed) heldAtEntry.Add(button);
            }
            return false;
        }
        ButtonControl selected = up ?? down;
        answer = up != null ? "Far" : "Near";
        device = selected.device is Keyboard ? "Keyboard" : "Gamepad";
        return true;
    }

    private Selectable[] SessionControls() => new Selectable[] {
        experimentButton, startButton, backButton, participantIdInput, ageInput,
        maleToggle, femaleToggle, undisclosedToggle
    };

    private void LockManualControls()
    {
        controlsLocked = true;
        keyboardWasEnabled = sphereController.ManualKeyboardEnabled;
        manualWasEnabled = manualStimulusController != null && manualStimulusController.enabled;
        sphereController.SetManualKeyboardEnabled(false);
        if (manualStimulusController != null) manualStimulusController.enabled = false;
        Selectable[] controls = SessionControls();
        uiInteractableStates = controls.Select(c => c != null && c.interactable).ToArray();
        foreach (Selectable control in controls) if (control != null) control.interactable = false;
        if (panelsToHide != null)
        {
            panelStates = new bool[panelsToHide.Length];
            for (int i = 0; i < panelsToHide.Length; i++)
                panelStates[i] = panelsToHide[i] != null && panelsToHide[i].activeSelf;
            foreach (GameObject panel in panelsToHide) if (panel != null) panel.SetActive(false);
        }
        if (UnityEngine.EventSystems.EventSystem.current != null)
            UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
    }

    private void UnlockManualControls()
    {
        if (!controlsLocked) return;
        controlsLocked = false;
        if (sphereController != null) sphereController.SetManualKeyboardEnabled(keyboardWasEnabled);
        if (manualStimulusController != null) manualStimulusController.enabled = manualWasEnabled;
        Selectable[] controls = SessionControls();
        if (uiInteractableStates != null)
            for (int i = 0; i < controls.Length; i++)
                if (controls[i] != null) controls[i].interactable = uiInteractableStates[i];
        if (panelsToHide != null && panelStates != null)
            for (int i = 0; i < panelsToHide.Length; i++) if (panelsToHide[i] != null) panelsToHide[i].SetActive(panelStates[i]);
    }

    private void FinishSession(bool completed, string message)
    {
        IsRunning = false;
        IsResting = false;
        sessionFinished = true;
        experimentRoutine = null;
        // Publish exactly one completed CSV before scene cleanup can fail.
        // Never publish from an interruption/error path.
        if (completed)
        {
            try
            {
                PublishCompletedCsv();
            }
            catch (Exception ex)
            {
                completed = false;
                message = "Final CSV could not be published. In-progress journal retained. " + ex.Message;
                Debug.LogException(ex, this);
            }
        }
        if (imageController != null) { imageController.ResetFade(); imageController.SetFadeAmount(1f); }
        if (sphereController != null)
        {
            sphereController.Stop();
            if (sessionDirectionSpecificReference && initialReferencePosition.HasValue)
            {
                // Restore the pre-session configuration, and require a new load before P.
                try { sphereController.SetReferencePosition(initialReferencePosition.Value); }
                catch (Exception ex) { Debug.LogWarning("Cannot restore previous reference: " + ex.Message, this); }
                sphereController.BlockManualPlayback();
            }
            // Randomization must not become the nominal configuration of a later session.
            if (sessionFixedMovementTime)
            {
                try
                {
                    sphereController.ConfigureTrajectory(initialStartPosition, initialEndPosition,
                        sessionMoveSpeed, sphereController.FadeDuration);
                }
                catch (Exception ex) { Debug.LogWarning("Cannot restore previous trajectory: " + ex.Message, this); }
                // Require a new manual JSON load rather than replaying potentially stale geometry.
                sphereController.BlockManualPlayback();
            }
            if (sessionFixedMovementTime)
                sphereController.SetMoveSpeed(sessionMoveSpeed);
        }
        if (dhitController != null)
        {
            dhitController.SetDynamicEnabled(false);
            dhitController.SetBaseShiftPixels(baseShift);
            dhitController.SetDynamicEnabled(initialDynamic);
            dhitController.EndTrial();
        }
        UnlockManualControls();
        if (completed) SetFinishVisible(true);
        else
        {
            SetParticipantMessage("Stopped", true);
            Debug.LogError("[PreExperiment] Session stopped: " + message + "\n" +
                progressText + "\n" + completedText, this);
        }
        SetStatus((completed ? "" : "Stopped — ") + message +
            $"\nResponses durably saved: {csvSavedCount}/{sessionTrialCount}" +
            (finalCsvPublished ? "\nCompleted CSV: " + CsvResultPath :
                "\nNo completed CSV created." +
                (string.IsNullOrEmpty(InProgressPath) ? "" : "\nRecoverable in-progress CSV: " + InProgressPath)));
    }

    private void SetFinishVisible(bool visible) => SetParticipantMessage("Finish", visible);

    // Reuse the existing Finish Texts references for both rest and finish.
    private void SetParticipantMessage(string message, bool visible)
    {
        if (finishTexts == null) return;
        foreach (TMP_Text label in finishTexts)
        {
            if (label == null) continue;
            label.text = message;
            label.gameObject.SetActive(visible);
        }
    }

    private void SetStatus(string message)
    {
        if (outputText != null)
            outputText.text = "<b>Pre Experiment</b>\n" +
                (string.IsNullOrEmpty(progressText) ? "" : progressText + "\n" + completedText + "\n\n") +
                "State : " + message +
                (string.IsNullOrEmpty(lastAnswerText) ? "" : "\n\n" + lastAnswerText);
        Debug.Log("[PreExperimentalController] " + message, this);
    }

    private string CreateResultPath()
    {
        string configured = string.IsNullOrWhiteSpace(resultDirectoryPath)
            ? packedResultDirectoryPath : resultDirectoryPath;
        string directory;
        if (string.IsNullOrWhiteSpace(configured))
            directory = Path.Combine(Application.persistentDataPath, "Results");
        else
        {
            configured = configured.Trim();
            if (!Path.IsPathRooted(configured))
                throw new InvalidOperationException("Result Directory Path must be an absolute path: " + configured);
            directory = Path.GetFullPath(configured);
        }
        Directory.CreateDirectory(directory);
        // Use the participant ID only: same ID cannot create multiple finished
        // files merely because timestamp/age/gender differ. Never overwrite.
        if (participantId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            participantId.Any(c => char.IsControl(c) || "<>:\"/\\|?*".IndexOf(c) >= 0) ||
            participantId.EndsWith(".", StringComparison.Ordinal))
            throw new InvalidOperationException("Participant ID contains characters invalid in a filename.");
        string name = "Result_" + participantId + ".csv";
        string path = Path.Combine(directory, name);
        if (File.Exists(path) || Directory.Exists(path) ||
            Directory.EnumerateFiles(directory).Any(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Completed CSV already exists for this participant ID. Use another ID or a different result folder; no data overwritten: " + path);

        // Fail early if the destination is not writable. This creates no CSV.
        string probe = Path.Combine(directory, ".volleyvr_" + Guid.NewGuid().ToString("N") + ".tmp");
        using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Flush(true);
        File.Delete(probe);
        return path;
    }

    private static bool SameDirectory(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private string CreateJournal(DateTime now, IEnumerable<object[]> records, string stage)
    {
        Exception last = null;
        string filename = $"Result_{participantId}_{now:yyyyMMdd_HHmmss}_{stage}_{Guid.NewGuid():N}.partial";
        // persistentDataPath first, instead of a volatile OS cache; the latter
        // is an emergency fallback if the durable location is unavailable.
        foreach (string directory in new[] { InProgressDirectory,
            Path.Combine(Application.temporaryCachePath, "PreExperiment_InProgress") }.Distinct())
        {
            if (SameDirectory(directory, Path.GetDirectoryName(ResultPath))) continue;
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, filename);
                WriteCsvJournal(path, false, records);
                sessionJournalPaths.Add(path);
                return path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                last = ex;
                Debug.LogWarning("[PreExperiment] In-progress journal write failed: " + ex.Message, this);
            }
        }
        throw new IOException("Cannot create a recoverable in-progress journal outside the result folder.", last);
    }

    private void PublishCompletedCsv()
    {
        if (sessionTrialCount <= 0 || rows.Count != sessionTrialCount || csvSavedCount != sessionTrialCount)
            throw new InvalidOperationException("Not all scheduled responses are durably saved; no final CSV created.");
        if (string.IsNullOrEmpty(CsvResultPath))
            throw new InvalidOperationException("Completed CSV path is unavailable.");
        // Rebuild from all validated rows without relying on any potentially
        // torn append. Stage on the same filesystem, then rename without
        // overwriting so a partial .csv can never appear in the analysis folder.
        string staged = Path.Combine(Path.GetDirectoryName(CsvResultPath),
            ".volleyvr_" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            WriteCsvJournal(staged, false, rows);
            File.Move(staged, CsvResultPath);
            finalCsvPublished = true;
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); }
            catch (Exception ex) { Debug.LogWarning("[PreExperiment] Cannot clean temporary staging file: " + ex.Message, this); }
        }
        // Only after successful publication remove journals for THIS session.
        // Other participants' interrupted-session data is never deleted.
        foreach (string journal in sessionJournalPaths)
            try { File.Delete(journal); }
            catch (Exception ex) { Debug.LogWarning("[PreExperiment] Completed CSV saved; cannot remove journal " + journal + ": " + ex.Message, this); }
        InProgressPath = null;
        Debug.Log("[PreExperiment] Completed CSV: " + CsvResultPath, this);
    }

    private static readonly string[] ResultHeaders = {
        "ParticipantID", "Age", "Gender", "SessionDate", "RandomSeed", "RepeatCount", "TotalTrials",
        "Trial", "Block", "MotionDirection", "StimulusJSON", "HIT", "Repeat", "SignedOffset_cm", "Answer", "NearResponse", "Correct",
        "InputDevice", "ResponseTime_s", "StartX_m", "StartY_m", "StartZ_m", "EndX_m", "EndY_m", "EndZ_m",
        "Speed_m_s", "MovementTime_s", "InitialShift_px", "EndpointShift_px", "FadeIn_s", "PreMotionDelay_s",
        "PostMotionDelay_s", "FadeOut_s", "AnsweredAt",
        "TargetStaticRelativeDisparity_deg", "CalculatedStaticRelativeDisparity_deg", "EndpointRelativeDisparity_deg",
        "RelativeDisparity_px", "EndpointReferenceDisparity_deg", "EndpointComparisonDisparity_deg", "BaseShift_px",
        "StaticReferenceDisparity_deg", "StaticComparisonDisparity_deg", "ConditionBlockID",
        "ReferenceX_m", "ReferenceY_m", "ReferenceZ_m", "DirectionSpecificReference",
        "StaticZdpMode", "StartZRandomized", "SpeedRandomized",
        "NominalStartZ_m", "StartZOffset_m", "NominalSpeed_m_s", "MovementDistance_m", "PlannedMovementTime_s",
        "StartZOffsetMin_m", "StartZOffsetMax_m", "SpeedMin_m_s", "SpeedMax_m_s",
        "FixedMovementTime", "RequestedMovementTime_s", "MovementTimeError_s",
        "EffectiveSpeedMin_m_s", "EffectiveSpeedMax_m_s", "DhitTimeMargin_s", "SessionMinDhitMotion_s",
        "DhitRequiredShiftTime_s", "DhitTargetShift_px", "DhitEndpointError_px", "DhitReachedTarget"
    };

    // Every response is persisted to a separate, CSV-format .partial
    // file, never to the analysis folder. A recovery journal contains all
    // completed rows if a prior append fails or is interrupted.
    private void SaveResponseJournal()
    {
        try
        {
            WriteCsvJournal(InProgressPath, true, new[] { rows[rows.Count - 1] });
            csvSavedCount = rows.Count;
            return;
        }
        catch (Exception first) when (first is IOException || first is UnauthorizedAccessException)
        {
            Debug.LogWarning("[PreExperiment] Journal append failed; recovering all responses: " + first, this);
            InProgressPath = CreateJournal(DateTime.Now, rows, "recovery");
            csvSavedCount = rows.Count;
            Debug.LogWarning("[PreExperiment] All responses recovered to: " + InProgressPath, this);
        }
    }

    private static void WriteCsvJournal(string path, bool append, IEnumerable<object[]> records)
    {
        using (var stream = new FileStream(path, append ? FileMode.Append : FileMode.CreateNew,
            FileAccess.Write, FileShare.Read))
        {
            if (append && stream.Length == 0)
                throw new IOException("CSV journal is empty or missing: " + path);
            using (var writer = new StreamWriter(stream, new UTF8Encoding(!append), 4096, true))
            {
                if (!append) writer.WriteLine(string.Join(",", ResultHeaders.Select(x => CsvField(x))));
                foreach (object[] row in records)
                {
                    if (row.Length != ResultHeaders.Length)
                        throw new InvalidDataException("Result row length mismatch.");
                    writer.WriteLine(string.Join(",", row.Select(CsvField)));
                }
                writer.Flush();
            }
            stream.Flush(true);
        }
    }

    private static string CsvField(object value)
    {
        if (value == null) return "";
        if (value is double d && (double.IsNaN(d) || double.IsInfinity(d))) return "";
        if (value is float f && (float.IsNaN(f) || float.IsInfinity(f))) return "";
        string text = value is double dd ? dd.ToString("R", Invariant) :
            value is float ff ? ff.ToString("R", Invariant) :
            value is IFormattable formattable
                ? formattable.ToString(null, Invariant) : value.ToString();
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static bool TryGetOffset(string fileName, out double cm)
    {
        cm = 0;
        Match match = Regex.Match(Path.GetFileNameWithoutExtension(fileName), @"_([+-]\d+(?:\.\d+)?)cm$", RegexOptions.IgnoreCase);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, Invariant, out cm) &&
            !double.IsNaN(cm) && !double.IsInfinity(cm) && cm != 0;
    }

    private void AddResult(int trialNumber, int total, Trial trial, string answer, string device, float rt, float initialShift)
    {
        object offset = trial.legacyOffsetCm.HasValue ? (object)trial.legacyOffsetCm.Value : null;
        int correct = answer == trial.CorrectAnswer ? 1 : 0;
        double? staticRelative = null, endpointRelative = null, relativePx = null, refAngle = null, compAngle = null;
        double? staticReference = null, staticComparison = null;
        float trialBaseShift = trial.data.staticBaseShiftPx ?? baseShift;
        var calc = sphereController.DisparityCalculator;
        if (calc != null && trial.data.referenceRawPx.HasValue && trial.data.endpointRawPx.HasValue)
        {
            double refRaw = trial.data.referenceRawPx.Value, endRaw = trial.data.endpointRawPx.Value;
            relativePx = endRaw - refRaw;
            // Do not discard a participant response if endpoint vergence is outside the model domain.
            try
            {
                staticReference = calc.AngularDisparityDeg(refRaw, trialBaseShift);
                staticComparison = calc.AngularDisparityDeg(endRaw, trialBaseShift);
                staticRelative = staticComparison.Value - staticReference.Value;
            }
            catch (Exception ex) { Debug.LogWarning("Static angular logging: " + ex.Message, this); }
            try
            {
                refAngle = calc.AngularDisparityDeg(refRaw, endpointShift);
                compAngle = calc.AngularDisparityDeg(endRaw, endpointShift);
                endpointRelative = compAngle.Value - refAngle.Value;
            }
            catch (Exception ex) { Debug.LogWarning("Endpoint angular logging: " + ex.Message, this); }
        }
        Vector3 s = trial.startPosition, e = trial.data.endPosition;
        rows.Add(new object[] { participantId, age, gender, sessionDate, seed, sessionRepeats, total,
            trialNumber, trial.block, trial.motionDirection, trial.fileName, trial.dynamicCondition ? "Dynamic" : "Static", trial.repeat, offset,
            answer, answer == "Near" ? 1 : 0, correct, device, rt,
            s.x, s.y, s.z, e.x, e.y, e.z, trial.moveSpeed, sphereController.ActualMovementSeconds,
            initialShift, endpointShift, fadeInDuration, preMotionDelay, postMotionDelay, fadeOutDuration,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", Invariant),
            trial.data.targetStaticDisparityDeg, staticRelative, endpointRelative, relativePx, refAngle, compAngle,
            trialBaseShift, staticReference, staticComparison, trial.conditionBlock,
            trial.data.referencePosition.HasValue ? (object)trial.data.referencePosition.Value.x : null,
            trial.data.referencePosition.HasValue ? (object)trial.data.referencePosition.Value.y : null,
            trial.data.referencePosition.HasValue ? (object)trial.data.referencePosition.Value.z : null,
            trial.data.directionSpecificReference ? 1 : 0,
            trial.data.targetStaticDisparityDeg.HasValue ? "Balanced" : "Legacy",
            sessionFixedMovementTime ? 1 : 0,
            sessionFixedMovementTime ? 1 : 0,
            trial.data.startPosition.z, s.z - trial.data.startPosition.z, sessionMoveSpeed,
            trial.MovementDistance, trial.PlannedMovementSeconds,
            sessionFixedMovementTime ? (object)sessionStartZOffsetRangeM.x : null,
            sessionFixedMovementTime ? (object)sessionStartZOffsetRangeM.y : null,
            sessionFixedMovementTime ? (object)sessionMoveSpeedRangeMps.x : null,
            sessionFixedMovementTime ? (object)sessionMoveSpeedRangeMps.y : null,
            sessionFixedMovementTime ? 1 : 0,
            sessionFixedMovementTime ? (object)sessionMovementTimeSec : null,
            sessionFixedMovementTime ? (object)(sphereController.ActualMovementSeconds - sessionMovementTimeSec) : null,
            sessionEffectiveSpeedRange.HasValue ? (object)sessionEffectiveSpeedRange.Value.x : null,
            sessionEffectiveSpeedRange.HasValue ? (object)sessionEffectiveSpeedRange.Value.y : null,
            sessionFixedMovementTime ? (object)sessionDhitMarginSec : null,
            sessionFixedMovementTime ? (object)sessionMinDhitMotionSec : null,
            trialDhitRequiredSeconds, trialDhitTargetShift,
            trialDhitTargetShift.HasValue ? (object)(endpointShift - trialDhitTargetShift.Value) : null,
            trialDhitTargetShift.HasValue ? (object)(Finite(endpointShift) &&
                Mathf.Abs(endpointShift - trialDhitTargetShift.Value) <= DhitTargetTolerancePx ? 1 : 0) : null });
    }

#if UNITY_EDITOR
    // Store direct TextAsset references, not a Resources path. The references survive builds.
    public bool RefreshPackedStimulusJsonsEditor()
    {
        if (stimulusFolder == null) throw new InvalidOperationException("Assign a stimulus folder.");
        string path = UnityEditor.AssetDatabase.GetAssetPath(stimulusFolder);
        if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !UnityEditor.AssetDatabase.IsValidFolder(path))
            throw new InvalidOperationException("Select a folder under Assets, not a file.");
        var assets = UnityEditor.AssetDatabase.FindAssets("t:TextAsset", new[] { path })
            .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetFileName(f), "manifest.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(f))
            .Where(t => t != null).ToList();
        if (assets.Count == 0) throw new InvalidOperationException("No stimulus JSON files in " + path);
        if (packedStimulusJsons != null && packedStimulusJsons.SequenceEqual(assets)) return false;
        packedStimulusJsons = assets;
        return true;
    }

    // Convert a Project folder to a serialized absolute path before building.
    public bool RefreshResultDirectoryEditor()
    {
        string resolved = "";
        if (resultDirectory != null && string.IsNullOrWhiteSpace(resultDirectoryPath))
        {
            string assetPath = UnityEditor.AssetDatabase.GetAssetPath(resultDirectory);
            if (!UnityEditor.AssetDatabase.IsValidFolder(assetPath) ||
                !(assetPath == "Assets" || assetPath.StartsWith("Assets/", StringComparison.Ordinal)))
                throw new InvalidOperationException("Result Directory must be a folder under Assets.");
            resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), assetPath));
        }
        if (string.Equals(packedResultDirectoryPath, resolved, StringComparison.Ordinal)) return false;
        packedResultDirectoryPath = resolved;
        return true;
    }
#endif

}

#if UNITY_EDITOR
[UnityEditor.CustomEditor(typeof(PreExperimentalController))]
public class PreExperimentalControllerEditor : UnityEditor.Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        serializedObject.Update();
        var controller = (PreExperimentalController)target;
        if (Application.isPlaying)
        {
            // No per-frame runtime polling; synchronize only during Inspector use
            // and at experiment start. Running sessions keep their selected mode.
            controller.ApplyReferenceModeForPreview();
            if (controller.IsRunning)
                UnityEditor.EditorGUILayout.HelpBox("Experiment Mode and Fixed Movement Duration changes apply to the next session.",
                    UnityEditor.MessageType.Info);
        }
        var resultPath = serializedObject.FindProperty("resultDirectoryPath");
        if (GUILayout.Button("Browse Result Directory..."))
        {
            string folder = UnityEditor.EditorUtility.OpenFolderPanel("Select result directory", resultPath.stringValue, "");
            if (!string.IsNullOrEmpty(folder))
            {
                resultPath.stringValue = folder;
                serializedObject.ApplyModifiedProperties();
            }
        }
        bool changed = false;
        try
        {
            if (!Application.isPlaying) changed |= controller.RefreshResultDirectoryEditor();
            serializedObject.Update();
            string chosen = serializedObject.FindProperty("resultDirectoryPath").stringValue;
            if (string.IsNullOrWhiteSpace(chosen)) chosen = serializedObject.FindProperty("packedResultDirectoryPath").stringValue;
            if (string.IsNullOrWhiteSpace(chosen)) chosen = Path.Combine(Application.persistentDataPath, "Results");
            UnityEditor.EditorGUILayout.LabelField("Completed CSV Folder", chosen, UnityEditor.EditorStyles.wordWrappedLabel);
            UnityEditor.EditorGUILayout.LabelField("In-progress Journal Folder", PreExperimentalController.InProgressDirectory, UnityEditor.EditorStyles.wordWrappedLabel);
        }
        catch (Exception e) { UnityEditor.EditorGUILayout.HelpBox(e.Message, UnityEditor.MessageType.Error); }
        try
        {
            if (!Application.isPlaying) changed |= controller.RefreshPackedStimulusJsonsEditor();
            serializedObject.Update();
            UnityEditor.EditorGUILayout.LabelField("Packed JSONs", serializedObject.FindProperty("packedStimulusJsons").arraySize.ToString());
        }
        catch (Exception e) { UnityEditor.EditorGUILayout.HelpBox(e.Message, UnityEditor.MessageType.Warning); }
        if (changed)
        {
            UnityEditor.EditorUtility.SetDirty(controller);
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(controller);
            if (controller.gameObject.scene.IsValid() && !Application.isPlaying)
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(controller.gameObject.scene);
        }
    }
}

public class PreExperimentBuildSceneCheck : UnityEditor.Build.IProcessSceneWithReport
{
    public int callbackOrder => 0;
    public void OnProcessScene(UnityEngine.SceneManagement.Scene scene, UnityEditor.Build.Reporting.BuildReport report)
    {
        if (report == null) return;
        foreach (GameObject root in scene.GetRootGameObjects())
            foreach (PreExperimentalController c in root.GetComponentsInChildren<PreExperimentalController>(true))
                try { c.RefreshPackedStimulusJsonsEditor(); c.RefreshResultDirectoryEditor(); }
                catch (Exception e) { throw new UnityEditor.Build.BuildFailedException("PreExperimentalController: " + e.Message); }
    }
}
#endif
