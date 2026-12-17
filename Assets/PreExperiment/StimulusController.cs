using System;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using UnityEngine;
using UnityEngine.UI;

/// <summary>Angular and legacy coordinate stimuli; speed, fade and HIT remain independent.</summary>
public class StimulusController : MonoBehaviour
{
    [Serializable]
    public class StimulusData
    {
        public Vector3 startPosition;
        public Vector3 endPosition;
    }

    [Serializable]
    public class AngularStimulusData
    {
        public string direction;
        // Historical JSON key; now explicitly the endpoint angle relative to the reference.
        public double staticDisparityDeg;
    }

    [Serializable]
    private class PreviousAngularStimulusData
    {
        public string direction;
        public double relativeDisparityDeg;
    }

    public sealed class ResolvedStimulus
    {
        public Vector3 startPosition;
        public Vector3 endPosition;
        public string direction;
        // Relative endpoint angle under the Balanced static shift.
        public double? targetStaticDisparityDeg;
        public double? referenceRawPx;
        public double? endpointRawPx;
        public Vector3? referencePosition;
        public float? staticBaseShiftPx;
        public bool directionSpecificReference;
    }

    private static bool HasField(string json, string field) =>
        Regex.IsMatch(json, "\"" + field + "\"\\s*:");

    public static bool IsAngularJson(string json) =>
        HasField(json, "direction") || HasField(json, "staticDisparityDeg") || HasField(json, "relativeDisparityDeg");

    // Balanced ZDP depends ONLY on the camera, display and Near/Far poles.
    // This calculation never moves a reference sphere or applies a shift.
    public static float CalculateBalancedStaticShift(SphereController sphere)
    {
        if (sphere == null || sphere.DisparityCalculator == null)
            throw new InvalidOperationException("Assign SphereController and DisparityCalculator.");
        if (!sphere.DisparityCalculator.TryGetBalancedZdp(
            out BallDisparityCalculator.BalancedZdpResult balanced, out string reason))
            throw new InvalidOperationException("Balanced ZDP unavailable: " + reason);
        double perEye = balanced.requiredShiftPixels;
        if (double.IsNaN(perEye) || double.IsInfinity(perEye) || Math.Abs(perEye) > float.MaxValue)
            throw new InvalidOperationException("Invalid Balanced ZDP shift.");
        return (float)perEye;
    }

    public static float ApplyBalancedStaticCalibration(SphereController sphere,
        Perception_DHITController dhit, Vector3 referencePosition, float shift)
    {
        if (dhit == null) throw new InvalidOperationException("Assign Perception_DHITController.");
        float expected = CalculateBalancedStaticShift(sphere);
        if (float.IsNaN(shift) || float.IsInfinity(shift) || Math.Abs(expected - shift) > 0.0001f)
            throw new InvalidOperationException("Balanced ZDP geometry changed after trajectory calculation. Reload stimulus.");
        // Reference sphere position may vary by direction, but must NOT set ZDP.
        sphere.SetReferencePosition(referencePosition);
        // Pole markers must be independent of the reference sphere.
        if (Math.Abs(CalculateBalancedStaticShift(sphere) - shift) > 0.0001f)
            throw new InvalidOperationException("Moving the reference changed Balanced ZDP. Keep the Near/Far Pole markers fixed.");
        dhit.SetBaseShiftPixels(shift);
        dhit.RestoreBaseShiftForPreview();
        float applied = dhit.BaseShiftPixels;
        float current = sphere.DisparityCalculator.AngularCurrentShiftPixels;
        if (float.IsNaN(applied) || float.IsInfinity(applied) ||
            float.IsNaN(current) || float.IsInfinity(current) ||
            Math.Abs(applied - shift) > 0.0001f || Math.Abs(current - shift) > 0.0001f)
            throw new InvalidOperationException("Balanced ZDP shift was not applied. Check shared ImageController references and shift limits.");
        return applied;
    }

    // Shared by manual loading and the experiment. Do not use the final dynamic shift here.
    public static ResolvedStimulus ResolveJson(string json, SphereController sphere, double staticShiftPx)
    {
        if (sphere == null || sphere.StereoCamera == null)
            throw new InvalidOperationException("Assign SphereController and Stereo Camera.");
        var result = new ResolvedStimulus();
        bool hasStatic = HasField(json, "staticDisparityDeg");
        bool hasPrevious = HasField(json, "relativeDisparityDeg");
        if (HasField(json, "direction") || hasStatic || hasPrevious)
        {
            if (!HasField(json, "direction") || hasStatic == hasPrevious)
                throw new InvalidDataException("Angular JSON needs direction and exactly one angle field (staticDisparityDeg or previous relativeDisparityDeg).");
            if (HasField(json, "startPosition") || HasField(json, "endPosition"))
                throw new InvalidDataException("Do not mix angular and coordinate JSON formats.");
            string direction;
            double angle;
            if (hasStatic)
            {
                var angular = new AngularStimulusData { staticDisparityDeg = double.NaN };
                JsonUtility.FromJsonOverwrite(json, angular);
                direction = angular.direction;
                angle = angular.staticDisparityDeg;
            }
            else
            {
                // Accept the older explicit relative-angle key as well.
                var angular = new PreviousAngularStimulusData { relativeDisparityDeg = double.NaN };
                JsonUtility.FromJsonOverwrite(json, angular);
                direction = angular.direction;
                angle = angular.relativeDisparityDeg;
            }
            if (double.IsNaN(angle) || double.IsInfinity(angle))
                throw new InvalidDataException("Invalid Static disparity angle.");
            Vector3 referencePosition = sphere.GetReferencePositionForDirection(direction);
            // Manual and experimental loading both use the same balanced per-eye shift.
            float trialShift = CalculateBalancedStaticShift(sphere);
            if (double.IsNaN(staticShiftPx) || double.IsInfinity(staticShiftPx) ||
                Math.Abs(trialShift - staticShiftPx) > 0.0001)
                throw new InvalidOperationException("Balanced ZDP changed during stimulus resolution. Reload or restart experiment.");
            sphere.ResolveAngularTrajectory(direction, angle, trialShift, referencePosition,
                out result.startPosition, out result.endPosition);
            result.direction = direction;
            result.targetStaticDisparityDeg = angle;
            result.referencePosition = referencePosition;
            result.staticBaseShiftPx = trialShift;
            result.directionSpecificReference = sphere.UseDirectionSpecificReferenceZ;
        }
        else
        {
            if (sphere.UseDirectionSpecificReferenceZ)
                throw new InvalidDataException("Direction-specific reference requires angular JSON, not legacy coordinates.");
            if (!HasField(json, "startPosition") || !HasField(json, "endPosition"))
                throw new InvalidDataException("Legacy JSON needs startPosition and endPosition.");
            var nan = new Vector3(float.NaN, float.NaN, float.NaN);
            var legacy = new StimulusData { startPosition = nan, endPosition = nan };
            JsonUtility.FromJsonOverwrite(json, legacy);
            result.startPosition = legacy.startPosition;
            result.endPosition = legacy.endPosition;
        }
        if (!IsFinite(result.startPosition) || !IsFinite(result.endPosition) ||
            Vector3.Distance(result.startPosition, result.endPosition) <= 0.000001f ||
            sphere.CameraDepth(result.startPosition) <= 0f || sphere.CameraDepth(result.endPosition) <= 0f)
            throw new InvalidDataException("Invalid stimulus positions or endpoint behind camera.");
        if (sphere.DisparityCalculator != null && sphere.ReferenceSphere != null)
        {
            if (!result.referencePosition.HasValue) result.referencePosition = sphere.ReferenceSphere.position;
            result.referenceRawPx = sphere.DisparityCalculator.AngularRawDisparityPixels(result.referencePosition.Value);
            result.endpointRawPx = sphere.DisparityCalculator.AngularRawDisparityPixels(result.endPosition);
        }
        return result;
    }

    [Header("Angular Preview / Save")]
    [SerializeField] private string manualDirection = "Far_To_Near";
    [UnityEngine.Serialization.FormerlySerializedAs("manualRelativeDisparityDeg")]
    [Tooltip("Endpoint disparity relative to Reference Sphere [deg], calculated at Balanced Static ZDP.")]
    [SerializeField] private double manualStaticDisparityDeg = 0.025;
    [Tooltip("Save current markers as direction + Static reference-relative angle. Turn OFF to save legacy coordinates.")]
    [SerializeField] private bool saveAngularJson = true;

    private double GetStaticShift()
    {
        if (sphereController == null || sphereController.DisparityCalculator == null || dhitController == null)
            throw new InvalidOperationException("Assign SphereController, its Disparity Calculator and DHITController.");
        return dhitController.IsDynamic ? dhitController.BaseShiftPixels : sphereController.DisparityCalculator.AngularCurrentShiftPixels;
    }

    [ContextMenu("Apply Angular Stimulus")]
    public void ApplyAngularStimulus()
    {
        if (!CanOpenFileDialog()) return;
        try
        {
            Vector3 referencePosition = sphereController.GetReferencePositionForDirection(manualDirection);
            float staticShift = CalculateBalancedStaticShift(sphereController);
            sphereController.ResolveAngularTrajectory(manualDirection, manualStaticDisparityDeg, staticShift, referencePosition,
                out Vector3 start, out Vector3 end);
            ApplyBalancedStaticCalibration(sphereController, dhitController, referencePosition, staticShift);
            sphereController.ConfigureTrajectory(start, end, sphereController.MoveSpeed, sphereController.FadeDuration);
            stimulusId = manualDirection + "_" + manualStaticDisparityDeg.ToString("+0.########;-0.########;0", CultureInfo.InvariantCulture) + "deg";
            currentFilePath = "";
            RefreshPreview();
            status = $"Applied {manualStaticDisparityDeg:F6} deg; end Z = {end.z:F6}";
            Debug.Log(status, this);
        }
        catch (Exception e)
        {
            if (sphereController != null) sphereController.BlockManualPlayback();
            status = "Apply failed: " + e.Message;
            Debug.LogError(status, this);
        }
    }

    [Header("References")]
    [SerializeField] private SphereController sphereController;
    [SerializeField] private Perception_DHITController dhitController;
    [Header("JSON Buttons")]
    [SerializeField] private Button saveButton;
    [SerializeField] private Button loadButton;

    [Header("JSON")]
    [SerializeField] private bool playAfterLoad = false;
    private string stimulusId = "Stimulus";
    private string lastDirectory;
    [SerializeField] private string currentFilePath;
    [Header("Preview (calculated from current scene)")]
    [SerializeField] private StimulusData preview;
    [SerializeField] private string status;
    [Header("Last playback (readouts for future trial logging)")]
    [SerializeField] private string lastPlayedStimulusId;
    [SerializeField] private string lastPlaybackMode;
    [SerializeField] private float lastInitialShiftPx;
    [SerializeField] private float lastEndpointShiftPx;
    [SerializeField] private float lastActualMovementSec;
    [SerializeField] private float lastActualFadeSec;
    [SerializeField] private bool lastPlaybackCompleted;

    public StimulusData CurrentStimulus => preview;
    public string CurrentStimulusId => stimulusId;
    public string LastPlayedStimulusId => lastPlayedStimulusId;
    public bool LastPlaybackCompleted => lastPlaybackCompleted;
    public string LastPlaybackMode => lastPlaybackMode;
    public float LastInitialShiftPx => lastInitialShiftPx;
    public float LastEndpointShiftPx => lastEndpointShiftPx;
    public float LastActualMovementSec => lastActualMovementSec;
    public float LastActualFadeSec => lastActualFadeSec;
    public string SaveFolder => string.IsNullOrEmpty(lastDirectory) ? Application.persistentDataPath : lastDirectory;
    public string CurrentFilePath => currentFilePath;

    private void BindButtons()
    {
        if (saveButton != null && saveButton == loadButton)
        {
            Debug.LogError("[StimulusController] Assign separate Save and Load Buttons.", this);
            return;
        }
        if (saveButton != null)
        {
            saveButton.onClick.RemoveListener(SaveStimulus);
            saveButton.onClick.AddListener(SaveStimulus);
        }
        if (loadButton != null)
        {
            loadButton.onClick.RemoveListener(LoadStimulus);
            loadButton.onClick.AddListener(LoadStimulus);
        }
    }

    private void UnbindButtons()
    {
        if (saveButton != null) saveButton.onClick.RemoveListener(SaveStimulus);
        if (loadButton != null) loadButton.onClick.RemoveListener(LoadStimulus);
    }

    private void OnEnable()
    {
        BindButtons();
        if (sphereController == null) return;
        sphereController.PlaybackStarted += OnPlaybackStarted;
        sphereController.EndpointReached += OnEndpointReached;
        sphereController.PlaybackFinished += OnPlaybackFinished;
        sphereController.PlaybackCancelled += OnPlaybackCancelled;
        sphereController.ManualResetRequested += OnManualResetRequested;
    }

    private void OnDisable()
    {
        UnbindButtons();
        if (sphereController != null)
        {
            sphereController.PlaybackStarted -= OnPlaybackStarted;
            sphereController.EndpointReached -= OnEndpointReached;
            sphereController.PlaybackFinished -= OnPlaybackFinished;
            sphereController.PlaybackCancelled -= OnPlaybackCancelled;
            sphereController.ManualResetRequested -= OnManualResetRequested;
        }
        if (dhitController != null) dhitController.EndTrial();
    }

    private void Start()
    {
        if (dhitController != null) dhitController.EndTrial();
        RefreshPreview();
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static bool IsFinite(Vector3 value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
    }

    private bool IsValidStimulus(StimulusData data)
    {
        return data != null && sphereController != null && sphereController.StereoCamera != null &&
            IsFinite(data.startPosition) && IsFinite(data.endPosition) &&
            Vector3.Distance(data.startPosition, data.endPosition) > 0.000001f &&
            sphereController.CameraDepth(data.startPosition) > 0f &&
            sphereController.CameraDepth(data.endPosition) > 0f;
    }

    private bool TryBuildData(out StimulusData data)
    {
        data = null;
        if (sphereController == null || sphereController.StartPoint == null ||
            sphereController.EndPoint == null || sphereController.StereoCamera == null)
        { status = "Assign SphereController, markers and stereo camera."; return false; }
        data = new StimulusData
        {
            startPosition = sphereController.StartPoint.position,
            endPosition = sphereController.EndPoint.position
        };
        if (!IsValidStimulus(data))
        { status = "Invalid trajectory or endpoint behind camera."; return false; }
        return true;
    }

    [ContextMenu("Refresh Stimulus Preview")]
    public void RefreshPreview()
    {
        if (TryBuildData(out StimulusData data)) { preview = data; status = "Preview updated"; }
    }

    public void SetPlayAfterLoad(bool value) => playAfterLoad = value;

    // Buttons are assigned on this component and bound in OnEnable.
    [ContextMenu("Save Stimulus JSON")]
    public void SaveStimulus()
    {
        if (!CanOpenFileDialog()) return;
        try
        {
            if (!TryBuildData(out StimulusData data))
            { Debug.LogError(status, this); return; }
            string jsonToSave = JsonUtility.ToJson(data, true);
            if (saveAngularJson)
            {
                double staticShift = CalculateBalancedStaticShift(sphereController);
                var calc = sphereController.DisparityCalculator;
                if (sphereController.ReferenceSphere == null) throw new InvalidOperationException("Assign Size Reference Sphere.");
                double endRaw = calc.AngularRawDisparityPixels(data.endPosition);
                double startRaw = calc.AngularRawDisparityPixels(data.startPosition);
                double referenceRaw = calc.AngularRawDisparityPixels(sphereController.ReferenceSphere.position);
                double angle = calc.AngularDisparityDeg(endRaw, staticShift) -
                    calc.AngularDisparityDeg(referenceRaw, staticShift);
                // Preserve the specified angle if the current markers still match it.
                if (Math.Abs(angle - manualStaticDisparityDeg) <= 0.00001) angle = manualStaticDisparityDeg;
                string direction = endRaw < startRaw ? "Near_To_Far" : "Far_To_Near";
                // Angular JSON must reproduce the current geometry from the common settings.
                Vector3 referencePosition = sphereController.GetReferencePositionForDirection(direction);
                if (Vector3.Distance(referencePosition, sphereController.ReferenceSphere.position) > 0.0001f)
                    throw new InvalidOperationException("Reference does not match the selected direction. Apply Angular Stimulus first.");
                sphereController.ResolveAngularTrajectory(direction, angle, staticShift, referencePosition,
                    out Vector3 start, out Vector3 end);
                if (Vector3.Distance(start, data.startPosition) > 0.0001f || Vector3.Distance(end, data.endPosition) > 0.001f)
                    throw new InvalidOperationException("Markers differ from common Angular Stimulus Settings. Apply Angular Stimulus first, or turn Save Angular Json OFF.");
                jsonToSave = JsonUtility.ToJson(new AngularStimulusData { direction = direction, staticDisparityDeg = angle }, true);
                stimulusId = direction + "_" + angle.ToString("+0.########;-0.########;0", CultureInfo.InvariantCulture) + "deg";
            }
            string path = SelectFile(true);
            if (string.IsNullOrEmpty(path)) return; // Cancel: no changes.
            if (string.IsNullOrEmpty(Path.GetExtension(path))) path += ".json";
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .json filename.");
            // The save dialog handles explicit overwrite confirmation.
            File.WriteAllText(path, jsonToSave, new UTF8Encoding(false));
            stimulusId = Path.GetFileNameWithoutExtension(path);
            currentFilePath = Path.GetFullPath(path);
            lastDirectory = Path.GetDirectoryName(currentFilePath);
            preview = data;
            status = "Saved: " + currentFilePath;
            Debug.Log(status, this);
        }
        catch (Exception e) { status = "Save failed: " + e.Message; Debug.LogError(status, this); }
    }

    [ContextMenu("Load Stimulus JSON")]
    public void LoadStimulus()
    {
        Debug.Log("[StimulusController] Load button invoked.", this);
        if (!Application.isPlaying)
        {
            ReportLoadBlocked("Enter Play Mode before loading a stimulus.");
            return;
        }
        // Preserve the experiment lock, but do not require a valid trajectory
        // or camera calibration merely to open the file picker.
        if (!isActiveAndEnabled ||
            (sphereController != null && !sphereController.ManualKeyboardEnabled))
        {
            ReportLoadBlocked("Manual stimulus loading is disabled (controller inactive or experiment locked).");
            return;
        }
        try
        {
            status = "Opening stimulus JSON dialog...";
            Debug.Log("[StimulusController] Opening JSON dialog.", this);
            string path = SelectFile(false);
            if (string.IsNullOrEmpty(path))
            {
                status = "Load cancelled.";
                Debug.Log("[StimulusController] Load cancelled (no file selected).", this);
                return;
            }
            Debug.Log("[StimulusController] Selected: " + path, this);
            LoadStimulusFromPath(path);
        }
        catch (Exception e)
        {
            status = "Load dialog failed: " + e.Message;
            Debug.LogError(status, this);
            Debug.LogException(e, this);
        }
    }

    private void ReportLoadBlocked(string reason)
    {
        status = "Load blocked: " + reason;
        Debug.LogWarning("[StimulusController] " + status, this);
    }

    private bool CanOpenFileDialog()
    {
        if (!Application.isPlaying)
        { Debug.LogWarning("Use Save/Load in Play Mode.", this); return false; }
        if (sphereController == null || sphereController.IsMoving || sphereController.IsFading || !sphereController.ManualKeyboardEnabled)
        { Debug.LogWarning("Stop playback before using Save/Load.", this); return false; }
        return true;
    }

    private string SelectFile(bool save)
    {
        string directory = Directory.Exists(SaveFolder) ? SaveFolder : Application.persistentDataPath;
        Directory.CreateDirectory(directory);
#if UNITY_EDITOR
        return save
            ? UnityEditor.EditorUtility.SaveFilePanel("Save Stimulus", directory, stimulusId, "json")
            : UnityEditor.EditorUtility.OpenFilePanel("Load Stimulus", directory, "json");
#elif UNITY_STANDALONE_WIN
        return WindowsFileDialog.Open(save, directory, stimulusId);
#else
        throw new PlatformNotSupportedException("File dialogs are supported in Unity Editor and Windows standalone builds.");
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    // Native Windows common dialogs. No external Unity package required.
    private static class WindowsFileDialog
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner, hInstance, lpstrFilter, lpstrCustomFilter;
            public int nMaxCustFilter, nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrInitialDir;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrTitle;
            public int Flags;
            public ushort nFileOffset, nFileExtension;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpstrDefExt;
            public IntPtr lCustData, lpfnHook, lpTemplateName, pvReserved;
            public int dwReserved, FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSaveFileNameW(ref OpenFileName data);
        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetOpenFileNameW(ref OpenFileName data);
        [DllImport("comdlg32.dll", ExactSpelling = true)]
        private static extern uint CommDlgExtendedError();
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetActiveWindow();

        public static string Open(bool save, string directory, string defaultName)
        {
            const int capacity = 32768; // UTF-16 characters, including terminator.
            IntPtr file = IntPtr.Zero;
            IntPtr filter = IntPtr.Zero;
            try
            {
                file = Marshal.AllocHGlobal(capacity * 2);
                filter = Marshal.StringToHGlobalUni("JSON files (*.json)\0*.json\0\0");
                // Zero the native filename buffer and prefill the save name.
                Marshal.Copy(new byte[capacity * 2], 0, file, capacity * 2);
                if (save)
                {
                    byte[] initial = Encoding.Unicode.GetBytes(defaultName + ".json");
                    Marshal.Copy(initial, 0, file, Math.Min(initial.Length, (capacity - 1) * 2));
                }
                var data = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = filter,
                    nFilterIndex = 1,
                    lpstrFile = file,
                    nMaxFile = capacity,
                    lpstrInitialDir = directory,
                    lpstrTitle = save ? "Save Stimulus" : "Load Stimulus",
                    lpstrDefExt = "json",
                    // Explorer style, existing directory, no CWD change, hide read-only.
                    // Save: confirm overwrite. Load: require existing file.
                    Flags = 0x00080000 | 0x00000800 | 0x00000008 | 0x00000004 |
                        (save ? 0x00000002 : 0x00001000)
                };
                bool ok = save ? GetSaveFileNameW(ref data) : GetOpenFileNameW(ref data);
                if (ok) return Marshal.PtrToStringUni(file);
                uint error = CommDlgExtendedError();
                if (error != 0) throw new IOException("Windows file dialog error: 0x" + error.ToString("X"));
                return null; // User cancelled.
            }
            finally
            {
                if (file != IntPtr.Zero) Marshal.FreeHGlobal(file);
                if (filter != IntPtr.Zero) Marshal.FreeHGlobal(filter);
            }
        }
    }
#endif

    public void LoadStimulusFromPath(string path)
    {
        if (!Application.isPlaying) { Debug.LogWarning("Load in Play Mode.", this); return; }
        try
        {
            if (!isActiveAndEnabled || (sphereController != null && !sphereController.ManualKeyboardEnabled))
                throw new InvalidOperationException("Manual stimulus loading is disabled (controller inactive or experiment locked).");
            if (sphereController == null)
                throw new InvalidOperationException("Assign Sphere Controller in the StimulusController Inspector.");
            if (sphereController.IsMoving || sphereController.IsFading)
                throw new InvalidOperationException("Stop manual playback before applying the selected stimulus.");
            string json = File.ReadAllText(path);
            bool angular = IsAngularJson(json);
            if (angular && sphereController.ReferenceSphere == null)
                throw new InvalidOperationException("Assign Size Reference Sphere.");
            double staticShift = angular ? CalculateBalancedStaticShift(sphereController) : 0.0;
            ResolvedStimulus data = ResolveJson(json, sphereController, staticShift);
            if (angular)
                staticShift = ApplyBalancedStaticCalibration(sphereController, dhitController,
                    data.referencePosition.Value, data.staticBaseShiftPx.Value);
            sphereController.ConfigureTrajectory(data.startPosition, data.endPosition,
                sphereController.MoveSpeed, sphereController.FadeDuration);
            if (data.targetStaticDisparityDeg.HasValue)
            {
                manualDirection = data.direction;
                manualStaticDisparityDeg = data.targetStaticDisparityDeg.Value;
            }
            stimulusId = Path.GetFileNameWithoutExtension(path);
            currentFilePath = Path.GetFullPath(path);
            lastDirectory = Path.GetDirectoryName(currentFilePath);
            RefreshPreview();
            status = "Loaded: " + path +
                $"\nStart: {data.startPosition.ToString("F6")} / End: {data.endPosition.ToString("F6")}";
            if (angular && data.referenceRawPx.HasValue && data.endpointRawPx.HasValue)
            {
                var calc = sphereController.DisparityCalculator;
                double referenceAngle = calc.AngularDisparityDeg(data.referenceRawPx.Value, staticShift);
                double endpointAngle = calc.AngularDisparityDeg(data.endpointRawPx.Value, staticShift);
                string startDiagnostic;
                try
                {
                    double startAngle = calc.AngularDisparityDeg(
                        calc.AngularRawDisparityPixels(data.startPosition), staticShift);
                    startDiagnostic = $"Static start (absolute): {startAngle:F8} deg; relative to ref: {startAngle - referenceAngle:F8} deg";
                }
                catch (Exception ex)
                {
                    // An added diagnostic must not invalidate a previously accepted stimulus.
                    startDiagnostic = "Static start angle unavailable: " + ex.Message;
                }
                status += $"\nReference Z: {data.referencePosition.Value.z:F6}; Relative target: {manualStaticDisparityDeg:F8} deg; Balanced Base Shift (per eye): {staticShift:F8} px" +
                    $"\nStatic reference (absolute): {referenceAngle:F8} deg" +
                    $"\n{startDiagnostic}" +
                    $"\nStatic endpoint (absolute): {endpointAngle:F8} deg; relative to ref: {endpointAngle - referenceAngle:F8} deg" +
                    $"\nSize calibration Z: {sphereController.SizeCalibrationWorldZ:F6}; camera depth: {sphereController.SizeReferenceDepth:F6}";
                if (calc.TryGetBalancedZdp(out var balanced, out _))
                    status += $"\nBalanced ZDP world Z: {balanced.worldPosition.z:F6}; Total Shift: {staticShift * 2.0:F6} px" +
                        $"\nNear Pole: {balanced.nearAngleDeg:+0.000000;-0.000000;0.000000} deg; Far Pole: {balanced.farAngleDeg:+0.000000;-0.000000;0.000000} deg";
            }
            Debug.Log(status, this);
            if (playAfterLoad) PlayStimulus();
        }
        catch (Exception e)
        {
            if (sphereController != null && sphereController.ManualKeyboardEnabled && !sphereController.IsMoving)
                sphereController.BlockManualPlayback();
            status = "Load failed: " + e.Message;
            Debug.LogError(status, this);
        }
    }

    [ContextMenu("Play Stimulus")]
    public void PlayStimulus() { if (sphereController != null) sphereController.Restart(); }
    [ContextMenu("Stop Stimulus")]
    public void StopStimulus() { if (sphereController != null) sphereController.Stop(); }
    [ContextMenu("Reset Stimulus")]
    public void ResetStimulus()
    {
        if (sphereController != null && sphereController.ManualKeyboardEnabled)
            sphereController.ResetManualPreview();
    }

    private void OnManualResetRequested()
    {
        try
        {
            if (dhitController != null) dhitController.RestoreBaseShiftForPreview();
            RefreshPreview();
            status = "Reset to start + Static Base Shift";
            Debug.Log($"[StimulusController] {status}; Base (per eye)={GetStaticShift():F6} px.", this);
        }
        catch (Exception e)
        {
            status = "Reset failed: " + e.Message;
            Debug.LogError(status, this);
        }
    }

    private void OnPlaybackStarted()
    {
        RefreshPreview();
        lastPlayedStimulusId = stimulusId;
        lastPlaybackCompleted = false;
        lastActualMovementSec = 0f;
        lastActualFadeSec = 0f;
        lastInitialShiftPx = 0f;
        lastEndpointShiftPx = 0f;
        lastPlaybackMode = "unassigned";
        if (dhitController != null)
        {
            dhitController.BeginTrial();
            lastPlaybackMode = dhitController.IsDynamic ? "dynamic" : "static";
            lastInitialShiftPx = dhitController.CurrentShiftPixels;
        }
    }

    private void OnEndpointReached()
    {
        lastActualMovementSec = sphereController.ActualMovementSeconds;
        if (dhitController != null)
        {
            // Freeze the shift during the stationary fade; avoid further DHIT after arrival.
            lastEndpointShiftPx = dhitController.CurrentShiftPixels;
            dhitController.EndTrial();
        }
    }

    private void OnPlaybackFinished()
    {
        lastActualFadeSec = sphereController.ActualFadeSeconds;
        lastPlaybackCompleted = true;
        status = "Playback completed: " + lastPlayedStimulusId;
        if (sphereController == null || !sphereController.ManualKeyboardEnabled ||
            sphereController.ReferenceSphere == null || sphereController.DisparityCalculator == null) return;
        try
        {
            var calc = sphereController.DisparityCalculator;
            double shift = calc.AngularCurrentShiftPixels;
            Vector3 refPosition = sphereController.ReferenceSphere.position;
            Vector3 comparisonPosition = sphereController.transform.position;
            double refRaw = calc.AngularRawDisparityPixels(refPosition);
            double compRaw = calc.AngularRawDisparityPixels(comparisonPosition);
            double referenceAngle = calc.AngularDisparityDeg(refRaw, shift);
            double comparisonAngle = calc.AngularDisparityDeg(compRaw, shift);
            Debug.Log($"[Endpoint check] {lastPlayedStimulusId} ({lastPlaybackMode})" +
                $"\nReference Z: {refPosition.z:F6}; Comparison Z: {comparisonPosition.z:F6}" +
                $"\nReference absolute: {referenceAngle:F8} deg; Comparison absolute: {comparisonAngle:F8} deg" +
                $"\nRelative: {comparisonAngle - referenceAngle:F8} deg; Relative (native-equivalent): {compRaw - refRaw:F6} px" +
                $"\nTotal shift: {2.0 * shift:F6} px", this);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Endpoint check] " + ex.Message, this);
        }
    }

    private void OnPlaybackCancelled()
    {
        lastPlaybackCompleted = false;
        if (dhitController != null) dhitController.EndTrial();
    }
}
