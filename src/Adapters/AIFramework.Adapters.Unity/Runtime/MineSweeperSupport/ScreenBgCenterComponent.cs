using System;
using UnityEngine;

public class ScreenBgCenterComponent : MonoBehaviour
{
    [Header("背景设置")]
    [SerializeField] private bool autoSetupBackground = true;
    [SerializeField] private bool autoSetupScale = true;

    private RectTransform rectTransform;

    public void Start()
    {
        rectTransform = GetComponent<RectTransform>();
        SetupBackground();
    }

    private void SetupBackground()
    {
        if (!autoSetupBackground || rectTransform == null) return;

        SetupFullScreenBackground(rectTransform);
        SetupBackgroundScale(rectTransform);
    }

    /// <summary>
    /// 设置背景RectTransform居中到整个屏幕
    /// </summary>
    /// <param name="bgRect">背景RectTransform</param>
    public void SetupFullScreenBackground(RectTransform bgRect)
    {
        if (bgRect == null) return;

        // 计算屏幕中心和安全区域中心的偏移量
        Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        Rect safeArea = Screen.safeArea;
        Vector2 safeAreaCenter = new Vector2(safeArea.x + safeArea.width * 0.5f, safeArea.y + safeArea.height * 0.5f);

        // 计算需要的偏移量（屏幕中心 - 安全区域中心）
        Vector2 offsetToScreenCenter = screenCenter - safeAreaCenter;

        Vector2 currentLocalPos = bgRect.localPosition;
        bgRect.localPosition = new Vector2(currentLocalPos.x + offsetToScreenCenter.x, currentLocalPos.y + offsetToScreenCenter.y);
    }

    public void SetupBackgroundScale(RectTransform bgRect)
    {
        if (!autoSetupScale || bgRect == null) return;

        RectTransform uiRoot = UIRoot.FindUIRoot().transform as RectTransform;
        if (uiRoot == null) return;
        // 计算缩放比例，使背景铺满整个uiRoot
        float scaleX = uiRoot.rect.width / bgRect.rect.width;
        float scaleY = uiRoot.rect.height / bgRect.rect.height;
        // 使用较大的缩放值确保背景完全覆盖uiRoot
        float scale = Mathf.Max(scaleX, scaleY);
        bgRect.localScale = Vector3.one * scale;
    }

    /// <summary>
    /// 手动刷新背景
    /// </summary>
    public void RefreshBackground()
    {
        SetupBackground();
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        // 在编辑器中修改参数时自动刷新
        if (Application.isPlaying)
        {
            SetupBackground();
        }
    }
#endif
}