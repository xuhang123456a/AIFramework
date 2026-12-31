#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Core.Cqe;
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
                ? UnityAssetRuntimeContext.ForYooAsset(packageName)
                : UnityAssetRuntimeContext.ForEditorPreview();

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

            Debug.Log("[HotUpdate] 启动完成 " + Describe() + " → " + target
                + "（YooAsset=" + useYooAsset + ", SceneLoaded=" + loaded + "）");
        }

        private static void EnsureQualityTierAdapter()
        {
            var runtimeRoot = new GameObject("AIFramework.QualityTierRuntime");
            UnityEngine.Object.DontDestroyOnLoad(runtimeRoot);
            runtimeRoot.AddComponent<QualityTierAutoAdapter>();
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
