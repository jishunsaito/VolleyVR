using System;
using System.Globalization;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class UIController : MonoBehaviour
{
    // =========================================================
    // Controller
    // =========================================================

    [Header("Controller")]

    [SerializeField]
    private ImageController imageController;

    [SerializeField]
    private RallyController rallyController;

    [Tooltip("Static / Dynamic HITを管理するDHITController")]
    [SerializeField]
    private DHITController dhitController;

    [Tooltip("予備実験用。設定した場合は通常のDHITControllerより優先します。")]
    [SerializeField]
    private Perception_DHITController perceptionDhitController;


    // =========================================================
    // Play Selection / Start
    // =========================================================

    [Header("Play Selection")]

    [Tooltip("提示を開始するPlay Phaseを選択するDropdown")]
    [SerializeField]
    private TMP_Dropdown startPlayDropdown;

    [Tooltip("提示を終了するPlay Phaseを選択するDropdown")]
    [SerializeField]
    private TMP_Dropdown endPlayDropdown;

    [Tooltip("選択したStart / End Phaseでシミュレーションを開始するButton")]
    [SerializeField]
    private Button startButton;


    // =========================================================
    // Experiment Fade
    // =========================================================

    [Header("Experiment Fade")]

    [Tooltip("実験用FadeのON / OFFを切り替えるToggle")]
    [SerializeField]
    private Toggle experimentFadeToggle;


    // =========================================================
    // Rally Save / Load
    // =========================================================

    [Header("Rally Save / Load")]

    [Tooltip("現在のRallyController設定をJSONへ保存するButton")]
    [SerializeField]
    private Button rallySaveButton;

    [Tooltip("Rally JSONを読み込み、RallyController設定を復元するButton")]
    [SerializeField]
    private Button rallyLoadButton;

    [Tooltip("ONならRally Load直後に、そのRallyを自動再生する")]
    [SerializeField]
    private bool playImmediatelyAfterRallyLoad =
        true;


    // =========================================================
    // Court Change
    // =========================================================

    [Header("Court Change")]

    [SerializeField]
    private Button courtChangeButton;


    // =========================================================
    // Ball Disparity
    // =========================================================

    [Header("Ball Disparity")]

    [SerializeField]
    private BallDisparityCalculator disparityCalculator;


    // =========================================================
    // Output
    // =========================================================

    [Header("Output")]

    [SerializeField]
    private TMP_Text outputText;

    [Tooltip("実験者用Output Textの定期更新間隔 [秒]。刺激・DHITの更新頻度には影響しません。")]
    [SerializeField, Min(0.02f)]
    private float outputRefreshInterval = 0.1f;
    private float nextOutputRefreshTime;

    // Instantaneous FPS (no averaging)
    private float currentFps = 0f;
    private float currentFrameTimeMs = 0f;
    private string cachedOutputBody = string.Empty;


    // =========================================================
    // Shift
    // =========================================================

    [Header("Shift UI")]

    [Tooltip("両眼合計の Static / Base Shift [px]。内部では左右に半分ずつ適用する。")]
    [SerializeField]
    private Slider shiftSlider;

    [Tooltip("両眼合計の Static / Base Shift [px]。小数値も入力可能。")]
    [SerializeField]
    private TMP_InputField shiftInputField;

    [Tooltip("ON = Dynamic HIT、OFF = Static HIT")]
    [SerializeField]
    private Toggle dynamicShiftToggle;

    // The perception controller takes precedence when assigned.
    private bool HasDhitController =>
        perceptionDhitController != null || dhitController != null;

    private bool IsDhitDynamic =>
        perceptionDhitController != null
            ? perceptionDhitController.IsDynamic
            : dhitController != null && dhitController.IsDynamic;

    private bool CanToggleDhit =>
        perceptionDhitController != null
            ? perceptionDhitController.isActiveAndEnabled
            : dhitController != null && dhitController.isActiveAndEnabled;


    // =========================================================
    // Focal Length
    // =========================================================

    [Header("Focal Length UI")]

    [SerializeField]
    private Slider focalLengthSlider;

    [SerializeField]
    private TMP_InputField focalLengthInputField;


    // =========================================================
    // Baseline
    // =========================================================

    [Header("Baseline UI")]

    [SerializeField]
    private Slider baselineSlider;

    [SerializeField]
    private TMP_InputField baselineInputField;


    // =========================================================
    // Position X
    // =========================================================

    [Header("Position X UI")]

    [SerializeField]
    private Slider positionXSlider;

    [SerializeField]
    private TMP_InputField positionXInputField;


    // =========================================================
    // Position Y
    // =========================================================

    [Header("Position Y UI")]

    [SerializeField]
    private Slider positionYSlider;

    [SerializeField]
    private TMP_InputField positionYInputField;


    // =========================================================
    // Position Z
    // =========================================================

    [Header("Position Z UI")]

    [SerializeField]
    private Slider positionZSlider;

    [SerializeField]
    private TMP_InputField positionZInputField;


    // =========================================================
    // Pitch
    // =========================================================

    [Header("Pitch UI")]

    [SerializeField]
    private Slider pitchSlider;

    [SerializeField]
    private TMP_InputField pitchInputField;


    // =========================================================
    // Radius r
    // =========================================================

    [Header("Polar Radius r UI")]

    [SerializeField]
    private Slider radiusSlider;

    [SerializeField]
    private TMP_InputField radiusInputField;


    // =========================================================
    // Theta
    // =========================================================

    [Header("Polar Theta UI")]

    [SerializeField]
    private Slider thetaSlider;

    [SerializeField]
    private TMP_InputField thetaInputField;


    // =========================================================
    // Slider Range
    // =========================================================

    // Total binocular shift range (previous range was ±500 px per eye).
    private int shiftMin = -1000;
    private int shiftMax = 1000;

    private float focalLengthMin = 1.0f;
    private float focalLengthMax = 300.0f;

    private float baselineMin = 0.0f;
    private float baselineMax = 5000.0f;

    private float positionXMin = -50.0f;
    private float positionXMax = 50.0f;

    private float positionYMin = 0.0f;
    private float positionYMax = 100.0f;

    private float positionZMin = -300.0f;
    private float positionZMax = 0.0f;

    private float pitchMin = -60.0f;
    private float pitchMax = 60.0f;


    /*
     * 現在のプロジェクトでは
     * 1 Unity Unit = 1 m想定。
     */
    private float radiusMin = 0.1f;
    private float radiusMax = 100.0f;


    /*
     * NetCenterから見た仰角。
     */
    private float thetaMin = -89.0f;
    private float thetaMax = 89.0f;


    // =========================================================
    // Internal
    // =========================================================

    private bool isSynchronizing;


    // =========================================================
    // Unity
    // =========================================================

    private void Start()
    {
        if (imageController == null)
        {
            Debug.LogError(
                "UIControllerにImageControllerが設定されていません。",
                this
            );


            enabled =
                false;


            return;
        }


        BindDynamicShiftToggle();

        BindShift();

        BindFocalLength();

        BindBaseline();

        BindPositionX();

        BindPositionY();

        BindPositionZ();

        BindPitch();

        BindRadius();

        BindTheta();

        BindCourtChange();

        BindPlaySelection();

        BindStartButton();

        BindExperimentFadeToggle();

        BindRallySaveLoadButtons();


        UpdateOutputText();
    }


    private void Update()
    {
        float dt = Time.unscaledDeltaTime;
        currentFps = dt > 0f ? 1f / dt : 0f;
        currentFrameTimeMs = dt * 1000f;

        if (imageController == null) return;

        float now = Time.unscaledTime;
        if (now >= nextOutputRefreshTime)
        {
            nextOutputRefreshTime = now + Mathf.Max(0.02f, outputRefreshInterval);

            // External mode changes (Inspector, JSON load, experiment) are
            // reflected even when Output Text is not assigned or visible.
            RefreshDynamicShiftToggleFromController();
            UpdateOutputText();
        }
        else if (outputText != null && outputText.isActiveAndEnabled)
        {
            // FPS only: reuse the cached camera/disparity information.
            RefreshPerformanceText();
        }
    }

    private void RefreshPerformanceText()
    {
        if (outputText == null) return;

        string text =
            "<b>Performance</b>\n" +
            $"FPS : {currentFps:F1}\n" +
            $"Frame Time : {currentFrameTimeMs:F2} ms\n\n" +
            cachedOutputBody;

        if (outputText.text != text) outputText.text = text;
    }


    private void OnDestroy()
    {
        if (courtChangeButton != null)
        {
            courtChangeButton.onClick.RemoveListener(
                OnCourtChangeButtonClicked
            );
        }

        if (startPlayDropdown != null)
        {
            startPlayDropdown.onValueChanged.RemoveListener(
                OnStartPlayChanged
            );
        }

        if (endPlayDropdown != null)
        {
            endPlayDropdown.onValueChanged.RemoveListener(
                OnEndPlayChanged
            );
        }

        if (startButton != null)
        {
            startButton.onClick.RemoveListener(
                OnStartButtonClicked
            );
        }

        if (experimentFadeToggle != null)
        {
            experimentFadeToggle.onValueChanged.RemoveListener(
                OnExperimentFadeToggleChanged
            );
        }

        if (dynamicShiftToggle != null)
        {
            dynamicShiftToggle.onValueChanged.RemoveListener(
                OnDynamicShiftToggleChanged
            );
        }

        if (rallySaveButton != null)
        {
            rallySaveButton.onClick.RemoveListener(
                OnRallySaveButtonClicked
            );
        }

        if (rallyLoadButton != null)
        {
            rallyLoadButton.onClick.RemoveListener(
                OnRallyLoadButtonClicked
            );
        }
    }


    // =========================================================
    // Play Selection / Start
    // =========================================================

    private void BindPlaySelection()
    {
        if (rallyController == null)
        {
            Debug.LogWarning(
                "UIControllerにRallyControllerが設定されていません。",
                this
            );

            return;
        }

        List<string> playOptions =
            new List<string>
            {
                "Serve",
                "Receive",
                "Toss",
                "Spike",
                "Block"
            };

        if (startPlayDropdown != null)
        {
            startPlayDropdown.ClearOptions();
            startPlayDropdown.AddOptions(
                playOptions
            );

            startPlayDropdown.SetValueWithoutNotify(
                Mathf.Clamp(
                    (int)rallyController.StartPhase,
                    0,
                    playOptions.Count - 1
                )
            );

            startPlayDropdown.RefreshShownValue();

            startPlayDropdown.onValueChanged.AddListener(
                OnStartPlayChanged
            );
        }
        else
        {
            Debug.LogWarning(
                "UIControllerにStartPlay Dropdownが設定されていません。",
                this
            );
        }

        if (endPlayDropdown != null)
        {
            endPlayDropdown.ClearOptions();
            endPlayDropdown.AddOptions(
                playOptions
            );

            endPlayDropdown.SetValueWithoutNotify(
                Mathf.Clamp(
                    (int)rallyController.EndPhase,
                    0,
                    playOptions.Count - 1
                )
            );

            endPlayDropdown.RefreshShownValue();

            endPlayDropdown.onValueChanged.AddListener(
                OnEndPlayChanged
            );
        }
        else
        {
            Debug.LogWarning(
                "UIControllerにEndPlay Dropdownが設定されていません。",
                this
            );
        }

        RefreshPlaySelectionFromController();
    }

    private void BindStartButton()
    {
        if (startButton == null)
        {
            Debug.LogWarning(
                "UIControllerにStart Buttonが設定されていません。",
                this
            );

            return;
        }

        if (rallyController == null)
        {
            Debug.LogWarning(
                "UIControllerにRallyControllerが設定されていません。",
                this
            );

            return;
        }

        startButton.onClick.AddListener(
            OnStartButtonClicked
        );
    }

    private void OnStartPlayChanged(
        int index
    )
    {
        if (rallyController == null)
        {
            return;
        }

        rallyController.SetStartPhase(
            index
        );

        /*
         * Start > Endになった場合、
         * RallyController側でEndがStartへ補正されるため、
         * Dropdown表示も実際の値へ合わせる。
         */
        RefreshPlaySelectionFromController();
    }

    private void OnEndPlayChanged(
        int index
    )
    {
        if (rallyController == null)
        {
            return;
        }

        rallyController.SetEndPhase(
            index
        );

        /*
         * 不正なStart / Endの組み合わせが補正された場合に
         * Dropdown表示を同期する。
         */
        RefreshPlaySelectionFromController();
    }

    private void RefreshPlaySelectionFromController()
    {
        if (rallyController == null)
        {
            return;
        }

        if (startPlayDropdown != null)
        {
            startPlayDropdown.SetValueWithoutNotify(
                (int)rallyController.StartPhase
            );

            startPlayDropdown.RefreshShownValue();
        }

        if (endPlayDropdown != null)
        {
            endPlayDropdown.SetValueWithoutNotify(
                (int)rallyController.EndPhase
            );

            endPlayDropdown.RefreshShownValue();
        }
    }

    private void OnStartButtonClicked()
    {
        if (rallyController == null)
        {
            return;
        }

        /*
         * Vキーと同じ処理を直接呼ぶ。
         * Input.GetKeyDownを擬似的に発生させる必要はない。
         */
        rallyController.StartSelectedSimulation();
    }


    // =========================================================
    // Experiment Fade
    // =========================================================

    private void BindExperimentFadeToggle()
    {
        if (experimentFadeToggle == null)
        {
            Debug.LogWarning(
                "UIControllerにExperiment Fade Toggleが設定されていません。",
                this
            );

            return;
        }

        if (rallyController == null)
        {
            Debug.LogWarning(
                "UIControllerにRallyControllerが設定されていません。",
                this
            );

            return;
        }

        /*
         * RallyControllerを正としてToggle表示を合わせる。
         * Rally JSON Load後も同じ方法で同期する。
         */
        experimentFadeToggle.SetIsOnWithoutNotify(
            rallyController.ExperimentFadeEnabled
        );

        experimentFadeToggle.onValueChanged.AddListener(
            OnExperimentFadeToggleChanged
        );
    }


    private void OnExperimentFadeToggleChanged(
        bool enabled
    )
    {
        if (rallyController == null)
        {
            return;
        }

        rallyController.SetExperimentFadeEnabled(
            enabled
        );
    }


    // =========================================================
    // Rally Save / Load
    // =========================================================

    private void BindRallySaveLoadButtons()
    {
        if (rallyController == null)
        {
            Debug.LogWarning(
                "UIControllerにRallyControllerが設定されていません。",
                this
            );

            return;
        }

        if (rallySaveButton != null)
        {
            rallySaveButton.onClick.AddListener(
                OnRallySaveButtonClicked
            );
        }
        else
        {
            Debug.LogWarning(
                "UIControllerにRally Save Buttonが設定されていません。",
                this
            );
        }

        if (rallyLoadButton != null)
        {
            rallyLoadButton.onClick.AddListener(
                OnRallyLoadButtonClicked
            );
        }
        else
        {
            Debug.LogWarning(
                "UIControllerにRally Load Buttonが設定されていません。",
                this
            );
        }
    }


    private void OnRallySaveButtonClicked()
    {
        if (rallyController == null)
        {
            return;
        }

        rallyController.SaveRallyJson();
    }


    private void OnRallyLoadButtonClicked()
    {
        if (rallyController == null)
        {
            return;
        }

        bool loaded =
            playImmediatelyAfterRallyLoad
                ? rallyController.LoadRallyJsonAndPlay()
                : rallyController.LoadRallyJson();

        if (!loaded)
        {
            return;
        }

        /*
         * Rally JSONにはStart / End / Fadeだけでなく、
         * DHITのStatic Base Shift / Dynamic ON-OFFも含まれる。
         * Load後はUI全体をControllerの値へ同期する。
         */
        RefreshFromController();
    }


    private void RefreshRallyControlsFromController()
    {
        if (rallyController == null)
        {
            return;
        }

        RefreshPlaySelectionFromController();

        if (experimentFadeToggle != null)
        {
            experimentFadeToggle.SetIsOnWithoutNotify(
                rallyController.ExperimentFadeEnabled
            );
        }
    }


    // =========================================================
    // Dynamic Shift Toggle
    // =========================================================

    private void BindDynamicShiftToggle()
    {
        if (dynamicShiftToggle == null)
            return; // Optional UI control.

        if (perceptionDhitController != null && dhitController != null)
        {
            Debug.LogWarning(
                "Both DHIT controllers are assigned. UI uses Perception_DHITController. " +
                "Use only one active controller for the same ImageController.", this);
        }

        if (!HasDhitController)
            Debug.LogWarning("UIController: assign a DHIT controller.", this);

        dynamicShiftToggle.onValueChanged.AddListener(OnDynamicShiftToggleChanged);
        RefreshDynamicShiftToggleFromController();
    }


    private void OnDynamicShiftToggleChanged(bool enabled)
    {
        SetDhitMode(enabled);
    }


    private void SetDhitMode(bool enabled)
    {
        if (!CanToggleDhit)
        {
            RefreshDynamicShiftToggleFromController();
            return;
        }

        // Do not disable the component: OFF restores the existing static
        // base shift through the controller's own mode transition.
        if (IsDhitDynamic != enabled)
        {
            if (perceptionDhitController != null)
                perceptionDhitController.SetDynamicEnabled(enabled);
            else
                dhitController.SetDynamicEnabled(enabled);
        }

        RefreshDynamicShiftToggleFromController();
        RefreshShiftControlsFromController();
        UpdateOutputText();
    }


    private void RefreshDynamicShiftToggleFromController()
    {
        if (dynamicShiftToggle == null)
            return;

        bool available = CanToggleDhit;
        bool isDynamic = IsDhitDynamic;

        if (dynamicShiftToggle.interactable != available)
            dynamicShiftToggle.interactable = available;

        if (dynamicShiftToggle.isOn != isDynamic)
            dynamicShiftToggle.SetIsOnWithoutNotify(isDynamic);
    }


    // =========================================================
    // Shift
    // =========================================================

    private void BindShift()
    {
        BindParameter(
            shiftSlider,
            shiftInputField,

            GetTotalBaseShiftPixels,

            SetTotalBaseShiftPixels,

            shiftMin,
            shiftMax,

            "F3",

            false
        );
    }


    private float GetTotalBaseShiftPixels()
    {
        if (perceptionDhitController != null)
            return 2f * perceptionDhitController.BaseShiftPixels;

        if (dhitController != null)
        {
            return 2f * dhitController.BaseShiftPixels;
        }

        return imageController != null
            ? 2f * imageController.shiftPixels
            : 0.0f;
    }


    private void SetTotalBaseShiftPixels(
        float value
    )
    {
        // Convert the UI total to the existing signed per-eye shift.
        // All disparity and DHIT computations retain their original units.
        float perEyeShift = value * 0.5f;
        if (perceptionDhitController != null)
        {
            perceptionDhitController.SetBaseShiftPixels(perEyeShift);
            return;
        }

        if (dhitController != null)
        {
            dhitController.SetBaseShiftPixels(
                perEyeShift
            );

            return;
        }

        /*
         * DHITController未設定時だけImageControllerへ直接書く。
         * 通常はDHITControllerをShiftの唯一の所有者として使う。
         */
        if (imageController != null)
        {
            imageController.SetShiftPixels(perEyeShift);
        }
    }


    private void RefreshShiftControlsFromController()
    {
        RefreshParameter(
            shiftSlider,
            shiftInputField,
            GetTotalBaseShiftPixels(),
            "F3",
            false
        );
    }


    // =========================================================
    // Focal Length
    // =========================================================

    private void BindFocalLength()
    {
        BindParameter(
            focalLengthSlider,
            focalLengthInputField,

            () =>
                imageController.focalLength,

            value =>
                imageController.focalLength =
                    value,

            focalLengthMin,
            focalLengthMax,

            "F1"
        );
    }


    // =========================================================
    // Baseline
    // =========================================================

    private void BindBaseline()
    {
        BindParameter(
            baselineSlider,
            baselineInputField,

            () =>
                imageController.baseline,

            value =>
                imageController.baseline =
                    value,

            baselineMin,
            baselineMax,

            "F1"
        );
    }


    // =========================================================
    // Position X
    // =========================================================

    private void BindPositionX()
    {
        BindParameter(
            positionXSlider,
            positionXInputField,

            () =>
                imageController
                    .stereoCameraPosition.x,

            value =>
            {
                Vector3 position =
                    imageController
                        .stereoCameraPosition;


                position.x =
                    value;


                imageController
                    .SetStereoCameraPosition(
                        position
                    );


                /*
                 * XYZ変更によりr / Thetaも変わるので
                 * 極座標UIへ即時反映。
                 */
                RefreshPolarControlsFromController();
            },

            positionXMin,
            positionXMax,

            "F3"
        );
    }


    // =========================================================
    // Position Y
    // =========================================================

    private void BindPositionY()
    {
        BindParameter(
            positionYSlider,
            positionYInputField,

            () =>
                imageController
                    .stereoCameraPosition.y,

            value =>
            {
                Vector3 position =
                    imageController
                        .stereoCameraPosition;


                position.y =
                    value;


                imageController
                    .SetStereoCameraPosition(
                        position
                    );


                RefreshPolarControlsFromController();
            },

            positionYMin,
            positionYMax,

            "F3"
        );
    }


    // =========================================================
    // Position Z
    // =========================================================

    private void BindPositionZ()
    {
        BindParameter(
            positionZSlider,
            positionZInputField,

            () =>
                imageController
                    .stereoCameraPosition.z,

            value =>
            {
                Vector3 position =
                    imageController
                        .stereoCameraPosition;


                position.z =
                    value;


                imageController
                    .SetStereoCameraPosition(
                        position
                    );


                RefreshPolarControlsFromController();
            },

            positionZMin,
            positionZMax,

            "F3"
        );
    }


    // =========================================================
    // Pitch
    // =========================================================

    private void BindPitch()
    {
        BindParameter(
            pitchSlider,
            pitchInputField,

            () =>
                imageController
                    .stereoCameraRotationX,

            value =>
                imageController
                    .SetStereoCameraPitch(
                        value
                    ),

            pitchMin,
            pitchMax,

            "F1"
        );
    }


    // =========================================================
    // Radius r
    // =========================================================

    private void BindRadius()
    {
        BindParameter(
            radiusSlider,
            radiusInputField,

            () =>
                imageController
                    .orbitRadius,

            value =>
            {
                imageController
                    .SetOrbitRadius(
                        value
                    );


                /*
                 * r操作により
                 * XYZとPitchが変更される。
                 */
                RefreshCartesianCameraControlsFromController();
            },

            radiusMin,
            radiusMax,

            "F3"
        );
    }


    // =========================================================
    // Theta
    // =========================================================

    private void BindTheta()
    {
        BindParameter(
            thetaSlider,
            thetaInputField,

            () =>
                imageController
                    .orbitThetaDeg,

            value =>
            {
                imageController
                    .SetOrbitTheta(
                        value
                    );


                /*
                 * Theta操作により
                 * XYZとPitchが変更される。
                 */
                RefreshCartesianCameraControlsFromController();
            },

            thetaMin,
            thetaMax,

            "F1"
        );
    }


    // =========================================================
    // Court Change
    // =========================================================

    private void BindCourtChange()
    {
        if (courtChangeButton == null)
        {
            Debug.LogWarning(
                "UIControllerにCourtChange Buttonが設定されていません。",
                this
            );


            return;
        }


        if (rallyController == null)
        {
            Debug.LogWarning(
                "UIControllerにRallyControllerが設定されていません。",
                this
            );


            return;
        }


        courtChangeButton.onClick.AddListener(
            OnCourtChangeButtonClicked
        );
    }


    private void OnCourtChangeButtonClicked()
    {
        if (rallyController == null)
        {
            return;
        }


        rallyController.ToggleCourt();
    }


    // =========================================================
    // Parameter Binding
    // =========================================================

    private void BindParameter(
        Slider slider,
        TMP_InputField inputField,
        Func<float> getter,
        Action<float> setter,
        float defaultMin,
        float defaultMax,
        string format,
        bool wholeNumbers = false
    )
    {
        if (slider == null ||
            inputField == null)
        {
            Debug.LogWarning(
                "UIControllerに未設定のSliderまたはInputFieldがあります。",
                this
            );


            return;
        }


        slider.wholeNumbers =
            wholeNumbers;


        inputField.contentType =
            wholeNumbers

                ? TMP_InputField
                    .ContentType
                    .IntegerNumber

                : TMP_InputField
                    .ContentType
                    .DecimalNumber;


        float initialValue =
            getter();


        if (wholeNumbers)
        {
            initialValue =
                Mathf.Round(
                    initialValue
                );
        }


        SetInitialSliderRange(
            slider,
            defaultMin,
            defaultMax,
            initialValue,
            wholeNumbers
        );


        SynchronizeControls(
            slider,
            inputField,
            initialValue,
            format
        );


        // =====================================================
        // Slider
        // =====================================================

        slider.onValueChanged.AddListener(
            value =>
            {
                if (isSynchronizing)
                {
                    return;
                }


                float newValue =
                    value;


                if (wholeNumbers)
                {
                    newValue =
                        Mathf.Round(
                            newValue
                        );
                }


                setter(
                    newValue
                );


                SynchronizeControls(
                    slider,
                    inputField,
                    newValue,
                    format
                );


                UpdateOutputText();
            }
        );


        // =====================================================
        // InputField
        // =====================================================

        inputField.onEndEdit.AddListener(
            text =>
            {
                if (isSynchronizing)
                {
                    return;
                }


                if (!TryParseFloat(
                    text,
                    out float inputValue
                ))
                {
                    float currentValue =
                        getter();


                    if (wholeNumbers)
                    {
                        currentValue =
                            Mathf.Round(
                                currentValue
                            );
                    }


                    SynchronizeControls(
                        slider,
                        inputField,
                        currentValue,
                        format
                    );


                    return;
                }


                if (wholeNumbers)
                {
                    inputValue =
                        Mathf.Round(
                            inputValue
                        );
                }


                ExpandSliderRange(
                    slider,
                    inputValue,
                    wholeNumbers
                );


                setter(
                    inputValue
                );


                SynchronizeControls(
                    slider,
                    inputField,
                    inputValue,
                    format
                );


                UpdateOutputText();
            }
        );
    }


    // =========================================================
    // ParameterManager
    // =========================================================

    public void RefreshFromController()
    {
        if (imageController == null)
        {
            return;
        }


        /*
         * Reset / LoadなどでXYZが変化している可能性があるので、
         * XYZから極座標も再計算。
         */
        imageController
            .SynchronizePolarFromCartesian();


        RefreshShiftControlsFromController();


        RefreshParameter(
            focalLengthSlider,
            focalLengthInputField,
            imageController.focalLength,
            "F1"
        );


        RefreshParameter(
            baselineSlider,
            baselineInputField,
            imageController.baseline,
            "F1"
        );


        RefreshParameter(
            positionXSlider,
            positionXInputField,
            imageController
                .stereoCameraPosition.x,
            "F3"
        );


        RefreshParameter(
            positionYSlider,
            positionYInputField,
            imageController
                .stereoCameraPosition.y,
            "F3"
        );


        RefreshParameter(
            positionZSlider,
            positionZInputField,
            imageController
                .stereoCameraPosition.z,
            "F3"
        );


        RefreshParameter(
            pitchSlider,
            pitchInputField,
            imageController
                .stereoCameraRotationX,
            "F1"
        );


        RefreshParameter(
            radiusSlider,
            radiusInputField,
            imageController
                .orbitRadius,
            "F3"
        );


        RefreshParameter(
            thetaSlider,
            thetaInputField,
            imageController
                .orbitThetaDeg,
            "F1"
        );


        RefreshRallyControlsFromController();
        RefreshDynamicShiftToggleFromController();


        UpdateOutputText();
    }


    // =========================================================
    // Dependent Camera UI synchronization
    // =========================================================

    private void RefreshPolarControlsFromController()
    {
        if (imageController == null)
        {
            return;
        }


        RefreshParameter(
            radiusSlider,
            radiusInputField,
            imageController
                .orbitRadius,
            "F3"
        );


        RefreshParameter(
            thetaSlider,
            thetaInputField,
            imageController
                .orbitThetaDeg,
            "F1"
        );
    }


    private void RefreshCartesianCameraControlsFromController()
    {
        if (imageController == null)
        {
            return;
        }


        Vector3 position =
            imageController
                .stereoCameraPosition;


        RefreshParameter(
            positionXSlider,
            positionXInputField,
            position.x,
            "F3"
        );


        RefreshParameter(
            positionYSlider,
            positionYInputField,
            position.y,
            "F3"
        );


        RefreshParameter(
            positionZSlider,
            positionZInputField,
            position.z,
            "F3"
        );


        RefreshParameter(
            pitchSlider,
            pitchInputField,
            imageController
                .stereoCameraRotationX,
            "F1"
        );
    }


    // =========================================================
    // Refresh Parameter
    // =========================================================

    private void RefreshParameter(
        Slider slider,
        TMP_InputField inputField,
        float value,
        string format,
        bool wholeNumbers = false
    )
    {
        if (slider == null ||
            inputField == null)
        {
            return;
        }


        if (wholeNumbers)
        {
            value =
                Mathf.Round(
                    value
                );
        }


        ExpandSliderRange(
            slider,
            value,
            wholeNumbers
        );


        SynchronizeControls(
            slider,
            inputField,
            value,
            format
        );
    }


    // =========================================================
    // Initial Slider Range
    // =========================================================

    private static void SetInitialSliderRange(
        Slider slider,
        float defaultMin,
        float defaultMax,
        float initialValue,
        bool wholeNumbers
    )
    {
        float minValue =
            Mathf.Min(
                defaultMin,
                defaultMax
            );


        float maxValue =
            Mathf.Max(
                defaultMin,
                defaultMax
            );


        if (initialValue < minValue)
        {
            minValue =
                initialValue;
        }


        if (initialValue > maxValue)
        {
            maxValue =
                initialValue;
        }


        if (wholeNumbers)
        {
            minValue =
                Mathf.Floor(
                    minValue
                );


            maxValue =
                Mathf.Ceil(
                    maxValue
                );
        }


        if (Mathf.Approximately(
            minValue,
            maxValue
        ))
        {
            minValue -=
                1.0f;


            maxValue +=
                1.0f;
        }


        slider.minValue =
            minValue;


        slider.maxValue =
            maxValue;
    }


    // =========================================================
    // Expand Slider Range
    // =========================================================

    private static void ExpandSliderRange(
        Slider slider,
        float value,
        bool wholeNumbers
    )
    {
        float minValue =
            slider.minValue;


        float maxValue =
            slider.maxValue;


        float currentRange =
            Mathf.Max(
                maxValue -
                minValue,

                1.0f
            );


        float padding =
            Mathf.Max(
                currentRange *
                0.1f,

                1.0f
            );


        if (value < minValue)
        {
            minValue =
                value -
                padding;
        }


        if (value > maxValue)
        {
            maxValue =
                value +
                padding;
        }


        if (wholeNumbers)
        {
            minValue =
                Mathf.Floor(
                    minValue
                );


            maxValue =
                Mathf.Ceil(
                    maxValue
                );
        }


        slider.minValue =
            minValue;


        slider.maxValue =
            maxValue;
    }


    // =========================================================
    // Slider / InputField Sync
    // =========================================================

    private void SynchronizeControls(
        Slider slider,
        TMP_InputField inputField,
        float value,
        string format
    )
    {
        isSynchronizing =
            true;


        try
        {
            slider.SetValueWithoutNotify(
                value
            );


            inputField.SetTextWithoutNotify(
                value.ToString(
                    format,
                    CultureInfo.InvariantCulture
                )
            );
        }
        finally
        {
            isSynchronizing =
                false;
        }
    }


    // =========================================================
    // String -> Float
    // =========================================================

    private static bool TryParseFloat(
        string text,
        out float value
    )
    {
        if (string.IsNullOrWhiteSpace(
            text
        ))
        {
            value =
                0.0f;


            return false;
        }


        if (float.TryParse(
            text,
            NumberStyles.Float,
            CultureInfo.CurrentCulture,
            out value
        ))
        {
            return true;
        }


        string normalizedText =
            text
                .Trim()
                .Replace(
                    ',',
                    '.'
                );


        return float.TryParse(
            normalizedText,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out value
        );
    }


    // =========================================================
    // Output
    // =========================================================

    private void UpdateOutputText()
    {
        if (outputText == null || !outputText.isActiveAndEnabled ||
            imageController == null)
        {
            return;
        }


        Vector3 cameraPosition =
            imageController
                .stereoCameraPosition;


        float baseShiftPixels =
            GetTotalBaseShiftPixels();

        float dynamicShiftPixels =
            perceptionDhitController != null
                ? 2f * perceptionDhitController.CurrentDynamicShiftPixels
                : dhitController != null
                    ? 2f * dhitController.CurrentDynamicShiftPixels
                    : 0.0f;

        string shiftMode =
            HasDhitController
                ? (IsDhitDynamic ? "Dynamic" : "Static")
                : "Direct";


        string text =

            "<b>Image Parameters</b>\n" +

            $"Shift Mode : {shiftMode}\n" +

            $"Base Shift (Total) : " +
            $"{baseShiftPixels:F3} px\n" +

            $"Dynamic Shift (Total) : " +
            $"{dynamicShiftPixels:F3} px\n" +

            $"Final Shift (Total) : " +
            $"{(2f * imageController.shiftPixels):F3} px\n" +
            $"Per-Eye Shift (L / R) : {imageController.shiftPixels:F3} / {(-imageController.shiftPixels):F3} px\n\n" +


            "<b>Stereo Camera Parameters</b>\n" +

            $"Baseline : " +
            $"{imageController.baseline:F1} mm\n" +

            $"Focal Length : " +
            $"{imageController.focalLength:F1} mm\n\n" +


            "<b>Stereo Camera Transform</b>\n" +

            $"Position X : " +
            $"{cameraPosition.x:F3}\n" +

            $"Position Y : " +
            $"{cameraPosition.y:F3}\n" +

            $"Position Z : " +
            $"{cameraPosition.z:F3}\n" +

            $"Pitch : " +
            $"{imageController.stereoCameraRotationX:F1}" +
            "°\n" +

            $"Orbit Radius r : " +
            $"{imageController.orbitRadius:F3} m\n" +

            $"Orbit Theta : " +
            $"{imageController.orbitThetaDeg:F1}" +
            "°\n\n";


        // =====================================================
        // Disparity Information
        // =====================================================

        text +=
            "<b>Disparity Information</b>\n\n";


        if (disparityCalculator == null)
        {
            text +=
                "Calculator : Not Assigned";


            cachedOutputBody = text;


            RefreshPerformanceText();


            return;
        }


        // =====================================================
        // Ball
        // =====================================================

        text +=
            "<b>Ball</b>\n";


        if (!disparityCalculator.HasBall)
        {
            text +=
                "Ball : Not Active\n\n";
        }
        else
        {
            Vector3 ballPosition =
                disparityCalculator
                    .BallWorldPosition;


            text +=
                $"X : {ballPosition.x:F3}\n" +

                $"Y : {ballPosition.y:F3}\n" +

                $"Z : {ballPosition.z:F3}\n\n" +


                $"Depth Z : " +
                $"{disparityCalculator.DepthMeters:F3} m\n" +

                $"Image Disparity : " +
                $"{disparityCalculator.DisparityPixels:F2} px\n" +

                $"Disparity Angle : " +
                $"{disparityCalculator.DisparityAngleDeg:F3}°\n" +

                $"After Shift : " +
                $"{disparityCalculator.ShiftedDisparityPixels:F2} px\n" +

                $"After Shift Angle : " +
                $"{disparityCalculator.ShiftedDisparityAngleDeg:F3}°\n\n";
        }


        // =====================================================
        // Near Pole
        // =====================================================

        text +=
            "<b>Near Pole (Front)</b>\n";


        if (!disparityCalculator.HasNearPole)
        {
            text +=
                $"{disparityCalculator.NearPoleStatusMessage}\n\n";
        }
        else
        {
            text +=

                $"Depth Z : " +
                $"{disparityCalculator.NearPoleDepthMeters:F3} m\n" +

                $"Image Disparity : " +
                $"{disparityCalculator.NearPoleDisparityPixels:F2} px\n" +

                $"Disparity Angle : " +
                $"{disparityCalculator.NearPoleDisparityAngleDeg:F3}°\n" +

                $"After Shift : " +
                $"{disparityCalculator.NearPoleShiftedDisparityPixels:F2} px\n" +

                $"After Shift Angle : " +
                $"{disparityCalculator.NearPoleShiftedDisparityAngleDeg:F3}°\n\n";
        }


        // =====================================================
        // Far Pole
        // =====================================================

        text +=
            "<b>Far Pole (Back)</b>\n";


        if (!disparityCalculator.HasFarPole)
        {
            text +=
                $"{disparityCalculator.FarPoleStatusMessage}\n\n";
        }
        else
        {
            text +=

                $"Depth Z : " +
                $"{disparityCalculator.FarPoleDepthMeters:F3} m\n" +

                $"Image Disparity : " +
                $"{disparityCalculator.FarPoleDisparityPixels:F2} px\n" +

                $"Disparity Angle : " +
                $"{disparityCalculator.FarPoleDisparityAngleDeg:F3}°\n" +

                $"After Shift : " +
                $"{disparityCalculator.FarPoleShiftedDisparityPixels:F2} px\n" +

                $"After Shift Angle : " +
                $"{disparityCalculator.FarPoleShiftedDisparityAngleDeg:F3}°\n\n";
        }


        // =====================================================
        // Net Center
        // =====================================================

        text +=
            "<b>Net Center</b>\n";


        if (!disparityCalculator.HasNetCenter)
        {
            text +=
                disparityCalculator
                    .NetCenterStatusMessage;
        }
        else
        {
            text +=

                $"Depth Z : " +
                $"{disparityCalculator.NetCenterDepthMeters:F3} m\n" +

                $"Image Disparity : " +
                $"{disparityCalculator.NetCenterDisparityPixels:F2} px\n" +

                $"Disparity Angle : " +
                $"{disparityCalculator.NetCenterDisparityAngleDeg:F3}°\n" +

                $"After Shift : " +
                $"{disparityCalculator.NetCenterShiftedDisparityPixels:F2} px\n" +

                $"After Shift Angle : " +
                $"{disparityCalculator.NetCenterShiftedDisparityAngleDeg:F3}°";
        }


        // =====================================================
        // Balanced ZDP (Near / Far angular symmetry)
        // =====================================================

        text += "\n\n<b>Balanced ZDP</b>\n";

        if (disparityCalculator.TryGetBalancedZdp(
            out BallDisparityCalculator.BalancedZdpResult zdp,
            out string zdpStatus))
        {
            text +=
                $"Required Shift (Total) : {(2.0 * zdp.requiredShiftPixels):F3} px\n" +
                $"Additional Shift (Total) : {(2.0 * zdp.additionalShiftPixels):+0.000;-0.000;0.000} px\n\n" +
                $"World Z : {zdp.worldPosition.z:F3} (Unity units)\n" +
                $"Camera Depth Z : {zdp.cameraDepthMeters:F3} m\n\n" +
                $"Near Pole Angle : {zdp.nearAngleDeg:+0.000;-0.000;0.000}°\n" +
                $"Far Pole Angle : {zdp.farAngleDeg:+0.000;-0.000;0.000}°";
        }
        else
        {
            text += zdpStatus;
        }

        cachedOutputBody = text;

        RefreshPerformanceText();
    }
}