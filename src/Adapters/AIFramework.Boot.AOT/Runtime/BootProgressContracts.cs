#nullable enable
using System;
using UnityEngine;

namespace AIFramework.Boot.AOT
{
    /// <summary>AOT 启动流程所处阶段。</summary>
    public enum BootStage
    {
        ColdStartGuard = 0,
        UpdatingResources = 1,
        DownloadingResources = 2,
        VerifyingHotUpdate = 3,
        LoadingAssemblies = 4,
        EnteringScene = 5,
        Ready = 6,
        Failed = 7
    }

    /// <summary>AOT 启动进度快照（值类型，零装箱）。</summary>
    public readonly struct BootProgressSnapshot
    {
        public BootProgressSnapshot(
            BootStage stage,
            string statusText,
            float progress01,
            int downloadedCount = 0,
            int totalDownloadCount = 0,
            long downloadedBytes = 0,
            long totalDownloadBytes = 0,
            string? errorMessage = null,
            bool canRetry = false)
        {
            Stage = stage;
            StatusText = statusText ?? string.Empty;
            Progress01 = progress01 < 0f ? 0f : (progress01 > 1f ? 1f : progress01);
            DownloadedCount = downloadedCount;
            TotalDownloadCount = totalDownloadCount;
            DownloadedBytes = downloadedBytes;
            TotalDownloadBytes = totalDownloadBytes;
            ErrorMessage = errorMessage;
            CanRetry = canRetry;
        }

        public BootStage Stage { get; }
        public string StatusText { get; }
        public float Progress01 { get; }
        public int DownloadedCount { get; }
        public int TotalDownloadCount { get; }
        public long DownloadedBytes { get; }
        public long TotalDownloadBytes { get; }
        public string? ErrorMessage { get; }
        public bool CanRetry { get; }
    }

    /// <summary>
    /// 可插拔的 AOT 启动进度与失败重试视图接口：产品可在 BootScene 上挂接自定义 UGUI 视图，
    /// 或启用 <see cref="BootStatusOverlay"/> 零依赖内置进度遮罩，消除冷启动黑屏。
    /// </summary>
    public interface IBootProgressView
    {
        void OnProgress(in BootProgressSnapshot snapshot);
        void OnFailure(string errorMessage, Action? retryAction);
    }

    /// <summary>AOT 启动与热更可观测性事件类型（零第三方 SDK 依赖）。</summary>
    public enum BootTelemetryEventKind
    {
        BootStarted = 0,
        ColdStartDecided = 1,
        ResourceUpdateSucceeded = 2,
        ResourceUpdateFallback = 3,
        QuarantinedSkip = 4,
        PreloadFailed = 5,
        ActivationPending = 6,
        BootSucceeded = 7,
        BootFailed = 8
    }

    /// <summary>AOT 启动/热更遥测事件快照（值类型，供外部埋点/Crash 监控桥接）。</summary>
    public readonly struct BootTelemetryEvent
    {
        public BootTelemetryEvent(
            BootTelemetryEventKind kind,
            long elapsedMs,
            string packageName,
            string target = "",
            string motherId = "",
            string mode = "",
            string version = "",
            string reason = "",
            string detail = "",
            int quarantinedCount = 0,
            bool ledgerCorrupted = false,
            bool forcedBuiltin = false)
        {
            Kind = kind;
            ElapsedMs = elapsedMs < 0 ? 0 : elapsedMs;
            PackageName = packageName ?? string.Empty;
            Target = target ?? string.Empty;
            MotherId = motherId ?? string.Empty;
            Mode = mode ?? string.Empty;
            Version = version ?? string.Empty;
            Reason = reason ?? string.Empty;
            Detail = detail ?? string.Empty;
            QuarantinedCount = quarantinedCount < 0 ? 0 : quarantinedCount;
            LedgerCorrupted = ledgerCorrupted;
            ForcedBuiltin = forcedBuiltin;
        }

        public BootTelemetryEventKind Kind { get; }
        public long ElapsedMs { get; }
        public string PackageName { get; }
        public string Target { get; }
        public string MotherId { get; }
        public string Mode { get; }
        public string Version { get; }
        public string Reason { get; }
        public string Detail { get; }
        public int QuarantinedCount { get; }
        public bool LedgerCorrupted { get; }
        public bool ForcedBuiltin { get; }
    }

    /// <summary>
    /// 可插拔的 AOT 启动遥测接收器：产品可在 BootScene 上挂接实现类对接自有埋点或 Crash SDK；
    /// 同时 <see cref="BootController.GetRecentTelemetryEvents"/> 保留最近启动事件供后续查询。
    /// </summary>
    public interface IBootTelemetrySink
    {
        void Record(in BootTelemetryEvent telemetryEvent);
    }

    /// <summary>
    /// 零第三方 UI 依赖的内置 AOT 启动进度遮罩（纯 IMGUI，不引入 UGUI/TMP 依赖）。
    /// 适用于冷启动加载 HybridCLR / YooAsset 期间展示阶段、进度条、下载字节及可重试失败提示。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BootStatusOverlay : MonoBehaviour, IBootProgressView
    {
        private BootProgressSnapshot _snapshot = new BootProgressSnapshot(BootStage.ColdStartGuard, "Starting...", 0.05f);
        private Action? _retryAction;
        private bool _visible = true;
        private Texture2D? _whiteTex;

        public BootProgressSnapshot CurrentSnapshot => _snapshot;

        public void OnProgress(in BootProgressSnapshot snapshot)
        {
            _snapshot = snapshot;
            if (snapshot.Stage != BootStage.Failed)
            {
                _retryAction = null;
            }

            _visible = snapshot.Stage != BootStage.Ready;
        }

        public void OnFailure(string errorMessage, Action? retryAction)
        {
            _snapshot = new BootProgressSnapshot(
                BootStage.Failed,
                "Startup failed",
                0f,
                errorMessage: errorMessage,
                canRetry: retryAction != null);
            _retryAction = retryAction;
            _visible = true;
        }

        private void OnDestroy()
        {
            if (_whiteTex != null)
            {
                Destroy(_whiteTex);
                _whiteTex = null;
            }
        }

        private void OnGUI()
        {
            if (!_visible)
            {
                return;
            }

            EnsureTexture();
            float w = Screen.width;
            float h = Screen.height;
            if (w <= 0f || h <= 0f)
            {
                return;
            }

            Color prevColor = GUI.color;
            GUI.color = new Color(0.06f, 0.12f, 0.15f, 1f);
            GUI.DrawTexture(new Rect(0f, 0f, w, h), _whiteTex);

            int fontSize = Mathf.Clamp(Mathf.RoundToInt(Mathf.Min(w, h) * 0.036f), 16, 36);
            var titleStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = Mathf.RoundToInt(fontSize * 1.45f),
                fontStyle = FontStyle.Bold
            };
            titleStyle.normal.textColor = new Color(0.97f, 0.78f, 0.35f, 1f);

            var bodyStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = fontSize,
                wordWrap = true
            };
            bodyStyle.normal.textColor = new Color(0.88f, 0.94f, 0.95f, 1f);

            float barWidth = w * 0.72f;
            float barHeight = Mathf.Clamp(h * 0.022f, 16f, 34f);
            float barX = (w - barWidth) * 0.5f;
            float barY = h * 0.54f;

            GUI.color = Color.white;
            GUI.Label(new Rect(w * 0.08f, h * 0.34f, w * 0.84f, fontSize * 2.4f), Application.productName, titleStyle);

            string detail = _snapshot.StatusText;
            if (_snapshot.TotalDownloadCount > 0)
            {
                detail += " (" + _snapshot.DownloadedCount + "/" + _snapshot.TotalDownloadCount
                    + ", " + FormatBytes(_snapshot.DownloadedBytes) + "/" + FormatBytes(_snapshot.TotalDownloadBytes) + ")";
            }

            GUI.Label(new Rect(w * 0.08f, barY - fontSize * 2.6f, w * 0.84f, fontSize * 2.2f), detail, bodyStyle);

            // Progress bar track & fill
            GUI.color = new Color(0.18f, 0.28f, 0.32f, 1f);
            GUI.DrawTexture(new Rect(barX, barY, barWidth, barHeight), _whiteTex);
            GUI.color = _snapshot.Stage == BootStage.Failed
                ? new Color(0.88f, 0.32f, 0.28f, 1f)
                : new Color(0.97f, 0.76f, 0.30f, 1f);
            GUI.DrawTexture(new Rect(barX, barY, barWidth * _snapshot.Progress01, barHeight), _whiteTex);

            if (!string.IsNullOrEmpty(_snapshot.ErrorMessage))
            {
                GUI.color = Color.white;
                GUI.Label(new Rect(w * 0.08f, barY + barHeight + 20f, w * 0.84f, h * 0.22f), _snapshot.ErrorMessage!, bodyStyle);
            }

            if (_snapshot.CanRetry && _retryAction != null)
            {
                GUI.color = Color.white;
                var btnStyle = new GUIStyle(GUI.skin.button)
                {
                    fontSize = fontSize,
                    fontStyle = FontStyle.Bold
                };
                float btnW = Mathf.Clamp(w * 0.38f, 180f, 360f);
                float btnH = Mathf.Clamp(h * 0.065f, 48f, 92f);
                if (GUI.Button(new Rect((w - btnW) * 0.5f, h * 0.78f, btnW, btnH), "Retry", btnStyle))
                {
                    Action retry = _retryAction;
                    _retryAction = null;
                    retry();
                }
            }

            GUI.color = prevColor;
        }

        private void EnsureTexture()
        {
            if (_whiteTex != null)
            {
                return;
            }

            _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply();
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L)
            {
                return (bytes / (1024.0 * 1024.0)).ToString("F1") + " MB";
            }

            if (bytes >= 1024L)
            {
                return (bytes / 1024.0).ToString("F0") + " KB";
            }

            return bytes + " B";
        }
    }
}
