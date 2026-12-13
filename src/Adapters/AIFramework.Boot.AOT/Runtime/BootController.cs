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
        [SerializeField] private bool useYooAsset = true;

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
            ResourcePackage? package = null;
            bool yooAssetActive = false;

            if (useYooAsset)
            {
                var config = new YooAssetBootConfig
                {
                    PlayMode = playMode,
                    PackageName = string.IsNullOrWhiteSpace(packageName)
                        ? HotUpdatePackage.DefaultPackageName
                        : packageName,
                    HostServerUrl = hostServerUrl,
                    FallbackHostServerUrl = fallbackHostServerUrl
                };

                try
                {
                    package = await YooAssetPatchPipeline.InitializeAndUpdateAsync(
                        config,
                        stage => Debug.Log(LogPrefix + "[YooAsset] " + stage),
                        (cur, total, curBytes, totalBytes) => Debug.Log(
                            LogPrefix + "[YooAsset] 下载进度 " + cur + "/" + total + " (" + curBytes + "/" + totalBytes + " B)"),
                        cancellationToken);
                    yooAssetActive = true;
                }
                catch (Exception
#if UNITY_EDITOR
                    exception
#endif
                )
                {
#if UNITY_EDITOR
                    Debug.LogWarning(
                        LogPrefix + "YooAsset 初始化降级（未配置收集规则时在 Editor 允许回退内置/SceneManager）："
                        + exception.Message);
                    package = null;
                    yooAssetActive = false;
#else
                    throw;
#endif
                }
            }

            await HybridClrAssemblyLoader.LoadAndStartAsync(
                package,
                string.IsNullOrWhiteSpace(packageName) ? HotUpdatePackage.DefaultPackageName : packageName,
                nextScene,
                yooAssetActive,
                cancellationToken);
        }
    }
}
