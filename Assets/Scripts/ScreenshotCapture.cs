using UnityEngine;
using UnityEngine.InputSystem;
using System.IO;

public class ScreenshotCapture : MonoBehaviour
{
    void Update()
    {
        if (Keyboard.current != null &&
            Keyboard.current.pKey.wasPressedThisFrame)
        {
            string path = Path.Combine(
                System.Environment.GetFolderPath(
                    System.Environment.SpecialFolder.Desktop),
                "Screenshot.png"
            );

            ScreenCapture.CaptureScreenshot(path, 1);

            Debug.Log("Screenshot: " + path);
        }
    }
}