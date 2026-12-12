#nullable enable
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Gameplay.Turn;
using AIFramework.Contracts.Meta;
using UnityEngine;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 音游场景控制器：建宿主 → 直接构造 <see cref="RhythmWorld"/> → 每帧把真实时间喂给歌曲时钟 →
    /// 只读视图推给 HUD → 曲终结算一次。
    /// <para>
    /// <b>为什么本类可以直接 <c>new RhythmWorld</c>，而其它玩法控制器要走 <c>host.Sessions.Begin</c></b>：
    /// 适配层是组合根（<c>AIFramework.Adapters.Unity</c> 的 asmdef 已引用 <c>AIFramework.Kernel.Turn</c>），
    /// 而 <see cref="GameplayKernelType"/> 没有 Rhythm 值、<c>UnityKernelFactory</c> 也没有对应分支。
    /// 为了一个纯演示场景去扩枚举与工厂，会让存档协议/契约为一套"对主板完全同构"的卡带付长期成本；
    /// 因此这里直接构造并<b>自己持有这次会话</b>（不登记进 <c>host.Sessions</c>），结算时直接调
    /// <see cref="IGameplaySession.CollectResult"/>。宿主仍然负责总线、日志与背包——本类只借它广播与发奖。
    /// </para>
    /// <para>
    /// <b>为什么这里没有任何音游规则</b>：判定窗口、漏打扫描、连击、准确率、胜负门槛全部由内核决定；
    /// 适配层一旦自己算一遍（哪怕是"看起来等价"的复算），改内核而不改 UI 时两侧就会静默分叉。
    /// 本类只做四件事：装配宿主、把帧时间翻译成 <see cref="IRhythmInput.Tick"/>、把只读视图推给 HUD、
    /// 曲终结算并广播事实。
    /// </para>
    /// <para>
    /// <b>为什么用 <see cref="Update"/> 而不是协程</b>：宪法禁止把业务节奏挂到 <c>IEnumerator</c> /
    /// <c>StartCoroutine</c> 上——协程在场景卸载、组件禁用、<c>Time.timeScale = 0</c> 时的行为各不相同，
    /// 且无法在无头测试里驱动。每帧一次 <c>Tick</c> 只有一条可读的时间线。
    /// </para>
    /// <para>
    /// <b>AutoPlay 的演示契约</b>：内核在 <c>Tick</c> 里把已进入 ±0.045s 完美窗的音符自动打掉，
    /// 前提是适配层每一步都 &lt; 0.09s。这里把单帧增量夹到 <see cref="MaxFrameDeltaSeconds"/>（0.05s），
    /// 即使编辑器编译/切窗口产生一次长帧，也不会让音符整窗跳过（那会变成一串 Miss，与"自动演示全 Perfect"
    /// 的承诺相矛盾）。本场景没有音频，因此夹取造成的时间轴略微落后于墙钟是不可见的。
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RhythmController : MonoBehaviour
    {
        /// <summary>
        /// 建会话时交给内核的单位数。<b>为什么是 1</b>：音游是单人玩法，该字段对内核算术无影响，
        /// 但保持与"单人心智模型"一致，便于日志与快照比对。
        /// </summary>
        private const int SinglePlayerUnitCount = 1;

        /// <summary>
        /// 单帧喂给歌曲时钟的上限（秒）。<b>为什么是 0.05</b>：内核的 AutoPlay 要求单步不超过
        /// 完美窗的整个宽度（±0.045s 合计 0.09s），否则一个音符可能被整窗跳过；0.05 留了余量。
        /// 再大就会在编辑器长帧后出现"自动演奏漏打"，让演示看起来像坏了。
        /// </summary>
        private const double MaxFrameDeltaSeconds = 0.05;

        /// <summary>音游皮肤（渲染状态行与 4 行轨道文本，本类不碰任何 UI 组件）。</summary>
        [SerializeField] private RhythmHud hud = null!;

        /// <summary>
        /// 场次/谱面 ID：交给 <see cref="GameplayInitData"/>，并作为结算广播的场次标识。
        /// 内核只认 2（谱面 2），其它值一律夹到谱面 1（夹取属于内核规则，本类不复制）。
        /// </summary>
        [SerializeField] private int levelId = 1;

        /// <summary>随机种子：固定值让同一谱面的 ±0.012s 抖动与轨道偏移可复现。</summary>
        [SerializeField] private int randomSeed = 20261120;

        /// <summary>是否自动完美演奏（默认开：场景一进来就能看到连击增长与全 Perfect）。</summary>
        [SerializeField] private bool autoPlay = true;

        /// <summary>宿主（总线/日志/背包的唯一入口）；销毁时置空。</summary>
        private AIFrameworkUnityHost? _host;

        /// <summary>
        /// 当前对局会话（<see cref="IGameplaySession"/> 视角，与 <see cref="_world"/> 是<b>同一个对象</b>）。
        /// 结算后置空，表示会话所有权已交还；重开时与 <see cref="_world"/> 一起替换。
        /// </summary>
        private IGameplaySession? _session;
        private IRhythmReadView? _readView;
        private IRhythmInput? _input;

        /// <summary>本局是否已结算（<c>CollectResult</c> 只允许发生一次，用它兜住重入）。</summary>
        private bool _collected;

        /// <summary>当前歌曲时间（秒；结算后仍可读，无会话时为 0）。</summary>
        public double SongTime
        {
            get
            {
                IRhythmReadView? view = _readView;
                return view != null ? view.SongTime : 0.0;
            }
        }

        /// <summary>当前连击（结算后仍可读，无会话时为 0）。</summary>
        public int Combo
        {
            get
            {
                IRhythmReadView? view = _readView;
                return view != null ? view.Combo : 0;
            }
        }

        /// <summary>当前准确率 <c>0..1</c>（结算后仍可读，无会话时为 0）。</summary>
        public double Accuracy
        {
            get
            {
                IRhythmReadView? view = _readView;
                return view != null ? view.Accuracy : 0.0;
            }
        }

        public void Restart()
        {
            if (!_collected && _readView != null && _readView.IsFinished)
            {
                Finish();
            }

            CreateWorld();
        }

        public void HitLane(int lane)
        {
            IRhythmInput? input = _input;
            if (input != null)
            {
                input.Hit(lane);
            }
        }

        public void ToggleAutoPlay()
        {
            autoPlay = !autoPlay;

            IRhythmInput? input = _input;
            if (input != null)
            {
                input.AutoPlay = autoPlay;
            }

            AIFrameworkUnityHost? host = _host;
            if (host != null)
            {
                host.Log.Info("[Rhythm] 自动演奏=" + autoPlay);
            }
        }

        /// <summary>
        /// 建宿主并开局。<b>为什么在 <c>Awake</c> 而不是 <c>Start</c></b>：HUD 的按钮订阅与首帧渲染要在
        /// 玩家可能点下去之前就绪；挂到 <c>Start</c> 会留一个"第一次点击没反应"的空窗。
        /// </summary>
        private void Awake()
        {
            var host = new AIFrameworkUnityHost();
            host.Initialize();
            _host = host;

            SubscribeHud();
            CreateWorld();
        }

        /// <summary>
        /// 每帧：推动歌曲时钟 → 刷新 HUD → 曲终则结算一次。
        /// <b>顺序不可换</b>：先 Tick 再渲染，玩家看到的就是这一步之后的真实连击/判定；
        /// 先渲染再 Tick 会让画面永远慢一格（曲终也要多等一帧才显示结果）。
        /// </summary>
        private void Update()
        {
            IGameplaySession? session = _session;
            IRhythmInput? input = _input;
            if (session == null || input == null)
            {
                return;
            }

            input.Tick(EffectiveDeltaSeconds());

            RenderHud();

            if (!_collected && session.IsFinished)
            {
                Finish();
            }
        }

        /// <summary>退订 HUD 并释放宿主（<c>Dispose</c> 会丢弃未结算的会话引用）。</summary>
        private void OnDestroy()
        {
            UnsubscribeHud();

            _session = null;
            _readView = null;
            _input = null;
            _collected = true;

            AIFrameworkUnityHost? host = _host;
            _host = null;
            if (host != null)
            {
                host.Dispose();
            }
        }

        private void CreateWorld()
        {
            AIFrameworkUnityHost? host = _host;
            if (host == null)
            {
                return;
            }

            _session = null;
            _readView = null;
            _input = null;
            _collected = false;

            if (host.Sessions.HasActiveSession)
            {
                host.Sessions.Release();
            }

            var init = new GameplayInitData(levelId, randomSeed, SinglePlayerUnitCount);
            IGameplaySession session = host.Sessions.Begin(
                new GameplayCartridgeId("Rhythm"),
                in init,
                new RhythmLaunchOptions(autoPlay));
            IRhythmReadView? readView = session as IRhythmReadView;
            IRhythmInput? input = session as IRhythmInput;
            if (readView == null || input == null)
            {
                host.Log.Error("[Rhythm] 会话未实现 IRhythmReadView/IRhythmInput，本局已放弃。");
                host.Sessions.Release();
                _collected = true;
                return;
            }

            _session = session;
            _readView = readView;
            _input = input;

            RenderHud();

            host.Log.Info("[Rhythm] 开局：场次=" + levelId
                + " 谱面=" + readView.LevelId
                + " 音符=" + readView.NoteCount
                + " 曲长=" + readView.SongLengthSeconds + "s"
                + " 种子=" + randomSeed
                + " 自动演奏=" + input.AutoPlay);
        }

        private void Finish()
        {
            AIFrameworkUnityHost? host = _host;
            IGameplaySession? session = _session;
            IRhythmReadView? readView = _readView;
            if (host == null || session == null || readView == null || _collected)
            {
                return;
            }

            // 先置标记再结算：CollectResult 失败（未结束/二次结算）时不允许再重试，否则每帧都会抛一次。
            _collected = true;
            _session = null;

            RhythmJudgement best = BestJudgement(readView);
            double accuracy = readView.Accuracy;
            int chartId = readView.LevelId;
            int maxCombo = readView.MaxCombo;

            GameplayResult result;
            try
            {
                result = host.Sessions.EndAndCollect();
            }
            catch (InvalidOperationException exception)
            {
                host.Log.Error("[Rhythm] 结算失败：" + exception.Message);
                return;
            }

            host.PublishGameFinished(GameplayKernelType.Turn, levelId, result.IsVictory);

            var loots = result.Loots;
            for (int i = 0; i < loots.Count; i++)
            {
                LootItem loot = loots[i];
                host.Bus.Send(new GrantItemCommand(loot.ItemId, loot.Count, MetaReasonTags.GameLoot));
            }

            RhythmHud? view = hud;
            if (view != null)
            {
                view.ShowResult(best, accuracy);
            }

            host.Log.Info("[Rhythm] 结算：场次=" + levelId
                + " 谱面=" + chartId
                + " 胜负=" + result.IsVictory
                + " 准确率=" + accuracy.ToString("P1")
                + " 最佳判定=" + best
                + " 最高连击=" + maxCombo
                + " 战利品条目=" + loots.Count);
        }

        /// <summary>把 HUD 的"重新开始 / 4 个轨道按钮"接到本类（<c>Awake</c> 调用，与 <see cref="OnDestroy"/> 严格配对）。</summary>
        private void SubscribeHud()
        {
            RhythmHud? view = hud;
            if (view == null)
            {
                return;
            }

            view.OnRestartClicked += HandleRestartClicked;
            view.OnLaneClicked += HandleLaneClicked;
        }

        /// <summary>退订 HUD（避免场景重载后残留监听导致一次点击触发两次）。</summary>
        private void UnsubscribeHud()
        {
            RhythmHud? view = hud;
            if (view == null)
            {
                return;
            }

            view.OnRestartClicked -= HandleRestartClicked;
            view.OnLaneClicked -= HandleLaneClicked;
        }

        /// <summary>点"重新开始"：无论局中还是终局，都走同一条重建路径。</summary>
        private void HandleRestartClicked()
        {
            Restart();
        }

        /// <summary>点某条轨道：直接转发给内核判定，命中与否由内核决定。</summary>
        /// <param name="lane">轨道下标（0..3）。</param>
        private void HandleLaneClicked(int lane)
        {
            HitLane(lane);
        }

        /// <summary>渲染一次（会话可能已不在，故先取本地副本；视图为空时 HUD 自己会跳过）。</summary>
        private void RenderHud()
        {
            RhythmHud? view = hud;
            IRhythmReadView? readView = _readView;
            if (view != null && readView != null)
            {
                view.Render(readView);
            }
        }

        private static RhythmJudgement BestJudgement(IRhythmReadView readView)
        {
            if (readView.PerfectCount > 0)
            {
                return RhythmJudgement.Perfect;
            }

            if (readView.GreatCount > 0)
            {
                return RhythmJudgement.Great;
            }

            if (readView.GoodCount > 0)
            {
                return RhythmJudgement.Good;
            }

            return RhythmJudgement.Miss;
        }

        /// <summary>
        /// 本帧要喂给内核的时间（秒）：<see cref="Time.deltaTime"/> 夹到 <see cref="MaxFrameDeltaSeconds"/>。
        /// <para>
        /// <b>为什么不夹到 0</b>：暂停/首帧送来 0 是合法状态，内核自己会忽略非正数增量；
        /// 这里只负责"长帧不要一次跨过整个完美窗"。
        /// </para>
        /// </summary>
        /// <returns>0..<see cref="MaxFrameDeltaSeconds"/> 之间的帧增量。</returns>
        private static double EffectiveDeltaSeconds()
        {
            double delta = Time.deltaTime;
            return delta > MaxFrameDeltaSeconds ? MaxFrameDeltaSeconds : delta;
        }
    }
}
