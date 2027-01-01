using System.Collections;
using System.Collections.Generic;
using AIFramework.Adapters.Unity.Battle;
using AIFramework.Adapters.Unity.Assets;
using AIFramework.Contracts.Services;
using AIFramework.Kernel.Realtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace AIFramework.Tests.PlayMode
{
    /// <summary>
    /// 战斗音效桥（T5-7）验收：真跑 <c>ArenaScene</c> 断言"桥确实在请求播放 cue"，
    /// 再用假音频端口验证 cue id 的翻译与节流，最后确认场景卸载时音源被干净释放。
    /// <para>
    /// 对每个战斗音效独立校验实际导入的音频采样，无需依赖测试机的声卡。
    /// </para>
    /// <para>
    /// 日志接管沿用 <c>SceneSmokeTests</c> / <c>ArenaReplayTests</c> 的写法：PlayMode 默认把任何
    /// <c>Debug.Log</c> 当失败，这里接管后只把 Error/Exception/Assert 记为失败。
    /// </para>
    /// </summary>
    public sealed class BattleAudioTests
    {
        private const string SceneName = "ArenaScene";

        [TestCase(BattleAudioCues.Shot)]
        [TestCase(BattleAudioCues.Hit)]
        [TestCase(BattleAudioCues.Shield)]
        [TestCase(BattleAudioCues.Death)]
        public void BattleClip_ContainsPlayableSamples(int cue)
        {
            string key = "Audio/" + cue;
            var provider = UnityAssetRuntimeContext.ForEditorPreview().CreateUnityAssetProvider();
            AudioClip clip = provider.TryLoad<AudioClip>(key);
            Assert.IsNotNull(clip, key);
            try
            {
                Assert.Greater(clip.samples, 0, key);
                var samples = new float[clip.samples * clip.channels];
                Assert.IsTrue(clip.GetData(samples, 0), key);
                Assert.IsTrue(System.Array.Exists(samples, sample => Mathf.Abs(sample) > 0.01f), key);
            }
            finally { provider.Release(clip); }
        }

        /// <summary>热身帧数：开局第一波布场当帧就有敌方齐射，1.5 秒足够走完"发射 → 命中/反射"。</summary>
        private const int WarmupFrames = 90;

        /// <summary>
        /// 卸载用例等待 cue 的上限秒数（墙钟）。
        /// <para>
        /// <b>为什么不数渲染帧</b>：<c>AudioCueCount</c> 增长的前提是"至少推进过 2 个逻辑步"——
        /// <c>BattleAudioFrameSampler</c> 第一帧只建立基线不出 cue，而逻辑步由
        /// <c>ArenaStepClock.Consume(Time.deltaTime)</c> 按 <c>1/60</c> 秒累积。
        /// batchmode 无渲染节流时，30 个渲染帧的墙钟时间可能只有 20 毫秒，累积不足一个步长，
        /// 于是"帧数够"与"逻辑步够"完全脱钩：本用例曾在整套 PlayMode 中稳定失败（duration≈0.02s），
        /// 单独跑却通过（宿主更闲、单帧更长）。改成按墙钟上限轮询，才能只断言真正要验的事实。
        /// </para>
        /// </summary>
        private const float UnloadCueWaitSeconds = 5f;

        [UnityTest]
        public IEnumerator ArenaScene_RunFrames_RequestsBattleAudioCues()
        {
            var errors = new List<string>();
            int cueCount = 0;

            void OnLogReceived(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    errors.Add("[" + type + "] " + message);
                }
            }

            bool previousIgnore = LogAssert.ignoreFailingMessages;
            int previousCaptureFramerate = Time.captureFramerate;
            Time.captureFramerate = 60;
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += OnLogReceived;

            Scene scene = default;
            try
            {
                AsyncOperation load = SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
                Assert.IsNotNull(load, "无法加载场景：" + SceneName + "（检查 Build Settings）");
                yield return load;

                scene = SceneManager.GetSceneByName(SceneName);
                Assert.IsTrue(scene.IsValid() && scene.isLoaded, SceneName + " 加载后场景句柄无效。");

                // 等 Awake（建宿主 + 布第一波）跑完。
                yield return null;
                yield return null;

                ArenaController controller = FindController(scene);
                Assert.IsNotNull(controller, SceneName + " 里找不到 ArenaController（装配脚本没跑或字段没注入）");

                int previous = controller.AudioCueCount;
                for (int i = 0; i < WarmupFrames; i++)
                {
                    yield return null;

                    int current = controller.AudioCueCount;
                    Assert.GreaterOrEqual(
                        current,
                        previous,
                        "AudioCueCount 回退了：它必须是本局生命周期累计值（Reset 不回退）。");
                    previous = current;
                }

                cueCount = controller.AudioCueCount;

                // 卸载放在日志接管区内：OnDestroy 里的音源释放一旦出错，必须被算进 errors。
                AsyncOperation unload = SceneManager.UnloadSceneAsync(scene);
                Assert.IsNotNull(unload, "UnloadSceneAsync 返回 null，场景可能根本没加载成功。");
                yield return unload;
            }
            finally
            {
                Time.captureFramerate = previousCaptureFramerate;
                Application.logMessageReceived -= OnLogReceived;
                LogAssert.ignoreFailingMessages = previousIgnore;

                // 兜底：断言中途抛出时也要把场景卸干净，避免污染后续用例（finally 里不能 yield）。
                if (scene.IsValid() && scene.isLoaded)
                {
                    SceneManager.UnloadSceneAsync(scene);
                }
            }

            Assert.Greater(cueCount, 0, SceneName + " 跑了 " + WarmupFrames + " 帧，音效桥一条 cue 都没请求（AudioCueCount=0）");
            Assert.IsFalse(SceneManager.GetSceneByName(SceneName).isLoaded, SceneName + " 卸载后仍然处于加载状态。");
            Assert.IsEmpty(errors, SceneName + " 运行期出现错误日志：\n" + string.Join("\n", errors));
        }

        [Test]
        public void BattleAudioBridge_ForwardsEveryCueKind_AndThrottlesRepeats()
        {
            // 纯逻辑 + 假音频端口：验证"选择器算出的 id 真的被翻译成 PlaySfx 调用"，
            // 且同类 cue 在节流窗口内不会重复打到音源池上。
            var audio = new RecordingAudioService();
            var selector = new BattleAudioCueSelector(0.05f, 4);
            var bridge = new BattleAudioBridge(audio, selector);

            // 1) 齐射出膛 → Shot
            bridge.Tick(audio, new BattleAudioFrame(4, 3, 0, 0, 0), 0.016f);

            // 2) 有单位掉血 → Hit
            bridge.Tick(audio, new BattleAudioFrame(4, 3, 0, 5, 0), 0.016f);

            // 3) 护盾当帧吃到攻击 → Shield（不再发 Hit）
            bridge.Tick(audio, new BattleAudioFrame(4, 3, 1, 5, 0), 0.016f);

            // 4) 有单位阵亡 → Death
            bridge.Tick(audio, new BattleAudioFrame(3, 3, 0, 0, 1), 0.016f);

            // 5) 紧跟一帧又掉血：Hit 还在 0.05 秒窗口内，不能再响。
            bridge.Tick(audio, new BattleAudioFrame(3, 3, 0, 5, 0), 0.016f);

            CollectionAssert.AreEqual(
                new[] { BattleAudioCues.Shot, BattleAudioCues.Hit, BattleAudioCues.Shield, BattleAudioCues.Death },
                audio.SfxIds,
                "桥没有把四类 cue 按顺序翻成 PlaySfx：实际=" + audio.Describe());

            Assert.AreEqual(4, selector.EmittedCount, "EmittedCount 与实际发出的 cue 条数不一致。");
            Assert.AreEqual(1, selector.SuppressedCount, "第 5 帧的 Hit 应被节流抑制。");
        }

        [UnityTest]
        public IEnumerator ArenaScene_Unload_AfterAudioBridgeRuns_LogsNoErrors()
        {
            var errors = new List<string>();
            int cueCount = 0;

            void OnLogReceived(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    errors.Add("[" + type + "] " + message);
                }
            }

            bool previousIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += OnLogReceived;

            Scene scene = default;
            try
            {
                AsyncOperation load = SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
                Assert.IsNotNull(load, "无法加载场景：" + SceneName + "（检查 Build Settings）");
                yield return load;

                scene = SceneManager.GetSceneByName(SceneName);
                Assert.IsTrue(scene.IsValid() && scene.isLoaded, SceneName + " 加载后场景句柄无效。");

                yield return null;
                yield return null;

                ArenaController controller = FindController(scene);
                Assert.IsNotNull(controller, SceneName + " 里找不到 ArenaController");

                // 卸载前必须先有 cue：没有 cue 就无法证明"卸载期音源释放顺序正确"。
                // 等待条件用墙钟而不是渲染帧数，原因见 UnloadCueWaitSeconds 的注释。
                float cueWaitStart = Time.realtimeSinceStartup;
                while (controller.AudioCueCount == 0 && Time.realtimeSinceStartup - cueWaitStart < UnloadCueWaitSeconds)
                {
                    yield return null;
                }

                cueCount = controller.AudioCueCount;
                Assert.Greater(
                    cueCount,
                    0,
                    "卸载用例的前置条件不成立：跑了 " + UnloadCueWaitSeconds.ToString("0.#") + " 秒，桥一条 cue 都没请求。"
                    + "（波次=" + controller.CurrentWave + "；若不是 0，说明桥或采样器没接上）");

                // 卸载会走 OnDestroy：音效桥摘引用 + Dispose 音源节点。任何顺序错误/重复销毁都会在这里变成错误日志。
                AsyncOperation unload = SceneManager.UnloadSceneAsync(scene);
                Assert.IsNotNull(unload, "UnloadSceneAsync 返回 null，场景可能根本没加载成功。");
                yield return unload;
            }
            finally
            {
                Application.logMessageReceived -= OnLogReceived;
                LogAssert.ignoreFailingMessages = previousIgnore;

                if (scene.IsValid() && scene.isLoaded)
                {
                    SceneManager.UnloadSceneAsync(scene);
                }
            }

            Assert.IsFalse(
                SceneManager.GetSceneByName(SceneName).isLoaded,
                SceneName + " 卸载后仍然处于加载状态。");
            Assert.IsEmpty(errors, SceneName + " 卸载期出现错误日志（音源释放顺序有问题？）：\n" + string.Join("\n", errors));
        }

        /// <summary>在场景里找竞技场控制器（含未激活子节点）。</summary>
        /// <param name="scene">已加载的场景。</param>
        /// <returns>找到的控制器；没有则为 <c>null</c>。</returns>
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

        /// <summary>
        /// 记录 <see cref="IAudioService.PlaySfx"/> 调用的假端口。<b>为什么需要它</b>：
        /// PlayMode 下的真实现没有音频资源，唯一能观察的就是"桥到底调了什么"。
        /// </summary>
        private sealed class RecordingAudioService : IAudioService
        {
            /// <summary>按调用顺序记录的 cue id。</summary>
            private readonly List<int> _sfxIds = new List<int>();

            /// <summary>已记录的 cue id（按调用顺序）。</summary>
            public IReadOnlyList<int> SfxIds
            {
                get { return _sfxIds; }
            }

            /// <inheritdoc />
            public int ActiveVoiceCount
            {
                get { return 0; }
            }

            /// <inheritdoc />
            public void PlaySfx(int sfxId)
            {
                _sfxIds.Add(sfxId);
            }

            /// <inheritdoc />
            public void PlayBgm(int bgmId)
            {
            }

            /// <inheritdoc />
            public void StopBgm()
            {
            }

            /// <inheritdoc />
            public void SetVolume(AudioChannel channel, float volume01)
            {
            }

            private readonly bool[] _muted = new bool[4];

            /// <inheritdoc />
            public float GetVolume(AudioChannel channel)
            {
                return 1f;
            }

            /// <inheritdoc />
            public void SetMuted(AudioChannel channel, bool muted)
            {
                int index = (int)channel;
                if (index >= 0 && index < _muted.Length)
                {
                    _muted[index] = muted;
                }
            }

            /// <inheritdoc />
            public bool IsMuted(AudioChannel channel)
            {
                int index = (int)channel;
                if (index < 0 || index >= _muted.Length)
                {
                    return false;
                }

                return _muted[(int)AudioChannel.Master] || _muted[index];
            }

            /// <summary>拼一条便于定位的失败信息。</summary>
            /// <returns>形如 <c>[1001,1002]</c> 的文本。</returns>
            public string Describe()
            {
                return "[" + string.Join(",", _sfxIds) + "]";
            }
        }
    }
}
