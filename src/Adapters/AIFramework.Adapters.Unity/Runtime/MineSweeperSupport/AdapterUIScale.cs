#nullable enable
using System;
using UnityEngine;

public class AdapterUIScale : MonoBehaviour
{
    [SerializeField] private float refHeight = 1920f;
    [SerializeField] private float refWidth = 1080f;
    public RectTransform? _rectTransform;
    private Vector3 _defaultScale = Vector3.one;
    private bool _hasDefaultScale;

    private void Awake()
    {
        _defaultScale = transform.localScale;
        _hasDefaultScale = true;
    }

    private void Start()
    {
        UpdateScale();
    }

    public void UpdateScale()
    {
        if (!_hasDefaultScale)
        {
            _defaultScale = transform.localScale;
            _hasDefaultScale = true;
        }

        RectTransform? uiRoot = _rectTransform;
        if (uiRoot == null)
        {
            Canvas? canvas = GetComponentInParent<Canvas>();
            if (canvas != null && canvas.rootCanvas != null)
            {
                uiRoot = canvas.rootCanvas.GetComponent<RectTransform>();
            }
        }

        if (uiRoot == null || refWidth <= 0f || refHeight <= 0f)
        {
            return;
        }

        float scale1 = uiRoot.rect.height / refHeight;
        float scale2 = uiRoot.rect.width / refWidth;
        if (scale1 <= 0f || scale2 <= 0f)
        {
            return;
        }

        transform.localScale = _defaultScale * Math.Min(scale1, scale2);
    }
}
