using System;
using AIFramework.Adapters.Unity;
using AIFramework.Contracts.Ports;
using NUnit.Framework;

namespace AIFramework.Tests.EditMode
{
    /// <summary>
    /// <see cref="AIFrameworkApp"/> 全局入口路由验收（06A-3 波次 1）：默认 <c>EnsureHost</c> 走 Demo 组合根，
    /// <c>ConfigureHostFactory</c> 可替换组合根，<c>EnsureMinimalHost</c> 直接构造空白通用宿主。
    /// <para>
    /// 独立成类是为了在用例前后统一 <see cref="AIFrameworkApp.ShutdownForTests"/> 收口全局单例，
    /// 避免污染同进程内其它 EditMode 用例。
    /// </para>
    /// </summary>
    public sealed class AppHostEntrypointTests
    {
        private const string TestStorageDir = "aiframework-editmode-entrypoint-";

        private static string NewStorageDir(string tag)
        {
            return TestStorageDir + tag + "-" + Guid.NewGuid().ToString("N");
        }

        [Test]
        public void EnsureHost_Paths_RouteToDemoFactoryAndMinimalMode()
        {
            AIFrameworkApp.ShutdownForTests();
            try
            {
                // 默认 EnsureHost 走 Demo 组合根工厂（读默认随包配置表，零缺表报错）。
                AIFrameworkUnityHost demoHost = AIFrameworkApp.EnsureHost(new AIFrameworkHostOptions
                {
                    StorageSubDirectory = NewStorageDir("ensure-demo")
                });
                Assert.IsTrue(demoHost.IsInitialized);
                Assert.AreEqual(3, demoHost.Cartridges.RegisteredIds.Count, "EnsureHost 默认应装 Demo 卡带。");
                Assert.IsTrue(demoHost.SignInAvailable, "Demo 宿主应装配签到切片。");
                Assert.IsNotNull(demoHost.Account);
                Assert.IsNotNull(demoHost.Iap);
                Assert.IsNotNull(demoHost.Social);
                Assert.IsNotNull(demoHost.Push);
                Assert.IsNotNull(demoHost.CloudSave);
                Assert.AreSame(demoHost, AIFrameworkApp.CurrentHost);

                // 已启动 Demo 宿主后，请求冲突的 minimal 模式或不同资源后端必须显式拒绝，不得静默丢弃。
                Assert.Throws<InvalidOperationException>(() => AIFrameworkApp.EnsureMinimalHost());
                Assert.Throws<InvalidOperationException>(() => AIFrameworkApp.EnsureHost(new AIFrameworkHostOptions
                {
                    AssetRuntimeContext = AIFramework.Adapters.Unity.Assets.UnityAssetRuntimeContext.ForYooAsset("OtherPkg")
                }));

                // 自定义工厂可替换默认组合根。
                int factoryCalls = 0;
                AIFrameworkUnityHost customHost = null;
                AIFrameworkApp.ConfigureHostFactory(options =>
                {
                    factoryCalls++;
                    customHost = new AIFrameworkUnityHost(options);
                    return customHost;
                });
                AIFrameworkApp.ShutdownForTests();
                Assert.IsNull(AIFrameworkApp.CurrentHost);

                AIFrameworkUnityHost fromFactory = AIFrameworkApp.EnsureHost(new AIFrameworkHostOptions
                {
                    StorageSubDirectory = NewStorageDir("ensure-factory"),
                    TableLoader = new EmptyTableLoader()
                });
                Assert.AreEqual(1, factoryCalls, "ConfigureHostFactory 安装的工厂应被调用一次。");
                Assert.AreSame(customHost, fromFactory);
                Assert.AreEqual(0, fromFactory.Cartridges.RegisteredIds.Count, "自定义工厂返回的通用宿主应保持空白。");

                // 恢复默认工厂；EnsureMinimalHost 直接构造通用宿主，不调用组合根。
                AIFrameworkApp.ConfigureHostFactory(null);
                AIFrameworkApp.ShutdownForTests();

                AIFrameworkUnityHost minimal = AIFrameworkApp.EnsureMinimalHost(new AIFrameworkHostOptions
                {
                    StorageSubDirectory = NewStorageDir("ensure-minimal"),
                    TableLoader = new EmptyTableLoader()
                });
                Assert.IsTrue(minimal.IsInitialized);
                Assert.AreEqual(0, minimal.Modules.InstalledCount);
                Assert.AreEqual(0, minimal.Cartridges.RegisteredIds.Count);
                Assert.IsNull(minimal.Account);
                Assert.IsNull(minimal.Iap);
                Assert.IsNull(minimal.Social);
                Assert.IsNull(minimal.Push);
                Assert.IsNull(minimal.CloudSave);

                // 直接销毁后，托管宿主的作用域也必须已释放。
                AIFrameworkApp.ShutdownForTests();
                Assert.IsTrue(minimal.AssetsScope.IsDisposed, "ShutdownForTests 应释放托管的通用宿主。");
                Assert.AreEqual(0, minimal.AssetsScope.ActiveHandleCount);
            }
            finally
            {
                AIFrameworkApp.ConfigureHostFactory(null);
                AIFrameworkApp.ShutdownForTests();
            }
        }

        /// <summary>不提供任何子表的加载器：验证宿主入口不会因缺表而失败。</summary>
        private sealed class EmptyTableLoader : IBinaryTableLoader
        {
            public byte[] Load(string tableName)
            {
                return null;
            }
        }
    }
}
