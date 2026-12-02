using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#endif

public class PreExperimentalController : MonoBehaviour
{
    // ============================================================
    // Controllers
    // ============================================================

    [Header("Controllers")]

    [SerializeField]
    private SphereController sphereController;

    [SerializeField]
    private Perception_DHITController dhitController;

    [SerializeField]
    private ImageController imageController;

    [Tooltip("実験中は手動刺激Controllerを無効化する")]
    [SerializeField]
    private StimulusController manualStimulusController;


    // ============================================================
    // Stimuli
    // ============================================================

    [Header("Stimuli")]

#if UNITY_EDITOR

    [Tooltip(
        "刺激JSONが入ったFolderを登録する。\n" +
        "Assets内であればResources配下でなくてもよい。\n" +
        "サブフォルダも再帰的に検索する。"
    )]
    [SerializeField]
    private DefaultAsset stimulusFolder;

#endif

    // Editor / Build時に自動収集する。
    // TextAsset参照を保持することでBuildにJSONを同梱する。
    [SerializeField, HideInInspector]
    private List<TextAsset> packedStimulusJsons =
        new List<TextAsset>();

    [Min(1)]
    [SerializeField]
    private int repeatCount = 1;


    // ============================================================
    // Timing
    // ============================================================

    [Header("Timing [sec]")]

    [Min(0f)]
    [SerializeField]
    private float fadeInDuration = 0.2f;

    [Min(0f)]
    [SerializeField]
    private float preMotionDelay = 0.5f;

    [Min(0f)]
    [SerializeField]
    private float postMotionDelay = 0.2f;

    [Min(0f)]
    [SerializeField]
    private float fadeOutDuration = 0.2f;


    // ============================================================
    // Panel Navigation
    // ============================================================

    [Header("Panel Navigation")]

    [SerializeField]
    private GameObject mainPanel;

    [SerializeField]
    private GameObject experimentPanel;

    [SerializeField]
    private Button experimentButton;

    [SerializeField]
    private Button startButton;

    [SerializeField]
    private Button backButton;


    // ============================================================
    // Participant UI
    // ============================================================

    [Header("Participant UI")]

    [SerializeField]
    private TMP_InputField participantIdInput;

    [SerializeField]
    private TMP_InputField ageInput;

    [SerializeField]
    private Toggle maleToggle;

    [SerializeField]
    private Toggle femaleToggle;

    [Tooltip("任意：性別を回答しない場合")]
    [SerializeField]
    private Toggle undisclosedToggle;

    [Tooltip(
        "実験中に非表示にする追加Panel。\n" +
        "ExperimentPanelは登録しない。"
    )]
    [SerializeField]
    private GameObject[] panelsToHide;

    [Tooltip("実験者用の進捗・回答表示")]
    [UnityEngine.Serialization.FormerlySerializedAs("statusText")]
    [SerializeField]
    private TMP_Text outputText;

    [Tooltip("被験者用ディスプレイにRest / Finishを表示するText")]
    [SerializeField]
    private TMP_Text[] finishTexts;


    // ============================================================
    // Public Properties
    // ============================================================

    public bool IsRunning { get; private set; }

    public bool IsResting { get; private set; }

    public string ResultPath { get; private set; }

    public int PackedJsonCount =>
        packedStimulusJsons != null
            ? packedStimulusJsons.Count
            : 0;


    // ============================================================
    // Stimulus Data
    // ============================================================

    [Serializable]
    private class StimulusData
    {
        public Vector3 startPosition;
        public Vector3 endPosition;
    }


    // ============================================================
    // Trial
    // ============================================================

    private class Trial
    {
        public string fileName;

        public StimulusData data;

        public bool dynamicCondition;

        public int repeat;

        public int block;

        public double offsetCm;

        // Block 1 : Near_To_Far / Static
        // Block 2 : Near_To_Far / Dynamic
        // Block 3 : Far_To_Near / Static
        // Block 4 : Far_To_Near / Dynamic

        public string MotionDirection =>
            block <= 2
                ? "Near_To_Far"
                : "Far_To_Near";

        public string DirectionLabel =>
            block <= 2
                ? "Near To Far (Away)"
                : "Far To Near (Approach)";

        public string ShiftLabel =>
            dynamicCondition
                ? "Dynamic"
                : "Static";

        public string CorrectAnswer =>
            offsetCm > 0
                ? "Near"
                : "Far";
    }


    // ============================================================
    // Runtime
    // ============================================================

    private static readonly CultureInfo Invariant =
        CultureInfo.InvariantCulture;

    private readonly List<object[]> rows =
        new List<object[]>();

    private Coroutine experimentRoutine;

    private bool endpointReached;

    private bool cancelled;

    private bool manualWasEnabled;

    private bool keyboardWasEnabled;

    private bool controlsLocked;

    private bool[] panelStates;

    private bool[] uiInteractableStates;

    private float baseShift;

    private float endpointShift;

    private float endpointTime;

    private float sessionMoveSpeed;

    private bool initialDynamic;

    private string participantId;

    private string gender;

    private string sessionDate;

    private int age;

    private int seed;

    private int sessionRepeats;

    private string progressText = "";

    private string completedText = "";

    private string lastAnswerText = "";

    private bool experimentPanelOpen;

    private bool sessionFinished;


    // ============================================================
    // Editor : JSON Packing
    // ============================================================

#if UNITY_EDITOR

    /// <summary>
    /// Inspectorで登録されたFolder以下のJSONを取得し、
    /// TextAsset参照としてSerializeする。
    ///
    /// Resourcesへのコピーや移動は不要。
    /// </summary>
    public bool RefreshPackedStimulusJsonsEditor()
    {
        if (stimulusFolder == null)
        {
            throw new InvalidOperationException(
                "Assign a stimulus folder."
            );
        }

        string folderPath =
            AssetDatabase.GetAssetPath(stimulusFolder);

        if (
            string.IsNullOrWhiteSpace(folderPath) ||
            !folderPath.StartsWith(
                "Assets/",
                StringComparison.Ordinal
            ) ||
            !AssetDatabase.IsValidFolder(folderPath)
        )
        {
            throw new InvalidOperationException(
                "Select a valid folder under Assets."
            );
        }

        // サブディレクトリも含めて検索
        string[] guids =
            AssetDatabase.FindAssets(
                "t:TextAsset",
                new[] { folderPath }
            );

        List<string> jsonPaths =
            new List<string>();

        foreach (string guid in guids)
        {
            string path =
                AssetDatabase.GUIDToAssetPath(guid);

            // JSON以外は無視
            if (
                !string.Equals(
                    Path.GetExtension(path),
                    ".json",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                continue;
            }

            // manifest.jsonは無視
            if (
                string.Equals(
                    Path.GetFileName(path),
                    "manifest.json",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                continue;
            }

            jsonPaths.Add(path);
        }

        // 乱数によるShuffle前の並び順を固定
        jsonPaths.Sort(StringComparer.Ordinal);

        List<TextAsset> newPackedJsons =
            new List<TextAsset>();

        foreach (string path in jsonPaths)
        {
            TextAsset asset =
                AssetDatabase.LoadAssetAtPath<TextAsset>(
                    path
                );

            if (asset == null)
            {
                throw new InvalidDataException(
                    "Cannot load JSON as TextAsset: " + path
                );
            }

            newPackedJsons.Add(asset);
        }

        if (newPackedJsons.Count == 0)
        {
            throw new InvalidOperationException(
                "No stimulus JSON files found: " + folderPath
            );
        }

        bool changed =
            packedStimulusJsons == null ||
            !packedStimulusJsons.SequenceEqual(
                newPackedJsons
            );

        packedStimulusJsons =
            newPackedJsons;

        return changed;
    }


    /// <summary>
    /// ComponentのContext Menuから手動で再収集する。
    /// </summary>
    [ContextMenu("Refresh Packed Stimulus JSONs")]
    private void RefreshPackedJsonsContextMenu()
    {
        try
        {
            RefreshPackedStimulusJsonsEditor();

            EditorUtility.SetDirty(this);

            PrefabUtility
                .RecordPrefabInstancePropertyModifications(
                    this
                );

            if (
                gameObject.scene.IsValid() &&
                !Application.isPlaying
            )
            {
                EditorSceneManager.MarkSceneDirty(
                    gameObject.scene
                );
            }

            Debug.Log(
                "[PreExperimentalController] " +
                $"Packed JSONs = {PackedJsonCount}",
                this
            );
        }
        catch (Exception e)
        {
            Debug.LogError(
                e.Message,
                this
            );
        }
    }

#endif


    // ============================================================
    // Unity
    // ============================================================

    private void OnEnable()
    {
        BindUI();

        if (sphereController != null)
        {
            sphereController.EndpointReached +=
                OnEndpointReached;

            sphereController.PlaybackCancelled +=
                OnPlaybackCancelled;
        }
    }


    private void Start()
    {
        SetFinishVisible(false);

        try
        {
            ValidatePanels();
        }
        catch (Exception e)
        {
            Debug.LogError(e.Message, this);
            return;
        }

        experimentPanel.SetActive(false);

        mainPanel.SetActive(true);

        experimentPanelOpen = false;

        if (ageInput != null)
        {
            ageInput.contentType =
                TMP_InputField.ContentType.IntegerNumber;
        }

        if (outputText != null)
        {
            outputText.richText = true;
        }

        SetStatus("Ready");
    }


    private void OnDisable()
    {
        UnbindUI();

        if (sphereController != null)
        {
            sphereController.EndpointReached -=
                OnEndpointReached;

            sphereController.PlaybackCancelled -=
                OnPlaybackCancelled;
        }

        if (experimentRoutine != null)
        {
            StopCoroutine(experimentRoutine);
        }

        experimentRoutine = null;

        if (IsRunning)
        {
            FinishSession(
                false,
                "Experiment interrupted."
            );
        }
    }


    // ============================================================
    // UI Binding
    // ============================================================

    private void BindUI()
    {
        if (experimentButton != null)
        {
            experimentButton.onClick.AddListener(
                OpenExperimentPanel
            );
        }

        if (startButton != null)
        {
            startButton.onClick.AddListener(
                StartExperiment
            );
        }

        if (backButton != null)
        {
            backButton.onClick.AddListener(
                BackToMainPanel
            );
        }

        if (maleToggle != null)
        {
            maleToggle.onValueChanged.AddListener(
                OnMaleChanged
            );
        }

        if (femaleToggle != null)
        {
            femaleToggle.onValueChanged.AddListener(
                OnFemaleChanged
            );
        }

        if (undisclosedToggle != null)
        {
            undisclosedToggle.onValueChanged.AddListener(
                OnUndisclosedChanged
            );
        }
    }


    private void UnbindUI()
    {
        if (experimentButton != null)
        {
            experimentButton.onClick.RemoveListener(
                OpenExperimentPanel
            );
        }

        if (startButton != null)
        {
            startButton.onClick.RemoveListener(
                StartExperiment
            );
        }

        if (backButton != null)
        {
            backButton.onClick.RemoveListener(
                BackToMainPanel
            );
        }

        if (maleToggle != null)
        {
            maleToggle.onValueChanged.RemoveListener(
                OnMaleChanged
            );
        }

        if (femaleToggle != null)
        {
            femaleToggle.onValueChanged.RemoveListener(
                OnFemaleChanged
            );
        }

        if (undisclosedToggle != null)
        {
            undisclosedToggle.onValueChanged.RemoveListener(
                OnUndisclosedChanged
            );
        }
    }


    // ============================================================
    // Gender Toggle
    // ============================================================

    private Toggle[] GenderToggles =>
        new[]
        {
            maleToggle,
            femaleToggle,
            undisclosedToggle
        };


    private void SelectGender(
        Toggle selected,
        bool value
    )
    {
        if (!value)
            return;

        foreach (Toggle toggle in GenderToggles)
        {
            if (toggle != null && toggle != selected)
            {
                toggle.SetIsOnWithoutNotify(false);
            }
        }
    }


    private void OnMaleChanged(bool value)
    {
        SelectGender(maleToggle, value);
    }


    private void OnFemaleChanged(bool value)
    {
        SelectGender(femaleToggle, value);
    }


    private void OnUndisclosedChanged(bool value)
    {
        SelectGender(undisclosedToggle, value);
    }


    // ============================================================
    // Panel Validation
    // ============================================================

    private static bool Inside(
        Transform child,
        GameObject parent
    )
    {
        return
            parent != null &&
            child != null &&
            (
                child == parent.transform ||
                child.IsChildOf(parent.transform)
            );
    }


    private void ValidatePanels()
    {
        if (
            mainPanel == null ||
            experimentPanel == null ||
            mainPanel == experimentPanel ||
            Inside(mainPanel.transform, experimentPanel) ||
            Inside(experimentPanel.transform, mainPanel)
        )
        {
            throw new InvalidOperationException(
                "Assign separate Main Panel and Experiment Panel."
            );
        }

        foreach (
            GameObject panel
            in new[] { mainPanel, experimentPanel }
        )
        {
            if (
                Inside(transform, panel) ||
                (
                    sphereController != null &&
                    Inside(sphereController.transform, panel)
                ) ||
                (
                    dhitController != null &&
                    Inside(dhitController.transform, panel)
                ) ||
                (
                    imageController != null &&
                    Inside(imageController.transform, panel)
                ) ||
                (
                    manualStimulusController != null &&
                    Inside(
                        manualStimulusController.transform,
                        panel
                    )
                )
            )
            {
                throw new InvalidOperationException(
                    "Controllers must be outside both panels."
                );
            }

            if (
                finishTexts != null &&
                finishTexts.Any(
                    t => t != null &&
                    Inside(t.transform, panel)
                )
            )
            {
                throw new InvalidOperationException(
                    "Rest / Finish Texts must be outside both panels."
                );
            }
        }

        if (
            experimentButton != null &&
            !Inside(
                experimentButton.transform,
                mainPanel
            )
        )
        {
            throw new InvalidOperationException(
                "Experiment Button must be inside Main Panel."
            );
        }

        foreach (
            Selectable control
            in new Selectable[]
            {
                startButton,
                backButton,
                participantIdInput,
                ageInput,
                maleToggle,
                femaleToggle,
                undisclosedToggle
            }
        )
        {
            if (
                control != null &&
                !Inside(
                    control.transform,
                    experimentPanel
                )
            )
            {
                throw new InvalidOperationException(
                    "Participant inputs and buttons must be inside Experiment Panel."
                );
            }
        }

        if (
            outputText == null ||
            !Inside(
                outputText.transform,
                experimentPanel
            )
        )
        {
            throw new InvalidOperationException(
                "Assign Output Text inside Experiment Panel."
            );
        }
    }


    // ============================================================
    // Panel Navigation
    // ============================================================

    public void OpenExperimentPanel()
    {
        if (IsRunning)
            return;

        try
        {
            ValidatePanels();
        }
        catch (Exception e)
        {
            SetStatus(e.Message);

            Debug.LogError(
                e.Message,
                this
            );

            return;
        }

        mainPanel.SetActive(false);

        experimentPanel.SetActive(true);

        experimentPanelOpen = true;

        sessionFinished = false;

        progressText = "";

        completedText = "";

        lastAnswerText = "";

        SetFinishVisible(false);

        SetStatus(
            "Ready - enter participant information and press Start."
        );
    }


    public void BackToMainPanel()
    {
        if (IsRunning || !experimentPanelOpen)
            return;

        SetFinishVisible(false);

        if (
            sessionFinished &&
            imageController != null
        )
        {
            imageController.ResetFade();
        }

        experimentPanelOpen = false;

        sessionFinished = false;

        experimentPanel.SetActive(false);

        mainPanel.SetActive(true);
    }


    // ============================================================
    // Experiment Start
    // ============================================================

    public void StartExperiment()
    {
        if (
            IsRunning ||
            !experimentPanelOpen
        )
        {
            return;
        }

        progressText = "";

        completedText = "";

        lastAnswerText = "";

        try
        {
            ValidateSetup();

#if UNITY_EDITOR

            // Editor Playでは開始直前に再収集する。
            // JSONの追加・削除も反映される。
            RefreshPackedStimulusJsonsEditor();

#endif

            List<Trial> trials =
                CreateTrials();

            rows.Clear();

            DateTime now =
                DateTime.Now;

            sessionDate =
                now.ToString(
                    "yyyy-MM-dd HH:mm:ss zzz",
                    Invariant
                );

            ResultPath =
                CreateResultPath(now);

            // 実験開始前にExcelを作成
            XlsxWriter.Write(
                ResultPath,
                ResultHeaders,
                rows
            );

            initialDynamic =
                dhitController.IsDynamic;

            baseShift =
                initialDynamic
                    ? dhitController.BaseShiftPixels
                    : imageController.ShiftPixels;

            sessionMoveSpeed =
                sphereController.MoveSpeed;

            sessionRepeats =
                repeatCount;

            SetFinishVisible(false);

            sessionFinished = false;

            IsRunning = true;

            IsResting = false;

            LockManualControls();

            dhitController.EndTrial();

            imageController.ResetFade();

            imageController.SetFadeAmount(1f);

            experimentRoutine =
                StartCoroutine(
                    RunExperimentSafely(trials)
                );
        }
        catch (Exception e)
        {
            if (IsRunning)
            {
                FinishSession(
                    false,
                    e.Message
                );
            }
            else
            {
                SetStatus(
                    "Start failed: " + e.Message
                );
            }

            Debug.LogException(e, this);
        }
    }


    // ============================================================
    // Validate Setup
    // ============================================================

    private void ValidateSetup()
    {
        ValidatePanels();

        if (
            sphereController == null ||
            dhitController == null ||
            imageController == null ||
            participantIdInput == null ||
            ageInput == null ||
            maleToggle == null ||
            femaleToggle == null ||
            experimentButton == null ||
            startButton == null
        )
        {
            throw new InvalidOperationException(
                "Assign Controllers, ID/Age, Gender Toggles and Buttons."
            );
        }

        if (
            GenderToggles
                .Where(t => t != null)
                .Distinct()
                .Count()
            !=
            GenderToggles.Count(t => t != null)
        )
        {
            throw new InvalidOperationException(
                "Assign different gender Toggles."
            );
        }

        if (
            !sphereController.isActiveAndEnabled ||
            !dhitController.isActiveAndEnabled ||
            !imageController.isActiveAndEnabled
        )
        {
            throw new InvalidOperationException(
                "Sphere, DHIT and ImageController must be enabled."
            );
        }

        if (
            sphereController.IsMoving ||
            sphereController.IsFading
        )
        {
            throw new InvalidOperationException(
                "Stop manual playback before starting."
            );
        }

        if (
            sphereController.StartPoint == null ||
            sphereController.EndPoint == null ||
            sphereController.StereoCamera == null
        )
        {
            throw new InvalidOperationException(
                "Assign sphere trajectory markers and camera."
            );
        }

        if (
            repeatCount < 1 ||
            !Finite(sphereController.MoveSpeed) ||
            sphereController.MoveSpeed <= 0f ||
            Time.timeScale != 1f
        )
        {
            throw new InvalidOperationException(
                "Repeat Count and Move Speed must be positive; Time Scale must be 1."
            );
        }

        if (
            !Finite(fadeInDuration) ||
            !Finite(preMotionDelay) ||
            !Finite(postMotionDelay) ||
            !Finite(fadeOutDuration) ||
            fadeInDuration < 0f ||
            preMotionDelay < 0f ||
            postMotionDelay < 0f ||
            fadeOutDuration < 0f
        )
        {
            throw new InvalidOperationException(
                "Timing values must be finite and nonnegative."
            );
        }

        if (panelsToHide != null)
        {
            foreach (GameObject panel in panelsToHide)
            {
                if (panel == null)
                    continue;

                if (
                    Inside(transform, panel) ||
                    Inside(
                        sphereController.transform,
                        panel
                    ) ||
                    Inside(
                        dhitController.transform,
                        panel
                    ) ||
                    Inside(
                        imageController.transform,
                        panel
                    ) ||
                    Inside(
                        experimentPanel.transform,
                        panel
                    ) ||
                    Inside(outputText.transform, panel) ||
                    Inside(
                        panel.transform,
                        experimentPanel
                    ) ||
                    (
                        finishTexts != null &&
                        finishTexts.Any(
                            t => t != null &&
                            Inside(t.transform, panel)
                        )
                    )
                )
                {
                    throw new InvalidOperationException(
                        "Panels To Hide must not contain Controllers, Experiment Panel, Output Text or Rest/Finish Texts."
                    );
                }
            }
        }

        participantId =
            participantIdInput.text.Trim();

        int selectedCount =
            GenderToggles.Count(
                t => t != null && t.isOn
            );

        if (selectedCount != 1)
        {
            throw new InvalidOperationException(
                "Select exactly one gender option."
            );
        }

        gender =
            maleToggle.isOn
                ? "Male"
                : femaleToggle.isOn
                    ? "Female"
                    : "Undisclosed";

        if (
            participantId.Length == 0 ||
            !int.TryParse(
                ageInput.text.Trim(),
                NumberStyles.None,
                Invariant,
                out age
            ) ||
            age < 1 ||
            age > 120
        )
        {
            throw new InvalidOperationException(
                "Enter participant ID and age (1-120)."
            );
        }
    }


    // ============================================================
    // Create Trials
    // ============================================================

    private List<Trial> CreateTrials()
    {
        // Resources.LoadAllは使用しない。
        // SerializeされたTextAsset参照を直接使用する。

        if (
            packedStimulusJsons == null ||
            packedStimulusJsons.Count == 0
        )
        {
            throw new InvalidOperationException(
                "No packed stimulus JSONs.\n" +
                "Assign a stimulus folder and rebuild."
            );
        }

        // 4つの独立したBlock
        List<Trial>[] blocks =
        {
            new List<Trial>(),
            new List<Trial>(),
            new List<Trial>(),
            new List<Trial>()
        };

        HashSet<string> names =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase
            );

        if (packedStimulusJsons.Any(a => a == null))
        {
            throw new InvalidDataException(
                "Packed JSON contains missing references."
            );
        }

        foreach (
            TextAsset asset
            in packedStimulusJsons.OrderBy(
                a => a.name,
                StringComparer.Ordinal
            )
        )
        {
            string fileName =
                asset.name + ".json";

            if (!names.Add(fileName))
            {
                throw new InvalidDataException(
                    "Duplicate stimulus filename: " +
                    fileName
                );
            }

            // JSONの座標が欠落していないかを確認
            Vector3 nan =
                new Vector3(
                    float.NaN,
                    float.NaN,
                    float.NaN
                );

            StimulusData data =
                new StimulusData
                {
                    startPosition = nan,
                    endPosition = nan
                };

            try
            {
                JsonUtility.FromJsonOverwrite(
                    asset.text,
                    data
                );
            }
            catch (Exception e)
            {
                throw new InvalidDataException(
                    "Invalid JSON: " + fileName,
                    e
                );
            }

            if (
                !ValidVector(data.startPosition) ||
                !ValidVector(data.endPosition) ||
                Vector3.Distance(
                    data.startPosition,
                    data.endPosition
                ) <= 0.000001f ||
                sphereController.CameraDepth(
                    data.startPosition
                ) <= 0f ||
                sphereController.CameraDepth(
                    data.endPosition
                ) <= 0f
            )
            {
                throw new InvalidDataException(
                    "Invalid stimulus positions: " +
                    fileName
                );
            }

            // ====================================================
            // Motion Direction
            // ====================================================

            bool away =
                fileName.StartsWith(
                    "Near_To_Far_",
                    StringComparison.OrdinalIgnoreCase
                );

            bool approach =
                fileName.StartsWith(
                    "Far_To_Near_",
                    StringComparison.OrdinalIgnoreCase
                );

            if (!away && !approach)
            {
                throw new InvalidDataException(
                    "Expected Near_To_Far_ or Far_To_Near_: " +
                    fileName
                );
            }

            float startDepth =
                sphereController.CameraDepth(
                    data.startPosition
                );

            float endDepth =
                sphereController.CameraDepth(
                    data.endPosition
                );

            // ファイル名と実際の運動方向を確認する
            if (
                (away && endDepth <= startDepth) ||
                (approach && endDepth >= startDepth)
            )
            {
                throw new InvalidDataException(
                    "Filename and camera-space motion direction disagree: " +
                    fileName
                );
            }

            if (
                !TryGetOffset(
                    fileName,
                    out double offsetCm
                )
            )
            {
                throw new InvalidDataException(
                    "Expected signed nonzero offset: " +
                    fileName
                );
            }

            // Away     : Block 1 / 2
            // Approach : Block 3 / 4

            int firstBlock =
                away ? 0 : 2;

            for (
                int rep = 1;
                rep <= repeatCount;
                rep++
            )
            {
                // Static
                blocks[firstBlock].Add(
                    new Trial
                    {
                        fileName = fileName,
                        data = data,
                        dynamicCondition = false,
                        repeat = rep,
                        block = firstBlock + 1,
                        offsetCm = offsetCm
                    }
                );

                // Dynamic
                blocks[firstBlock + 1].Add(
                    new Trial
                    {
                        fileName = fileName,
                        data = data,
                        dynamicCondition = true,
                        repeat = rep,
                        block = firstBlock + 2,
                        offsetCm = offsetCm
                    }
                );
            }
        }

        if (blocks.Any(b => b.Count == 0))
        {
            throw new InvalidDataException(
                "Both motion directions require stimulus JSONs."
            );
        }

        // ========================================================
        // Randomize
        // ========================================================

        // 手動でSeedを指定する必要はない。
        // 再現性のためExcelには記録する。

        seed =
            BitConverter.ToInt32(
                Guid.NewGuid().ToByteArray(),
                0
            ) & int.MaxValue;

        System.Random random =
            new System.Random(seed);

        List<Trial> trials =
            new List<Trial>();

        // Blockの順序は固定。
        // Block内の刺激だけをRandomizeする。

        foreach (List<Trial> block in blocks)
        {
            FisherYatesShuffle(
                block,
                random
            );

            trials.AddRange(block);
        }

        Debug.Log(
            "[PreExperimentalController] Trial Generation\n" +
            $"Packed JSONs = {PackedJsonCount}\n" +
            $"Block 1 = {blocks[0].Count}\n" +
            $"Block 2 = {blocks[1].Count}\n" +
            $"Block 3 = {blocks[2].Count}\n" +
            $"Block 4 = {blocks[3].Count}\n" +
            $"Total = {trials.Count}\n" +
            $"Seed = {seed}",
            this
        );

        return trials;
    }


    // ============================================================
    // Fisher-Yates Shuffle
    // ============================================================

    private static void FisherYatesShuffle(
        List<Trial> trials,
        System.Random random
    )
    {
        for (
            int i = trials.Count - 1;
            i > 0;
            i--
        )
        {
            int j =
                random.Next(i + 1);

            Trial swap =
                trials[i];

            trials[i] =
                trials[j];

            trials[j] =
                swap;
        }
    }


    // ============================================================
    // Vector Validation
    // ============================================================

    private static bool ValidVector(Vector3 v)
    {
        return
            Finite(v.x) &&
            Finite(v.y) &&
            Finite(v.z);
    }


    private static bool Finite(float f)
    {
        return
            !float.IsNaN(f) &&
            !float.IsInfinity(f);
    }


    // ============================================================
    // Experiment Safety Wrapper
    // ============================================================

    private IEnumerator RunExperimentSafely(
        List<Trial> trials
    )
    {
        yield return null;

        IEnumerator main =
            RunExperiment(trials);

        while (true)
        {
            bool more = false;

            object current = null;

            Exception failure = null;

            try
            {
                more =
                    main.MoveNext();

                if (more)
                {
                    current =
                        main.Current;
                }
            }
            catch (Exception e)
            {
                failure = e;
            }

            if (failure != null)
            {
                Debug.LogException(
                    failure,
                    this
                );

                FinishSession(
                    false,
                    failure.Message
                );

                yield break;
            }

            if (!more)
                break;

            yield return current;
        }

        FinishSession(
            true,
            $"Finish - {trials.Count} trials saved."
        );
    }


    // ============================================================
    // Experiment Sequence
    // ============================================================

    private IEnumerator RunExperiment(
        List<Trial> trials
    )
    {
        for (
            int i = 0;
            i < trials.Count;
            i++
        )
        {
            Trial trial =
                trials[i];

            int blockTotal =
                trials.Count(
                    t => t.block == trial.block
                );

            int blockIndex =
                trials.Take(i + 1).Count(
                    t => t.block == trial.block
                );

            // ====================================================
            // Output Text
            // ====================================================

            progressText =
                $"<b>Block {trial.block} / 4</b>\n" +
                $"Direction : {trial.DirectionLabel}\n" +
                $"HIT : {trial.ShiftLabel}\n" +
                $"Block Trial : {blockIndex} / {blockTotal}\n" +
                $"Total Trial : {i + 1} / {trials.Count}";

            completedText =
                $"Completed : {i} / {trials.Count}";

            SetStatus("Preparing");

            // ====================================================
            // Preparation
            // ====================================================

            imageController.SetFadeAmount(1f);

            dhitController.SetDynamicEnabled(false);

            dhitController.SetBaseShiftPixels(
                baseShift
            );

            dhitController.EndTrial();

            sphereController.ConfigureTrajectory(
                trial.data.startPosition,
                trial.data.endPosition,
                sessionMoveSpeed,
                sphereController.FadeDuration
            );

            if (
                !sphereController.PrepareForPlayback()
            )
            {
                throw new InvalidOperationException(
                    "Cannot prepare " +
                    trial.fileName
                );
            }

            endpointReached = false;

            cancelled = false;

            // 黒画面中に球体の位置とScaleを更新
            yield return null;

            // ====================================================
            // Fade In
            // ====================================================

            IEnumerator fade =
                FadeTo(
                    0f,
                    fadeInDuration
                );

            while (fade.MoveNext())
            {
                yield return fade.Current;
            }

            // ====================================================
            // Pre Motion Delay
            // ====================================================

            // フェードイン完了後0.5秒待機する

            if (preMotionDelay > 0f)
            {
                yield return
                    new WaitForSecondsRealtime(
                        preMotionDelay
                    );
            }

            if (cancelled)
            {
                throw new InvalidOperationException(
                    "Stimulus preparation was cancelled."
                );
            }

            // ====================================================
            // Motion Start
            // ====================================================

            dhitController.BeginTrial(
                trial.dynamicCondition
            );

            float initialShift =
                dhitController.CurrentShiftPixels;

            if (
                !sphereController.StartPreparedPlayback()
            )
            {
                throw new InvalidOperationException(
                    "Cannot start " +
                    trial.fileName
                );
            }

            SetStatus("Playing");

            float timeout =
                Time.realtimeSinceStartup +
                Vector3.Distance(
                    trial.data.startPosition,
                    trial.data.endPosition
                ) / sessionMoveSpeed +
                5f;

            // ====================================================
            // Wait for Endpoint
            // ====================================================

            while (!endpointReached)
            {
                if (
                    cancelled ||
                    !sphereController.IsMoving ||
                    Time.realtimeSinceStartup > timeout
                )
                {
                    throw new InvalidOperationException(
                        "Playback interrupted or timed out: " +
                        trial.fileName
                    );
                }

                yield return null;
            }

            // ====================================================
            // Post Motion Delay
            // ====================================================

            // 到達位置で球体を表示したまま0.2秒待機

            while (
                Time.realtimeSinceStartup -
                endpointTime <
                postMotionDelay
            )
            {
                yield return null;
            }

            // ====================================================
            // Fade Out
            // ====================================================

            fade =
                FadeTo(
                    1f,
                    fadeOutDuration
                );

            while (fade.MoveNext())
            {
                yield return fade.Current;
            }

            // 完全な黒画面になってから回答開始
            yield return null;

            // ====================================================
            // Response
            // ====================================================

            SetStatus(
                "Awaiting response (Up: Far / Down: Near)"
            );

            float answerStart =
                Time.realtimeSinceStartup;

            string answer = null;

            string device = null;

            // 長押しによる連続回答を防止
            while (AnyDirectionHeld())
            {
                yield return null;
            }

            while (
                !TryReadAnswer(
                    out answer,
                    out device
                )
            )
            {
                yield return null;
            }

            float reactionTime =
                Time.realtimeSinceStartup -
                answerStart;

            // ====================================================
            // Save Result
            // ====================================================

            SetStatus(
                $"Trial {i + 1}/{trials.Count}: saving"
            );

            AddResult(
                i + 1,
                trials.Count,
                trial,
                answer,
                device,
                reactionTime,
                initialShift
            );

            // 回答ごとにExcelを更新
            XlsxWriter.Write(
                ResultPath,
                ResultHeaders,
                rows
            );

            // ====================================================
            // Display Last Response
            // ====================================================

            bool correct =
                answer == trial.CorrectAnswer;

            string resultLabel =
                correct
                    ? "<color=#55CC77>Correct</color>"
                    : "<color=#FF6666>Incorrect</color>";

            lastAnswerText =
                $"<b>Last Response - Trial {i + 1}</b>\n" +
                $"Block : {trial.block}\n" +
                $"Stimulus : {trial.fileName}\n" +
                $"Answer : {answer}\n" +
                $"Correct Answer : {trial.CorrectAnswer}\n" +
                $"Result : {resultLabel}\n" +
                $"RT : {reactionTime:F3} s";

            completedText =
                $"Completed : {i + 1} / {trials.Count}";

            SetStatus("Response saved");

            // ====================================================
            // Block Rest
            // ====================================================

            // 次の試行が異なるBlockなら休憩する。
            // 最終Blockの終了後は休憩しない。

            if (
                i + 1 < trials.Count &&
                trials[i + 1].block != trial.block
            )
            {
                IEnumerator rest =
                    WaitForBlockResume(
                        trial.block
                    );

                while (rest.MoveNext())
                {
                    yield return rest.Current;
                }
            }
        }
    }


    // ============================================================
    // Rest
    // ============================================================

    private IEnumerator WaitForBlockResume(
        int completedBlock
    )
    {
        IsResting = true;

        imageController.SetFadeAmount(1f);

        SetParticipantMessage(
            "Rest",
            true
        );

        SetStatus(
            $"Rest | Block {completedBlock}/4 complete\n" +
            "Press Enter / A to continue."
        );

        // Restを最低1フレーム表示
        yield return null;

        // 長押しが解除されるまで待機
        while (AnyResumeHeld())
        {
            yield return null;
        }

        yield return null;

        // Enter / Aを待機
        while (!ResumePressedThisFrame())
        {
            yield return null;
        }

        SetParticipantMessage(
            "Rest",
            false
        );

        IsResting = false;

        // 黒画面を維持したまま次のBlockへ
        yield return null;
    }


    // ============================================================
    // Rest Input
    // ============================================================

    private static bool AnyResumeHeld()
    {
        Keyboard keyboard =
            Keyboard.current;

        if (
            keyboard != null &&
            (
                keyboard.enterKey.isPressed ||
                keyboard.numpadEnterKey.isPressed
            )
        )
        {
            return true;
        }

        foreach (Gamepad pad in Gamepad.all)
        {
            if (pad.buttonSouth.isPressed)
            {
                return true;
            }
        }

        return false;
    }


    private static bool ResumePressedThisFrame()
    {
        Keyboard keyboard =
            Keyboard.current;

        if (
            keyboard != null &&
            (
                keyboard.enterKey.wasPressedThisFrame ||
                keyboard.numpadEnterKey.wasPressedThisFrame
            )
        )
        {
            return true;
        }

        foreach (Gamepad pad in Gamepad.all)
        {
            if (pad.buttonSouth.wasPressedThisFrame)
            {
                return true;
            }
        }

        return false;
    }


    // ============================================================
    // Fade
    // ============================================================

    private IEnumerator FadeTo(
        float target,
        float duration
    )
    {
        // FadeAmount:
        // 0 = Normal
        // 1 = Black

        float from =
            imageController.FadeAmount;

        float started =
            Time.realtimeSinceStartup;

        if (duration > 0f)
        {
            while (
                Time.realtimeSinceStartup -
                started <
                duration
            )
            {
                float t =
                    (
                        Time.realtimeSinceStartup -
                        started
                    ) / duration;

                imageController.SetFadeAmount(
                    Mathf.Lerp(
                        from,
                        target,
                        t
                    )
                );

                yield return null;
            }
        }

        imageController.SetFadeAmount(
            target
        );

        yield return null;
    }


    // ============================================================
    // Sphere Events
    // ============================================================

    private void OnEndpointReached()
    {
        if (!IsRunning)
            return;

        // 到達時点のShiftを固定する
        dhitController.EndTrial();

        endpointShift =
            dhitController.CurrentShiftPixels;

        endpointTime =
            Time.realtimeSinceStartup;

        endpointReached = true;
    }


    private void OnPlaybackCancelled()
    {
        if (IsRunning)
        {
            cancelled = true;
        }
    }


    // ============================================================
    // Response Input
    // ============================================================

    private static bool AnyDirectionHeld()
    {
        Keyboard keyboard =
            Keyboard.current;

        if (
            keyboard != null &&
            (
                keyboard.upArrowKey.isPressed ||
                keyboard.downArrowKey.isPressed
            )
        )
        {
            return true;
        }

        foreach (Gamepad pad in Gamepad.all)
        {
            if (
                pad.dpad.up.isPressed ||
                pad.dpad.down.isPressed
            )
            {
                return true;
            }
        }

        return false;
    }


    private static bool TryReadAnswer(
        out string answer,
        out string device
    )
    {
        Keyboard keyboard =
            Keyboard.current;

        bool keyboardUp =
            keyboard != null &&
            keyboard.upArrowKey.wasPressedThisFrame;

        bool keyboardDown =
            keyboard != null &&
            keyboard.downArrowKey.wasPressedThisFrame;

        bool gamepadUp = false;

        bool gamepadDown = false;

        foreach (Gamepad pad in Gamepad.all)
        {
            gamepadUp |=
                pad.dpad.up.wasPressedThisFrame;

            gamepadDown |=
                pad.dpad.down.wasPressedThisFrame;
        }

        bool far =
            keyboardUp || gamepadUp;

        bool near =
            keyboardDown || gamepadDown;

        answer = null;

        device = null;

        // 同時押しまたは入力なし
        if (far == near)
        {
            return false;
        }

        answer =
            far
                ? "Far"
                : "Near";

        device =
            far
                ? (
                    keyboardUp
                        ? "Keyboard"
                        : "Gamepad"
                )
                : (
                    keyboardDown
                        ? "Keyboard"
                        : "Gamepad"
                );

        return true;
    }


    // ============================================================
    // UI Lock
    // ============================================================

    private Selectable[] SessionControls()
    {
        return new Selectable[]
        {
            experimentButton,
            startButton,
            backButton,
            participantIdInput,
            ageInput,
            maleToggle,
            femaleToggle,
            undisclosedToggle
        };
    }


    private void LockManualControls()
    {
        controlsLocked = true;

        keyboardWasEnabled =
            sphereController.ManualKeyboardEnabled;

        manualWasEnabled =
            manualStimulusController != null &&
            manualStimulusController.enabled;

        // Pキーによる手動再生を無効化
        sphereController.SetManualKeyboardEnabled(
            false
        );

        if (manualStimulusController != null)
        {
            manualStimulusController.enabled =
                false;
        }

        // UIの操作を無効化
        Selectable[] controls =
            SessionControls();

        uiInteractableStates =
            controls.Select(
                c => c != null && c.interactable
            ).ToArray();

        foreach (Selectable control in controls)
        {
            if (control != null)
            {
                control.interactable = false;
            }
        }

        if (panelsToHide != null)
        {
            panelStates =
                new bool[panelsToHide.Length];

            for (
                int i = 0;
                i < panelsToHide.Length;
                i++
            )
            {
                panelStates[i] =
                    panelsToHide[i] != null &&
                    panelsToHide[i].activeSelf;
            }

            foreach (
                GameObject panel
                in panelsToHide
            )
            {
                if (panel != null)
                {
                    panel.SetActive(false);
                }
            }
        }

        // 矢印キーや十字キーによるUI操作を防止
        if (
            UnityEngine.EventSystems.EventSystem.current
            != null
        )
        {
            UnityEngine.EventSystems.EventSystem.current
                .SetSelectedGameObject(null);
        }
    }


    private void UnlockManualControls()
    {
        if (!controlsLocked)
            return;

        controlsLocked = false;

        if (sphereController != null)
        {
            sphereController.SetManualKeyboardEnabled(
                keyboardWasEnabled
            );
        }

        if (manualStimulusController != null)
        {
            manualStimulusController.enabled =
                manualWasEnabled;
        }

        Selectable[] controls =
            SessionControls();

        if (uiInteractableStates != null)
        {
            for (
                int i = 0;
                i < controls.Length &&
                i < uiInteractableStates.Length;
                i++
            )
            {
                if (controls[i] != null)
                {
                    controls[i].interactable =
                        uiInteractableStates[i];
                }
            }
        }

        if (
            panelsToHide != null &&
            panelStates != null
        )
        {
            for (
                int i = 0;
                i < panelsToHide.Length &&
                i < panelStates.Length;
                i++
            )
            {
                if (panelsToHide[i] != null)
                {
                    panelsToHide[i].SetActive(
                        panelStates[i]
                    );
                }
            }
        }

        uiInteractableStates = null;

        panelStates = null;
    }


    // ============================================================
    // Finish
    // ============================================================

    private void FinishSession(
        bool completed,
        string message
    )
    {
        IsRunning = false;

        IsResting = false;

        sessionFinished = true;

        experimentRoutine = null;

        if (imageController != null)
        {
            imageController.ResetFade();

            imageController.SetFadeAmount(1f);
        }

        if (sphereController != null)
        {
            sphereController.Stop();
        }

        if (dhitController != null)
        {
            dhitController.SetDynamicEnabled(
                false
            );

            dhitController.SetBaseShiftPixels(
                baseShift
            );

            dhitController.SetDynamicEnabled(
                initialDynamic
            );

            dhitController.EndTrial();
        }

        UnlockManualControls();

        SetFinishVisible(
            completed
        );

        SetStatus(
            message +
            (
                string.IsNullOrEmpty(ResultPath)
                    ? ""
                    : "\n" + ResultPath
            )
        );
    }


    private void SetFinishVisible(
        bool visible
    )
    {
        SetParticipantMessage(
            "Finish",
            visible
        );
    }


    // Rest / Finishで同じTMP_Textを使用
    private void SetParticipantMessage(
        string message,
        bool visible
    )
    {
        if (finishTexts == null)
            return;

        foreach (TMP_Text label in finishTexts)
        {
            if (label == null)
                continue;

            label.text =
                message;

            label.gameObject.SetActive(
                visible
            );
        }
    }


    // ============================================================
    // Output Text
    // ============================================================

    private void SetStatus(
        string message
    )
    {
        if (outputText != null)
        {
            outputText.text =
                "<b>Pre Experiment</b>\n\n" +

                (
                    string.IsNullOrEmpty(progressText)
                        ? ""
                        : progressText +
                          "\n" +
                          completedText +
                          "\n\n"
                ) +

                "State : " +
                message +

                (
                    string.IsNullOrEmpty(lastAnswerText)
                        ? ""
                        : "\n\n" +
                          lastAnswerText
                );
        }

        Debug.Log(
            "[PreExperimentalController] " +
            message,
            this
        );
    }


    // ============================================================
    // Result File Path
    // ============================================================

    private string CreateResultPath(
        DateTime now
    )
    {
        string directory =
            Path.Combine(
                Application.persistentDataPath,
                "Results"
            );

        Directory.CreateDirectory(
            directory
        );

        string name =
            $"Result_{SafeName(participantId)}_" +
            $"{age}_{SafeName(gender)}_" +
            $"{now:yyyyMMdd_HHmmss}";

        string path =
            Path.Combine(
                directory,
                name + ".xlsx"
            );

        // 同名ファイルの上書きを防止
        for (
            int n = 2;
            File.Exists(path);
            n++
        )
        {
            path =
                Path.Combine(
                    directory,
                    name + "_" + n + ".xlsx"
                );
        }

        return path;
    }


    private static string SafeName(
        string value
    )
    {
        foreach (
            char c
            in Path.GetInvalidFileNameChars()
        )
        {
            value =
                value.Replace(c, '_');
        }

        return
            value.Trim().TrimEnd('.');
    }


    // ============================================================
    // Excel Header
    // ============================================================

    private static readonly string[] ResultHeaders =
    {
        "ParticipantID",
        "Age",
        "Gender",
        "SessionDate",
        "RandomSeed",
        "RepeatCount",
        "TotalTrials",

        "Trial",
        "Block",
        "MotionDirection",
        "StimulusJSON",
        "HIT",
        "Repeat",
        "SignedOffset_cm",

        "Answer",
        "NearResponse",
        "Correct",

        "InputDevice",
        "ResponseTime_s",

        "StartX_m",
        "StartY_m",
        "StartZ_m",

        "EndX_m",
        "EndY_m",
        "EndZ_m",

        "Speed_m_s",
        "MovementTime_s",

        "InitialShift_px",
        "EndpointShift_px",

        "FadeIn_s",
        "PreMotionDelay_s",
        "PostMotionDelay_s",
        "FadeOut_s",

        "AnsweredAt"
    };


    // ============================================================
    // Offset from Filename
    // ============================================================

    private static bool TryGetOffset(
        string fileName,
        out double cm
    )
    {
        cm = 0;

        Match match =
            Regex.Match(
                Path.GetFileNameWithoutExtension(
                    fileName
                ),
                @"_([+-]\d+(?:\.\d+)?)cm$",
                RegexOptions.IgnoreCase
            );

        return
            match.Success &&

            double.TryParse(
                match.Groups[1].Value,
                NumberStyles.Float,
                Invariant,
                out cm
            ) &&

            !double.IsNaN(cm) &&
            !double.IsInfinity(cm) &&
            cm != 0;
    }


    // ============================================================
    // Add Result
    // ============================================================

    private void AddResult(
        int trialNumber,
        int total,
        Trial trial,
        string answer,
        string device,
        float rt,
        float initialShift
    )
    {
        // 正の変位 = Near
        // 負の変位 = Far

        int correct =
            answer == trial.CorrectAnswer
                ? 1
                : 0;

        Vector3 s =
            trial.data.startPosition;

        Vector3 e =
            trial.data.endPosition;

        rows.Add(
            new object[]
            {
                participantId,
                age,
                gender,
                sessionDate,
                seed,
                sessionRepeats,
                total,

                trialNumber,
                trial.block,
                trial.MotionDirection,
                trial.fileName,
                trial.ShiftLabel,
                trial.repeat,
                trial.offsetCm,

                answer,
                answer == "Near" ? 1 : 0,
                correct,

                device,
                rt,

                s.x,
                s.y,
                s.z,

                e.x,
                e.y,
                e.z,

                sessionMoveSpeed,
                sphereController.ActualMovementSeconds,

                initialShift,
                endpointShift,

                fadeInDuration,
                preMotionDelay,
                postMotionDelay,
                fadeOutDuration,

                DateTime.Now.ToString(
                    "yyyy-MM-dd HH:mm:ss.fff zzz",
                    Invariant
                )
            }
        );
    }


    // ============================================================
    // XLSX Writer
    // ============================================================
    //
    // Excel出力を同一ファイル内に実装。
    // 外部ライブラリ不要。
    // 回答ごとにExcelを更新する。
    //
    // ============================================================

    private static class XlsxWriter
    {
        private const string SheetNs =
            "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        private const string RelNs =
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        private const string PackageRelNs =
            "http://schemas.openxmlformats.org/package/2006/relationships";

        private const string ContentNs =
            "http://schemas.openxmlformats.org/package/2006/content-types";

        private static readonly CultureInfo Invariant =
            CultureInfo.InvariantCulture;


        // ========================================================
        // Write Excel
        // ========================================================

        public static void Write(
            string path,
            string[] headers,
            IList<object[]> rows
        )
        {
            if (
                headers == null ||
                headers.Length == 0 ||
                headers.Length > 16384 ||
                rows.Count >= 1048576
            )
            {
                throw new ArgumentException(
                    "Excel sheet dimensions are invalid."
                );
            }

            string temp =
                path +
                "." +
                Guid.NewGuid().ToString("N") +
                ".tmp";

            bool archiveComplete =
                false;

            try
            {
                using (
                    FileStream file =
                        new FileStream(
                            temp,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None
                        )
                )
                using (
                    ZipArchive zip =
                        new ZipArchive(
                            file,
                            ZipArchiveMode.Create
                        )
                )
                {
                    WriteContentTypes(zip);

                    WriteRootRelationships(zip);

                    WriteWorkbook(zip);

                    WriteWorkbookRelationships(zip);

                    WriteWorksheet(
                        zip,
                        headers,
                        rows
                    );
                }

                archiveComplete = true;

                // Excelの作成が完了してから
                // 既存ファイルを置き換える。
                if (File.Exists(path))
                {
                    File.Replace(
                        temp,
                        path,
                        null
                    );
                }
                else
                {
                    File.Move(
                        temp,
                        path
                    );
                }
            }
            catch (Exception e)
            {
                if (
                    !archiveComplete &&
                    File.Exists(temp)
                )
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch
                    {
                    }
                }

                throw new IOException(
                    "Cannot save Excel result: " +
                    path +

                    (
                        archiveComplete
                            ? "\nRecovery workbook " +
                              "(rename .tmp to .xlsx): " +
                              temp
                            : ""
                    ),
                    e
                );
            }
        }


        // ========================================================
        // Content Types
        // ========================================================

        private static void WriteContentTypes(
            ZipArchive zip
        )
        {
            WriteXml(
                zip,
                "[Content_Types].xml",
                x =>
                {
                    x.WriteStartElement(
                        "Types",
                        ContentNs
                    );

                    x.WriteStartElement(
                        "Default",
                        ContentNs
                    );

                    x.WriteAttributeString(
                        "Extension",
                        "rels"
                    );

                    x.WriteAttributeString(
                        "ContentType",
                        "application/vnd.openxmlformats-package.relationships+xml"
                    );

                    x.WriteEndElement();

                    x.WriteStartElement(
                        "Default",
                        ContentNs
                    );

                    x.WriteAttributeString(
                        "Extension",
                        "xml"
                    );

                    x.WriteAttributeString(
                        "ContentType",
                        "application/xml"
                    );

                    x.WriteEndElement();

                    OverrideType(
                        x,
                        "/xl/workbook.xml",
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"
                    );

                    OverrideType(
                        x,
                        "/xl/worksheets/sheet1.xml",
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"
                    );

                    x.WriteEndElement();
                }
            );
        }


        // ========================================================
        // Root Relationships
        // ========================================================

        private static void WriteRootRelationships(
            ZipArchive zip
        )
        {
            WriteXml(
                zip,
                "_rels/.rels",
                x =>
                {
                    x.WriteStartElement(
                        "Relationships",
                        PackageRelNs
                    );

                    Relationship(
                        x,
                        "rId1",
                        RelNs + "/officeDocument",
                        "xl/workbook.xml"
                    );

                    x.WriteEndElement();
                }
            );
        }


        // ========================================================
        // Workbook
        // ========================================================

        private static void WriteWorkbook(
            ZipArchive zip
        )
        {
            WriteXml(
                zip,
                "xl/workbook.xml",
                x =>
                {
                    x.WriteStartElement(
                        "workbook",
                        SheetNs
                    );

                    x.WriteStartElement(
                        "bookViews",
                        SheetNs
                    );

                    x.WriteStartElement(
                        "workbookView",
                        SheetNs
                    );

                    x.WriteEndElement();

                    x.WriteEndElement();

                    x.WriteStartElement(
                        "sheets",
                        SheetNs
                    );

                    x.WriteStartElement(
                        "sheet",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "name",
                        "Trials"
                    );

                    x.WriteAttributeString(
                        "sheetId",
                        "1"
                    );

                    x.WriteAttributeString(
                        "r",
                        "id",
                        RelNs,
                        "rId1"
                    );

                    x.WriteEndElement();

                    x.WriteEndElement();

                    x.WriteEndElement();
                }
            );
        }


        // ========================================================
        // Workbook Relationships
        // ========================================================

        private static void WriteWorkbookRelationships(
            ZipArchive zip
        )
        {
            WriteXml(
                zip,
                "xl/_rels/workbook.xml.rels",
                x =>
                {
                    x.WriteStartElement(
                        "Relationships",
                        PackageRelNs
                    );

                    Relationship(
                        x,
                        "rId1",
                        RelNs + "/worksheet",
                        "worksheets/sheet1.xml"
                    );

                    x.WriteEndElement();
                }
            );
        }


        // ========================================================
        // Worksheet
        // ========================================================

        private static void WriteWorksheet(
            ZipArchive zip,
            string[] headers,
            IList<object[]> rows
        )
        {
            WriteXml(
                zip,
                "xl/worksheets/sheet1.xml",
                x =>
                {
                    x.WriteStartElement(
                        "worksheet",
                        SheetNs
                    );

                    string range =
                        "A1:" +
                        ColumnName(
                            headers.Length - 1
                        ) +
                        (rows.Count + 1)
                            .ToString(Invariant);

                    x.WriteStartElement(
                        "dimension",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "ref",
                        range
                    );

                    x.WriteEndElement();

                    // ============================================
                    // ヘッダー行を固定
                    // ============================================

                    x.WriteStartElement(
                        "sheetViews",
                        SheetNs
                    );

                    x.WriteStartElement(
                        "sheetView",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "workbookViewId",
                        "0"
                    );

                    x.WriteStartElement(
                        "pane",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "ySplit",
                        "1"
                    );

                    x.WriteAttributeString(
                        "topLeftCell",
                        "A2"
                    );

                    x.WriteAttributeString(
                        "activePane",
                        "bottomLeft"
                    );

                    x.WriteAttributeString(
                        "state",
                        "frozen"
                    );

                    x.WriteEndElement();

                    x.WriteEndElement();

                    x.WriteEndElement();

                    // ============================================
                    // Sheet Data
                    // ============================================

                    x.WriteStartElement(
                        "sheetData",
                        SheetNs
                    );

                    WriteRow(
                        x,
                        1,
                        headers
                    );

                    for (
                        int i = 0;
                        i < rows.Count;
                        i++
                    )
                    {
                        if (
                            rows[i].Length !=
                            headers.Length
                        )
                        {
                            throw new InvalidDataException(
                                "Result row length mismatch."
                            );
                        }

                        WriteRow(
                            x,
                            i + 2,
                            rows[i]
                        );
                    }

                    x.WriteEndElement();

                    // ============================================
                    // Auto Filter
                    // ============================================

                    x.WriteStartElement(
                        "autoFilter",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "ref",
                        range
                    );

                    x.WriteEndElement();

                    x.WriteEndElement();
                }
            );
        }


        // ========================================================
        // Write XML
        // ========================================================

        private static void WriteXml(
            ZipArchive zip,
            string name,
            Action<XmlWriter> body
        )
        {
            // UnityEngine.CompressionLevelとの競合を回避
            ZipArchiveEntry entry =
                zip.CreateEntry(
                    name,
                    System.IO.Compression.CompressionLevel.Optimal
                );

            using (Stream stream = entry.Open())
            using (
                XmlWriter x =
                    XmlWriter.Create(
                        stream,
                        new XmlWriterSettings
                        {
                            Encoding =
                                new UTF8Encoding(false),

                            CloseOutput = false
                        }
                    )
            )
            {
                x.WriteStartDocument();

                body(x);

                x.WriteEndDocument();
            }
        }


        // ========================================================
        // Override Content Type
        // ========================================================

        private static void OverrideType(
            XmlWriter x,
            string part,
            string type
        )
        {
            x.WriteStartElement(
                "Override",
                ContentNs
            );

            x.WriteAttributeString(
                "PartName",
                part
            );

            x.WriteAttributeString(
                "ContentType",
                type
            );

            x.WriteEndElement();
        }


        // ========================================================
        // Relationship
        // ========================================================

        private static void Relationship(
            XmlWriter x,
            string id,
            string type,
            string target
        )
        {
            x.WriteStartElement(
                "Relationship",
                PackageRelNs
            );

            x.WriteAttributeString(
                "Id",
                id
            );

            x.WriteAttributeString(
                "Type",
                type
            );

            x.WriteAttributeString(
                "Target",
                target
            );

            x.WriteEndElement();
        }


        // ========================================================
        // Write Row
        // ========================================================

        private static void WriteRow(
            XmlWriter x,
            int number,
            IList<object> values
        )
        {
            x.WriteStartElement(
                "row",
                SheetNs
            );

            x.WriteAttributeString(
                "r",
                number.ToString(Invariant)
            );

            for (
                int i = 0;
                i < values.Count;
                i++
            )
            {
                object value =
                    values[i];

                if (value == null)
                    continue;

                if (
                    value is double d &&
                    (
                        double.IsNaN(d) ||
                        double.IsInfinity(d)
                    )
                )
                {
                    continue;
                }

                if (
                    value is float f &&
                    (
                        float.IsNaN(f) ||
                        float.IsInfinity(f)
                    )
                )
                {
                    continue;
                }

                x.WriteStartElement(
                    "c",
                    SheetNs
                );

                x.WriteAttributeString(
                    "r",
                    ColumnName(i) +
                    number.ToString(Invariant)
                );

                if (
                    value is int ||
                    value is long ||
                    value is float ||
                    value is double ||
                    value is decimal
                )
                {
                    x.WriteAttributeString(
                        "t",
                        "n"
                    );

                    x.WriteElementString(
                        "v",
                        SheetNs,
                        Convert.ToString(
                            value,
                            Invariant
                        )
                    );
                }
                else
                {
                    x.WriteAttributeString(
                        "t",
                        "inlineStr"
                    );

                    x.WriteStartElement(
                        "is",
                        SheetNs
                    );

                    x.WriteStartElement(
                        "t",
                        SheetNs
                    );

                    x.WriteAttributeString(
                        "xml",
                        "space",
                        "http://www.w3.org/XML/1998/namespace",
                        "preserve"
                    );

                    x.WriteString(
                        Convert.ToString(
                            value,
                            Invariant
                        )
                    );

                    x.WriteEndElement();

                    x.WriteEndElement();
                }

                x.WriteEndElement();
            }

            x.WriteEndElement();
        }


        // ========================================================
        // Excel Column Name
        // ========================================================

        private static string ColumnName(
            int zeroBased
        )
        {
            string result = "";

            int n =
                zeroBased + 1;

            while (n > 0)
            {
                n--;

                result =
                    (char)('A' + n % 26) +
                    result;

                n /= 26;
            }

            return result;
        }
    }
}


// ================================================================
// Custom Inspector
// ================================================================

#if UNITY_EDITOR

[CustomEditor(typeof(PreExperimentalController))]
public class PreExperimentalControllerEditor :
    Editor
{
    private string packingError = "";

    private bool needsRefresh = true;


    public override void OnInspectorGUI()
    {
        // 通常のInspector
        bool changed =
            DrawDefaultInspector();

        serializedObject.Update();

        PreExperimentalController controller =
            (PreExperimentalController)target;

        SerializedProperty folder =
            serializedObject.FindProperty(
                "stimulusFolder"
            );

        EditorGUILayout.Space();

        EditorGUILayout.LabelField(
            "Stimulus JSON Packing",
            EditorStyles.boldLabel
        );

        if (
            folder == null ||
            folder.objectReferenceValue == null
        )
        {
            EditorGUILayout.HelpBox(
                "Assign a stimulus folder under Assets.",
                MessageType.Warning
            );

            needsRefresh = true;

            return;
        }

        if (changed)
        {
            needsRefresh = true;
        }

        if (
            GUILayout.Button(
                "Refresh Packed Stimulus JSONs"
            )
        )
        {
            needsRefresh = true;
        }

        // Inspectorを描画するたびにAssetDatabaseを
        // 検索するのではなく、変更時のみ実行する。

        if (
            needsRefresh &&
            !Application.isPlaying
        )
        {
            needsRefresh = false;

            try
            {
                bool packedChanged =
                    controller
                        .RefreshPackedStimulusJsonsEditor();

                packingError = "";

                if (packedChanged)
                {
                    EditorUtility.SetDirty(
                        controller
                    );

                    PrefabUtility
                        .RecordPrefabInstancePropertyModifications(
                            controller
                        );

                    if (
                        controller.gameObject.scene.IsValid()
                    )
                    {
                        EditorSceneManager.MarkSceneDirty(
                            controller.gameObject.scene
                        );
                    }
                }

                serializedObject.Update();
            }
            catch (Exception e)
            {
                packingError =
                    e.Message;
            }
        }

        if (
            !string.IsNullOrEmpty(packingError)
        )
        {
            EditorGUILayout.HelpBox(
                packingError,
                MessageType.Error
            );

            return;
        }

        string folderPath =
            AssetDatabase.GetAssetPath(
                folder.objectReferenceValue
            );

        EditorGUILayout.LabelField(
            "Source Folder",
            folderPath
        );

        EditorGUILayout.LabelField(
            "Packed JSON Count",
            controller.PackedJsonCount.ToString()
        );

        SerializedProperty repeatProperty =
            serializedObject.FindProperty(
                "repeatCount"
            );

        int repeat =
            repeatProperty != null
                ? Mathf.Max(
                    1,
                    repeatProperty.intValue
                )
                : 1;

        int totalTrials =
            controller.PackedJsonCount *
            2 *
            repeat;

        EditorGUILayout.LabelField(
            "Estimated Total Trials",
            totalTrials.ToString()
        );

        if (controller.PackedJsonCount > 0)
        {
            EditorGUILayout.HelpBox(
                $"{controller.PackedJsonCount} JSON files packed.\n" +
                "JSON references will be refreshed during Build.",
                MessageType.Info
            );
        }
    }
}


// ================================================================
// Build Scene Processor
// ================================================================
//
// Build時に指定FolderからJSONを再収集する。
//
// 収集したTextAsset参照をBuild対象Scene内の
// PreExperimentalControllerへ格納する。
//
// 元のJSONをResourcesへコピーする必要はない。
// ================================================================

public class PreExperimentBuildSceneCheck :
    IProcessSceneWithReport
{
    public int callbackOrder => 0;


    public void OnProcessScene(
        Scene scene,
        BuildReport report
    )
    {
        // 通常のPlayer Build以外は処理しない
        if (report == null)
            return;

        foreach (
            GameObject root
            in scene.GetRootGameObjects()
        )
        {
            PreExperimentalController[] controllers =
                root.GetComponentsInChildren
                    <PreExperimentalController>(
                        true
                    );

            foreach (
                PreExperimentalController controller
                in controllers
            )
            {
                try
                {
                    controller
                        .RefreshPackedStimulusJsonsEditor();

                    Debug.Log(
                        "[PreExperimentalController] Build Packing\n" +
                        $"Scene = {scene.name}\n" +
                        $"Packed JSONs = {controller.PackedJsonCount}",
                        controller
                    );
                }
                catch (Exception e)
                {
                    throw new BuildFailedException(
                        "PreExperimentalController: " +
                        controller.gameObject.name +
                        "\n" +
                        e.Message
                    );
                }
            }
        }
    }
}

#endif