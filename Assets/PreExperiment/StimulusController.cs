using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

public class StimulusController : MonoBehaviour
{
    // =========================================================
    // References
    // =========================================================

    [Header("References")]
    [SerializeField] private SphereController sphereController;
    [SerializeField] private Perception_DHITController dhitController;

    // =========================================================
    // UI
    // =========================================================

    [Header("UI")]
    [SerializeField] private Button saveButton;
    [SerializeField] private Button loadButton;

    // =========================================================
    // JSON Data
    // =========================================================

    [Serializable]
    private class StimulusData
    {
        public Vector3 startPosition;
        public Vector3 endPosition;
    }

    private string lastDirectory;

    // =========================================================
    // Unity
    // =========================================================

    private void OnEnable()
    {
        // UI Events
        if (saveButton != null)
            saveButton.onClick.AddListener(SaveStimulus);

        if (loadButton != null)
            loadButton.onClick.AddListener(LoadStimulus);

        // Sphere Events
        if (sphereController != null)
        {
            sphereController.PlaybackStarted += OnPlaybackStarted;
            sphereController.EndpointReached += OnEndpointReached;
            sphereController.PlaybackCancelled += OnPlaybackCancelled;
        }
    }

    private void Start()
    {
        if (dhitController != null)
            dhitController.EndTrial();
    }

    private void OnDisable()
    {
        // UI Events
        if (saveButton != null)
            saveButton.onClick.RemoveListener(SaveStimulus);

        if (loadButton != null)
            loadButton.onClick.RemoveListener(LoadStimulus);

        // Sphere Events
        if (sphereController != null)
        {
            sphereController.PlaybackStarted -= OnPlaybackStarted;
            sphereController.EndpointReached -= OnEndpointReached;
            sphereController.PlaybackCancelled -= OnPlaybackCancelled;
        }

        if (dhitController != null)
            dhitController.EndTrial();
    }

    // =========================================================
    // Save
    // =========================================================

    public void SaveStimulus()
    {
        if (!CanUseFileDialog())
            return;

        try
        {
            StimulusData data = new StimulusData
            {
                startPosition = sphereController.StartPoint.position,
                endPosition = sphereController.EndPoint.position
            };

            string path = OpenFileDialog(true);

            if (string.IsNullOrEmpty(path))
                return;

            if (!path.EndsWith(
                ".json", StringComparison.OrdinalIgnoreCase))
            {
                path += ".json";
            }

            string json = JsonUtility.ToJson(data, true);

            File.WriteAllText(path, json);

            lastDirectory = Path.GetDirectoryName(path);

            Debug.Log("Stimulus Saved: " + path);
        }
        catch (Exception e)
        {
            Debug.LogError("Save Error: " + e.Message);
        }
    }

    // =========================================================
    // Load
    // =========================================================

    public void LoadStimulus()
    {
        if (!CanUseFileDialog())
            return;

        try
        {
            string path = OpenFileDialog(false);

            if (string.IsNullOrEmpty(path))
                return;

            string json = File.ReadAllText(path);

            // 未定義の座標を検出するためNaNで初期化
            Vector3 invalidPosition = new Vector3(
                float.NaN,
                float.NaN,
                float.NaN
            );

            StimulusData data = new StimulusData
            {
                startPosition = invalidPosition,
                endPosition = invalidPosition
            };

            JsonUtility.FromJsonOverwrite(json, data);

            if (!IsValidPosition(data.startPosition) ||
                !IsValidPosition(data.endPosition))
            {
                throw new InvalidDataException(
                    "Invalid stimulus JSON."
                );
            }

            if (Vector3.Distance(
                data.startPosition,
                data.endPosition) <= 0.000001f)
            {
                throw new InvalidDataException(
                    "StartPoint and EndPoint must be different."
                );
            }

            if (sphereController.CameraDepth(data.startPosition) <= 0f ||
                sphereController.CameraDepth(data.endPosition) <= 0f)
            {
                throw new InvalidDataException(
                    "StartPoint or EndPoint is behind the camera."
                );
            }

            // 座標のみ変更
            // 移動速度とフェード時間は現在の設定を維持
            sphereController.ConfigureTrajectory(
                data.startPosition,
                data.endPosition,
                sphereController.MoveSpeed,
                sphereController.FadeDuration
            );

            lastDirectory = Path.GetDirectoryName(path);

            Debug.Log("Stimulus Loaded: " + path);
        }
        catch (Exception e)
        {
            Debug.LogError("Load Error: " + e.Message);
        }
    }

    // =========================================================
    // Validation
    // =========================================================

    private bool CanUseFileDialog()
    {
        if (sphereController == null ||
            sphereController.StartPoint == null ||
            sphereController.EndPoint == null ||
            sphereController.StereoCamera == null)
        {
            Debug.LogError(
                "SphereController references are missing."
            );

            return false;
        }

        if (sphereController.IsMoving ||
            sphereController.IsFading)
        {
            Debug.LogWarning("Stop playback first.");

            return false;
        }

        return true;
    }

    private bool IsValidPosition(Vector3 position)
    {
        return
            !float.IsNaN(position.x) &&
            !float.IsNaN(position.y) &&
            !float.IsNaN(position.z) &&
            !float.IsInfinity(position.x) &&
            !float.IsInfinity(position.y) &&
            !float.IsInfinity(position.z);
    }

    // =========================================================
    // Playback
    // =========================================================

    public void PlayStimulus()
    {
        sphereController?.Restart();
    }

    public void StopStimulus()
    {
        sphereController?.Stop();
    }

    public void ResetStimulus()
    {
        sphereController?.ResetSphere();
    }

    // =========================================================
    // DHIT
    // =========================================================

    private void OnPlaybackStarted()
    {
        // 初期シフト位置からDHITを開始
        dhitController?.BeginTrial();
    }

    private void OnEndpointReached()
    {
        // 到着時にDHITを停止
        // 最終シフト位置を維持
        dhitController?.EndTrial();
    }

    private void OnPlaybackCancelled()
    {
        dhitController?.EndTrial();
    }

    // =========================================================
    // File Dialog
    // =========================================================

    private string OpenFileDialog(bool save)
    {
        string directory = Directory.Exists(lastDirectory)
            ? lastDirectory
            : Application.dataPath;

#if UNITY_EDITOR

        if (save)
        {
            return UnityEditor.EditorUtility.SaveFilePanel(
                "Save Stimulus",
                directory,
                "",
                "json"
            );
        }

        return UnityEditor.EditorUtility.OpenFilePanel(
            "Load Stimulus",
            directory,
            "json"
        );

#elif UNITY_STANDALONE_WIN

        return OpenWindowsFileDialog(save, directory);

#else

        Debug.LogWarning("File dialog is not supported.");
        return null;

#endif
    }

    // =========================================================
    // Windows Standalone File Dialog
    // =========================================================

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int lStructSize;

        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public IntPtr lpstrFilter;
        public IntPtr lpstrCustomFilter;

        public int nMaxCustFilter;
        public int nFilterIndex;

        public IntPtr lpstrFile;
        public int nMaxFile;

        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpstrInitialDir;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpstrTitle;

        public int Flags;

        public ushort nFileOffset;
        public ushort nFileExtension;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpstrDefExt;

        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public IntPtr lpTemplateName;
        public IntPtr pvReserved;

        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport(
        "comdlg32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(
        ref OpenFileName data
    );

    [DllImport(
        "comdlg32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(
        ref OpenFileName data
    );

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("comdlg32.dll")]
    private static extern uint CommDlgExtendedError();

    private string OpenWindowsFileDialog(
        bool save,
        string directory
    )
    {
        const int capacity = 32768;

        IntPtr fileBuffer = IntPtr.Zero;
        IntPtr filterBuffer = IntPtr.Zero;

        try
        {
            fileBuffer = Marshal.AllocHGlobal(capacity * 2);

            Marshal.Copy(
                new byte[capacity * 2],
                0,
                fileBuffer,
                capacity * 2
            );

            filterBuffer = Marshal.StringToHGlobalUni(
                "JSON Files (*.json)\0*.json\0\0"
            );

            OpenFileName data = new OpenFileName
            {
                lStructSize = Marshal.SizeOf(typeof(OpenFileName)),

                hwndOwner = GetActiveWindow(),

                lpstrFilter = filterBuffer,
                nFilterIndex = 1,

                lpstrFile = fileBuffer,
                nMaxFile = capacity,

                lpstrInitialDir = directory,

                lpstrTitle = save
                    ? "Save Stimulus"
                    : "Load Stimulus",

                lpstrDefExt = "json",

                Flags =
                    0x00080000 |
                    0x00000800 |
                    0x00000008 |
                    0x00000004 |
                    (save ? 0x00000002 : 0x00001000)
            };

            bool result = save
                ? GetSaveFileNameW(ref data)
                : GetOpenFileNameW(ref data);

            if (result)
                return Marshal.PtrToStringUni(fileBuffer);

            uint error = CommDlgExtendedError();

            if (error != 0)
            {
                throw new IOException(
                    "File dialog error: " + error
                );
            }

            return null;
        }
        finally
        {
            if (fileBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(fileBuffer);

            if (filterBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(filterBuffer);
        }
    }

#endif
}