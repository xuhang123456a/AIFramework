#nullable enable
using UnityEngine;

public class ScreenBgCenterComponent : MonoBehaviour
{
    [Header("背景设置")]
    [SerializeField] private bool autoSetupBackground = true;
    [SerializeField] private bool autoSetupScale = true;

    private RectTransform? _rectTransform;

    public void Start()
    {
        _rectTransform = GetComponent<RectTransform>();
        SetupBackground();
    }

    private void SetupBackground()
    {
        if (!autoSetupBackground || _rectTransform == null)
        {
            return;
        }

        SetupFullScreenBackground(_rectTransform);
        SetupBackgroundScale(_rectTransform);
    }

    /// <summary>
    /// 设置背景 RectTransform 居中到整个屏幕。
    /// </summary>
    public void SetupFullScreenBackground(RectTransform? bgRect)
    {
        if (bgRect == null)
        {
            return;
        }

        Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        Rect safeArea = Screen.safeArea;
        Vector2 safeAreaCenter = new Vector2(safeArea.x + safeArea.width * 0.5f, safeArea.y + safeArea.height * 0.5f);

        Vector2 offsetToScreenCenter = screenCenter - safeAreaCenter;
        Vector2 currentLocalPos = bgRect.localPosition;
        bgRect.localPosition = new Vector2(currentLocalPos.x + offsetToScreenCenter.x, currentLocalPos.y + offsetToScreenCenter.y);
    }

    public void SetupBackgroundScale(RectTransform? bgRect)
    {
        if (!autoSetupScale || bgRect == null)
        {
            return;
        }

        Canvas? canvas = GetComponentInParent<Canvas>();
        Canvas? rootCanvas = canvas != null ? canvas.rootCanvas : null;
        RectTransform? uiRoot = rootCanvas != null ? rootCanvas.GetComponent<RectTransform>() : null;
        if (uiRoot == null || bgRect.rect.width <= 0f || bgRect.rect.height <= 0f)
        {
            return;
        }

        float scaleX = uiRoot.rect.width / bgRect.rect.width;
        float scaleY = uiRoot.rect.height / bgRect.rect.height;
        float scale = Mathf.Max(scaleX, scaleY);
        if (scale > 0f)
        {
            bgRect.localScale = Vector3.one * scale;
        }
    }

    /// <summary>手动刷新背景。</summary>
    public void RefreshBackground()
    {
        if (_rectTransform == null)
        {
            _rectTransform = GetComponent<RectTransform>();
        }

        SetupBackground();
    }
}
