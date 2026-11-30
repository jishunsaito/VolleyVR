
using UnityEngine;
using UnityEngine.InputSystem;

public class SphereController : MonoBehaviour
{
    [Header("Movement Settings")]
    [SerializeField] private Transform startPoint;
    [SerializeField] private Transform endPoint;

    [SerializeField, Min(0f)]
    private float moveSpeed = 2.0f;

    [SerializeField] private bool playOnStart = false;

    [Header("Stereo Camera Settings")]
    [SerializeField] private Transform stereoCamera;

    [SerializeField] private bool keepApparentSize = true;

    private Vector3 initialScale;
    private float initialDepth;
    private bool isMoving = false;

    public bool IsMoving => isMoving;

    private void Start()
    {
        if (startPoint == null ||
            endPoint == null ||
            stereoCamera == null)
        {
            Debug.LogError("SphereController: Missing references.");
            enabled = false;
            return;
        }

        initialScale = transform.localScale;

        ResetSphere();

        if (playOnStart)
            Play();
    }

    private void Update()
    {
        // Enterキーで最初から再生
        if (Keyboard.current != null &&
            Keyboard.current.pKey.wasPressedThisFrame)
        {
            Restart();
        }

        if (!isMoving)
            return;

        // 指定速度で直線移動
        transform.position = Vector3.MoveTowards(
            transform.position,
            endPoint.position,
            moveSpeed * Time.deltaTime
        );

        // 終点への到達判定
        if (Vector3.Distance(
            transform.position,
            endPoint.position) < 0.0001f)
        {
            isMoving = false;
        }
    }

    private void LateUpdate()
    {
        if (keepApparentSize)
        {
            UpdateApparentSize();
        }
    }

    // ステレオカメラの6DoFから光軸方向の距離を取得
    private float GetCameraDepth(Vector3 worldPosition)
    {
        return Vector3.Dot(
            worldPosition - stereoCamera.position,
            stereoCamera.forward
        );
    }

    // 見かけの大きさを一定に保つ
    private void UpdateApparentSize()
    {
        float currentDepth = GetCameraDepth(transform.position);

        if (initialDepth <= 0.001f ||
            currentDepth <= 0.001f)
            return;

        float scaleRatio = currentDepth / initialDepth;

        transform.localScale = initialScale * scaleRatio;
    }

    // 移動開始
    public void Play()
    {
        isMoving = true;
    }

    // 移動停止
    public void Stop()
    {
        isMoving = false;
    }

    // 初期位置・サイズに戻す
    public void ResetSphere()
    {
        isMoving = false;

        transform.position = startPoint.position;
        transform.localScale = initialScale;

        initialDepth = GetCameraDepth(startPoint.position);
    }

    // 最初から再生
    public void Restart()
    {
        ResetSphere();
        Play();
    }

    // 移動速度の変更
    public void SetMoveSpeed(float speed)
    {
        moveSpeed = Mathf.Max(0f, speed);
    }

    // Sceneビューで移動経路と光軸を可視化
    private void OnDrawGizmos()
    {
        if (stereoCamera != null)
        {
            Vector3 center = stereoCamera.position;
            Vector3 forward = stereoCamera.forward;

            // 中央光軸
            Gizmos.color = Color.cyan;
            Gizmos.DrawRay(center, forward * 30f);

            // スフィアを光軸上に投影
            float depth = GetCameraDepth(transform.position);

            Vector3 projectedPoint =
                center + forward * depth;

            Gizmos.color = Color.magenta;
            Gizmos.DrawLine(
                projectedPoint,
                transform.position
            );
        }

        if (startPoint != null && endPoint != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawLine(
                startPoint.position,
                endPoint.position
            );

            Gizmos.DrawWireSphere(startPoint.position, 0.1f);
            Gizmos.DrawWireSphere(endPoint.position, 0.1f);
        }
    }
}
