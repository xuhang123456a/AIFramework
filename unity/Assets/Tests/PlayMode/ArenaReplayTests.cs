using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using AIFramework.Adapters.Unity;
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Core.Replay;
using AIFramework.Features.Arena;
using AIFramework.Kernel.Realtime;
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
    public sealed class ArenaReplayTests : AdditiveSceneTest
    {
        private const string SceneName = "ArenaScene";

        /// <summary>每个渲染帧携带多个竞技场逻辑步。</summary>
        private const int CaptureFramerate = 15;

        /// <summary>录制足够推进到后续波次的渲染帧。</summary>
        private const int WarmupFrames = 240;

        private const int SettleFrames = 5;

        private sealed class RewardProbe : IEventHandler<GameFinishedEvent>, IEventHandler<ItemGrantedEvent>
        {
            public int Events { get; private set; }
            public void Handle(in GameFinishedEvent evt) => Events++;
            public void Handle(in ItemGrantedEvent evt) => Events++;
        }

        private static void CheckReplay(ArenaController controller)
        {
            var host = AIFrameworkApp.EnsureHost();
            var session = host.Sessions.Current;
            var wave = controller.CurrentWave;
            var audio = controller.AudioCueCount;
            int recorded = controller.RecordedFrames;
            var probe = new RewardProbe();
            using var games = CqeSubscription.Subscribe<GameFinishedEvent>(host.Bus, probe);
            using var items = CqeSubscription.Subscribe<ItemGrantedEvent>(host.Bus, probe);
            long Fingerprint() => session == null ? 0 : StateFingerprint.Of((IUnitWorldReadView)session, (IProjectileWorldReadView)session);
            long before = Fingerprint();
            Assert.IsTrue(controller.ReplayLastRun());
            Assert.AreEqual(recorded, controller.RecordedFrames);
            Assert.AreEqual(recorded, controller.LastReplayFrames);
            Assert.AreSame(session, host.Sessions.Current);
            Assert.AreEqual(before, Fingerprint());
            Assert.AreEqual(wave, controller.CurrentWave);
            Assert.AreEqual(audio, controller.AudioCueCount);
            Assert.Zero(probe.Events);
        }

        [UnityTest]
        public IEnumerator ArenaScene_TwentyCycles_ReturnToSharedBaseline()
        {
            var host = AIFrameworkApp.EnsureHost();
            var subscribers = host.Bus.SubscriberCount;
            var scenes = SceneManager.sceneCount;
            for (int clip = 1001; clip <= 1004; clip++)
            {
                var task = host.Audio.PreloadClipAsync(clip);
                while (!task.IsCompleted) yield return null;
                Assert.IsTrue(task.GetAwaiter().GetResult());
            }
            int retained = host.Audio.RetainedClipCount;
            for (int cycle = 1; cycle <= 20; cycle++)
            {
                yield return LoadTestScene(SceneName);
                var controller = FindController(SceneManager.GetSceneByName(SceneName));
                Assert.IsNotNull(controller);
                Assert.Greater(host.Spatial.RegisteredUnitCount, 0);
                float deadline = Time.realtimeSinceStartup + 5f;
                while (controller.RecordedFrames < 4 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.GreaterOrEqual(controller.RecordedFrames, 4);
                CheckReplay(controller);
                yield return UnloadTestScene();
                deadline = Time.realtimeSinceStartup + 5f;
                while ((SceneManager.sceneCount != scenes || host.Audio.ActiveVoiceCount > 0) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.AreSame(host, AIFrameworkApp.CurrentHost);
                Assert.IsFalse(host.Sessions.HasActiveSession);
                Assert.AreEqual(scenes, SceneManager.sceneCount);
                Assert.Zero(host.Spatial.RegisteredUnitCount);
                Assert.Zero(host.Spatial.RegisteredProjectileCount);
                Assert.AreEqual(subscribers, host.Bus.SubscriberCount);
                Assert.AreEqual(retained, host.Audio.RetainedClipCount);
                Assert.Zero(host.Audio.PendingClipLoads);
                Assert.Zero(host.Audio.ActiveVoiceCount);
                Assert.Zero(host.Vfx.ActiveCount);
                Assert.Zero(host.Ui.OpenCount);
                Debug.Log($"[04B] cycle={cycle} clips={host.Audio.RetainedClipCount} pending={host.Audio.PendingClipLoads} " +
                    $"subscriptions={host.Bus.SubscriberCount} voices={host.Audio.ActiveVoiceCount} vfx={host.Vfx.ActiveCount} " +
                    $"managed={System.GC.GetTotalMemory(true)} unity={UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong()}");
            }
        }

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
            bool matched = false;
            bool crossedWave = false;
            bool won = false;
            int comparedFrames = 0;

            try
            {
                yield return LoadTestScene(SceneName);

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
                CheckReplay(controller);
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

            var sessions = AIFrameworkApp.EnsureHost().Sessions;
            var init = new GameplayInitData(1, 7, 2);
            using var next = sessions.BeginOwned(GameplayCartridgeId.Turn, in init);
            yield return UnloadTestScene();
            Assert.IsTrue(next.IsCurrent);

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
        public IEnumerator ArenaScene_ReplaysPrefixAndContinuesSameSession()
        {
            return VerifyReplayAtBoundary(timeout: false);
        }

        private IEnumerator VerifyReplayAtBoundary(bool timeout)
        {
            int previousCaptureFramerate = Time.captureFramerate;
            Time.captureFramerate = CaptureFramerate;
            Scene scene = default;
            try
            {
                yield return LoadTestScene(SceneName);
                scene = SceneManager.GetSceneByName(SceneName);
                ArenaController controller = FindController(scene);
                Assert.IsNotNull(controller);

                if (timeout)
                {
                    Assert.AreEqual(10, controller.TotalWaves, "应使用随包波次表，不能回退到内置三波。");
                    // 保持严格的 BattleWorld 固定步长契约，通过拉长波次间隔超过帧预算触发真实超时判负，
                    // 且实战与回放共用同一份波次脚本。
                    const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                    FieldInfo tableField = typeof(ArenaController).GetField("_tableWaves", privateInstance);
                    Array rawWaves = (Array)tableField.GetValue(controller);
                    Assert.IsNotNull(rawWaves, "应加载波次表。");
                    Type rowType = rawWaves.GetType().GetElementType();
                    ConstructorInfo rowCtor = rowType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0];
                    Array delayedWaves = Array.CreateInstance(rowType, rawWaves.Length);
                    for (int i = 0; i < rawWaves.Length; i++)
                    {
                        object row = rawWaves.GetValue(i);
                        object delayed = rowCtor.Invoke(new[]
                        {
                            rowType.GetProperty("WaveIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row),
                            rowType.GetProperty("EnemyCount", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row),
                            rowType.GetProperty("EnemyHp", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row),
                            rowType.GetProperty("EnemySpeedPermille", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row),
                            (object)100000,
                            rowType.GetProperty("RewardGold", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row),
                            rowType.GetProperty("BossFlag", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(row)
                        });
                        delayedWaves.SetValue(delayed, i);
                    }
                    tableField.SetValue(controller, delayedWaves);
                    typeof(ArenaController).GetMethod("StartArena", privateInstance).Invoke(controller, null);

                    int budget = ArenaRules.FrameBudget(controller.TotalWaves);
                    for (int i = 0; i < budget + 10 && controller.CurrentWave > 0; i++)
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

                CheckReplay(controller);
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
                    yield return null;
                    Assert.Greater(controller.RecordedFrames, controller.LastReplayFrames);
                }
            }
            finally
            {
                Time.captureFramerate = previousCaptureFramerate;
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
