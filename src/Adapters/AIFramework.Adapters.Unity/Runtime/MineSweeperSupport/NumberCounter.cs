#define UNITY_TextMeshPro
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
#if TMP_PRESENT || UNITY_TextMeshPro
using TMPro;
#endif

[AddComponentMenu("UI/Number Counter")]
public class NumberCounter : MonoBehaviour
{
    [Header("Value Settings")]
    [SerializeField] private float fromValue = 1000;
    [SerializeField] private float toValue = 2500;
    [SerializeField] private float duration = 1f;
    [Tooltip("当大小写改变中断再播放时是否从当前显示值继续")]
    [SerializeField] private bool continueFromCurrentDisplayed = true;

    [Header("Curves & Easing")]
    [Tooltip("数值插值曲线：x=归一化时间, y=插值进度(0-1)")]
    [SerializeField] private AnimationCurve valueCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);
    [Tooltip("缩放脉冲基础曲线：x=归一化时间, y=基线幅度权重")]
    [SerializeField] private AnimationCurve pulseEnvelopeCurve = AnimationCurve.EaseInOut(0, 1, 1, 0.2f);

    [Header("Pulse Settings")]
    [Tooltip("最大缩放放大比例增量（在强脉冲时叠加到1上）")]
    [SerializeField] private float maxPulseAmplitude = 0.25f;
    [Tooltip("基础脉冲频率(Hz)，会再乘以变化速率因子")]
    [SerializeField] private float basePulseFrequency = 6f;
    [Tooltip("速度影响频率的倍率（变化速度越快，频率越高）")]
    [SerializeField] private float speedFrequencyFactor = 6f;
    [Tooltip("速度影响幅度的倍率（变化速度越快，幅度越高）")]
    [SerializeField] private float speedAmplitudeFactor = 1.2f;
    [Tooltip("缩放变化的平滑 (越大响应越迟缓)")]
    [Range(0f, 1f)][SerializeField] private float scaleSmoothing = 0.25f;

    [Header("Formatting")]
    [Tooltip("格式化, 留空=原始数值。示例：N0(千位分隔), N1, 000000, 自定义等")]
    [SerializeField] private string numberFormat = "N0";
    [Tooltip("是否强制 >=0 显示（避免负数）")]
    [SerializeField] private bool clampToZero = false;

    [Header("Time")]
    [SerializeField] private bool useUnscaledTime = false;

    [Header("Optional Hooks")]
    public Action<float> OnValueUpdated;
    public Action OnCompleted;
    public Func<float, string> CustomFormatter;

    // 缓存文本组件
#if TMP_PRESENT || UNITY_TextMeshPro
    private TextMeshProUGUI _tmp;
#endif
    private Text _uiText;

    private Coroutine _routine;
    private float _currentDisplayed;
    private Vector3 _originalScale;
    private float _smoothedScaleFactor = 1f;

    // 计算用
    private float _maxChangePerSecond;
    private bool _initialized;

    private void Awake()
    {
        CacheComponents();
        _originalScale = transform.localScale;
        _initialized = true;
    }

    private void OnEnable()
    {
        if (!_initialized)
        {
            Awake();
        }
        // 可选：自动开播
        // Play(fromValue, toValue, duration);
    }

    private void CacheComponents()
    {
#if TMP_PRESENT || UNITY_TextMeshPro
        _tmp = GetComponent<TextMeshProUGUI>();
        if (_tmp == null)
#endif
        {
            _uiText = GetComponent<Text>();
        }
    }

    public void Play(float from, float to, float time)
    {
        if (Mathf.Approximately(from, to))
        {
            SetValueInstant(to);
            return;
        }
        fromValue = from;
        toValue = to;
        duration = Mathf.Max(0.0001f, time);
        InternalPlay(false);
    }

    public void Play()
    {
        InternalPlay(false);
    }

    public void Restart()
    {
        InternalPlay(true);
    }

    public void Stop(bool applyTarget = false)
    {
        if (_routine != null)
        {
            StopCoroutine(_routine);
            _routine = null;
        }
        if (applyTarget)
        {
            SetValueInstant(toValue);
            transform.localScale = _originalScale;
        }
    }

    private void InternalPlay(bool forceRestart)
    {
        if (continueFromCurrentDisplayed && !forceRestart)
        {
            fromValue = _currentDisplayed;
        }

        if (_routine != null)
            StopCoroutine(_routine);

        _routine = StartCoroutine(Co_Count());
    }

    private IEnumerator Co_Count()
    {
        float start = fromValue;
        float end = toValue;
        float dur = Mathf.Max(0.0001f, duration);

        _maxChangePerSecond = Mathf.Abs(end - start) / dur;
        float elapsed = 0f;
        _smoothedScaleFactor = 1f;
        float lastValue = start;
        SetValueInstant(start);

        while (elapsed < dur)
        {
            float dt = useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
            elapsed += dt;
            float t = Mathf.Clamp01(elapsed / dur);

            float curveT = valueCurve != null ? valueCurve.Evaluate(t) : t;
            float rawValue = Mathf.LerpUnclamped(start, end, curveT);
            float displayValue = (float)Math.Round(rawValue,1);
            if (clampToZero)
                displayValue = Mathf.Max(0, displayValue);

            if (displayValue != _currentDisplayed)
            {
                SetValueInstant(displayValue);
                // 钩子：可在此处播放跳动音效
                // PlayTickSound();
            }

            // 增量速度（当前帧变化量 * 每秒估算）
            float delta = Mathf.Abs(displayValue - lastValue);
            float speedPerSecond = delta / Mathf.Max(dt, 0.00001f);
            float speedNorm = _maxChangePerSecond > 0f ? Mathf.Clamp01(speedPerSecond / _maxChangePerSecond) : 0f;

            // 频率 & 幅度 动态
            float dynamicFreq = basePulseFrequency + speedNorm * speedFrequencyFactor;
            float dynamicAmp = maxPulseAmplitude * (pulseEnvelopeCurve != null ? pulseEnvelopeCurve.Evaluate(t) : 1f) * (1f + speedNorm * speedAmplitudeFactor);

            // 正弦脉冲
            float pulse = Mathf.Sin((useUnscaledTime ? Time.unscaledTime : Time.time) * dynamicFreq * Mathf.PI * 2f);
            float targetScaleFactor = 1f + Mathf.Max(0f, pulse) * dynamicAmp; // 只在正半周放大，更像“呼吸”

            // 平滑
            _smoothedScaleFactor = Mathf.Lerp(_smoothedScaleFactor, targetScaleFactor, 1f - scaleSmoothing);

            transform.localScale = _originalScale * _smoothedScaleFactor;

            lastValue = displayValue;
            yield return null;
        }

        // 终值校准
        SetValueInstant(end);
        transform.localScale = _originalScale;
        _routine = null;
        OnCompleted?.Invoke();
    }

    private void SetValueInstant(float v)
    {
        _currentDisplayed = v;
        string txt;
        if (CustomFormatter != null)
        {
            txt = CustomFormatter.Invoke(v);
        }
        else if (!string.IsNullOrEmpty(numberFormat))
        {
            try
            {
                txt = v.ToString(numberFormat);
            }
            catch
            {
                txt = v.ToString(); // 防止格式异常
            }
        }
        else
        {
            txt = v.ToString();
        }

#if TMP_PRESENT || UNITY_TextMeshPro
        if (_tmp != null)
        {
            _tmp.text = txt;
            OnValueUpdated?.Invoke(v);
            return;
        }
#endif
        if (_uiText != null)
        {
            _uiText.text = txt;
        }
        OnValueUpdated?.Invoke(v);
    }
    
     [ContextMenu("Demo 1000->2500 (1s)")]
    private void Demo()
    {
        Play(1000, 2500, 1f);
    }
  
}