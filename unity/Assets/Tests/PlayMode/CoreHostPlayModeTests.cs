#nullable enable
using System;
using System.Collections;
using AIFramework.Adapters.Unity;
using AIFramework.Boot.AOT;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>
    /// 通用底座 PlayMode 生命周期验证：无 Demo 条件下验证 <see cref="AIFrameworkCoreHost"/> 与
    /// <see cref="BootStatusOverlay"/> 在真实帧循环中的创建、渲染与清理无异常。
    /// </summary>
    public sealed class CoreHostPlayModeTests
    {
        [UnityTest]
        public IEnumerator CoreHostAndBootOverlay_RunAcrossFramesWithoutErrors()
        {
            var root = new GameObject("PlayModeCoreHostRoot");
            BootStatusOverlay overlay = root.AddComponent<BootStatusOverlay>();
            overlay.OnProgress(new BootProgressSnapshot(BootStage.LoadingAssemblies, "Loading modules...", 0.8f));

            using var host = new AIFrameworkCoreHost(new AIFrameworkCoreHostOptions
            {
                StorageSubDirectory = "aifw-playmode-core-" + Guid.NewGuid().ToString("N"),
                ServiceRoot = root.transform
            });
            host.Initialize();

            yield return null;
            overlay.OnProgress(new BootProgressSnapshot(BootStage.Ready, "Ready", 1f));
            yield return null;

            Assert.IsTrue(host.IsInitialized);
            Assert.IsNotNull(host.Subpackages);
            Assert.AreEqual(0, host.AssetsScope.ActiveHandleCount);

            host.Dispose();
            UnityEngine.Object.Destroy(root);
            yield return null;
        }
    }
}
