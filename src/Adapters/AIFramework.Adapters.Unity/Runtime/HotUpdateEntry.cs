#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Http;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Services;
using AIFramework.Core.Cqe;
using AIFramework.Core.Services;
using UnityEngine;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 热更层唯一运行入口（位于可热更的 <c>AIFramework.Adapters.Unity</c> 程序集）：
    /// AOT 壳完成 YooAsset 更新与 HybridCLR DLL 加载后，通过反射调用 <see cref="StartAsync"/>。
    /// </summary>
    public static class HotUpdateEntry
    {
        public const string Version = "0.2.0";

        public static string Describe()
        {
            return "aiframework.hotupdate v" + Version;
        }

        /// <summary>验证热更域内 Contracts 与 Core 契约类型一致性。</summary>
        public static bool SelfCheck()
        {
            GameplayTagMask tags = GameplayTagMask.Empty.Add(GameplayTags.UnitShieldActive);
            if (!tags.Has(GameplayTags.UnitShieldActive) || !tags.Remove(GameplayTags.UnitShieldActive).IsEmpty)
            {
                return false;
            }

            var bus = new CqeBus();
            var handler = new NoOpSelfCheckHandler();
            bus.Subscribe(handler);
            var evt = new SelfCheckEvent(1);
            bus.Publish(in evt);
            return bus.Unsubscribe(handler) && handler.Count == 1;
        }

        /// <summary>热更域主入口：装配运行时全局组件并进入首个热更业务场景。</summary>
        /// <param name="commitHealthy">
        /// 启动健康提交回调（纯 BCL 委托，由 AOT 启动壳包装后传入）：
        /// 仅在 <see cref="SelfCheck"/> 通过且首个业务场景加载成功后调用一次；
        /// 回调抛出的异常不做吞并，直接向上抛出，以便启动器判定本次激活失败。
        /// </param>
        public static async Task StartAsync(
            string packageName,
            string nextScene,
            bool useYooAsset,
            Action? commitHealthy = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SelfCheck())
            {
                throw new InvalidOperationException("热更入口自检失败，类型系统与 Contracts/Core 不一致。");
            }

            IUnityAssetRuntimeContext context = useYooAsset
                ? Demo.DemoAssetRuntime.ForYooAsset(packageName)
                : Demo.DemoAssetRuntime.ForEditorPreview();

            EnsureQualityTierAdapter();
            AIFrameworkUnityHost host = AIFrameworkApp.EnsureHost(new AIFrameworkHostOptions
            {
                AssetRuntimeContext = context
            });

            string target = string.IsNullOrWhiteSpace(nextScene) ? "LobbyScene" : nextScene;
            bool loaded = await host.SceneLoader.LoadAsync(target, cancellationToken: cancellationToken);
            if (!loaded)
                throw new InvalidOperationException("无法进入首个业务场景：" + target);

            // 只有走到这里（自检通过 + 首场景已加载）才提交健康；提交失败必须向上抛出。
            commitHealthy?.Invoke();

            bool cacheCleared = useYooAsset
                && await YooAssetSubpackageLoader.TryClearUnusedPackageCacheAsync(packageName, cancellationToken);

            Debug.Log("[HotUpdate] 启动完成 " + Describe() + " → " + target
                + "（YooAsset=" + useYooAsset + ", SceneLoaded=" + loaded + ", CacheCleared=" + cacheCleared + "）");

            string[] probeArgs = ReadProbeArguments();
            if (HasFlag(probeArgs, "-aifw-storage-probe"))
            {
                MobileLifecycleMonitor.RunStoragePermissionProbe();
            }

            string? httpProbeUrl = ReadFlagValue(probeArgs, "-aifw-http-probe-url");
            if (!string.IsNullOrWhiteSpace(httpProbeUrl))
            {
                await RunHttpSpikeProbeSafeAsync(host, httpProbeUrl!, cancellationToken);
            }
        }

        private static void EnsureQualityTierAdapter()
        {
            var runtimeRoot = new GameObject("AIFramework.QualityTierRuntime");
            UnityEngine.Object.DontDestroyOnLoad(runtimeRoot);
            runtimeRoot.AddComponent<QualityTierAutoAdapter>();
            runtimeRoot.AddComponent<MobileLifecycleMonitor>();
        }

        /// <summary>
        /// 汇总命令行与可选的 <c>persistentDataPath/aifw-boot/v1/boot-args.txt</c> 参数（空格/制表符分 token，不支持含空格值；
        /// 与 <c>BootController.ResolveBootArguments</c> 保持相同拆分与 <c>#</c> 注释约定）。
        /// </summary>
        private static string[] ReadProbeArguments()
        {
            var tokens = new List<string>(Environment.GetCommandLineArgs());
            string persistentRoot = Application.persistentDataPath;
            if (string.IsNullOrWhiteSpace(persistentRoot))
            {
                return tokens.ToArray();
            }

            string argsFile = Path.Combine(persistentRoot, "aifw-boot", "v1", "boot-args.txt");
            if (!File.Exists(argsFile))
            {
                return tokens.ToArray();
            }

            try
            {
                string[] lines = File.ReadAllLines(argsFile);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    tokens.AddRange(line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                }
            }
            catch (Exception)
            {
                // 探针参数文件读取失败静默忽略，绝不阻断正常启动。
            }

            return tokens.ToArray();
        }

        private static bool HasFlag(string[] args, string flag)
        {
            return Array.IndexOf(args, flag) >= 0;
        }

        private static string? ReadFlagValue(string[] args, string flag)
        {
            int index = Array.IndexOf(args, flag);
            if (index >= 0 && index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]))
            {
                return args[index + 1].Trim();
            }

            return null;
        }

        private static async Task RunHttpSpikeProbeSafeAsync(
            AIFrameworkUnityHost host,
            string baseUrl,
            CancellationToken cancellationToken)
        {
            try
            {
                await RunHttpSpikeProbeAsync(host, baseUrl, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AIFramework/HttpProbe] 探针执行异常（不影响已提交的启动结果）：" + ex.GetType().Name + ": " + ex.Message);
                Debug.Log("[AIFramework/HttpProbe] RESULT retryOk=False retryStatus=0 retryAttempts=0 oversizeKind=Unknown oversizeBodyLen=0 redacted=False chainCount=0 cid=error");
            }
        }

        private static async Task RunHttpSpikeProbeAsync(
            AIFrameworkUnityHost host,
            string baseUrl,
            CancellationToken cancellationToken)
        {
            var raw = new UnityWebRequestRawTransport(baseUrl, host.Time);
            var transport = new GovernedHttpTransport(
                raw,
                host.Time,
                host.Correlation,
                host.Diagnostics,
                connectivity: new UnityConnectivityProbe(),
                baseBackoffMs: 100,
                maxBackoffMs: 500);

            CorrelationId cid = host.Correlation.NextId("android-spike");
            using (host.Correlation.BeginScope(cid))
            {
                HttpTransportResponse retryRes = await transport.SendAsync(new HttpTransportRequest(
                    HttpMethodKind.Post,
                    "/probe/retry",
                    headers: new[] { new HttpHeader("Authorization", "Bearer android-secret-token-07c") },
                    body: Encoding.UTF8.GetBytes("{\"probe\":true}"),
                    contentType: "application/json",
                    timeoutMs: 5000,
                    idempotencyKey: new OperationId("android-spike:1"),
                    maxRetries: 2), cancellationToken);

                HttpTransportResponse oversizeRes = await transport.SendAsync(new HttpTransportRequest(
                    HttpMethodKind.Get,
                    "/probe/oversize",
                    timeoutMs: 5000,
                    maxResponseBytes: 64,
                    maxRetries: 0), cancellationToken);

                // 主动向 07A 诊断日志写入一条带测试伪凭据的条目，实际验证真机环境下 PrivacyRedactor 脱敏生效。
                host.Diagnostics.Log(
                    DiagnosticLogLevel.Info,
                    "http",
                    "http.probe",
                    "Authorization: Bearer android-secret-token-07c",
                    cid);

                IReadOnlyList<DiagnosticLogEntry> chain = host.Diagnostics.ExportByCorrelation(cid);
                bool sawRedacted = false;
                bool leakedRawSecret = false;
                for (int i = 0; i < chain.Count; i++)
                {
                    string message = chain[i].Message ?? string.Empty;
                    if (message.IndexOf("[REDACTED]", StringComparison.Ordinal) >= 0)
                    {
                        sawRedacted = true;
                    }

                    if (message.IndexOf("android-secret-token-07c", StringComparison.Ordinal) >= 0)
                    {
                        leakedRawSecret = true;
                    }
                }

                bool redacted = chain.Count > 0 && sawRedacted && !leakedRawSecret;
                Debug.Log("[AIFramework/HttpProbe] RESULT retryOk=" + retryRes.IsSuccess
                    + " retryStatus=" + retryRes.StatusCode
                    + " retryAttempts=" + retryRes.AttemptCount
                    + " oversizeKind=" + oversizeRes.ErrorKind
                    + " oversizeBodyLen=" + oversizeRes.Body.Length
                    + " redacted=" + redacted
                    + " chainCount=" + chain.Count
                    + " cid=" + cid.Value);
            }
        }

        private readonly struct SelfCheckEvent : IEvent
        {
            public readonly int Token;

            public SelfCheckEvent(int token)
            {
                Token = token;
            }
        }

        private sealed class NoOpSelfCheckHandler : IEventHandler<SelfCheckEvent>
        {
            public int Count { get; private set; }

            public void Handle(in SelfCheckEvent evt)
            {
                Count += evt.Token;
            }
        }
    }
}
