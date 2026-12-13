using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class AdapterUIScale : MonoBehaviour
{
    [SerializeField] private float refHeight = 1920;
    [SerializeField] private float refWidth = 1080;
    public RectTransform _rectTransform;
    Vector3 defaultScale;
    // Start is called before the first frame update

    void Awake()
    {
        defaultScale = transform.localScale;
    }
    void Start()
    {
        UpdateScale();
    }

    public void UpdateScale()
    {
        RectTransform uiRoot = _rectTransform ? _rectTransform : UIRoot.FindUIRoot().transform as RectTransform;
        var scale1 = uiRoot.rect.height / refHeight;
        var scale2 = uiRoot.rect.width / refWidth;
        transform.localScale = defaultScale * Math.Min(scale1, scale2);
    }

}
