#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HybridCLR;
using UnityEngine;
using UnityEngine.Networking;
using YooAsset;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// 热更激活已在不可逆边界（第一次注入 AOT 元数据之后）失败。
    /// 调用方不得清除已落盘的 <c>Pending</c>，也不得在同一进程内重试加载其他程序集；
    /// 下次冷启动时 <see cref="BootHealthGuard.BeginColdStart"/> 会据此隔离该补丁并回退内置副本。
    /// </summary>
    public sealed class HotUpdateActivationException : Exception
    {
        public HotUpdateActivationException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// 一次冷启动内由 <see cref="BootController"/> 传给 <see cref="HybridClrAssemblyLoader"/> 的激活上下文：
    /// 预校验失败隔离、激活前原子落盘 Pending、健康提交与结构化探针日志。
    /// </summary>
    public sealed class HotUpdateActivationContext
    {
        /// <summary>
        /// 是否强制只运行内置包（冷启动裁决为 <c>ForceBuiltinOnly</c>、或命令行 <c>-aifw-no-hot-update</c>）。
        /// 为 true 时只使用母包锚点，不做远端下载与激活记账。
        /// </summary>
        public bool ForceBuiltinOnly { get; set; }

        /// <summary>子进程调试覆盖：无本地调试补丁时直接使用母包锚点（不回落 YooAsset）。</summary>
        public bool ForceMotherAnchor { get; set; }

        /// <summary>本次 YooAsset 更新是否来自远端（HostPlayMode），仅在为 true 时尝试从 YooAsset 加载远端候选热更包。</summary>
        public bool IsRemoteUpdate { get; set; }

        /// <summary>远端 YooAsset 协商得到的资源包版本号（用于候选补丁版本一致性校验与预校验失败隔离）。</summary>
        public string? RemotePackageVersion { get; set; }

        /// <summary>主流程已读取并校验过的母包锚点；为 null 时加载器按需从 <c>StreamingAssets/HotUpdate/</c> 读取。</summary>
        public LoadedHotUpdateBundle? PreloadedMotherAnchor { get; set; }

        /// <summary>本地调试补丁目录（等价于命令行 <c>-aifw-hot-update-dir</c>）。</summary>
        public string? OverrideDirectory { get; set; }

        /// <summary>热更入口程序集名（必须由产品显式配置）。</summary>
        public string EntryAssemblyName { get; set; } = string.Empty;

        /// <summary>热更入口类全名（必须由产品显式配置）。</summary>
        public string EntryTypeName { get; set; } = string.Empty;

        /// <summary>热更入口静态异步方法名；留空时使用 <see cref="HotUpdatePackage.EntryMethodName"/>。</summary>
        public string EntryMethodName { get; set; } = HotUpdatePackage.EntryMethodName;

        /// <summary>是否强制校验候选补丁发布者 RSA-SHA256 签名。</summary>
        public bool RequirePublisherSignature { get; set; }

        /// <summary>母包内置受信任发布者公钥列表。</summary>
        public IReadOnlyList<HotUpdateTrustedKey>? TrustedPublicKeys { get; set; }

        /// <summary>冷启动健康裁决原因（透传至版本化启动交接 JSON）。</summary>
        public string ColdStartReason { get; set; } = "Normal";

        /// <summary>当前隔离版本数（透传至版本化启动交接 JSON）。</summary>
        public int QuarantinedCount { get; set; }

        /// <summary>健康账本是否检测到损坏并处于降级模式（透传至版本化启动交接 JSON）。</summary>
        public bool LedgerCorrupted { get; set; }

        /// <summary>结构化探针日志回显（默认写到 <see cref="Debug.Log"/>）。</summary>
        public Action<string>? OnProbe { get; set; }

        /// <summary>启动阶段与进度回调（阶段、状态文案、0..1 进度）。</summary>
        public Action<BootStage, string, float>? OnStage { get; set; }

        /// <summary>远端候选预校验失败（尚未注入任何 AOT 元数据、尚未加载任何程序集）时调用，用于隔离该版本。</summary>
        public Action<BootPatchIdentity>? OnPreloadFailed { get; set; }

        /// <summary>远端补丁即将开始不可逆激活时调用（必须先完成 Pending 原子落盘）。内置启动不调用。</summary>
        public Action<BootPatchIdentity, string>? OnBeginActivation { get; set; }

        /// <summary>热更入口报告健康时调用；<c>isBuiltin</c> 为是否内置启动，<c>attemptId</c> 为本次激活尝试 ID。</summary>
        public Action<bool, BootPatchIdentity, string?>? OnCommitHealthy { get; set; }
    }

    /// <summary>
    /// HybridCLR 热更程序集两阶段加载与反射启动器（严格先全量预校验，再不可逆注入与加载）：
    /// 1. 从 <c>StreamingAssets/HotUpdate/</c> 读取并校验母包锚点（全部 AOT 元数据 + 有序内置热更 DLL）；
    /// 2. 非强制内置时：优先本地调试补丁，否则（远端模式）从 YooAsset 预校验候选补丁。
    ///    远端候选预校验失败时此时尚未注入任何 AOT 元数据，隔离该版本并切回内置资源包与母包锚点；
    /// 3. 远端激活前先原子落盘 Pending，再逐个注入母包锚点的 AOT 元数据，按拓扑序加载全部热更 DLL；
    /// 4. 反射调用产品配置的热更入口静态异步方法（5 个参数）移交控制权，
    ///    健康提交通过 <c>commitHealthy</c> 回调回传。
    /// </summary>
    public static class HybridClrAssemblyLoader
    {
        public const string NoHotUpdateArg = "-aifw-no-hot-update";
        public const string HotUpdateDirArg = "-aifw-hot-update-dir";
        public const string SimulateActivationCrashArg = "-aifw-simulate-activation-crash";

        public static Task LoadAndStartAsync(
            ResourcePackage? package,
            string packageName,
            string nextScene,
            bool useYooAsset,
            HotUpdateActivationContext? context = null,
            CancellationToken cancellationToken = default)
        {
            return LoadAndStartCoreAsync(
                package,
                packageName,
                nextScene,
                useYooAsset,
                context ?? new HotUpdateActivationContext(),
                cancellationToken);
        }

        private static async Task LoadAndStartCoreAsync(
            ResourcePackage? package,
            string packageName,
            string nextScene,
            bool useYooAsset,
            HotUpdateActivationContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string resolvedPackageName = string.IsNullOrWhiteSpace(packageName)
                ? HotUpdatePackage.DefaultPackageName
                : packageName.Trim();
            string resolvedNextScene = string.IsNullOrWhiteSpace(nextScene) ? string.Empty : nextScene.Trim();

#if ENABLE_IL2CPP && !UNITY_EDITOR
            string[] arguments = BootController.ResolveBootArguments();
            bool forceBuiltinOnly = context.ForceBuiltinOnly || Array.IndexOf(arguments, NoHotUpdateArg) >= 0;
#if DEVELOPMENT_BUILD || AIFW_ALLOW_BOOT_DEBUG_ARGS
            bool simulateActivationCrash = Array.IndexOf(arguments, SimulateActivationCrashArg) >= 0;
            string? overrideDirectory = ResolveOverrideDirectory(arguments) ?? context.OverrideDirectory;
#else
            bool simulateActivationCrash = false;
            string? overrideDirectory = null;
#endif

            // ---- 阶段一：只读校验，不注入任何 AOT 元数据、不加载任何程序集 ----
            LoadedHotUpdateBundle motherAnchor = context.PreloadedMotherAnchor
                ?? await HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(ReadStreamingAssetsBytesAsync, cancellationToken);
            BootPatchIdentity builtinIdentity = new BootPatchIdentity(
                motherAnchor.Manifest.Target,
                motherAnchor.Manifest.MotherId,
                motherAnchor.Manifest.Version,
                motherAnchor.Manifest.BundleDigest);

            LoadedHotUpdateBundle? remoteCandidate = null;
            if (!forceBuiltinOnly && !context.ForceMotherAnchor)
            {
                string? local = string.IsNullOrWhiteSpace(overrideDirectory) ? null : overrideDirectory;
                if (local != null)
                {
                    try
                    {
                        LoadedHotUpdateBundle localBundle = HotUpdatePackage.ReadBundle(local!, readAotPayloads: false);
                        HotUpdatePackage.ValidateCandidateAgainstMother(
                            motherAnchor.Manifest,
                            localBundle.Manifest,
                            localBundle.Manifest.Version);
                        remoteCandidate = localBundle;
                        Debug.Log("[HybridCLR] 本地调试补丁校验通过：" + local + " (v" + remoteCandidate.Manifest.Version + ")");
                    }
                    catch (Exception e) when (!(e is OperationCanceledException))
                    {
                        Debug.LogWarning("[HybridCLR] 本地调试补丁无效，改用内置母包锚点：" + e.Message);
                    }
                }
                else if (useYooAsset && context.IsRemoteUpdate && package != null && package.PackageValid)
                {
                    string expectedVersion = string.IsNullOrWhiteSpace(context.RemotePackageVersion)
                        ? motherAnchor.Manifest.Version
                        : context.RemotePackageVersion!.Trim();
                    try
                    {
                        remoteCandidate = await HotUpdatePackage.ReadAndVerifyCandidateAsync(
                            motherAnchor.Manifest,
                            expectedVersion,
                            (relativePath, ct) => ReadYooAssetBytesAsync(package, relativePath, ct),
                            cancellationToken,
                            context.TrustedPublicKeys,
                            context.RequirePublisherSignature);
                        Debug.Log("[HybridCLR] YooAsset 候选补丁预校验通过：v" + remoteCandidate.Manifest.Version);
                    }
                    catch (Exception e) when (!(e is OperationCanceledException))
                    {
                        // 此时尚未注入任何 AOT 元数据、尚未 Assembly.Load：可安全隔离该远端版本并切回内置资源包。
                        BootPatchIdentity failedIdentity = new BootPatchIdentity(
                            motherAnchor.Manifest.Target,
                            motherAnchor.Manifest.MotherId,
                            expectedVersion,
                            "preload-failed:" + e.GetType().Name);
                        if (context.OnPreloadFailed != null)
                        {
                            try
                            {
                                context.OnPreloadFailed(failedIdentity);
                            }
                            catch (Exception quarantineError) when (!(quarantineError is OperationCanceledException))
                            {
                                Debug.LogError("[HybridCLR] 记录预校验失败隔离账本异常（继续切回内置包）：" + quarantineError.Message);
                            }
                        }

                        Debug.LogWarning("[HybridCLR] 候选补丁预校验失败（v" + expectedVersion + "），隔离并切回内置资源包（OfflinePlayMode）：" + e.Message);
                        bool resourceSwitched = true;
                        try
                        {
                            await YooAssetPatchPipeline.RestartAsync(
                                resolvedPackageName,
                                stage => Debug.Log("[AIFramework/Boot] [YooAsset] " + stage),
                                cancellationToken,
                                backupHost: null);
                        }
                        catch (Exception switchError) when (!(switchError is OperationCanceledException))
                        {
                            // 无法切回内置资源包时拒绝继续：此时尚未注入任何 AOT 元数据，直接失败退出由下次冷启动恢复。
                            resourceSwitched = false;
                            Debug.LogError("[HybridCLR] 切回内置资源包失败，停止本次启动：" + switchError.Message);
                        }

                        if (!resourceSwitched)
                        {
                            throw new InvalidOperationException(
                                "候选补丁预校验失败且无法切回内置资源包，已中止启动。", e);
                        }

                        remoteCandidate = null;
                    }
                }
            }

            bool isBuiltin = remoteCandidate == null;
            LoadedHotUpdateBundle activeBundle = remoteCandidate ?? motherAnchor;
            BootPatchIdentity activeIdentity = isBuiltin
                ? builtinIdentity
                : new BootPatchIdentity(
                    activeBundle.Manifest.Target,
                    activeBundle.Manifest.MotherId,
                    activeBundle.Manifest.Version,
                    activeBundle.Manifest.BundleDigest);

            // ---- 阶段二：不可逆激活（远端必须先落盘 Pending）----
            string? attemptId = null;
            if (!isBuiltin)
            {
                attemptId = Guid.NewGuid().ToString("N");
                if (context.OnBeginActivation != null)
                {
                    // 必须在第一次 RuntimeApi.LoadMetadataForAOTAssembly 之前同步原子落盘 Pending；
                    // 落盘失败时立刻向上抛出，此时尚未注入任何元数据。
                    context.OnBeginActivation(activeIdentity, attemptId);
                }
            }

            Action commitHealthy = () =>
            {
                if (context.OnCommitHealthy != null)
                {
                    context.OnCommitHealthy(isBuiltin, activeIdentity, attemptId);
                }
            };

            bool activationStarted = false;
            try
            {
                context.OnStage?.Invoke(BootStage.LoadingAssemblies, "Loading AOT metadata...", 0.76f);
                for (int i = 0; i < motherAnchor.AotPayloads.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AotAssemblyPayload aotPayload = motherAnchor.AotPayloads[i];
                    activationStarted = true;
                    LoadImageErrorCode code = RuntimeApi.LoadMetadataForAOTAssembly(aotPayload.Bytes, HomologousImageMode.SuperSet);
                    if (code != LoadImageErrorCode.OK && code != LoadImageErrorCode.HOMOLOGOUS_ASSEMBLY_HAS_LOADED)
                    {
                        throw new InvalidOperationException("AOT 元数据加载失败：" + aotPayload.FileName + " (" + code + ")");
                    }
                }

                context.OnStage?.Invoke(BootStage.LoadingAssemblies, "Loading hot-update modules...", 0.84f);
                for (int i = 0; i < activeBundle.Assemblies.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    HotUpdateAssemblyPayload assemblyPayload = activeBundle.Assemblies[i];
                    activationStarted = true;
                    Assembly loaded = Assembly.Load(assemblyPayload.Bytes);
                    if (!string.Equals(loaded.GetName().Name, assemblyPayload.AssemblyName, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("加载后的热更程序集名称不匹配：" + loaded.GetName().Name);
                    }
                }

                Debug.Log("[HybridCLR] 热更程序集加载完成 v" + activeBundle.Manifest.Version
                    + "（" + (isBuiltin ? "内置母包锚点" : "远端/调试补丁") + "，共 "
                    + activeBundle.Assemblies.Count + " 个程序集）。");

                if (!isBuiltin && simulateActivationCrash)
                {
                    // 仅用于 06B-2 端到端故障矩阵验收：Pending 已落盘且已越过不可逆边界，在 commitHealthy 前模拟激活崩溃。
                    throw new InvalidOperationException("Simulated activation crash for anti-brick verification");
                }

                context.OnStage?.Invoke(BootStage.EnteringScene, "Loading " + resolvedNextScene + "...", 0.92f);
                string bootHandoffJson = BuildBootHandoffJson(
                    activeIdentity,
                    isBuiltin ? "Builtin" : "Remote",
                    forceBuiltinOnly,
                    context.ColdStartReason,
                    context.QuarantinedCount,
                    context.LedgerCorrupted,
                    attemptId);
                await InvokeHotUpdateEntryCoreAsync(
                    context,
                    resolvedPackageName,
                    resolvedNextScene,
                    useYooAsset,
                    commitHealthy,
                    bootHandoffJson,
                    cancellationToken);
            }
            catch (Exception e) when (activationStarted && !(e is OperationCanceledException))
            {
                // 不可逆边界已越过：严禁清除 Pending、严禁同进程重试其他程序集。
                throw new HotUpdateActivationException(
                    "热更激活失败（" + (isBuiltin ? "内置" : "远端") + " v" + activeBundle.Manifest.Version
                    + "，target=" + activeIdentity.Target + "，motherId=" + activeIdentity.MotherId
                    + "，attemptId=" + (attemptId ?? "<builtin>") + "）：" + e.Message,
                    e);
            }
#else
            BootPatchIdentity editorIdentity = CreateEditorPlaceholderIdentity();
            Action commitHealthy = () =>
            {
                if (context.OnCommitHealthy != null)
                {
                    // 编辑器 / Mono 模式没有母包锚点，使用占位身份仅用于探针输出。
                    context.OnCommitHealthy(true, editorIdentity, null);
                }
            };

            string bootHandoffJson = BuildBootHandoffJson(
                editorIdentity,
                "Editor",
                context.ForceBuiltinOnly,
                context.ColdStartReason,
                context.QuarantinedCount,
                context.LedgerCorrupted,
                null);
            await InvokeHotUpdateEntryCoreAsync(
                context,
                resolvedPackageName,
                resolvedNextScene,
                useYooAsset,
                commitHealthy,
                bootHandoffJson,
                cancellationToken);
#endif
        }

        /// <summary>
        /// 统一的热更入口反射调用与严格契约校验（Editor 与 IL2CPP 共享同一份实现）：
        /// 校验精确 6 参数类型、Task 返回类型、一次性健康提交保护，并在入口返回后强断言已触发 commitHealthy。
        /// </summary>
        internal static async Task InvokeHotUpdateEntryCoreAsync(
            HotUpdateActivationContext context,
            string packageName,
            string nextScene,
            bool useYooAsset,
            Action commitHealthy,
            string bootHandoffJson,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(context.EntryAssemblyName) || string.IsNullOrWhiteSpace(context.EntryTypeName))
            {
                throw new InvalidOperationException("未配置热更入口程序集名或入口类型全名（EntryAssemblyName / EntryTypeName）。");
            }

            string assemblyName = context.EntryAssemblyName.Trim();
            string typeName = context.EntryTypeName.Trim();
            string methodName = string.IsNullOrWhiteSpace(context.EntryMethodName)
                ? HotUpdatePackage.EntryMethodName
                : context.EntryMethodName.Trim();

            Assembly entryAssembly = FindLoadedAssembly(assemblyName)
                ?? throw new InvalidOperationException("找不到已加载的热更入口程序集：" + assemblyName + "。");

            Type entryType = entryAssembly.GetType(typeName, throwOnError: true)!;
            MethodInfo startMethod = entryType.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(typeName, methodName);

            ValidateEntrySignature(startMethod, typeName, methodName);

            int committedFlag = 0;
            Action oneShotCommit = () =>
            {
                if (Interlocked.Exchange(ref committedFlag, 1) != 0)
                {
                    return;
                }

                commitHealthy();
            };

            object? result = startMethod.Invoke(null, new object?[]
            {
                packageName,
                nextScene,
                useYooAsset,
                oneShotCommit,
                cancellationToken,
                bootHandoffJson
            });

            if (result is not Task entryTask)
            {
                throw new InvalidOperationException("热更入口 " + typeName + "." + methodName + " 返回了空 Task 或非 Task 对象。");
            }

            await entryTask;

            if (Volatile.Read(ref committedFlag) == 0)
            {
                throw new InvalidOperationException(
                    "热更入口 " + typeName + "." + methodName + " 已返回完成，但未调用 commitHealthy 提交健康状态。");
            }
        }

        internal static void ValidateEntrySignature(MethodInfo startMethod, string typeName, string methodName)
        {
            if (!typeof(Task).IsAssignableFrom(startMethod.ReturnType))
            {
                throw new MissingMethodException(
                    "热更入口返回类型非法：" + typeName + "." + methodName + " 必须返回 System.Threading.Tasks.Task，实际为 " + startMethod.ReturnType.FullName + "。");
            }

            ParameterInfo[] parameters = startMethod.GetParameters();
            if (parameters.Length != 6
                || parameters[0].ParameterType != typeof(string)
                || parameters[1].ParameterType != typeof(string)
                || parameters[2].ParameterType != typeof(bool)
                || parameters[3].ParameterType != typeof(Action)
                || parameters[4].ParameterType != typeof(CancellationToken)
                || parameters[5].ParameterType != typeof(string))
            {
                throw new MissingMethodException(
                    "热更入口签名不匹配：期望 (string, string, bool, Action?, CancellationToken, string)，实际参数个数=" + parameters.Length + "。");
            }
        }

        internal static string BuildBootHandoffJson(
            BootPatchIdentity identity,
            string mode,
            bool forcedBuiltin,
            string reason,
            int quarantinedCount,
            bool ledgerCorrupted,
            string? attemptId)
        {
            return "{"
                + "\"schemaVersion\":1,"
                + "\"target\":\"" + EscapeJson(identity.Target) + "\","
                + "\"motherId\":\"" + EscapeJson(identity.MotherId) + "\","
                + "\"mode\":\"" + EscapeJson(mode) + "\","
                + "\"version\":\"" + EscapeJson(identity.PackageVersion) + "\","
                + "\"forcedBuiltin\":" + (forcedBuiltin ? "true" : "false") + ","
                + "\"reason\":\"" + EscapeJson(reason) + "\","
                + "\"quarantinedCount\":" + quarantinedCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
                + "\"ledgerCorrupted\":" + (ledgerCorrupted ? "true" : "false") + ","
                + "\"attemptId\":\"" + EscapeJson(attemptId ?? string.Empty) + "\""
                + "}";
        }

        private static string EscapeJson(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value!.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR
        internal static Task<byte[]> ReadStreamingAssetsBytesAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string cleanRelative = relativePath.TrimStart('/');
            string streamingPath = Path.Combine(
                Application.streamingAssetsPath,
                cleanRelative.Replace('/', Path.DirectorySeparatorChar));

            if (streamingPath.Contains("://", StringComparison.Ordinal))
            {
                // Android APK 内为 jar:file:// 地址，只能通过 UnityWebRequest 读取。
                return ReadWebRequestBytesAsync(streamingPath, cleanRelative, cancellationToken);
            }

            if (!File.Exists(streamingPath))
            {
                return Task.FromException<byte[]>(new FileNotFoundException("找不到热更文件：" + streamingPath, streamingPath));
            }

            try
            {
                return Task.FromResult(File.ReadAllBytes(streamingPath));
            }
            catch (Exception e)
            {
                return Task.FromException<byte[]>(e);
            }
        }

        private static async Task<byte[]> ReadWebRequestBytesAsync(
            string streamingPath,
            string relativePath,
            CancellationToken cancellationToken)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(streamingPath))
            {
                var op = request.SendWebRequest();
                var tcs = new TaskCompletionSource<byte[]>();
                using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
                {
                    op.completed += _ =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            tcs.TrySetCanceled(cancellationToken);
                            return;
                        }

                        if (request.result != UnityWebRequest.Result.Success)
                        {
                            tcs.TrySetException(new FileNotFoundException(
                                "无法读取热更文件 " + relativePath + "：" + request.error, streamingPath));
                            return;
                        }

                        tcs.TrySetResult(request.downloadHandler?.data ?? Array.Empty<byte>());
                    };

                    return await tcs.Task;
                }
            }
        }

        private static async Task<byte[]> ReadYooAssetBytesAsync(
            ResourcePackage package,
            string relativePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string cleanRelative = relativePath.TrimStart('/');
            string? location = ResolveYooAssetLocation(package, cleanRelative);
            if (location == null)
            {
                throw new FileNotFoundException("资源包缺少热更文件：" + relativePath);
            }

            // DefaultPackage 使用 ScriptableBuildPipeline（AssetBundle），.json / .bytes 以 TextAsset 打包；
            // 若调用方使用 RawFileBuildPipeline，则自动回退到 LoadRawFileAsync。
            AssetHandle assetHandle = package.LoadAssetAsync<TextAsset>(location);
            try
            {
                await assetHandle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (assetHandle.Status == EOperationStatus.Succeed)
                {
                    TextAsset? textAsset = assetHandle.GetAssetObject<TextAsset>();
                    if (textAsset != null && textAsset.bytes != null && textAsset.bytes.Length > 0)
                    {
                        return textAsset.bytes;
                    }
                }
            }
            finally
            {
                assetHandle.Release();
            }

            RawFileHandle rawHandle = package.LoadRawFileAsync(location);
            try
            {
                await rawHandle.Task;
                cancellationToken.ThrowIfCancellationRequested();
                if (rawHandle.Status == EOperationStatus.Succeed)
                {
                    byte[] data = rawHandle.GetRawFileData();
                    if (data != null && data.Length > 0)
                    {
                        return data;
                    }
                }
            }
            finally
            {
                rawHandle.Release();
            }

            throw new FileNotFoundException("资源包缺少热更文件：" + relativePath);
        }

        private static string? ResolveYooAssetLocation(ResourcePackage package, string relativePath)
        {
            string shortAddress = Path.GetFileNameWithoutExtension(relativePath);
            if (!string.IsNullOrEmpty(shortAddress) && package.CheckLocationValid(shortAddress))
            {
                return shortAddress;
            }

            if (package.CheckLocationValid(relativePath))
            {
                return relativePath;
            }

            return null;
        }

#if DEVELOPMENT_BUILD || AIFW_ALLOW_BOOT_DEBUG_ARGS
        private static string? ResolveOverrideDirectory(string[] arguments)
        {
            int index = Array.IndexOf(arguments, HotUpdateDirArg);
            if (index >= 0 && index + 1 < arguments.Length && !string.IsNullOrWhiteSpace(arguments[index + 1]))
            {
                return Path.GetFullPath(arguments[index + 1]);
            }

            return null;
        }
#endif
#else
        private static BootPatchIdentity CreateEditorPlaceholderIdentity()
        {
            string target = Application.platform == RuntimePlatform.Android
                ? HotUpdateTarget.AndroidArm64
                : HotUpdateTarget.Windows64;
            return new BootPatchIdentity(target, "editor-simulate", "0.0.0", "editor-simulate");
        }
#endif

        private static Assembly? FindLoadedAssembly(string assemblyName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                if (string.Equals(assemblies[i].GetName().Name, assemblyName, StringComparison.Ordinal))
                {
                    return assemblies[i];
                }
            }

            return null;
        }
    }
}
