#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YooAsset;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// 极薄 AOT 启动控制器（挂在唯一内置场景 <c>BootScene.unity</c> 上）：
    /// 零引用任何 <c>AIFramework.*</c> 热更或业务程序集；
    /// 启动后按顺序完成 YooAsset 资源包更新 → HybridCLR 热更 DLL 加载 → 反射进入热更入口 <c>HotUpdateEntry</c>。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BootController : MonoBehaviour
    {
        public const string DefaultNextScene = "LobbyScene";
        private const string LogPrefix = "[AIFramework/Boot] ";

        [SerializeField] private string nextScene = DefaultNextScene;
        [SerializeField] private bool autoLoad = true;
        [SerializeField] private BootPlayMode playMode = BootPlayMode.Auto;
        [SerializeField] private string packageName = HotUpdatePackage.DefaultPackageName;
        [SerializeField] private string hostServerUrl = string.Empty;
        [SerializeField] private string fallbackHostServerUrl = string.Empty;

        private CancellationTokenSource? _bootCts;

        /// <summary>启动完成后进入的第一个热更场景名。</summary>
        public string NextScene
        {
            get { return nextScene; }
            set { nextScene = string.IsNullOrEmpty(value) ? string.Empty : value; }
        }

        private async void Start()
        {
            if (!autoLoad)
            {
                Debug.Log(LogPrefix + "autoLoad 已关闭，停留在启动场景（调试模式）。目标场景：" + nextScene);
                return;
            }

            if (string.IsNullOrEmpty(nextScene))
            {
                Debug.LogWarning(LogPrefix + "nextScene 为空，已停止自动跳转。");
                return;
            }

            _bootCts = new CancellationTokenSource();
            try
            {
                await RunBootSequenceAsync(_bootCts.Token);
            }
            catch (OperationCanceledException)
            {
                // 场景销毁触发取消，属于正常生命周期退出。
            }
            catch (Exception exception)
            {
                Debug.LogError(LogPrefix + "启动流程失败：" + (exception.InnerException ?? exception));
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
            ResourcePackage package;
            YooAssetBootConfig config = BuildBootConfig();
            Debug.Log(LogPrefix + "[YooAsset] 启动配置 PlayMode=" + config.PlayMode
                + ", Package=" + config.PackageName
                + (string.IsNullOrWhiteSpace(config.HostServerUrl) ? string.Empty : ", Host=" + config.HostServerUrl));

            try
            {
                try
                {
                    package = await YooAssetPatchPipeline.InitializeAndUpdateAsync(
                        config,
                        stage => Debug.Log(LogPrefix + "[YooAsset] " + stage),
                        (cur, total, curBytes, totalBytes) => Debug.Log(
                            LogPrefix + "[YooAsset] 下载进度 " + cur + "/" + total + " (" + curBytes + "/" + totalBytes + " B)"),
                        cancellationToken);
                }
                catch (Exception e) when (!(e is OperationCanceledException)
                    && YooAssetPatchPipeline.ResolvePlayMode(config) == EPlayMode.HostPlayMode
                    && !string.IsNullOrWhiteSpace(config.FallbackHostServerUrl)
                    && config.FallbackHostServerUrl != config.HostServerUrl)
                {
                    Debug.LogWarning(LogPrefix + "主站更新失败，重试备用站：" + e.Message);
                    package = await YooAssetPatchPipeline.RestartAsync(config.PackageName,
                        stage => Debug.Log(LogPrefix + "[YooAsset] " + stage), cancellationToken,
                        config.FallbackHostServerUrl);
                }
            }
            catch (Exception exception) when (!(exception is OperationCanceledException)
                && YooAssetPatchPipeline.ResolvePlayMode(config) == EPlayMode.HostPlayMode)
            {
                // 纯母包只有 BootScene。丢弃远端清单后必须重新挂载内置场景包。
                Debug.LogWarning(LogPrefix + "远端更新失败，切回内置资源包：" + exception.Message);
                package = await YooAssetPatchPipeline.RestartAsync(
                    config.PackageName, stage => Debug.Log(LogPrefix + "[YooAsset] " + stage), cancellationToken);
            }

            await HybridClrAssemblyLoader.LoadAndStartAsync(
                package,
                string.IsNullOrWhiteSpace(packageName) ? HotUpdatePackage.DefaultPackageName : packageName,
                nextScene,
                true,
                cancellationToken);
        }

        private YooAssetBootConfig BuildBootConfig()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-aifw-no-hot-update") >= 0)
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
