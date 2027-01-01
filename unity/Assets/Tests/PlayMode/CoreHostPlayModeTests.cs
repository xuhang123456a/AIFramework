#nullable enable
using System.Collections;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Boot.AOT;
using AIFramework.Core.Gameplay;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>
    /// 通用底座 PlayMode 生命周期验证：无 Demo、无万能宿主条件下验证 <see cref="GameplaySessionHost"/>、
    /// <see cref="YooAssetSubpackageLoader"/>、<see cref="AssetScope"/> 与 <see cref="BootStatusOverlay"/>
    /// 在真实帧循环中的创建、渲染与清理无异常。
    /// </summary>
    public sealed class CoreHostPlayModeTests
    {
        [UnityTest]
        public IEnumerator CorePrimitivesAndBootOverlay_RunAcrossFramesWithoutErrors()
        {
            var root = new GameObject("PlayModeCorePrimitivesRoot");
            BootStatusOverlay overlay = root.AddComponent<BootStatusOverlay>();
            overlay.OnProgress(new BootProgressSnapshot(BootStage.LoadingAssemblies, "Loading modules...", 0.8f));

            var cartridges = new GameplayCartridgeRegistry();
            using var sessions = new GameplaySessionHost(cartridges);
            using var scope = new AssetScope();
            var subpackages = new YooAssetSubpackageLoader();

            yield return null;
            overlay.OnProgress(new BootProgressSnapshot(BootStage.Ready, "Ready", 1f));
            yield return null;

            Assert.IsFalse(sessions.HasActiveSession);
            Assert.IsFalse(subpackages.IsPackageReady("ProbeSubpackage"));
            Assert.AreEqual(0, scope.ActiveHandleCount);

            UnityEngine.Object.Destroy(root);
            yield return null;
        }
    }
}
