#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Ai;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Numerics;
using AIFramework.Contracts.Ports;
using AIFramework.Adapters.Unity.Demo;
using AIFramework.Core.Ai;
using AIFramework.Core.Gameplay;
using AIFramework.Core.Replay;
using AIFramework.Core.Services;
using AIFramework.Features.Arena;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIFramework.Adapters.Unity.Battle
{
    /// <summary>
    /// 竞技场 Unity 适配。装配每波会话，并在逻辑步之间同步场景碰撞体；
    /// 正常运行与回放共用竞技场规则与敌人意图。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ArenaController : MonoBehaviour
    {
        /// <summary>
        /// 内置回退波数：<c>TbArenaWave</c> 缺失或非法时仍按老的三波跑。
        /// <para>
        /// <b>为什么保留常量而不是"没表就不开局"</b>：竞技场是演示场景，表没打进包时应当仍然能玩；
        /// 但"表没配"和"表读坏了"必须能区分开，所以回退时一律打 Warn（见 <see cref="LoadWaveTable"/>）。
        /// </para>
        /// </summary>
        private const int BuiltInWaves = ArenaRules.BuiltInWaves;

        /// <summary>波次表所在目录（相对资源包，与宿主/塔防控制器同一约定）。</summary>
        private const string TableRelativeDirectory = "AIFrameworkDemo";

        private const int EnemyAiLogIntervalFrames = 30;
        private const float ProjectileRadius = 0.1f;

        /// <summary>第一波序号（<see cref="CurrentWave"/> 从这个值开始）。</summary>
        private const int FirstWave = 1;

        /// <summary>竞技场皮肤（渲染状态行与重开按钮，本类不碰任何 UI 组件）。</summary>
        [SerializeField] private ArenaHud hud = null!;

        /// <summary>关卡 ID，进门前快照的一部分。</summary>
        [SerializeField] private int levelId = 1;

        /// <summary>随机种子：固定值让"同一波同一布场"可复现。</summary>
        [SerializeField] private int randomSeed = 20261120;

        /// <summary>每个逻辑步的固定时长（秒）。默认与强实时内核的帧长一致，便于对拍。</summary>
        [SerializeField] private float fixedStepSeconds = AIFramework.Kernel.Realtime.BattleWorld.DefaultFixedDeltaSeconds;

        /// <summary>宿主（总线/会话/日志/背包的唯一入口）；销毁时置空。</summary>
        private AIFrameworkUnityHost? _host;

        private sealed class ArenaRun : IDisposable
        {
            internal readonly GameplaySessionHost Sessions;
            internal readonly UnitySpatialQuery Spatial;
            internal readonly Transform Root;
            internal readonly UnityRandomSource Random;
            internal readonly ArenaEnemyAi Enemy = new ArenaEnemyAi(new BehaviorTree(ArenaEnemyStrategy.Create()));
            internal readonly ArenaEnemyDecision Decide;
            internal ArenaStepClock Clock;
            internal GameplaySessionHost.Lease? Lease;
            internal RealtimeSceneBinder? Binder;
            internal UnitHandle Protagonist;
            internal int NextWaveStartFrame;
            internal WaveSpec Wave;

            internal ArenaRun(GameplaySessionHost sessions, UnitySpatialQuery spatial, Transform root, int seed, float step)
            {
                Sessions = sessions;
                Spatial = spatial;
                Root = root;
                Random = new UnityRandomSource(seed);
                Clock = new ArenaStepClock(step);
                Decide = Enemy.Tick;
            }

            internal IGameplaySession? Session => Lease?.IsCurrent == true ? Lease.Session : null;

            public void Dispose() => ReleaseWave();

            internal void ReleaseWave()
            {
                try
                {
                    Binder?.Dispose();
                }
                finally
                {
                    Binder = null;
                    Lease?.Dispose();
                    Lease = null;
                }
            }
        }

        private ArenaRun? _live;
        private OperationId _settlementOperationId;

        /// <summary>敌人 AI 诊断日志的帧计数（每 <see cref="EnemyAiLogIntervalFrames"/> 帧输出一条）。</summary>
        private int _enemyAiLogCounter;

        /// <summary>借用常驻宿主的音效服务，卸载场景时只释放引用。</summary>
        private UnityAudioService? _audio;

        /// <summary>
        /// 音效选择器（纯逻辑，在 Core）。控制器持有它只为把"本局请求了多少条 cue"暴露成
        /// <see cref="AudioCueCount"/>；规则本身一个字都不在这里。
        /// </summary>
        private BattleAudioCueSelector? _audioSelector;

        /// <summary>音效桥：每帧把帧差翻成 cue 再交给 <see cref="_audio"/>。</summary>
        private BattleAudioBridge? _audioBridge;

        /// <summary>
        /// 帧快照采样器：把本波的两个只读视图 + 反射计数拼成 <c>BattleAudioFrame</c>。
        /// <b>换波不用换它</b>：差值口径已把"新会话基线"钳成 0（见 <c>BattleAudioFrameSampler</c> 注释）。
        /// </summary>
        private BattleAudioFrameSampler? _audioSampler;

        /// <summary>本局的回放脚本（种子 + 每波布场参数）；开局时生成，重开再生成。</summary>
        private ArenaReplayScript? _script;

        /// <summary>本局的录制器：每帧一个状态指纹；结算后保留，供"回放上一局"使用。</summary>
        private ArenaRecorder? _recorder;

        /// <summary>回放是否正在同步执行（期间禁止 <see cref="Update"/> 再推进真实战局）。</summary>
        private bool _replaying;

        /// <summary>最近一次回放是否逐帧一致（未回放或回放中断时为 <c>false</c>）。</summary>
        private bool _lastReplayMatched;

        /// <summary>最近一次回放已比对的帧数（未回放时为 0）。</summary>
        private int _lastReplayFrames;

        /// <summary>当前波次；结束后归 <see cref="FirstWave"/> 之外的 0。</summary>
        private int _wave;

        /// <summary>
        /// 本场总波数：优先取 <c>TbArenaWave</c> 的行数，缺表/非法时为 <see cref="BuiltInWaves"/>。
        /// <b>它只在开局前变一次</b>（<see cref="LoadWaveTable"/>），之后整局只读，回放脚本与它同源。
        /// </summary>
        private int _totalWaves = BuiltInWaves;

        /// <summary>
        /// 表驱动的每波参数；<c>null</c> = 没读到表（回退内置三波）。
        /// <para>
        /// <b>为什么只存"表里写了什么"而不是换算后的 <see cref="WaveSpec"/></b>：布场的唯一真源是回放脚本，
        /// 表在这里只是"生成脚本的原料"。把换算结果也缓存一份，回放局就一定会在"表被改过"时与录制局分叉。
        /// </para>
        /// </summary>
        private ArenaWaveRow[]? _tableWaves;

        /// <summary>整场累计推进的逻辑帧数（兜底上限按它算，而不是按单场帧号）。</summary>
        private int _framesTotal;

        /// <summary>已结束波次累计的反射次数（当前波的实时值另算，见 <see cref="ReflectedCount"/>）。</summary>
        private int _reflectedTotal;

        /// <summary>本场竞技场是否已结算（<c>EndAndCollect</c> 只允许发生一次）。</summary>
        private bool _finished;

        /// <summary>本场竞技场是否胜利（结算后与内核结果对齐）。</summary>
        private bool _isVictory;

        /// <summary>当前波次，1..<see cref="TotalWaves"/>；结束（胜利/失败/超时）后为 0。</summary>
        public int CurrentWave
        {
            get { return _wave; }
        }

        /// <summary>总波次：波次表（<c>TbArenaWave</c>）的行数；缺表/非法时为内置的 3 波。</summary>
        public int TotalWaves
        {
            get { return _totalWaves; }
        }

        /// <summary>本场竞技场是否胜利（未结算时为 <c>false</c>）。</summary>
        public bool IsVictory
        {
            get { return _isVictory; }
        }

        /// <summary>
        /// 最近一次敌人 AI 求值输出的动作（诊断；无敌人或尚未开局为 <see cref="BehaviorAction.None"/>）。
        /// <b>它是"最后一个被求值的敌人"的动作</b>，不是全队聚合结果；只用于观感排查，不参与胜负判定。
        /// </summary>
        public BehaviorAction LastEnemyAction
        {
            get
            {
                ArenaEnemyAi? ai = _live?.Enemy;
                return ai != null ? ai.LastAction : BehaviorAction.None;
            }
        }

        /// <summary>最近一次敌人 AI 求值访问的节点数（诊断，口径见 <c>BehaviorTree.EvaluationsUsed</c>）。</summary>
        public int LastEnemyEvaluationCount
        {
            get
            {
                ArenaEnemyAi? ai = _live?.Enemy;
                return ai != null ? ai.LastEvaluationCount : 0;
            }
        }

        /// <summary>最近一次"回放上一局"是否逐帧一致（未回放过或回放中断时为 <c>false</c>）。</summary>
        public bool LastReplayMatched
        {
            get { return _lastReplayMatched; }
        }

        /// <summary>最近一次"回放上一局"已比对的帧数（未回放时为 0）。</summary>
        public int LastReplayFrames
        {
            get { return _lastReplayFrames; }
        }

        /// <summary>
        /// 本局音效桥累计请求播放的 cue 条数（生命周期累计，重开不清）。
        /// <para>
        /// 剪辑采样由 PlayMode 单独验证，请求数不代表实际播放次数。
        /// </para>
        /// </summary>
        public int AudioCueCount
        {
            get
            {
                BattleAudioCueSelector? selector = _audioSelector;
                return selector != null ? selector.EmittedCount : 0;
            }
        }

        /// <summary>
        /// 累计反射次数（已结束波次 + 当前波实时值）。
        /// <b>为什么是 internal 而不是 public</b>：公开面只放"波次/胜负/回放结果"这类场景契约，
        /// 这是给同程序集的 <see cref="ArenaHud"/> 拼状态行用的诊断值，不该出现在场景对外契约里。
        /// </summary>
        internal int ReflectedCount
        {
            get
            {
                IRealtimeSandbox? sandbox = _live?.Session as IRealtimeSandbox;
                return _reflectedTotal + (sandbox != null ? sandbox.ReflectedCount : 0);
            }
        }

        /// <summary>
        /// 建宿主 → 挂 HUD 事件 → 布第一波。<b>为什么在 <c>Awake</c> 而不是 <c>Start</c></b>：
        /// 重开按钮的订阅要在玩家可能点下去之前挂好，第一波的布场也要在第一次 <c>Update</c> 之前完成。
        /// </summary>
        private void Awake()
        {
            AIFrameworkUnityHost host;
            try
            {
                host = AIFrameworkApp.EnsureHost();
            }
            catch (Exception exception) when (exception is InvalidOperationException
                || exception is ArgumentException
                || exception is IOException)
            {
                // 宿主装配失败（存档目录不可写等）时不能静默：整场竞技场都没法玩了。
                Debug.LogError("[Arena] 宿主装配失败：" + exception.Message);
                _finished = true;
                return;
            }

            _host = host;


            // 波次表必须在第一波布场之前读完：总波数与每波参数都会被开局路径（CreateScript/StartWave）读到。
            // 读失败只 Warn 并回退内置三波——竞技场是演示场景，"表没配"不该让整场玩不了。
            LoadWaveTable(host);

            _audio = host.Audio;
            _audioSelector = new BattleAudioCueSelector();
            _audioBridge = new BattleAudioBridge(_audio, _audioSelector);
            _audioSampler = new BattleAudioFrameSampler();

            // T8-1 敌人 AI：树在开局前编译一次（配置校验也发生在这一刻），之后每波复用。
            // 决策是纯函数（只读视图 + 黑板），所以回放局能逐帧复现同一串动作。

            ArenaHud? view = hud;
            if (view != null)
            {
                view.OnRestartClicked += HandleRestartClicked;
                view.OnReplayClicked += HandleReplayClicked;
            }
            else
            {
                host.Log.Error("[Arena] hud 未注入，竞技场没有任何状态显示与重开入口。");
            }

            StartArena();
        }

        private void Update()
        {
            ArenaRun? run = _live;
            if (run?.Session == null || _finished || _replaying)
            {
                return;
            }

            int steps = run.Clock.Consume(Time.deltaTime);
            for (int i = 0; i < steps && !_finished && run.Session != null; i++)
            {
                ArenaWaveOutcome outcome = AdvanceFrame(run, _wave, _totalWaves, ++_framesTotal, verifier: null);
                switch (outcome)
                {
                    case ArenaWaveOutcome.NextWave:
                        _reflectedTotal = ReflectedCount;
                        StartWave(_wave + 1);
                        break;
                    case ArenaWaveOutcome.Victory:
                    case ArenaWaveOutcome.Defeat:
                    case ArenaWaveOutcome.Timeout:
                        Finish();
                        break;
                }
            }

            if (steps > 0 && !_finished)
            {
                RenderHud();
            }
        }

        /// <summary>推进、采样、同步碰撞体，再提交下一步的敌人意图和判定波次。</summary>
        private ArenaWaveOutcome AdvanceFrame(
            ArenaRun run, int wave, int waveCount, int frames, ArenaReplayVerifier? verifier)
        {
            IGameplaySession session = run.Lease!.Session;
            float stepSeconds = run.Clock.StepSeconds;
            session.Step(stepSeconds);

            bool live = verifier == null;
            if (live)
            {
                TickAudio(session, stepSeconds);
            }

            // 下一逻辑步可以紧接着在同一个渲染帧中执行。
            run.Binder!.Sync();

            var units = (IUnitWorldReadView)session;
            var projectiles = (IProjectileWorldReadView)session;
            ArenaField field = ArenaRules.ReadField(units, run.Protagonist);
            ArenaWaveOutcome outcome = ArenaRules.ResolveWave(in field, wave, waveCount, frames, run.NextWaveStartFrame);
            long fingerprint = StateFingerprint.Of(units, projectiles);
            if (verifier != null)
            {
                verifier.PushFrame(fingerprint, outcome);
            }
            else
            {
                _recorder?.RecordFrame(fingerprint, outcome);
            }

            if (outcome == ArenaWaveOutcome.Continue)
            {
                int moved = ArenaEnemyMotion.SubmitMoves(
                    run.Decide, units, projectiles, (IIntentWriter)session, run.Protagonist, field.AliveEnemies, wave,
                    stepSeconds, run.Wave.EnemyHp, run.Wave.EnemySpeedPermille);
                if (live && ++_enemyAiLogCounter >= EnemyAiLogIntervalFrames)
                {
                    _enemyAiLogCounter = 0;
                    _host?.Log.Info("[Arena][AI] 波=" + wave + "，存活敌=" + field.AliveEnemies
                        + "，动作=" + LastEnemyAction + "，求值节点=" + LastEnemyEvaluationCount + "，本帧位移敌=" + moved);
                }
            }

            return outcome;
        }

        /// <summary>在波次释放之前采样音效，节流窗口按逻辑步长计时。</summary>
        private void TickAudio(IGameplaySession session, float stepSeconds)
        {
            BattleAudioBridge? bridge = _audioBridge;
            BattleAudioFrameSampler? sampler = _audioSampler;
            UnityAudioService? audio = _audio;
            if (bridge == null || sampler == null || audio == null)
            {
                return;
            }

            BattleAudioFrame frame = sampler.Capture((IUnitWorldReadView)session, (IProjectileWorldReadView)session, (IRealtimeSandbox)session);
            bridge.Tick(audio, in frame, stepSeconds);
        }

        private void StartWave(int wave)
        {
            AIFrameworkUnityHost? host = _host;
            ArenaReplayScript? script = _script;
            _wave = wave;
            if (host == null || script == null || _live == null || !TryBeginWave(host, _live, script, wave, _framesTotal))
            {
                _finished = true;
                _wave = 0;
            }
        }

        private bool TryBeginWave(
            AIFrameworkUnityHost host, ArenaRun run, ArenaReplayScript script, int wave, int framesUsed)
        {
            run.ReleaseWave();
            WaveSpec spec = script.Waves[wave - FirstWave];
            bool ready = false;
            try
            {
                var init = new GameplayInitData(levelId, run.Random.NextInt(1, int.MaxValue), spec.EnemyCount + 1);
                run.Lease = run.Sessions.BeginOwned(GameplayCartridgeId.Realtime, in init);
                IGameplaySession session = run.Lease.Session;
                if (session is not IRealtimeSandbox sandbox || session is not IUnitWorldReadView units
                    || session is not IProjectileWorldReadView projectiles || session is not IIntentWriter)
                {
                    throw new InvalidOperationException("会话缺少竞技场所需的布场或只读端口。");
                }

                if (session is IGameplayStepContract stepContract
                    && stepContract.StepMode == GameplayStepMode.Fixed)
                {
                    run.Clock = new ArenaStepClock(stepContract.FixedDeltaSeconds);
                }

                run.Wave = spec;
                UnitHandle protagonist = ArenaRules.DeployWave(sandbox, in spec);
                if (!protagonist.IsValid) throw new InvalidOperationException("无法部署主角。");
                run.Protagonist = protagonist;
                int next = script.NextWaveStartFrame(wave, framesUsed, run.Clock.StepSeconds);
                run.NextWaveStartFrame = next;
                UnityKernelFactory.SetRealtimeCompletionRule(session, (view, waveFrames) =>
                    ArenaRules.EvaluateCompletion(view, protagonist, wave, script.WaveCount, framesUsed + waveFrames, next));
                run.Binder = new RealtimeSceneBinder(run.Spatial, units, projectiles, run.Root);
                BindWave(run.Binder, units, projectiles, wave, protagonist);
                ready = true;
            }
            catch (InvalidOperationException exception)
            {
                host.Log.Error("[Arena] 第 " + wave + " 波开局失败：" + exception.Message);
                return false;
            }
            finally
            {
                if (!ready) run.ReleaseWave();
            }

            if (ReferenceEquals(run, _live))
            {
                // 新一波的齐射独立采样，避免与上一波残弹数量相同而漏报。
                _audioSampler?.Reset();
                host.Log.Info("[Arena] 第 " + wave + "/" + _totalWaves + " 波开战：主角 HP=" + ArenaRules.ProtagonistHp
                    + "，敌人=" + spec.EnemyCount + "，已用帧=" + _framesTotal);
            }

            return true;
        }

        private static void BindWave(
            RealtimeSceneBinder binder, IUnitWorldReadView units, IProjectileWorldReadView projectiles, int wave, UnitHandle protagonist)
        {
            int unitCount = units.Count;
            int enemyIndex = 0;
            for (int i = 0; i < unitCount; i++)
            {
                UnitReadView unit = units[i];
                string name = unit.Handle == protagonist ? "Protagonist" : "Enemy_" + wave + "_" + enemyIndex++;
                binder.AddUnit(unit.Handle, unit.Position, unit.Radius, name);
            }

            int projectileCount = projectiles.Count;
            for (int i = 0; i < projectileCount; i++)
            {
                ProjectileReadView projectile = projectiles[i];
                binder.AddProjectile(projectile.Handle, projectile.Position, ProjectileRadius, "Projectile_" + wave + "_" + i);
            }

            Physics.SyncTransforms();
        }

        private void Finish()
        {
            AIFrameworkUnityHost? host = _host;
            ArenaRun? run = _live;
            if (host == null || _finished || run?.Lease?.IsCurrent != true)
            {
                return;
            }

            _reflectedTotal = ReflectedCount;
            _finished = true;
            _wave = 0;
            GameplayResult result;
            try
            {
                result = run.Lease.EndAndCollect();
            }
            catch (InvalidOperationException exception)
            {
                host.Log.Error("[Arena] 结算失败：" + exception.Message);
                return;
            }
            finally
            {
                run.ReleaseWave();
            }

            _isVictory = result.IsVictory;

            ArenaDemoSettlement.Settle(
                host,
                levelId,
                result.IsVictory,
                _script,
                result.SessionId,
                _settlementOperationId);

            ArenaHud? view = hud;
            if (view != null)
            {
                view.ShowResult(result.IsVictory);
            }

            int remaining = result.TryGetDetail(out CombatOutcome outcome)
                ? outcome.RemainingUnits
                : 0;
            host.Log.Info("[Arena] 结算：胜负=" + result.IsVictory
                + "，总帧=" + _framesTotal
                + "，剩余单位=" + remaining
                + "，反射=" + _reflectedTotal
                + "，录制帧=" + RecordedFrames);

            ArenaRecorder? recorder = _recorder;
            if (recorder != null && recorder.DroppedFrames)
            {
                // 容量写满只影响回放尾段，不影响本局结算；显式留痕，避免"回放莫名短一截"。
                host.Log.Warn("[Arena] 录像帧容量耗尽，尾部帧已丢弃（回放只能比对已录部分）。");
            }
        }

        private void OnDestroy()
        {
            ArenaHud? view = hud;
            if (view != null)
            {
                view.OnRestartClicked -= HandleRestartClicked;
                view.OnReplayClicked -= HandleReplayClicked;
            }

            _live?.Dispose();
            _live = null;
            _finished = true;

            // 音效桥只摘引用：Audio 由常驻宿主持有，跨场景不销毁。
            _audio = null;
            _audioBridge = null;
            _audioSampler = null;
            _audioSelector = null;

            _host = null;
        }

        /// <summary>重开按钮：只有已经收场时才允许重来（打一半点重开会让结算报告对不上）。</summary>
        private void HandleRestartClicked()
        {
            if (!_finished)
            {
                return;
            }

            Restart();
        }

        /// <summary>
        /// 回放按钮：只有收场后且确实录到过帧才允许点。
        /// 回放语义（重开一局、逐帧比对指纹）由控制器决定，HUD 不做规则判断。
        /// </summary>
        private void HandleReplayClicked()
        {
            ArenaRecorder? recorder = _recorder;
            if (!_finished || recorder == null || recorder.FrameCount <= 0)
            {
                return;
            }

            ReplayLastRun();
        }

        /// <summary>把竞技场复位到第一波（计数器、胜负标记、反射累计一起清）。</summary>
        private void Restart()
        {
            AIFrameworkUnityHost? host = _host;
            if (host == null)
            {
                return;
            }

            StartArena();

            host.Log.Info("[Arena] 重开：回到第 " + FirstWave + "/" + _totalWaves + " 波。");
        }

        /// <summary>竞技场开局：复位计数并布第一波。</summary>
        private void StartArena()
        {
            AIFrameworkUnityHost host = _host ?? throw new InvalidOperationException("竞技场宿主未初始化。");
            _live?.Dispose();
            _live = new ArenaRun(host.Sessions, host.Spatial, transform, randomSeed, fixedStepSeconds);
            _settlementOperationId = new OperationId("arena:" + Guid.NewGuid().ToString("N"));
            _enemyAiLogCounter = 0;
            _finished = false;
            _isVictory = false;
            _wave = FirstWave;
            _framesTotal = 0;
            _reflectedTotal = 0;

            // 每局一份脚本 + 一份录制器：脚本在构造期复制波次参数，录制器一次性预分配指纹数组。
            _script = CreateScript(randomSeed);
            _recorder = new ArenaRecorder(_script);

            StartWave(FirstWave);
            RenderHud();
        }

        /// <summary>
        /// 在独立物理场景同步核对已录帧，不结算，也不改变实战的推进状态。
        /// </summary>
        /// <returns>回放是否完整且逐帧一致；没有可回放的录制时返回 <c>false</c>。</returns>
        public bool ReplayLastRun()
        {
            AIFrameworkUnityHost? host = _host;
            ArenaRecorder? recorder = _recorder;
            if (host == null || recorder == null || recorder.FrameCount <= 0 || _replaying)
            {
                return false;
            }

            _replaying = true;
            ArenaReplayVerifier verifier = new ArenaReplayVerifier(recorder);
            bool completed = false;
            try
            {
                completed = !recorder.DroppedFrames && RunReplay(host, recorder.Script, verifier, recorder.FrameCount);
            }
            catch (InvalidOperationException exception)
            {
                host.Log.Error("[Arena] 回放中断（会话不可用）：" + exception.Message);
            }
            finally
            {
                _replaying = false;
            }

            _lastReplayFrames = verifier.ComparedFrames;
            _lastReplayMatched = completed && verifier.IsComplete && verifier.IsMatch;

            ArenaHud? view = hud;
            if (view != null)
            {
                view.ShowReplayResult(_lastReplayMatched, verifier.ComparedFrames, verifier.FirstMismatchFrame);
            }

            host.Log.Info("[Arena] 回放" + (_lastReplayMatched ? "一致" : "不一致")
                + "：比对帧=" + verifier.ComparedFrames
                + "，录制帧=" + recorder.FrameCount
                + "，首个不匹配=" + verifier.FirstMismatchFrame);

            return _lastReplayMatched;
        }

        private bool RunReplay(
            AIFrameworkUnityHost host,
            ArenaReplayScript script,
            ArenaReplayVerifier verifier,
            int recordedFrames)
        {
            if (script.WaveCount <= 0 || recordedFrames <= 0)
            {
                return false;
            }

            var scene = SceneManager.CreateScene("ArenaReplay-" + Guid.NewGuid().ToString("N"),
                new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                var root = new GameObject("ArenaReplay");
                SceneManager.MoveGameObjectToScene(root, scene);
                var spatial = host.Spatial.ForScene(scene.GetPhysicsScene());
                var factory = new UnityKernelFactory(spatial, UnityKernelFactory.CreateDefaultPhases());
                factory.InstallBuiltInCartridges();
                using var sessions = new GameplaySessionHost(factory);
                using var replay = new ArenaRun(sessions, spatial, root.transform, script.RandomSeed, _live!.Clock.StepSeconds);
                return VerifyFrames(host, replay, script, verifier, recordedFrames);
            }
            finally
            {
                SceneManager.UnloadSceneAsync(scene);
            }
        }

        private bool VerifyFrames(AIFrameworkUnityHost host, ArenaRun replay, ArenaReplayScript script,
            ArenaReplayVerifier verifier, int recordedFrames)
        {
            int replayLimit = Math.Min(recordedFrames, ArenaRules.FrameBudget(script.WaveCount));
            int wave = FirstWave;
            if (!TryBeginWave(host, replay, script, wave, framesUsed: 0))
            {
                return false;
            }

            for (int frame = 1; frame <= replayLimit; frame++)
            {
                ArenaWaveOutcome outcome = AdvanceFrame(replay, wave, script.WaveCount, frame, verifier);
                switch (outcome)
                {
                    case ArenaWaveOutcome.Continue:
                        break;
                    case ArenaWaveOutcome.NextWave:
                        // 前缀可能正好停在波次边界。
                        if (frame == replayLimit)
                        {
                            return verifier.IsComplete;
                        }

                        if (!TryBeginWave(host, replay, script, ++wave, frame))
                        {
                            return false;
                        }

                        break;
                    default:
                        return frame == recordedFrames && verifier.IsComplete;
                }
            }

            return verifier.IsComplete;
        }

        /// <summary>本局录到的帧数（录制器未就绪时为 0）。</summary>
        public int RecordedFrames => _recorder?.FrameCount ?? 0;

        /// <summary>
        /// 读 <c>TbArenaWave</c> 决定本场波次：成功则用表里的行数与每波参数，失败则 Warn + 回退内置 3 波。
        /// <para>
        /// <b>为什么加载侧还要再校验一遍</b>：<c>tools/wavecheck</c> 只在构建期跑，打包后的 <c>.bin</c> 可能来自旧版本、
        /// 也可能被替换；运行期需要一条底线——"行号连续、数量/血量/速度/间隔在区间内、Boss 只在最后一行"，
        /// 保证布场不会越界。至于难度曲线好不好玩（回落、节奏突变），那是设计问题，不该让整场退化成 3 波。
        /// </para>
        /// <para>
        /// <b>为什么失败不是静默回退</b>：静默回退会让"表没打进包"和"表被配坏了"在真机上完全一样（都只是少打几波），
        /// 排查成本极高；这里一律 Warn 并带上原因。
        /// </para>
        /// </summary>
        /// <param name="host">宿主（资源端口与日志的唯一入口）。</param>
        private void LoadWaveTable(AIFrameworkUnityHost host)
        {
            _tableWaves = null;
            _totalWaves = BuiltInWaves;

            try
            {
                IBinaryTableLoader loader = host.TableLoader;
                byte[]? payload = loader.Load(ArenaWaveTableReader.TableName);
                if (payload == null)
                {
                    host.Log.Warn("[Arena] 没有找到波次表 " + ArenaWaveTableReader.TableName + ".bin（"
                        + TableRelativeDirectory + "），回退内置 " + BuiltInWaves + " 波。");
                    return;
                }

                ArenaWaveRow[] rows = ArenaWaveTableReader.Parse(payload);
                _tableWaves = rows;
                _totalWaves = rows.Length;

                int minEnemies = rows[0].EnemyCount;
                int maxEnemies = rows[0].EnemyCount;
                int bossWave = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    if (rows[i].EnemyCount < minEnemies)
                    {
                        minEnemies = rows[i].EnemyCount;
                    }

                    if (rows[i].EnemyCount > maxEnemies)
                    {
                        maxEnemies = rows[i].EnemyCount;
                    }

                    if (rows[i].IsBoss)
                    {
                        bossWave = rows[i].WaveIndex;
                    }
                }

                host.Log.Info("[Arena] 波次表已加载：" + rows.Length + " 波，每波敌人 " + minEnemies + ".." + maxEnemies
                    + "，Boss 波=" + (bossWave > 0 ? bossWave.ToString() : "无")
                    + "，整局帧预算=" + ArenaRules.FrameBudget(rows.Length));
            }
            catch (Exception exception) when (exception is InvalidDataException
                || exception is InvalidOperationException
                || exception is IOException
                || exception is ArgumentException)
            {
                _tableWaves = null;
                _totalWaves = BuiltInWaves;
                host.Log.Warn("[Arena] 波次表 " + ArenaWaveTableReader.TableName + " 读取失败，回退内置 "
                    + BuiltInWaves + " 波：" + exception.Message);
            }
        }

        /// <summary>
        /// 生成本局的回放脚本：种子 + 每波敌人数量/半径（波数取 <see cref="_totalWaves"/>）。
        /// <b>位置不放进脚本</b>：它是 <c>(序号, 数量)</c> 的纯函数，同一份代码必然算出同一组坐标。
        /// <b>波次参数只从"表或内置常量"取</b>（<see cref="SpecFromData"/>），绝不回读上一局的脚本——
        /// 否则重开会在表被改过时把旧参数带进新一局，录制/回放的口径就再也对不上了。
        /// </summary>
        private ArenaReplayScript CreateScript(int seed)
        {
            int waveCount = _totalWaves > 0 ? _totalWaves : BuiltInWaves;
            WaveSpec[] waves = new WaveSpec[waveCount];
            for (int i = 0; i < waveCount; i++)
            {
                waves[i] = SpecFromData(FirstWave + i);
            }

            return new ArenaReplayScript(seed, waveCount, waves);
        }

        private WaveSpec SpecFromData(int wave)
        {
            int index = wave - FirstWave;
            ArenaWaveRow[]? tableWaves = _tableWaves;
            if (tableWaves != null && index >= 0 && index < tableWaves.Length)
            {
                ArenaWaveRow row = tableWaves[index];
                return new WaveSpec(row.EnemyCount, ArenaRules.DefaultEnemyRadius, row.SpawnIntervalMs,
                    row.EnemyHp, row.EnemySpeedPermille, row.RewardGold);
            }

            return new WaveSpec(wave == FirstWave ? 2 : 3, ArenaRules.DefaultEnemyRadius);
        }

        /// <summary>渲染一次 HUD（会话可能已被置空，故先取本地副本）。</summary>
        private void RenderHud()
        {
            ArenaHud? view = hud;
            if (view != null)
            {
                view.Render(this, _live?.Session as IUnitWorldReadView, _live?.Session as IProjectileWorldReadView);
            }
        }

    }

    /// <summary>
    /// <c>TbArenaWave</c> 的一行：纯数据，列序与 <c>tables/TbArenaWave.json</c> 一致。
    /// <para>
    /// <b>为什么和 <see cref="ArenaController"/> 挤在同一个文件</b>：本轮改动范围只允许动这一个适配层文件，
    /// 而 Unity 程序集不能引用 <c>tools/wavecheck</c>（net10.0 工具工程），运行期读取器只能与控制器同文件；
    /// 构建期规则仍只在 <c>tools/wavecheck</c>，两边刻意不共享代码（工具侧多查"设计味道"，运行期只保底线）。
    /// </para>
    /// </summary>
    internal readonly struct ArenaWaveRow
    {
        /// <summary>构造一行。</summary>
        /// <param name="waveIndex">波次序号（1 起）。</param>
        /// <param name="enemyCount">本波敌人数量。</param>
        /// <param name="enemyHp">单个敌人血量。</param>
        /// <param name="enemySpeedPermille">敌人移动速度千分比。</param>
        /// <param name="spawnIntervalMs">整波齐射与上一波开场的最短间隔（毫秒）。</param>
        /// <param name="rewardGold">本波计入通关奖励的金币。</param>
        /// <param name="bossFlag">Boss 标记（0 / 1）。</param>
        internal ArenaWaveRow(
            int waveIndex,
            int enemyCount,
            int enemyHp,
            int enemySpeedPermille,
            int spawnIntervalMs,
            int rewardGold,
            int bossFlag)
        {
            WaveIndex = waveIndex;
            EnemyCount = enemyCount;
            EnemyHp = enemyHp;
            EnemySpeedPermille = enemySpeedPermille;
            SpawnIntervalMs = spawnIntervalMs;
            RewardGold = rewardGold;
            BossFlag = bossFlag;
        }

        /// <summary>波次序号（1 起）。</summary>
        internal int WaveIndex { get; }

        /// <summary>本波敌人数量。</summary>
        internal int EnemyCount { get; }

        /// <summary>单个敌人血量。</summary>
        internal int EnemyHp { get; }

        /// <summary>敌人速度（千分比）。</summary>
        internal int EnemySpeedPermille { get; }

        /// <summary>出怪间隔（毫秒）。</summary>
        internal int SpawnIntervalMs { get; }

        /// <summary>通关奖励金币。</summary>
        internal int RewardGold { get; }

        /// <summary>Boss 标记（0 / 1）。</summary>
        internal int BossFlag { get; }

        /// <summary>本行是否 Boss 波。</summary>
        internal bool IsBoss
        {
            get { return BossFlag == 1; }
        }
    }

    /// <summary>
    /// <c>TbArenaWave.bin</c> 的读取器：布局 = <c>[int32 行数]</c> + 每行 7 个 int32（列序即解析顺序）。
    /// <para>
    /// <b>为什么一处不合法就整表失败</b>：波次表是"整条时间轴"，少一行会让后面的波次编号全部前移；
    /// 悄悄跳过坏行等于把"第 7 波少一个 0"变成"第 7 波还在、只是参数变了"，真机上只会表现为"这波怎么这么弱"。
    /// 失败后由 <see cref="ArenaController"/> 统一 Warn 并回退内置波次，至少行为是可解释的。
    /// </para>
    /// </summary>
    internal static class ArenaWaveTableReader
    {
        /// <summary>表名（与 <c>tables/TbArenaWave.json</c> 的 <c>table</c> 字段一致）。</summary>
        internal const string TableName = "TbArenaWave";

        /// <summary><c>enemyCount</c> 允许区间。</summary>
        private const int MinEnemyCount = 1;

        /// <summary><c>enemyCount</c> 允许区间。</summary>
        private const int MaxEnemyCount = 30;

        /// <summary><c>enemyHp</c> 允许区间。</summary>
        private const int MinEnemyHp = 1;

        /// <summary><c>enemyHp</c> 允许区间。</summary>
        private const int MaxEnemyHp = 10000;

        /// <summary><c>enemySpeedPermille</c> 允许区间。</summary>
        private const int MinEnemySpeedPermille = 0;

        /// <summary><c>enemySpeedPermille</c> 允许区间。</summary>
        private const int MaxEnemySpeedPermille = 3000;

        /// <summary><c>spawnIntervalMs</c> 允许区间。</summary>
        private const int MinSpawnIntervalMs = 50;

        /// <summary><c>spawnIntervalMs</c> 允许区间。</summary>
        private const int MaxSpawnIntervalMs = 10000;

        /// <summary>解析整张表；任何一行不合法都抛 <see cref="InvalidDataException"/>。</summary>
        /// <param name="payload">表的字节流。</param>
        /// <returns>按行序排列的波次。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="payload"/> 为 <c>null</c>。</exception>
        /// <exception cref="InvalidDataException">长度、行号、列值或 Boss 位置不合法。</exception>
        internal static ArenaWaveRow[] Parse(byte[] payload)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            TbArenaWaveRow[] rawRows = TbArenaWaveReader.Parse(payload);
            int rowCount = rawRows.Length;
            if (rowCount <= 0)
            {
                throw new InvalidDataException("波次表行数为 " + rowCount + "，至少要有 1 波。");
            }

            var rows = new ArenaWaveRow[rowCount];
            for (int i = 0; i < rowCount; i++)
            {
                TbArenaWaveRow raw = rawRows[i];
                int waveIndex = raw.WaveIndex;
                int enemyCount = raw.EnemyCount;
                int enemyHp = raw.EnemyHp;
                int enemySpeed = raw.EnemySpeedPermille;
                int spawnInterval = raw.SpawnIntervalMs;
                int rewardGold = raw.RewardGold;
                int bossFlag = raw.BossFlag;

                if (waveIndex != i + 1)
                {
                    throw new InvalidDataException(
                        "波次表第 " + (i + 1) + " 行的 waveIndex 为 " + waveIndex + "，要求从 1 开始连续递增。");
                }

                EnsureRange(waveIndex, "enemyCount", enemyCount, MinEnemyCount, MaxEnemyCount);
                EnsureRange(waveIndex, "enemyHp", enemyHp, MinEnemyHp, MaxEnemyHp);
                EnsureRange(waveIndex, "enemySpeedPermille", enemySpeed, MinEnemySpeedPermille, MaxEnemySpeedPermille);
                EnsureRange(waveIndex, "spawnIntervalMs", spawnInterval, MinSpawnIntervalMs, MaxSpawnIntervalMs);

                if (rewardGold < 0)
                {
                    throw new InvalidDataException(
                        "波次表 waveIndex=" + waveIndex + " 的 rewardGold 为负数：" + rewardGold + "。");
                }

                if (bossFlag != 0 && bossFlag != 1)
                {
                    throw new InvalidDataException(
                        "波次表 waveIndex=" + waveIndex + " 的 bossFlag 只能是 0 或 1，实际 " + bossFlag + "。");
                }

                if (bossFlag == 1 && i != rowCount - 1)
                {
                    throw new InvalidDataException(
                        "波次表 waveIndex=" + waveIndex + " 标了 bossFlag=1 但不是最后一行（最后一行 waveIndex="
                        + rowCount + "）：Boss 必须且只能是最终波。");
                }

                rows[i] = new ArenaWaveRow(
                    waveIndex, enemyCount, enemyHp, enemySpeed, spawnInterval, rewardGold, bossFlag);
            }

            return rows;
        }

        private static void EnsureRange(int waveIndex, string column, int value, int min, int max)
        {
            if (value < min || value > max)
            {
                throw new InvalidDataException(
                    "波次表 waveIndex=" + waveIndex + " 的 " + column + "=" + value
                    + " 越界（允许 " + min + ".." + max + "）。");
            }
        }
    }
}
