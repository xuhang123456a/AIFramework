using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Features.Arena;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>
    /// 竞技场确定性回放验收：真跑一局 → 用录制脚本重开一局 → 逐帧比对状态指纹。
    /// <para>
    /// <b>为什么必须是 PlayMode</b>：竞技场的护盾反射走装配层的 <c>ISpatialQuery</c>（Unity 物理碰撞体），
    /// 回放要把"建绑定器 → Step → Sync"整条链路重跑一遍；EditMode 下没有物理帧，碰撞体不参与重叠查询，
    /// 回放会在第 0 帧就与录制分叉。这里沿用 <c>SceneSmokeTests</c> 的日志接管写法：
    /// 正常 Info 日志不算失败，Error/Exception/Assert 才算。
    /// </para>
    /// <para>
    /// 只加载、不生成场景：场景里必须已经由 <c>ArenaSceneBuilder</c> 注入 <c>replayButton</c>；
    /// 旧场景（没有该引用）只会让按钮不可点，不影响本用例直接调 <c>ReplayLastRun()</c>。
    /// </para>
    /// </summary>
    public sealed class ArenaReplayTests
    {
        private const string SceneName = "ArenaScene";

        /// <summary>每个渲染帧携带多个竞技场逻辑步。</summary>
        private const int CaptureFramerate = 15;

        /// <summary>录制足够推进到后续波次的渲染帧。</summary>
        private const int WarmupFrames = 240;

        /// <summary>回放后的观察帧数：局中回放会自动重开一局，多等几帧确认没有运行期错误。</summary>
        private const int SettleFrames = 5;

        [UnityTest]
        public IEnumerator ArenaScene_ReplaysLastRun_WithMatchingFingerprints()
        {
            var errors = new List<string>();

            void OnLogReceived(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    errors.Add("[" + type + "] " + message);
                }
            }

            bool previousIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            int previousCaptureFramerate = Time.captureFramerate;
            Time.captureFramerate = CaptureFramerate;
            Application.logMessageReceived += OnLogReceived;

            Scene scene = default;
            bool replayed = false;
            bool matched = false;
            bool crossedWave = false;
            bool won = false;
            int comparedFrames = 0;

            try
            {
                AsyncOperation load = SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
                Assert.IsNotNull(load, "无法加载场景：" + SceneName + "（检查 Build Settings）");
                yield return load;

                scene = SceneManager.GetSceneByName(SceneName);
                Assert.IsTrue(scene.IsValid() && scene.isLoaded, SceneName + " 加载后场景句柄无效。");

                // 等 Awake/Start 跑完（第一波就在 Awake 里布场）。
                yield return null;
                yield return null;

                ArenaController controller = FindController(scene);
                Assert.IsNotNull(controller, SceneName + " 里找不到 ArenaController（装配脚本没跑或字段没注入）");

                for (int i = 0; i < WarmupFrames; i++)
                {
                    yield return null;
                    crossedWave |= controller.CurrentWave > 1;
                }

                won = controller.IsVictory;
                replayed = controller.ReplayLastRun();
                matched = controller.LastReplayMatched;
                comparedFrames = controller.LastReplayFrames;

                for (int i = 0; i < SettleFrames; i++)
                {
                    yield return null;
                }
            }
            finally
            {
                Application.logMessageReceived -= OnLogReceived;
                LogAssert.ignoreFailingMessages = previousIgnore;
                Time.captureFramerate = previousCaptureFramerate;
            }

            if (scene.IsValid() && scene.isLoaded)
            {
                yield return SceneManager.UnloadSceneAsync(scene);
            }

            Assert.IsTrue(replayed, "ReplayLastRun() 返回 false：没有录到帧或回放端口缺失。");
            Assert.IsTrue(matched, "回放指纹与录制不一致（LastReplayMatched=false）。");
            Assert.IsTrue(won, "默认脚本应清完最后一波并胜利。");
            Assert.IsTrue(crossedWave, "回放录制期间没有经过换波。");
            Assert.Greater(comparedFrames, WarmupFrames, "应当在渲染帧之间推进多次逻辑步。");
            Assert.IsEmpty(errors, SceneName + " 回放期间出现错误日志：\n" + string.Join("\n", errors));
        }

        [UnityTest]
        public IEnumerator ArenaScene_ReplaysTimeoutAsDefeat()
        {
            return VerifyReplayAtBoundary(timeout: true);
        }

        [UnityTest]
        public IEnumerator ArenaScene_ReplaysPrefixAndRestarts()
        {
            return VerifyReplayAtBoundary(timeout: false);
        }

        private static IEnumerator VerifyReplayAtBoundary(bool timeout)
        {
            int previousCaptureFramerate = Time.captureFramerate;
            Time.captureFramerate = CaptureFramerate;
            Scene scene = default;
            AsyncOperation unload = null;
            try
            {
                yield return SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
                scene = SceneManager.GetSceneByName(SceneName);
                ArenaController controller = FindController(scene);
                Assert.IsNotNull(controller);

                if (timeout)
                {
                    Assert.AreEqual(10, controller.TotalWaves, "应使用随包波次表，不能回退到内置三波。");
                    // 使用场景现有的步长配置重开。帧数达到预算前，飞行物不会命中。
                    const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                    typeof(ArenaController).GetField("fixedStepSeconds", privateInstance).SetValue(controller, 0.000001f);
                    typeof(ArenaController).GetMethod("StartArena", privateInstance).Invoke(controller, null);

                    int budget = ArenaRules.FrameBudget(controller.TotalWaves);
                    for (int i = 0; i < budget && controller.CurrentWave > 0; i++)
                    {
                        yield return null;
                    }

                    Assert.AreEqual(0, controller.CurrentWave, "超时必须结束会话。");
                    Assert.IsFalse(controller.IsVictory);
                }
                else
                {
                    yield return null;
                    yield return null;
                    Assert.Greater(controller.CurrentWave, 0);
                }

                Assert.IsTrue(controller.ReplayLastRun());
                Assert.IsTrue(controller.LastReplayMatched);
                if (timeout)
                {
                    Assert.AreEqual(ArenaRules.FrameBudget(controller.TotalWaves), controller.LastReplayFrames);
                    Assert.IsFalse(controller.IsVictory);
                }
                else
                {
                    Assert.Greater(controller.LastReplayFrames, 0);
                    Assert.AreEqual(1, controller.CurrentWave);
                }
            }
            finally
            {
                Time.captureFramerate = previousCaptureFramerate;
                if (scene.IsValid() && scene.isLoaded)
                {
                    unload = SceneManager.UnloadSceneAsync(scene);
                }
            }

            if (unload != null)
            {
                yield return unload;
            }
        }

        private static ArenaController FindController(Scene scene)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                ArenaController found = roots[i].GetComponentInChildren<ArenaController>(true);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }
    }
}
