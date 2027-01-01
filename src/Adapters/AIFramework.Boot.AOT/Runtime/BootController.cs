#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YooAsset;
using Debug = UnityEngine.Debug;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// 极薄 AOT 启动控制器（挂在唯一内置场景 <c>BootScene.unity</c> 上）：
    /// 零引用任何 <c>AIFramework.*</c> 热更或业务程序集；
    /// 启动后按顺序完成健康账本冷启动裁决 → YooAsset 资源包更新（隔离/主备站/离线回退）
    /// → HybridCLR 热更 DLL 两阶段加载 → 反射进入热更入口 <c>HotUpdateEntry</c>。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BootController : MonoBehaviour
    {
        private const string LogPrefix = "[AIFramework/Boot] ";
        private const string HealthDirArg = "-aifw-health-dir";
        private const string NoHotUpdateArg = "-aifw-no-hot-update";

        [SerializeField] private string nextScene = string.Empty;
        [SerializeField] private bool autoLoad = true;
        [SerializeField] private BootPlayMode playMode = BootPlayMode.Auto;
        [SerializeField] private string packageName = HotUpdatePackage.DefaultPackageName;
        [SerializeField] private string hostServerUrl = string.Empty;
        [SerializeField] private string fallbackHostServerUrl = string.Empty;
        [SerializeField] private string entryAssemblyName = string.Empty;
        [SerializeField] private string entryTypeName = string.Empty;
        [SerializeField] private string entryMethodName = HotUpdatePackage.EntryMethodName;
        [SerializeField] private bool showDefaultOverlay = false;
        [SerializeField] private bool allowInteractiveRetry = false;
        [SerializeField] private bool requirePublisherSignature = false;
        [SerializeField] private HotUpdateTrustedKey[] trustedPublicKeys = Array.Empty<HotUpdateTrustedKey>();

        private const int MaxTelemetryHistory = 32;
        private static readonly object TelemetryLock = new object();
        private static readonly List<BootTelemetryEvent> RecentTelemetry = new List<BootTelemetryEvent>(MaxTelemetryHistory);

        private CancellationTokenSource? _bootCts;
        private IBootProgressView? _progressView;
        private IBootTelemetrySink? _telemetrySink;
        private BootDiagnosticsLog? _diagnosticsLog;
        private Stopwatch? _bootTimer;

        /// <summary>启动阶段与下载进度全局事件（供自定义 AOT 启动界面订阅）。</summary>
        public static event Action<BootProgressSnapshot>? ProgressChanged;

        /// <summary>AOT 启动与热更遥测全局事件（供自定义埋点/崩溃上报桥接）。</summary>
        public static event Action<BootTelemetryEvent>? TelemetryEmitted;

        /// <summary>获取最近一次冷启动以来的遥测事件快照（最多保留 32 条）。</summary>
        public static BootTelemetryEvent[] GetRecentTelemetryEvents()
        {
            lock (TelemetryLock)
            {
                return RecentTelemetry.ToArray();
            }
        }

        /// <summary>清空内存中的遥测历史（用于自动化测试隔离）。</summary>
        public static void ClearTelemetryHistory()
        {
            lock (TelemetryLock)
            {
                RecentTelemetry.Clear();
            }
        }

        /// <summary>显式绑定自定义 AOT 遥测接收器。</summary>
        public void SetTelemetrySink(IBootTelemetrySink? sink)
        {
            _telemetrySink = sink;
        }

        /// <summary>是否启用零依赖内置 AOT 启动进度遮罩（消除冷启黑屏）。</summary>
        public bool ShowDefaultOverlay
        {
            get { return showDefaultOverlay; }
            set { showDefaultOverlay = value; }
        }

        /// <summary>是否在远端补丁预校验阶段强制验证发布者 RSA-SHA256 签名（商业发布母包建议开启）。</summary>
        public bool RequirePublisherSignature
        {
            get { return requirePublisherSignature; }
            set { requirePublisherSignature = value; }
        }

        /// <summary>母包内置受信任发布者公钥列表（支持多密钥平滑轮换与吊销）。</summary>
        public HotUpdateTrustedKey[] TrustedPublicKeys
        {
            get { return trustedPublicKeys ?? Array.Empty<HotUpdateTrustedKey>(); }
            set { trustedPublicKeys = value ?? Array.Empty<HotUpdateTrustedKey>(); }
        }

        /// <summary>在不可逆热更激活前失败时是否允许交互重试（CI/自动化模式建议保持 false）。</summary>
        public bool AllowInteractiveRetry
        {
            get { return allowInteractiveRetry; }
            set { allowInteractiveRetry = value; }
        }

        /// <summary>显式绑定自定义 AOT 进度视图。</summary>
        public void SetProgressView(IBootProgressView? view)
        {
            _progressView = view;
        }

        /// <summary>启动完成后进入的第一个热更场景名。</summary>
        public string NextScene
        {
            get { return nextScene; }
            set { nextScene = string.IsNullOrEmpty(value) ? string.Empty : value; }
        }

        /// <summary>反射拉起的热更入口程序集名（必须由产品显式配置）。</summary>
        public string EntryAssemblyName
        {
            get { return entryAssemblyName; }
            set { entryAssemblyName = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim(); }
        }

        /// <summary>反射拉起的热更入口类全名（必须由产品显式配置）。</summary>
        public string EntryTypeName
        {
            get { return entryTypeName; }
            set { entryTypeName = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim(); }
        }

        /// <summary>反射拉起的热更入口静态方法名（留空时回退到 <see cref="HotUpdatePackage.EntryMethodName"/>）。</summary>
        public string EntryMethodName
        {
            get { return entryMethodName; }
            set { entryMethodName = string.IsNullOrWhiteSpace(value) ? HotUpdatePackage.EntryMethodName : value.Trim(); }
        }

        /// <summary>YooAsset 资源包名。</summary>
        public string PackageName
        {
            get { return packageName; }
            set { packageName = string.IsNullOrWhiteSpace(value) ? HotUpdatePackage.DefaultPackageName : value.Trim(); }
        }

        /// <summary>启动资源运行模式。</summary>
        public BootPlayMode PlayMode
        {
            get { return playMode; }
            set { playMode = value; }
        }

        private async void Start()
        {
            if (!autoLoad)
            {
                Debug.Log(LogPrefix + "autoLoad 已关闭，停留在启动场景（调试模式）。目标场景：" + nextScene);
                return;
            }

            if (string.IsNullOrWhiteSpace(nextScene))
            {
                await FailStopAsync("nextScene 为空，无法进入业务场景。");
                return;
            }

            if (string.IsNullOrWhiteSpace(entryAssemblyName) || string.IsNullOrWhiteSpace(entryTypeName))
            {
                await FailStopAsync("未配置热更入口（entryAssemblyName / entryTypeName 为空），无法启动。");
                return;
            }

            _bootCts = new CancellationTokenSource();
            CancellationToken bootToken = _bootCts.Token;
            bool keepAlive = Application.isPlaying;
            if (keepAlive)
            {
                // Single 场景切换会卸载 BootScene；提升为 DontDestroyOnLoad 确保完成 commitHealthy 与释放启动锁后再销毁。
                DontDestroyOnLoad(gameObject);
            }

            EnsureProgressView();
            EnsureTelemetrySink();
            EnsureDiagnosticsLog();
            _diagnosticsLog?.BeginSession("pkg=" + (string.IsNullOrWhiteSpace(packageName) ? HotUpdatePackage.DefaultPackageName : packageName.Trim())
                + " nextScene=" + nextScene + " sigRequired=" + requirePublisherSignature);
            _bootTimer = Stopwatch.StartNew();
            EmitTelemetry(new BootTelemetryEvent(
                BootTelemetryEventKind.BootStarted,
                0,
                string.IsNullOrWhiteSpace(packageName) ? HotUpdatePackage.DefaultPackageName : packageName.Trim()));
            ReportProgress(BootStage.ColdStartGuard, "Preparing startup...", 0.05f);

            bool keepAliveForRetry = false;
            try
            {
                await RunBootSequenceAsync(bootToken);
            }
            catch (OperationCanceledException) when (bootToken.IsCancellationRequested)
            {
                // 场景销毁触发取消，属于正常生命周期退出。
            }
            catch (Exception exception)
            {
                bool irreversible = exception is HotUpdateActivationException;
                keepAliveForRetry = allowInteractiveRetry && !irreversible && keepAlive;
                await FailStopAsync("启动流程失败：" + exception, allowRetry: keepAliveForRetry);
            }
            finally
            {
                if (keepAlive && !keepAliveForRetry && this != null && gameObject != null)
                {
                    Destroy(gameObject);
                }
            }
        }

        private void OnDestroy()
        {
            if (_bootCts != null)
            {
                _bootCts.Cancel();
                _bootCts.Dispose();
                _bootCts = null;
            }
        }

        private async Task RunBootSequenceAsync(CancellationToken cancellationToken)
        {
            string resolvedPackageName = string.IsNullOrWhiteSpace(packageName)
                ? HotUpdatePackage.DefaultPackageName
                : packageName.Trim();

            // ---- 冷启动第一步：在任何 YooAsset 网络请求之前完成健康账本裁决 ----
            string[] bootArgs = ResolveBootArguments();
            string healthDirectory = ReadArgValue(bootArgs, HealthDirArg)
                ?? Path.Combine(Application.persistentDataPath, "aifw-boot", "v1", "health");
            var store = new BootHealthStore(healthDirectory);
            IDisposable bootLock;
            try
            {
                bootLock = store.AcquireBootLock();
            }
            catch (Exception lockError) when (lockError is IOException || lockError is UnauthorizedAccessException)
            {
                await FailStopAsync("无法获取启动锁，终止本次启动：" + lockError.Message);
                return;
            }

            try
            {
                await RunBootSequenceCoreAsync(resolvedPackageName, store, cancellationToken);
            }
            finally
            {
                bootLock.Dispose();
            }
        }

        private async Task RunBootSequenceCoreAsync(
            string resolvedPackageName,
            BootHealthStore store,
            CancellationToken cancellationToken)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            // 只读本地 StreamingAssets/HotUpdate（不触碰网络），取得真实 Target / MotherId / AotDigest / BuiltinVersion。
            LoadedHotUpdateBundle? motherAnchor = null;
            string anchorError = string.Empty;
            try
            {
                motherAnchor = await HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(
                    HybridClrAssemblyLoader.ReadStreamingAssetsBytesAsync, cancellationToken);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                anchorError = e.Message;
                Debug.LogError(LogPrefix + "读取母包锚点失败：" + e.Message);
            }

            if (motherAnchor == null)
            {
                await FailStopAsync("母包锚点无效，无法建立启动健康裁决：" + anchorError);
                return;
            }

            string target = motherAnchor.Manifest.Target;
            string motherId = motherAnchor.Manifest.MotherId;
            string aotDigest = motherAnchor.Manifest.AotDigest;
#else
            LoadedHotUpdateBundle? motherAnchor = null;
            string target = Application.platform == RuntimePlatform.Android
                ? HotUpdateTarget.AndroidArm64
                : HotUpdateTarget.Windows64;
            string motherId = target + "-editor-simulate";
            string aotDigest = "editor-simulate";
#endif
            BootHealthLoadResult loadResult = store.Load();
            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(
                loadResult.Ledger, loadResult.Corrupted, motherId, target);
            BootHealthLedger ledger = decision.Ledger;
            bool preserveCorruptFiles = decision.PreserveCorruptFiles;

            if (loadResult.Corrupted || loadResult.RecoveredFromBackup)
            {
                Debug.LogWarning(LogPrefix + "健康账本异常（corrupted=" + loadResult.Corrupted
                    + ", recoveredFromBackup=" + loadResult.RecoveredFromBackup + "）："
                    + (loadResult.ErrorMessage ?? "<none>"));
            }

            if (decision.LedgerChanged && !preserveCorruptFiles)
            {
                try
                {
                    store.Save(ledger);
                }
                catch (Exception saveError) when (saveError is IOException || saveError is UnauthorizedAccessException)
                {
                    Debug.LogError(LogPrefix + "冷启动裁决落盘失败：" + saveError.Message);
                }
            }

            // 在 AOT 层显式读取 Application.internetReachability，确保 Unity Android 清单生成器自动声明
            // android.permission.ACCESS_NETWORK_STATE（热更 DLL 内的引用不会被母包构建期扫描到）。
            NetworkReachability reachability = Application.internetReachability;
            EmitTelemetry(new BootTelemetryEvent(
                BootTelemetryEventKind.ColdStartDecided,
                GetElapsedMs(),
                resolvedPackageName,
                target: target,
                motherId: motherId,
                reason: decision.Reason,
                detail: "reachability=" + reachability,
                quarantinedCount: ledger.Quarantined.Count,
                ledgerCorrupted: loadResult.Corrupted,
                forcedBuiltin: decision.ForceBuiltinOnly));
            Debug.Log(LogPrefix + "冷启动裁决 reason=" + decision.Reason
                + ", forceBuiltinOnly=" + decision.ForceBuiltinOnly
                + ", ledgerChanged=" + decision.LedgerChanged
                + (string.IsNullOrEmpty(decision.QuarantinedVersion)
                    ? string.Empty
                    : ", quarantinedVersion=" + decision.QuarantinedVersion)
                + ", quarantined=" + ledger.Quarantined.Count
                + ", corrupted=" + loadResult.Corrupted
                + ", reachability=" + reachability);

            YooAssetBootConfig config = BuildBootConfig();
            if (decision.ForceBuiltinOnly && YooAssetPatchPipeline.ResolvePlayMode(config) == EPlayMode.HostPlayMode)
            {
                // 强制内置：完全不请求远程版本、不连主备站。
                Debug.LogWarning(LogPrefix + "冷启动裁决要求只运行内置资源（" + decision.Reason
                    + "），跳过远端 YooAsset 更新（OfflinePlayMode）。");
                config.PlayMode = BootPlayMode.Offline;
            }

            Debug.Log(LogPrefix + "[YooAsset] 启动配置 PlayMode=" + config.PlayMode
                + ", Package=" + config.PackageName
                + (string.IsNullOrWhiteSpace(config.HostServerUrl) ? string.Empty : ", Host=" + config.HostServerUrl));

            Func<string, bool> isVersionAllowed = version =>
                !BootHealthGuard.IsVersionQuarantined(ledger, motherId, target, version);

            ReportProgress(BootStage.UpdatingResources, "Checking resources...", 0.2f);
            YooAssetUpdateResult updateResult = await RunYooAssetUpdateAsync(
                config, resolvedPackageName, target, motherId, ledger.Quarantined.Count, loadResult.Corrupted, decision.ForceBuiltinOnly,
                isVersionAllowed, decision.Reason, ReportProgress, EmitTelemetry, GetElapsedMs, cancellationToken);
            EmitTelemetry(new BootTelemetryEvent(
                BootTelemetryEventKind.ResourceUpdateSucceeded,
                GetElapsedMs(),
                resolvedPackageName,
                target: target,
                motherId: motherId,
                mode: updateResult.IsRemote ? "Remote" : "Builtin",
                version: updateResult.PackageVersion,
                reason: decision.Reason,
                quarantinedCount: ledger.Quarantined.Count,
                ledgerCorrupted: loadResult.Corrupted,
                forcedBuiltin: decision.ForceBuiltinOnly));

            ReportProgress(BootStage.VerifyingHotUpdate, "Verifying hot-update modules...", 0.7f);
            var context = new HotUpdateActivationContext
            {
                ForceBuiltinOnly = decision.ForceBuiltinOnly,
                IsRemoteUpdate = updateResult.IsRemote,
                RemotePackageVersion = updateResult.PackageVersion,
                PreloadedMotherAnchor = motherAnchor,
                EntryAssemblyName = entryAssemblyName.Trim(),
                EntryTypeName = entryTypeName.Trim(),
                EntryMethodName = string.IsNullOrWhiteSpace(entryMethodName)
                    ? HotUpdatePackage.EntryMethodName
                    : entryMethodName.Trim(),
                RequirePublisherSignature = requirePublisherSignature,
                TrustedPublicKeys = trustedPublicKeys ?? Array.Empty<HotUpdateTrustedKey>(),
                ColdStartReason = decision.Reason,
                QuarantinedCount = ledger.Quarantined.Count,
                LedgerCorrupted = loadResult.Corrupted,
                OnProbe = line => Debug.Log(LogPrefix + line),
                OnStage = (stage, message, progress) => ReportProgress(stage, message, progress),
                OnPreloadFailed = failedIdentity =>
                {
                    ledger = BootHealthGuard.RecordPreloadFailure(ledger, failedIdentity);
                    EmitTelemetry(new BootTelemetryEvent(
                        BootTelemetryEventKind.PreloadFailed,
                        GetElapsedMs(),
                        resolvedPackageName,
                        target: failedIdentity.Target,
                        motherId: failedIdentity.MotherId,
                        mode: "Remote",
                        version: failedIdentity.PackageVersion,
                        reason: decision.Reason,
                        detail: "remoteUpdatesDisabled=" + ledger.RemoteUpdatesDisabled,
                        quarantinedCount: ledger.Quarantined.Count,
                        ledgerCorrupted: loadResult.Corrupted,
                        forcedBuiltin: decision.ForceBuiltinOnly));
                    Debug.LogWarning(LogPrefix + "PRELOAD_FAILED version=" + failedIdentity.PackageVersion
                        + " quarantined=" + ledger.Quarantined.Count
                        + ", remoteUpdatesDisabled=" + ledger.RemoteUpdatesDisabled);
                    if (!preserveCorruptFiles)
                    {
                        try
                        {
                            store.Save(ledger);
                        }
                        catch (Exception saveError) when (saveError is IOException || saveError is UnauthorizedAccessException)
                        {
                            Debug.LogError(LogPrefix + "预校验失败隔离落盘失败：" + saveError.Message);
                        }
                    }
                },
                OnBeginActivation = (identity, attemptId) =>
                {
                    ledger = BootHealthGuard.BeginActivation(ledger, identity, attemptId);
                    store.Save(ledger);
                    EmitTelemetry(new BootTelemetryEvent(
                        BootTelemetryEventKind.ActivationPending,
                        GetElapsedMs(),
                        resolvedPackageName,
                        target: identity.Target,
                        motherId: identity.MotherId,
                        mode: "Remote",
                        version: identity.PackageVersion,
                        reason: decision.Reason,
                        detail: "attemptId=" + attemptId,
                        quarantinedCount: ledger.Quarantined.Count,
                        ledgerCorrupted: loadResult.Corrupted,
                        forcedBuiltin: decision.ForceBuiltinOnly));
                    Debug.Log(LogPrefix + "ACTIVATION_PENDING version=" + identity.PackageVersion
                        + " attemptId=" + attemptId);
                },
                OnCommitHealthy = (isBuiltin, identity, attemptId) =>
                {
                    BootCommitResult commit = BootHealthGuard.CommitHealthy(ledger, attemptId, isBuiltin, identity);
                    if (!isBuiltin && !commit.Committed)
                    {
                        throw new InvalidOperationException(
                            "远端热更健康提交被账本拒绝（attemptId=" + (attemptId ?? "<null>") + "）。");
                    }

                    if (commit.Committed)
                    {
                        ledger = commit.Ledger;
                        if (!preserveCorruptFiles)
                        {
                            // 落盘失败必须向上抛出，让启动器判定本次激活失败（不吞异常）。
                            store.Save(ledger);
                        }
                    }

                    long elapsedMs = GetElapsedMs();
                    string modeLabel = isBuiltin ? "Builtin" : "Remote";
                    EmitTelemetry(new BootTelemetryEvent(
                        BootTelemetryEventKind.BootSucceeded,
                        elapsedMs,
                        resolvedPackageName,
                        target: identity.Target,
                        motherId: identity.MotherId,
                        mode: modeLabel,
                        version: identity.PackageVersion,
                        reason: decision.Reason,
                        detail: "aotDigest=" + aotDigest,
                        quarantinedCount: ledger.Quarantined.Count,
                        ledgerCorrupted: loadResult.Corrupted,
                        forcedBuiltin: decision.ForceBuiltinOnly));
                    Debug.Log(LogPrefix + "TELEMETRY_SUMMARY status=Succeeded elapsedMs=" + elapsedMs
                        + " mode=" + modeLabel
                        + " version=" + identity.PackageVersion
                        + " reason=" + decision.Reason
                        + " quarantined=" + ledger.Quarantined.Count
                        + " events=" + GetRecentTelemetryCount());
                    Debug.Log(LogPrefix + "PROBE_READY target=" + identity.Target
                        + " motherId=" + identity.MotherId
                        + " aotDigest=" + aotDigest
                        + " mode=" + (isBuiltin ? "Builtin" : "Remote")
                        + " version=" + identity.PackageVersion
                        + " forcedBuiltin=" + decision.ForceBuiltinOnly
                        + " reason=" + decision.Reason
                        + " quarantined=" + ledger.Quarantined.Count
                        + " corrupted=" + loadResult.Corrupted);
                    ReportProgress(BootStage.Ready, "Ready", 1f);
                }
            };

            try
            {
                await HybridClrAssemblyLoader.LoadAndStartAsync(
                    updateResult.Package,
                    resolvedPackageName,
                    nextScene,
                    true,
                    context,
                    cancellationToken);
            }
            catch (HotUpdateActivationException activationError)
            {
                Debug.LogError(LogPrefix + "ACTIVATION_FAILED " + activationError.Message);
                await FailStopAsync(activationError.Message, allowRetry: false);
            }
        }

        /// <summary>
        /// 远端 YooAsset 更新：主站 →（仅非隔离类失败且备用站不同）备用站 → 内置离线包。
        /// 命中 <see cref="QuarantinedPatchException"/> 时直接切内置，不试备用站、不下载任何字节。
        /// </summary>
        private static async Task<YooAssetUpdateResult> RunYooAssetUpdateAsync(
            YooAssetBootConfig config,
            string resolvedPackageName,
            string target,
            string motherId,
            int quarantinedCount,
            bool ledgerCorrupted,
            bool forcedBuiltin,
            Func<string, bool> isVersionAllowed,
            string coldStartReason,
            Action<BootStage, string, float, int, int, long, long>? reportProgress,
            Action<BootTelemetryEvent>? emitTelemetry,
            Func<long> getElapsedMs,
            CancellationToken cancellationToken)
        {
            Action<string> stage = s =>
            {
                Debug.Log(LogPrefix + "[YooAsset] " + s);
                reportProgress?.Invoke(BootStage.UpdatingResources, s, 0.3f, 0, 0, 0, 0);
            };
            Action<int, int, long, long> progress = (cur, total, curBytes, totalBytes) =>
            {
                Debug.Log(LogPrefix + "[YooAsset] 下载进度 " + cur + "/" + total + " (" + curBytes + "/" + totalBytes + " B)");
                float ratio = totalBytes > 0
                    ? (float)((double)curBytes / totalBytes)
                    : (total > 0 ? (float)cur / total : 0f);
                reportProgress?.Invoke(
                    BootStage.DownloadingResources,
                    "Downloading resources...",
                    0.3f + 0.35f * Mathf.Clamp01(ratio),
                    cur,
                    total,
                    curBytes,
                    totalBytes);
            };

            EPlayMode mode = YooAssetPatchPipeline.ResolvePlayMode(config);
            try
            {
                return await YooAssetPatchPipeline.InitializeAndUpdateAsync(
                    config, stage, progress, isVersionAllowed, cancellationToken);
            }
            catch (QuarantinedPatchException quarantined)
            {
                emitTelemetry?.Invoke(new BootTelemetryEvent(
                    BootTelemetryEventKind.QuarantinedSkip,
                    getElapsedMs(),
                    resolvedPackageName,
                    target: target,
                    motherId: motherId,
                    mode: "Builtin",
                    version: quarantined.PackageVersion,
                    reason: coldStartReason,
                    quarantinedCount: quarantinedCount,
                    ledgerCorrupted: ledgerCorrupted,
                    forcedBuiltin: forcedBuiltin));
                Debug.LogWarning(LogPrefix + "QUARANTINED_SKIP version=" + quarantined.PackageVersion
                    + " reason=" + coldStartReason);
            }
            catch (Exception primaryError) when (!(primaryError is OperationCanceledException)
                && mode == EPlayMode.HostPlayMode)
            {
                bool fallbackDistinct = !string.IsNullOrWhiteSpace(config.FallbackHostServerUrl)
                    && !string.Equals(
                        config.FallbackHostServerUrl.Trim().TrimEnd('/'),
                        config.HostServerUrl.Trim().TrimEnd('/'),
                        StringComparison.Ordinal);
                if (!fallbackDistinct)
                {
                    emitTelemetry?.Invoke(new BootTelemetryEvent(
                        BootTelemetryEventKind.ResourceUpdateFallback,
                        getElapsedMs(),
                        resolvedPackageName,
                        target: target,
                        motherId: motherId,
                        mode: "Builtin",
                        reason: "PrimaryFailedNoBackup",
                        detail: primaryError.Message,
                        quarantinedCount: quarantinedCount,
                        ledgerCorrupted: ledgerCorrupted,
                        forcedBuiltin: forcedBuiltin));
                    Debug.LogWarning(LogPrefix + "主站更新失败（未配置独立备用站），切回内置资源包：" + primaryError.Message);
                }
                else
                {
                    Debug.LogWarning(LogPrefix + "主站更新失败，重试备用站：" + primaryError.Message);
                    try
                    {
                        return await YooAssetPatchPipeline.RestartAsync(
                            resolvedPackageName, stage, cancellationToken, config.FallbackHostServerUrl, isVersionAllowed);
                    }
                    catch (QuarantinedPatchException quarantined)
                    {
                        emitTelemetry?.Invoke(new BootTelemetryEvent(
                            BootTelemetryEventKind.QuarantinedSkip,
                            getElapsedMs(),
                            resolvedPackageName,
                            target: target,
                            motherId: motherId,
                            mode: "Builtin",
                            version: quarantined.PackageVersion,
                            reason: coldStartReason,
                            quarantinedCount: quarantinedCount,
                            ledgerCorrupted: ledgerCorrupted,
                            forcedBuiltin: forcedBuiltin));
                        Debug.LogWarning(LogPrefix + "QUARANTINED_SKIP version=" + quarantined.PackageVersion
                            + " reason=" + coldStartReason);
                    }
                    catch (Exception backupError) when (!(backupError is OperationCanceledException))
                    {
                        emitTelemetry?.Invoke(new BootTelemetryEvent(
                            BootTelemetryEventKind.ResourceUpdateFallback,
                            getElapsedMs(),
                            resolvedPackageName,
                            target: target,
                            motherId: motherId,
                            mode: "Builtin",
                            reason: "PrimaryAndBackupFailed",
                            detail: backupError.Message,
                            quarantinedCount: quarantinedCount,
                            ledgerCorrupted: ledgerCorrupted,
                            forcedBuiltin: forcedBuiltin));
                        Debug.LogWarning(LogPrefix + "备用站更新失败，切回内置资源包：" + backupError.Message);
                    }
                }
            }

            // 纯母包只有 BootScene。丢弃远端清单后必须重新挂载内置场景包。
            try
            {
                return await YooAssetPatchPipeline.RestartAsync(resolvedPackageName, stage, cancellationToken);
            }
            catch (Exception offlineError) when (!(offlineError is OperationCanceledException))
            {
                Debug.LogError(LogPrefix + "内置资源包初始化失败：" + offlineError.Message);
                throw;
            }
        }

        private async Task FailStopAsync(string reason, bool allowRetry = false)
        {
            long elapsedMs = GetElapsedMs();
            EmitTelemetry(new BootTelemetryEvent(
                BootTelemetryEventKind.BootFailed,
                elapsedMs,
                string.IsNullOrWhiteSpace(packageName) ? HotUpdatePackage.DefaultPackageName : packageName.Trim(),
                reason: allowRetry ? "RetryableFailure" : "FatalFailure",
                detail: reason));
            Debug.LogError(LogPrefix + "TELEMETRY_SUMMARY status=Failed elapsedMs=" + elapsedMs
                + " allowRetry=" + allowRetry
                + " events=" + GetRecentTelemetryCount());
            Debug.LogError(LogPrefix + "BOOT_ABORT " + reason);
            var snapshot = new BootProgressSnapshot(
                BootStage.Failed,
                "Startup failed",
                0f,
                errorMessage: reason,
                canRetry: allowRetry);
            ProgressChanged?.Invoke(snapshot);
            if (_progressView != null)
            {
                Action? retryAction = allowRetry ? RetryBoot : (Action?)null;
                _progressView.OnFailure(reason, retryAction);
            }

            await Task.CompletedTask;
            if (allowRetry)
            {
                return;
            }
#if !UNITY_EDITOR
            // 真机 / 构建 Player：以非零退出码结束进程，下次冷启动由健康账本裁决回退内置。
            Application.Quit(1);
#endif
        }

        private async void RetryBoot()
        {
            if (_bootCts == null || _bootCts.IsCancellationRequested)
            {
                return;
            }

            CancellationToken token = _bootCts.Token;
            ReportProgress(BootStage.ColdStartGuard, "Retrying startup...", 0.05f);
            bool keepAliveForRetry = false;
            try
            {
                await RunBootSequenceAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                bool irreversible = ex is HotUpdateActivationException;
                keepAliveForRetry = allowInteractiveRetry && !irreversible;
                await FailStopAsync("启动重试失败：" + ex, allowRetry: keepAliveForRetry);
            }
            finally
            {
                if (!keepAliveForRetry && this != null && gameObject != null)
                {
                    Destroy(gameObject);
                }
            }
        }

        private void EnsureProgressView()
        {
            if (_progressView != null)
            {
                return;
            }

            MonoBehaviour[] candidates = GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < candidates.Length; i++)
            {
                if (candidates[i] is IBootProgressView found)
                {
                    _progressView = found;
                    return;
                }
            }

            if (showDefaultOverlay && Application.isPlaying)
            {
                _progressView = gameObject.AddComponent<BootStatusOverlay>();
            }
        }

        private void EnsureTelemetrySink()
        {
            if (_telemetrySink != null)
            {
                return;
            }

            MonoBehaviour[] candidates = GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < candidates.Length; i++)
            {
                if (candidates[i] is IBootTelemetrySink found)
                {
                    _telemetrySink = found;
                    return;
                }
            }
        }

        private long GetElapsedMs()
        {
            return _bootTimer != null ? _bootTimer.ElapsedMilliseconds : 0L;
        }

        private static int GetRecentTelemetryCount()
        {
            lock (TelemetryLock)
            {
                return RecentTelemetry.Count;
            }
        }

        public static void PublishTelemetry(in BootTelemetryEvent telemetryEvent, IBootTelemetrySink? sink = null)
        {
            lock (TelemetryLock)
            {
                if (RecentTelemetry.Count >= MaxTelemetryHistory)
                {
                    RecentTelemetry.RemoveAt(0);
                }

                RecentTelemetry.Add(telemetryEvent);
            }

            try
            {
                sink?.Record(in telemetryEvent);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogPrefix + "IBootTelemetrySink.Record 抛出异常（已吞并避免阻断启动）：" + ex.Message);
            }

            try
            {
                TelemetryEmitted?.Invoke(telemetryEvent);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogPrefix + "TelemetryEmitted 回调抛出异常（已吞并避免阻断启动）：" + ex.Message);
            }
        }

        private void EnsureDiagnosticsLog()
        {
            if (_diagnosticsLog != null)
            {
                return;
            }

            string persistentRoot = Application.persistentDataPath;
            if (!string.IsNullOrWhiteSpace(persistentRoot))
            {
                _diagnosticsLog = new BootDiagnosticsLog(Path.Combine(persistentRoot, "aifw-boot", "v1", "logs"));
            }
        }

        private void EmitTelemetry(BootTelemetryEvent telemetryEvent)
        {
            _diagnosticsLog?.WriteTelemetry(
                telemetryEvent.Kind.ToString(),
                telemetryEvent.ElapsedMs,
                telemetryEvent.PackageName,
                telemetryEvent.Target,
                telemetryEvent.MotherId,
                telemetryEvent.Mode,
                telemetryEvent.Version,
                telemetryEvent.Reason,
                telemetryEvent.QuarantinedCount,
                telemetryEvent.LedgerCorrupted,
                telemetryEvent.ForcedBuiltin,
                telemetryEvent.Detail);
            PublishTelemetry(in telemetryEvent, _telemetrySink);
        }

        private void ReportProgress(BootStage stage, string statusText, float progress01)
        {
            ReportProgress(stage, statusText, progress01, 0, 0, 0, 0);
        }

        private void ReportProgress(
            BootStage stage,
            string statusText,
            float progress01,
            int downloadedCount,
            int totalDownloadCount,
            long downloadedBytes,
            long totalDownloadBytes)
        {
            var snapshot = new BootProgressSnapshot(
                stage,
                statusText,
                progress01,
                downloadedCount,
                totalDownloadCount,
                downloadedBytes,
                totalDownloadBytes);
            _progressView?.OnProgress(in snapshot);
            ProgressChanged?.Invoke(snapshot);
        }

        private YooAssetBootConfig BuildBootConfig()
        {
            string[] args = ResolveBootArguments();
            if (Array.IndexOf(args, NoHotUpdateArg) >= 0)
            {
                return new YooAssetBootConfig { PlayMode = BootPlayMode.Offline, PackageName = packageName };
            }
            string resolvedHost = ReadArgValue(args, "-aifw-host-url") ?? hostServerUrl;
            string resolvedFallback = ReadArgValue(args, "-aifw-fallback-url") ?? fallbackHostServerUrl;
            BootPlayMode resolvedMode = playMode;

            string? modeArg = ReadArgValue(args, "-aifw-play-mode");
            if (!string.IsNullOrWhiteSpace(modeArg))
            {
                resolvedMode = ParsePlayMode(modeArg!, resolvedMode);
            }
            else if (!string.IsNullOrWhiteSpace(resolvedHost) && resolvedMode == BootPlayMode.Auto)
            {
                resolvedMode = BootPlayMode.Host;
            }

            return new YooAssetBootConfig
            {
                PlayMode = resolvedMode,
                PackageName = string.IsNullOrWhiteSpace(packageName)
                    ? HotUpdatePackage.DefaultPackageName
                    : packageName,
                HostServerUrl = resolvedHost,
                FallbackHostServerUrl = resolvedFallback
            };
        }

        internal static string[] ResolveBootArguments()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD || AIFW_ALLOW_BOOT_DEBUG_ARGS
            string[] cliArgs = Environment.GetCommandLineArgs();
            string persistentRoot = Application.persistentDataPath;
            if (string.IsNullOrWhiteSpace(persistentRoot))
            {
                return cliArgs;
            }

            string argsFile = Path.Combine(persistentRoot, "aifw-boot", "v1", "boot-args.txt");
            if (!File.Exists(argsFile))
            {
                return cliArgs;
            }

            try
            {
                string[] lines = File.ReadAllLines(argsFile);
                var combined = new System.Collections.Generic.List<string>(cliArgs.Length + lines.Length * 2);
                combined.AddRange(cliArgs);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int j = 0; j < parts.Length; j++)
                    {
                        combined.Add(parts[j]);
                    }
                }

                return combined.ToArray();
            }
            catch (Exception)
            {
                return cliArgs;
            }
#else
            // 商业正式包默认关闭 CLI 与 boot-args.txt 覆盖入口，防止运行期劫持更新源或注入本地补丁。
            return Array.Empty<string>();
#endif
        }

        private static string? ReadArgValue(string[] args, string flag)
        {
            int index = Array.IndexOf(args, flag);
            if (index >= 0 && index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return args[index + 1].Trim();
            }

            return null;
        }

        private static BootPlayMode ParsePlayMode(string value, BootPlayMode fallback)
        {
            switch (value.Trim().ToLowerInvariant())
            {
                case "auto":
                    return BootPlayMode.Auto;
                case "editor":
                case "editorsimulate":
                    return BootPlayMode.EditorSimulate;
                case "offline":
                    return BootPlayMode.Offline;
                case "host":
                    return BootPlayMode.Host;
                case "web":
                    return BootPlayMode.Web;
                default:
                    return fallback;
            }
        }
    }
}
