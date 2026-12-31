#nullable enable
using System;

namespace AIFramework.Features.Arena
{
    /// <summary>
    /// 一局竞技场的可重放脚本：随机种子 + 每波敌人参数（本局不含玩家输入）。
    /// <para>
    /// 固定逻辑步、布场脚本和确定性的敌人决策共同生成位移意图。
    /// 回放用逐帧状态指纹和最后一帧的波次结果核对本局或已录前缀。
    /// </para>
    /// <para>
    /// <b>防御性复制</b>：构造期把传入数组复制一份，之后调用方改自己的数组不会影响脚本。
    /// 本类不依赖 Unity，可在纯 .NET 环境直接构造与断言。
    /// </para>
    /// </summary>
    public sealed class ArenaReplayScript
    {
        /// <summary>构造期复制出的每波参数；只读使用，长度恒等于 <see cref="WaveCount"/>。</summary>
        private readonly WaveSpec[] _waves;

        /// <summary>
        /// 构造脚本。
        /// </summary>
        /// <param name="randomSeed">每次实战或回放独立创建随机流的初始种子。</param>
        /// <param name="waveCount">参与回放的波次数，必须落在 <c>0..waves.Length</c>。</param>
        /// <param name="waves">每波敌人参数；构造期只复制前 <paramref name="waveCount"/> 项。</param>
        /// <exception cref="ArgumentNullException"><paramref name="waves"/> 为 <c>null</c>。</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="waveCount"/> 为负数或超过数组长度。</exception>
        public ArenaReplayScript(int randomSeed, int waveCount, WaveSpec[] waves)
        {
            if (waves == null)
            {
                throw new ArgumentNullException(nameof(waves));
            }

            if (waveCount < 0 || waveCount > waves.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(waveCount),
                    waveCount,
                    "波次数必须落在 0..waves.Length 之间。");
            }

            RandomSeed = randomSeed;
            WaveCount = waveCount;

            _waves = new WaveSpec[waveCount];
            Array.Copy(waves, _waves, waveCount);
        }

        /// <summary>本局随机种子；每波会话种子由装配层持有、以该种子初始化的随机流依次派生。</summary>
        public int RandomSeed { get; }

        /// <summary>参与回放的波次数（不含"主角"这个额外单位）。</summary>
        public int WaveCount { get; }

        /// <summary>场上敌人整波齐射。下一波的出怪间隔从本波开场算起，清场耗时也计入间隔。</summary>
        public int NextWaveStartFrame(int currentWave, int framesUsed, float stepSeconds)
        {
            if (currentWave < 1 || currentWave > WaveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(currentWave));
            }
            if (!(stepSeconds > 0f) || float.IsInfinity(stepSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(stepSeconds));
            }

            if (currentWave == WaveCount)
            {
                return framesUsed;
            }

            // 波次从 1 开始，当前波序号正好是下一波的数组下标。
            double interval = Math.Ceiling(_waves[currentWave].SpawnIntervalMs / (1000d * stepSeconds));
            return (int)Math.Min(ArenaRules.FrameBudget(WaveCount), framesUsed + interval);
        }

        public ReadOnlySpan<WaveSpec> Waves => _waves;
    }

    /// <summary>
    /// 一波敌人的布场参数：数量、判定半径、出怪间隔、血量、移动速度与胜利奖励。
    /// <para>位置由竞技场的等角圆算法按 <c>(序号, 数量)</c> 唯一决定，因此不需要进脚本；
    /// 其余可调参数随脚本保存，保证实战与回放使用同一份输入。</para>
    /// </summary>
    public readonly struct WaveSpec
    {
        /// <summary>构造一波参数。</summary>
        /// <param name="enemyCount">本波敌人数量（不包括主角）。</param>
        /// <param name="radius">敌人判定半径（世界单位）。</param>
        /// <param name="spawnIntervalMs">与上一波开场的最短间隔，内置脚本默认清场后立即换波。</param>
        /// <param name="enemyHp">单个敌人血量（1..10000）。</param>
        /// <param name="enemySpeedPermille">敌人移动速度千分比（0..3000）。</param>
        /// <param name="rewardGold">本波计入通关奖励的金币（&gt;=0）。</param>
        public WaveSpec(int enemyCount, float radius, int spawnIntervalMs = 0,
            int enemyHp = 10, int enemySpeedPermille = 1000, int rewardGold = 0)
        {
            if (enemyHp < 1 || enemyHp > 10000) throw new ArgumentOutOfRangeException(nameof(enemyHp));
            if (enemySpeedPermille < 0 || enemySpeedPermille > 3000) throw new ArgumentOutOfRangeException(nameof(enemySpeedPermille));
            if (rewardGold < 0) throw new ArgumentOutOfRangeException(nameof(rewardGold));
            if (!(radius > 0) || float.IsInfinity(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
            EnemyHp = enemyHp;
            EnemySpeedPermille = enemySpeedPermille;
            RewardGold = rewardGold;
            if (spawnIntervalMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(spawnIntervalMs));
            }
            EnemyCount = enemyCount;
            Radius = radius;
            SpawnIntervalMs = spawnIntervalMs;
        }

        /// <summary>本波敌人数量（不包括主角）。</summary>
        public int EnemyCount { get; }

        /// <summary>敌人判定半径（世界单位）。</summary>
        public float Radius { get; }

        /// <summary>与上一波开场的最短间隔（毫秒）。</summary>
        public int SpawnIntervalMs { get; }

        /// <summary>单个敌人血量。</summary>
        public int EnemyHp { get; }

        /// <summary>敌人移动速度千分比。</summary>
        public int EnemySpeedPermille { get; }

        /// <summary>本波计入通关奖励的金币。</summary>
        public int RewardGold { get; }
    }

    /// <summary>
    /// 录制一局的脚本 + 每帧状态指纹；回放时逐帧比对。
    /// <para>
    /// <b>定长预分配</b>：构造期一次性分配 <c>long[]</c>，<see cref="RecordFrame"/> 只写不扩容；
    /// 容量写满后置 <see cref="DroppedFrames"/> 并丢弃后续帧，不抛异常、不覆盖已录内容。
    /// 录制/读取路径零托管分配（构造期除外）。
    /// </para>
    /// <para>
    /// <b>为什么只存指纹</b>：单位/飞行物的完整快照每帧都要复制，内存与拷贝成本都不可控；
    /// 64 位指纹由 <c>StateFingerprint.Of</c> 按稳定顺序折叠全部可观测字段，
    /// 逐帧相等即"逻辑状态逐帧一致"，不相等时再由 <see cref="ArenaReplayVerifier"/> 定位首个差异帧。
    /// </para>
    /// </summary>
    public sealed class ArenaRecorder
    {
        /// <summary>本局可重放的布场脚本。</summary>
        private readonly ArenaReplayScript _script;

        /// <summary>逐帧指纹：定长直线缓冲，只追加、不回卷、不扩容。</summary>
        private readonly long[] _fingerprints;

        /// <summary>已记录帧数（成功写入的帧数，丢弃的帧不计）。</summary>
        private int _frameCount;

        /// <summary>是否发生过容量耗尽（发生即置位，不自动复位）。</summary>
        private bool _droppedFrames;

        public ArenaWaveOutcome LastOutcome { get; private set; }

        /// <summary>按本局的完整帧预算分配指纹，包含超时结算帧。</summary>
        public ArenaRecorder(ArenaReplayScript script)
            : this(script, ArenaRules.FrameBudget((script ?? throw new ArgumentNullException(nameof(script))).WaveCount))
        {
        }

        /// <summary>使用指定容量创建录制器。</summary>
        /// <param name="script">本局布场脚本。</param>
        /// <param name="frameCapacity">帧容量，必须为正数。</param>
        /// <exception cref="ArgumentNullException"><paramref name="script"/> 为 <c>null</c>。</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="frameCapacity"/> 小于等于 0。</exception>
        public ArenaRecorder(ArenaReplayScript script, int frameCapacity)
        {
            if (script == null)
            {
                throw new ArgumentNullException(nameof(script));
            }

            if (frameCapacity <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(frameCapacity),
                    frameCapacity,
                    "录制帧容量必须为正数。");
            }

            _script = script;
            _fingerprints = new long[frameCapacity];
            _frameCount = 0;
            _droppedFrames = false;
        }

        /// <summary>本局可重放的布场脚本。</summary>
        public ArenaReplayScript Script
        {
            get { return _script; }
        }

        /// <summary>已成功记录的帧数。</summary>
        public int FrameCount
        {
            get { return _frameCount; }
        }

        /// <summary>是否因容量耗尽丢弃过帧（回放只能比对已录部分）。</summary>
        public bool DroppedFrames
        {
            get { return _droppedFrames; }
        }

        /// <summary>
        /// 记录一帧指纹。<b>容量满后只置 <see cref="DroppedFrames"/> 并丢弃</b>：
        /// 回放尾部被截断是可诊断的降级，不能让整局录制抛异常。
        /// </summary>
        /// <param name="fingerprint">该逻辑帧结束后的状态指纹。</param>
        /// <param name="outcome">该帧的波次结果，保留最后一帧供回放核验。</param>
        public void RecordFrame(long fingerprint, ArenaWaveOutcome outcome)
        {
            if (_frameCount >= _fingerprints.Length)
            {
                _droppedFrames = true;
                return;
            }

            _fingerprints[_frameCount] = fingerprint;
            _frameCount++;
            LastOutcome = outcome;
        }

        /// <summary>按录制顺序取第 <paramref name="frame"/> 帧指纹。</summary>
        /// <param name="frame">帧下标（从 0 开始）。</param>
        /// <returns>该帧指纹。</returns>
        /// <exception cref="ArgumentOutOfRangeException">下标不在 <c>0..FrameCount-1</c>。</exception>
        public long GetFingerprint(int frame)
        {
            if (frame < 0 || frame >= _frameCount)
            {
                throw new ArgumentOutOfRangeException(nameof(frame), frame, "录制帧下标越界。");
            }

            return _fingerprints[frame];
        }
    }

    /// <summary>
    /// 回放执行器：喂同一脚本重开一局，逐帧比对指纹。
    /// <para>
    /// <b>比对语义</b>：每推进一帧就 <see cref="PushFrame"/> 一次；
    /// 一旦某帧与录制不符，<see cref="IsMatch"/> 置 <c>false</c> 并记录首个不匹配帧，
    /// 之后继续推也不抛异常（保留完整比对计数便于诊断）。
    /// </para>
    /// <para>
    /// <b>多出来的帧</b>：推入帧数超过录制帧数时没有对标对象，<see cref="IsMatch"/> 置 <c>false</c>，
    /// <see cref="FirstMismatchFrame"/> 为 <c>-1</c>（没有可定位的录制帧）。
    /// </para>
    /// <para>热路径（<see cref="PushFrame"/>）零托管分配。</para>
    /// </summary>
    public sealed class ArenaReplayVerifier
    {
        /// <summary>被比对的录制器（只读引用）。</summary>
        private readonly ArenaRecorder _recorded;

        /// <summary>已推入并参与比对的帧数（含录制范围之外的多余帧）。</summary>
        private int _comparedFrames;

        /// <summary>到目前为止是否逐帧一致（出现任何不一致或多余帧都会置 <c>false</c>）。</summary>
        private bool _isMatch;

        /// <summary>首个落在录制范围内的不匹配帧；<c>-1</c> 表示没有可定位的帧内不匹配。</summary>
        private int _firstMismatchFrame;

        /// <summary>
        /// 绑定一份已完成的录制。
        /// </summary>
        /// <param name="recorded">录制结果。</param>
        /// <exception cref="ArgumentNullException"><paramref name="recorded"/> 为 <c>null</c>。</exception>
        public ArenaReplayVerifier(ArenaRecorder recorded)
        {
            if (recorded == null)
            {
                throw new ArgumentNullException(nameof(recorded));
            }

            _recorded = recorded;
            _comparedFrames = 0;
            _isMatch = true;
            _firstMismatchFrame = -1;
        }

        /// <summary>推入的帧数是否已达到（或超过）录制帧数。</summary>
        public bool IsComplete
        {
            get { return _comparedFrames >= _recorded.FrameCount; }
        }

        /// <summary>到目前为止是否逐帧一致（尚未推入任何帧且录制为空时也为 <c>true</c>）。</summary>
        public bool IsMatch
        {
            get { return _isMatch; }
        }

        /// <summary>已推入并参与比对的帧数。</summary>
        public int ComparedFrames
        {
            get { return _comparedFrames; }
        }

        /// <summary>
        /// 首个不匹配帧：<c>&gt;= 0</c> 是录制范围内的帧下标；
        /// <c>-1</c> 表示"没有可定位的帧内不匹配"（包括从未不匹配，以及不匹配就是多出来的帧）。
        /// </summary>
        public int FirstMismatchFrame
        {
            get { return _firstMismatchFrame; }
        }

        /// <summary>
        /// 推入一帧实际指纹并与录制逐帧比对。
        /// </summary>
        /// <param name="actualFingerprint">回放局该帧结束后的状态指纹。</param>
        /// <param name="outcome">回放局该帧的波次结果。</param>
        /// <returns>本帧是否与录制一致（多出来的帧恒为 <c>false</c>）。</returns>
        public bool PushFrame(long actualFingerprint, ArenaWaveOutcome outcome)
        {
            int recordedFrames = _recorded.FrameCount;
            if (_comparedFrames < recordedFrames)
            {
                long expected = _recorded.GetFingerprint(_comparedFrames);
                bool matched = expected == actualFingerprint
                    && (_comparedFrames + 1 < recordedFrames || outcome == _recorded.LastOutcome);
                if (!matched)
                {
                    _isMatch = false;
                    if (_firstMismatchFrame < 0)
                    {
                        _firstMismatchFrame = _comparedFrames;
                    }
                }

                _comparedFrames++;
                return matched;
            }

            // 录制里没有这一帧：没有可比对的对象，位置无法定位，保持 -1。
            _isMatch = false;
            _comparedFrames++;
            return false;
        }
    }
}
