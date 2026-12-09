using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class PreExperimentalController : MonoBehaviour
{
    [Header("Controllers")]
    [SerializeField] private SphereController sphereController;
    [SerializeField] private Perception_DHITController dhitController;
    [SerializeField] private ImageController imageController;
    [Tooltip("Optional: disable the manual stimulus controller during the experiment to avoid duplicate HIT events.")]
    [SerializeField] private StimulusController manualStimulusController;

    [Header("Stimuli")]
#if UNITY_EDITOR
    [Tooltip("Drag a stimulus JSON folder anywhere under Assets.")]
    [SerializeField] private UnityEditor.DefaultAsset stimulusFolder;
#endif
    [SerializeField, HideInInspector] private List<TextAsset> packedStimulusJsons = new List<TextAsset>();
    [Min(1)] [SerializeField] private int repeatCount = 1;

    [Header("Result Save Folder")]
    [Tooltip("Absolute folder path on the experiment PC. If empty, use Result Directory or persistentDataPath/Results.")]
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

    private class Trial
    {
        public string fileName;
        public StimulusController.ResolvedStimulus data;
        public double? legacyOffsetCm;
        public string CorrectAnswer => (data.targetStaticDisparityDeg ?? legacyOffsetCm ?? 0.0) > 0 ? "Near" : "Far";
        public bool dynamicCondition;
        public int repeat;
        public int block; // 1: away/static, 2: away/dynamic, 3: approach/static, 4: approach/dynamic
        public string motionDirection => block <= 2 ? "Near_To_Far" : "Far_To_Near";
    }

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
    private float endpointShift;
    private float endpointTime;
    private float sessionMoveSpeed;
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
            // Capture Static shift before resolving any angular endpoints; never use live Dynamic shift.
            initialDynamic = dhitController.IsDynamic;
            baseShift = initialDynamic ? dhitController.BaseShiftPixels : imageController.ShiftPixels;
            List<Trial> trials = CreateTrials();
            rows.Clear();
            DateTime now = DateTime.Now;
            sessionDate = now.ToString("yyyy-MM-dd HH:mm:ss zzz", Invariant);
            ResultPath = CreateResultPath(now);
            // Check the destination before showing the first trial.
            XlsxWriter.Write(ResultPath, ResultHeaders, rows);

            sessionMoveSpeed = sphereController.MoveSpeed;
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
        if (repeatCount < 1 || sphereController.MoveSpeed <= 0f || Time.timeScale != 1f)
            throw new InvalidOperationException("Repeat Count and Move Speed must be positive; Time Scale must be 1.");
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

    private List<Trial> CreateTrials()
    {
        TextAsset[] assets = packedStimulusJsons == null
            ? new TextAsset[0] : packedStimulusJsons.Where(a => a != null).ToArray();
        if (assets.Length == 0) throw new InvalidOperationException("No packed stimulus JSONs. Assign the stimulus folder in the Inspector and rebuild.");
        var blocks = new List<Trial>[] { new List<Trial>(), new List<Trial>(), new List<Trial>(), new List<Trial>() };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            float startDepth = sphereController.CameraDepth(data.startPosition);
            float endDepth = sphereController.CameraDepth(data.endPosition);
            if ((away && endDepth <= startDepth) || (approach && endDepth >= startDepth))
                throw new InvalidDataException("Motion direction and camera-space depths disagree: " + fileName);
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
            int firstBlock = away ? 0 : 2;
            for (int rep = 1; rep <= repeatCount; rep++)
            {
                blocks[firstBlock].Add(new Trial { fileName = fileName, data = data, legacyOffsetCm = legacyOffsetCm,
                    dynamicCondition = false, repeat = rep, block = firstBlock + 1 });
                blocks[firstBlock + 1].Add(new Trial { fileName = fileName, data = data, legacyOffsetCm = legacyOffsetCm,
                    dynamicCondition = true, repeat = rep, block = firstBlock + 2 });
            }
        }
        if (blocks.Any(b => b.Count == 0))
            throw new InvalidDataException("Both motion directions require at least one stimulus JSON.");
        seed = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0) & int.MaxValue;
        var random = new System.Random(seed);
        var trials = new List<Trial>();
        // Fixed block order; randomize only the stimuli/repetitions within each block.
        foreach (List<Trial> block in blocks)
        {
            for (int i = block.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                Trial swap = block[i]; block[i] = block[j]; block[j] = swap;
            }
            trials.AddRange(block);
        }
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
        FinishSession(true, "Finish — " + trials.Count + " trials saved.");
    }

    private IEnumerator RunExperiment(List<Trial> trials)
    {
        for (int i = 0; i < trials.Count; i++)
        {
            Trial trial = trials[i];
            int blockTotal = trials.Count(t => t.block == trial.block);
            int blockIndex = trials.Take(i + 1).Count(t => t.block == trial.block);
            progressText = $"<b>Block {trial.block} / 4</b>\n" +
                $"Direction : {(trial.block <= 2 ? "Near To Far (Away)" : "Far To Near (Approach)")}\n" +
                $"HIT : {(trial.dynamicCondition ? "Dynamic" : "Static")}\n" +
                $"Block Trial : {blockIndex} / {blockTotal}\n" +
                $"Total Trial : {i + 1} / {trials.Count}";
            completedText = $"Completed : {i} / {trials.Count}";
            SetStatus("Preparing");
            imageController.SetFadeAmount(1f);
            // Re-establish exactly the same base shift for both modes before visible preview.
            dhitController.SetDynamicEnabled(false);
            dhitController.SetBaseShiftPixels(baseShift);
            dhitController.EndTrial();
            sphereController.ConfigureTrajectory(trial.data.startPosition, trial.data.endPosition,
                sessionMoveSpeed, sphereController.FadeDuration);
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

            dhitController.BeginTrial(trial.dynamicCondition);
            float initialShift = dhitController.CurrentShiftPixels;
            if (!sphereController.StartPreparedPlayback()) throw new InvalidOperationException("Cannot start " + trial.fileName);
            SetStatus("Playing");
            float timeout = Time.realtimeSinceStartup + Vector3.Distance(trial.data.startPosition, trial.data.endPosition) / sessionMoveSpeed + 5f;
            while (!endpointReached)
            {
                if (cancelled || !sphereController.IsMoving || Time.realtimeSinceStartup > timeout)
                    throw new InvalidOperationException("Playback interrupted or timed out: " + trial.fileName);
                yield return null;
            }
            // OnEndpointReached freezes the HIT shift. Keep the sphere visible and motionless.
            while (Time.realtimeSinceStartup - endpointTime < postMotionDelay) yield return null;
            fade = FadeTo(1f, fadeOutDuration);
            while (fade.MoveNext()) yield return fade.Current;

            // Response begins only after full black has been presented for a frame.
            yield return null;
            SetStatus("Awaiting response (Up: Far / Down: Near)");
            float answerStart = Time.realtimeSinceStartup;
            string answer = null, device = null;
            // Ignore a held direction from before the response phase.
            while (AnyDirectionHeld()) yield return null;
            while (!TryReadAnswer(out answer, out device)) yield return null;
            float reactionTime = Time.realtimeSinceStartup - answerStart;
            SetStatus($"Trial {i + 1}/{trials.Count}: saving");
            AddResult(i + 1, trials.Count, trial, answer, device, reactionTime, initialShift);
            // Replace the XLSX after every response. Stop on I/O failure rather than silently lose data.
            XlsxWriter.Write(ResultPath, ResultHeaders, rows);
            string correctAnswer = trial.CorrectAnswer;
            lastAnswerText = $"<b>Last Response - Trial {i + 1}</b>\n" +
                $"Block : {trial.block}\n" +
                $"Stimulus : {trial.fileName}\n" +
                (trial.data.targetStaticDisparityDeg.HasValue ? $"Target Static Angle : {trial.data.targetStaticDisparityDeg.Value:F6} deg\n" : "") +
                $"Answer : {answer}\n" +
                $"Correct Answer : {correctAnswer}\n" +
                $"Result : {(answer == correctAnswer ? "Correct" : "Incorrect")}\n" +
                $"RT : {reactionTime:F3} s";
            completedText = $"Completed : {i + 1} / {trials.Count}";
            SetStatus("Response saved");

            // Rest after blocks 1–3 only. The fourth block ends with Finish.
            if (i + 1 < trials.Count && trials[i + 1].block != trial.block)
            {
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
        SetStatus($"Rest | Block {completedBlock}/4 complete | Enter / A to continue");

        // Present Rest for at least a frame and require a fresh press.
        yield return null;
        while (AnyResumeHeld()) yield return null;
        // Ignore any press/release that happened during the release gate.
        yield return null;
        while (!ResumePressedThisFrame()) yield return null;

        SetParticipantMessage("Rest", false);
        IsResting = false;
        // Keep the screen black while the next trial is prepared.
        yield return null;
    }

    private static bool AnyResumeHeld()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && (keyboard.enterKey.isPressed || keyboard.numpadEnterKey.isPressed)) return true;
        foreach (Gamepad pad in Gamepad.all)
            if (pad.buttonSouth.isPressed) return true;
        return false;
    }

    private static bool ResumePressedThisFrame()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)) return true;
        foreach (Gamepad pad in Gamepad.all)
            if (pad.buttonSouth.wasPressedThisFrame) return true;
        return false;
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
        endpointShift = dhitController.CurrentShiftPixels;
        endpointTime = Time.realtimeSinceStartup;
        endpointReached = true;
    }

    private void OnPlaybackCancelled() { if (IsRunning) cancelled = true; }

    private static bool AnyDirectionHeld()
    {
        Keyboard k = Keyboard.current;
        if (k != null && (k.upArrowKey.isPressed || k.downArrowKey.isPressed)) return true;
        foreach (Gamepad pad in Gamepad.all)
            if (pad.dpad.up.isPressed || pad.dpad.down.isPressed) return true;
        return false;
    }

    private static bool TryReadAnswer(out string answer, out string device)
    {
        Keyboard k = Keyboard.current;
        bool ku = k != null && k.upArrowKey.wasPressedThisFrame;
        bool kd = k != null && k.downArrowKey.wasPressedThisFrame;
        bool gu = false, gd = false;
        foreach (Gamepad pad in Gamepad.all)
        {
            gu |= pad.dpad.up.wasPressedThisFrame;
            gd |= pad.dpad.down.wasPressedThisFrame;
        }
        bool far = ku || gu, near = kd || gd;
        answer = null; device = null;
        if (far == near) return false; // both or neither: no answer
        answer = far ? "Far" : "Near";
        device = far ? (ku ? "Keyboard" : "Gamepad") : (kd ? "Keyboard" : "Gamepad");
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
        if (imageController != null) { imageController.ResetFade(); imageController.SetFadeAmount(1f); }
        if (sphereController != null) sphereController.Stop();
        if (dhitController != null)
        {
            dhitController.SetDynamicEnabled(false);
            dhitController.SetBaseShiftPixels(baseShift);
            dhitController.SetDynamicEnabled(initialDynamic);
            dhitController.EndTrial();
        }
        UnlockManualControls();
        SetFinishVisible(completed);
        SetStatus(message + (string.IsNullOrEmpty(ResultPath) ? "" : "\n" + ResultPath));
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

    private string CreateResultPath(DateTime now)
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
        string name = $"Result_{SafeName(participantId)}_{age}_{SafeName(gender)}_{now:yyyyMMdd_HHmmss}";
        string path = Path.Combine(directory, name + ".xlsx");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(directory, name + "_" + n + ".xlsx");
        return path;
    }

    private static string SafeName(string value)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
        return value.Trim().TrimEnd('.');
    }

    private static readonly string[] ResultHeaders = {
        "ParticipantID", "Age", "Gender", "SessionDate", "RandomSeed", "RepeatCount", "TotalTrials",
        "Trial", "Block", "MotionDirection", "StimulusJSON", "HIT", "Repeat", "SignedOffset_cm", "Answer", "NearResponse", "Correct",
        "InputDevice", "ResponseTime_s", "StartX_m", "StartY_m", "StartZ_m", "EndX_m", "EndY_m", "EndZ_m",
        "Speed_m_s", "MovementTime_s", "InitialShift_px", "EndpointShift_px", "FadeIn_s", "PreMotionDelay_s",
        "PostMotionDelay_s", "FadeOut_s", "AnsweredAt",
        "TargetStaticAbsoluteDisparity_deg", "CalculatedStaticRelativeDisparity_deg", "EndpointRelativeDisparity_deg",
        "RelativeDisparity_px", "EndpointReferenceDisparity_deg", "EndpointComparisonDisparity_deg", "BaseShift_px",
        "StaticReferenceDisparity_deg", "StaticComparisonDisparity_deg"
    };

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
        var calc = sphereController.DisparityCalculator;
        if (calc != null && trial.data.referenceRawPx.HasValue && trial.data.endpointRawPx.HasValue)
        {
            double refRaw = trial.data.referenceRawPx.Value, endRaw = trial.data.endpointRawPx.Value;
            relativePx = endRaw - refRaw;
            // Do not discard a participant response if endpoint vergence is outside the model domain.
            try
            {
                staticReference = calc.AngularDisparityDeg(refRaw, baseShift);
                staticComparison = calc.AngularDisparityDeg(endRaw, baseShift);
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
        Vector3 s = trial.data.startPosition, e = trial.data.endPosition;
        rows.Add(new object[] { participantId, age, gender, sessionDate, seed, sessionRepeats, total,
            trialNumber, trial.block, trial.motionDirection, trial.fileName, trial.dynamicCondition ? "Dynamic" : "Static", trial.repeat, offset,
            answer, answer == "Near" ? 1 : 0, correct, device, rt,
            s.x, s.y, s.z, e.x, e.y, e.z, sessionMoveSpeed, sphereController.ActualMovementSeconds,
            initialShift, endpointShift, fadeInDuration, preMotionDelay, postMotionDelay, fadeOutDuration,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", Invariant),
            trial.data.targetStaticDisparityDeg, staticRelative, endpointRelative, relativePx, refAngle, compAngle, baseShift, staticReference, staticComparison });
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

    // ============================================================
    // XLSX output (integrated; no additional script required)
    // ============================================================
    // Minimal, genuine Office Open XML workbook. No Excel installation or third-party package.
    private static class XlsxWriter
    {
        private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string ContentNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static void Write(string path, string[] headers, IList<object[]> rows)
        {
            if (headers == null || headers.Length == 0 || headers.Length > 16384 || rows.Count >= 1048576)
                throw new ArgumentException("Excel sheet dimensions are invalid.");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool archiveComplete = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    WriteXml(zip, "[Content_Types].xml", x => {
                        x.WriteStartElement("Types", ContentNs);
                        x.WriteStartElement("Default", ContentNs);
                        x.WriteAttributeString("Extension", "rels");
                        x.WriteAttributeString("ContentType", "application/vnd.openxmlformats-package.relationships+xml");
                        x.WriteEndElement();
                        x.WriteStartElement("Default", ContentNs);
                        x.WriteAttributeString("Extension", "xml");
                        x.WriteAttributeString("ContentType", "application/xml");
                        x.WriteEndElement();
                        OverrideType(x, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                        OverrideType(x, "/xl/worksheets/sheet1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                        x.WriteEndElement();
                    });
                    WriteXml(zip, "_rels/.rels", x => {
                        x.WriteStartElement("Relationships", PackageRelNs);
                        Relationship(x, "rId1", RelNs + "/officeDocument", "xl/workbook.xml");
                        x.WriteEndElement();
                    });
                    WriteXml(zip, "xl/workbook.xml", x => {
                        x.WriteStartElement("workbook", SheetNs);
                        x.WriteStartElement("bookViews", SheetNs);
                        x.WriteStartElement("workbookView", SheetNs);
                        x.WriteEndElement(); x.WriteEndElement();
                        x.WriteStartElement("sheets", SheetNs);
                        x.WriteStartElement("sheet", SheetNs);
                        x.WriteAttributeString("name", "Trials");
                        x.WriteAttributeString("sheetId", "1");
                        x.WriteAttributeString("r", "id", RelNs, "rId1");
                        x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                    });
                    WriteXml(zip, "xl/_rels/workbook.xml.rels", x => {
                        x.WriteStartElement("Relationships", PackageRelNs);
                        Relationship(x, "rId1", RelNs + "/worksheet", "worksheets/sheet1.xml");
                        x.WriteEndElement();
                    });
                    WriteXml(zip, "xl/worksheets/sheet1.xml", x => {
                        x.WriteStartElement("worksheet", SheetNs);
                        x.WriteStartElement("dimension", SheetNs);
                        x.WriteAttributeString("ref", "A1:" + ColumnName(headers.Length - 1) + (rows.Count + 1).ToString(Invariant));
                        x.WriteEndElement();
                        // Freeze the header row for inspection in Excel.
                        x.WriteStartElement("sheetViews", SheetNs);
                        x.WriteStartElement("sheetView", SheetNs);
                        x.WriteAttributeString("workbookViewId", "0");
                        x.WriteStartElement("pane", SheetNs);
                        x.WriteAttributeString("ySplit", "1");
                        x.WriteAttributeString("topLeftCell", "A2");
                        x.WriteAttributeString("activePane", "bottomLeft");
                        x.WriteAttributeString("state", "frozen");
                        x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                        x.WriteStartElement("sheetData", SheetNs);
                        WriteRow(x, 1, headers);
                        for (int i = 0; i < rows.Count; i++)
                        {
                            if (rows[i].Length != headers.Length) throw new InvalidDataException("Result row length mismatch.");
                            WriteRow(x, i + 2, rows[i]);
                        }
                        x.WriteEndElement();
                        x.WriteStartElement("autoFilter", SheetNs);
                        x.WriteAttributeString("ref", "A1:" + ColumnName(headers.Length - 1) + (rows.Count + 1).ToString(Invariant));
                        x.WriteEndElement();
                        x.WriteEndElement();
                    });
                }
                archiveComplete = true;
                // Keep the last complete workbook until its replacement is ready.
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e)
            {
                if (!archiveComplete && File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
                // If the archive was complete but replacement failed, retain it as recovery data.
                throw new IOException("Cannot save Excel result: " + path +
                    (archiveComplete ? "\nRecovery workbook (rename .tmp to .xlsx): " + temp : ""), e);
            }
        }

        private static void WriteXml(ZipArchive zip, string name, Action<XmlWriter> body)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
            using (Stream stream = entry.Open())
            using (XmlWriter x = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false }))
            {
                x.WriteStartDocument();
                body(x);
                x.WriteEndDocument();
            }
        }

        private static void OverrideType(XmlWriter x, string part, string type)
        {
            x.WriteStartElement("Override", ContentNs);
            x.WriteAttributeString("PartName", part);
            x.WriteAttributeString("ContentType", type);
            x.WriteEndElement();
        }

        private static void Relationship(XmlWriter x, string id, string type, string target)
        {
            x.WriteStartElement("Relationship", PackageRelNs);
            x.WriteAttributeString("Id", id);
            x.WriteAttributeString("Type", type);
            x.WriteAttributeString("Target", target);
            x.WriteEndElement();
        }

        private static void WriteRow(XmlWriter x, int number, IList<object> values)
        {
            x.WriteStartElement("row", SheetNs);
            x.WriteAttributeString("r", number.ToString(Invariant));
            for (int i = 0; i < values.Count; i++)
            {
                object value = values[i];
                if (value == null) continue;
                if (value is double d && (double.IsNaN(d) || double.IsInfinity(d))) continue;
                if (value is float f && (float.IsNaN(f) || float.IsInfinity(f))) continue;
                x.WriteStartElement("c", SheetNs);
                x.WriteAttributeString("r", ColumnName(i) + number.ToString(Invariant));
                if (value is int || value is long || value is float || value is double || value is decimal)
                {
                    x.WriteAttributeString("t", "n");
                    x.WriteElementString("v", SheetNs, Convert.ToString(value, Invariant));
                }
                else
                {
                    x.WriteAttributeString("t", "inlineStr");
                    x.WriteStartElement("is", SheetNs);
                    x.WriteStartElement("t", SheetNs);
                    x.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                    x.WriteString(Convert.ToString(value, Invariant));
                    x.WriteEndElement(); x.WriteEndElement();
                }
                x.WriteEndElement();
            }
            x.WriteEndElement();
        }

        private static string ColumnName(int zeroBased)
        {
            string result = "";
            int n = zeroBased + 1;
            while (n > 0) { n--; result = (char)('A' + n % 26) + result; n /= 26; }
            return result;
        }
    }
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
            UnityEditor.EditorGUILayout.LabelField("Resolved Result Folder", chosen, UnityEditor.EditorStyles.wordWrappedLabel);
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
