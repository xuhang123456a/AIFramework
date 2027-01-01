#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Contracts.Cqe;
using AIFramework.Core.Cqe;
using UnityEngine;

namespace AIFramework.Probe
{
    /// <summary>
    /// 极简热更探针入口（供框架自身独立验证 Boot.AOT / HybridCLR / YooAsset 闭环，零业务/零 Demo）。
    /// </summary>
    public static class ProbeHotUpdateEntry
    {
        public const string Version = "0.1.0";

        public static bool SelfCheck()
        {
            var bus = new CqeBus();
            var handler = new ProbeEventHandler();
            bus.Subscribe(handler);
            var evt = new ProbeEvent(1);
            bus.Publish(in evt);
            return bus.Unsubscribe(handler) && handler.Count == 1;
        }

        public static async Task StartAsync(
            string packageName,
            string nextScene,
            bool useYooAsset,
            Action? commitHealthy = null,
            CancellationToken cancellationToken = default,
            string bootHandoffJson = "")
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SelfCheck())
            {
                throw new InvalidOperationException("AIFramework.Probe 热更入口自检失败。");
            }

            IUnityAssetRuntimeContext context = useYooAsset
                ? UnityAssetRuntimeContext.ForYooAsset(packageName)
                : UnityAssetRuntimeContext.ForEditorPreview();

            if (!string.IsNullOrWhiteSpace(nextScene))
            {
                bool loaded = await context.CreateSceneLoader().LoadAsync(nextScene.Trim(), cancellationToken: cancellationToken);
                if (!loaded)
                {
                    throw new InvalidOperationException("无法进入探针场景：" + nextScene);
                }
            }

            commitHealthy?.Invoke();

            bool cacheCleared = useYooAsset
                && await YooAssetSubpackageLoader.TryClearUnusedPackageCacheAsync(packageName, cancellationToken);

            Debug.Log("[AIFramework/Probe] READY v" + Version + " (YooAsset=" + useYooAsset + ", CacheCleared=" + cacheCleared + ")");
        }

        private readonly struct ProbeEvent : IEvent
        {
            public readonly int Delta;
            public ProbeEvent(int delta) => Delta = delta;
        }

        private sealed class ProbeEventHandler : IEventHandler<ProbeEvent>
        {
            public int Count { get; private set; }
            public void Handle(in ProbeEvent evt) => Count += evt.Delta;
        }
    }
}
