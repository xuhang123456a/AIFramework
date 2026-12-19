#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Adapters.Unity.Scene;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Core.Cqe;
using UnityEngine;
using UnityEngine.SceneManagement;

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
        public static async Task StartAsync(
            string packageName,
            string nextScene,
            bool useYooAsset,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SelfCheck())
            {
                throw new InvalidOperationException("热更入口自检失败，类型系统与 Contracts/Core 不一致。");
            }

            if (useYooAsset)
            {
                UnityAssetRuntime.ConfigureYooAsset(packageName);
            }
            else
            {
                UnityAssetRuntime.ResetToLocalFallback();
            }

            EnsureQualityTierAdapter();
            AIFrameworkApp.EnsureHost();

            string target = string.IsNullOrWhiteSpace(nextScene) ? "LobbyScene" : nextScene;
            bool loadedByYoo = await UnityAssetRuntime.TryLoadSceneViaYooAssetAsync(target, LoadSceneMode.Single);
            if (!loadedByYoo)
            {
                if (useYooAsset)
                    throw new InvalidOperationException("资源包未能加载首个业务场景 " + target);
                var director = new UnitySceneDirector(new UnityLogger("[AIFramework/HotUpdate] "));
                if (!director.Load(target))
                {
                    throw new InvalidOperationException("无法进入首个业务场景：" + target);
                }
            }

            Debug.Log("[HotUpdate] 启动完成 " + Describe() + " → " + target
                + "（YooAsset=" + useYooAsset + ", SceneViaYoo=" + loadedByYoo + "）");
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
