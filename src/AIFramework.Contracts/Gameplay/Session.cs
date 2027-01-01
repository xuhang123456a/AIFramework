#nullable enable
using System;

namespace AIFramework.Contracts.Gameplay
{
    /// <summary>一局玩法会话的确定性身份；0 表示未分配。</summary>
    public readonly struct GameSessionId : IEquatable<GameSessionId>
    {
        public GameSessionId(ulong value)
        {
            Value = value;
        }

        public static GameSessionId None
        {
            get { return default; }
        }

        public ulong Value { get; }

        public bool IsValid
        {
            get { return Value != 0UL; }
        }

        public bool Equals(GameSessionId other)
        {
            return Value == other.Value;
        }

        public override bool Equals(object? obj)
        {
            return obj is GameSessionId other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Value.GetHashCode();
        }

        public override string ToString()
        {
            return IsValid ? "session:" + Value : string.Empty;
        }

        public static bool operator ==(GameSessionId left, GameSessionId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(GameSessionId left, GameSessionId right)
        {
            return !left.Equals(right);
        }
    }

    /// <summary>会话步进模式。</summary>
    public enum GameplayStepMode
    {
        Variable = 0,
        Fixed = 1
    }

    /// <summary>会话步长契约：固定步内核声明唯一合法步长，可变步内核声明 0。</summary>
    public interface IGameplayStepContract
    {
        GameplayStepMode StepMode { get; }

        float FixedDeltaSeconds { get; }
    }

    /// <summary>
    /// 进门前数据快照：主板把战前所需数据打包为不可变结构体传入内核。
    /// 局内运行期间，内核严禁跨出沙盒读取背包、商店或玩家全局存档。
    /// </summary>
    public readonly struct GameplayInitData
    {
        public GameplayInitData(int levelId, int randomSeed)
        {
            LevelId = levelId;
            RandomSeed = randomSeed;
        }

        public int LevelId { get; }

        public int RandomSeed { get; }
    }

    /// <summary>
    /// 出门结算报告。不可变 DTO，<b>只允许在 <c>CollectResult()</c> 内构造一次</b>，
    /// <c>Step()</c> 内禁止构造或刷新它（否则帧内必然产生堆分配）。
    /// </summary>
    public sealed class GameplayResult
    {
        public GameplayResult(
            GameSessionId sessionId,
            GameplayCartridgeId cartridgeId,
            bool isVictory,
            int stepCount,
            object? detail = null)
        {
            SessionId = sessionId;
            CartridgeId = cartridgeId;
            IsVictory = isVictory;
            StepCount = stepCount;
            Detail = detail;
        }

        public GameSessionId SessionId { get; }

        public GameplayCartridgeId CartridgeId { get; }

        public bool IsVictory { get; }

        /// <summary>推演步数（回合数或逻辑帧数）。</summary>
        public int StepCount { get; }

        public object? Detail { get; }

        public bool TryGetDetail<T>(out T detail)
            where T : class
        {
            if (Detail is T typed)
            {
                detail = typed;
                return true;
            }

            detail = default!;
            return false;
        }
    }

    /// <summary>
    /// 玩法卡带沙盒会话。内核实现，主板只按此接口驱动。
    /// </summary>
    public interface IGameplaySession
    {
        /// <summary>推进一个逻辑步。推演期间禁止调用 CQE 总线，只允许写 <c>IIntentWriter</c>。</summary>
        void Step(float deltaSeconds);

        /// <summary>对局是否结束。</summary>
        bool IsFinished { get; }

        /// <summary>
        /// 取回结算报告。<c>IsFinished == false</c> 或第二次调用都必须抛 <see cref="System.InvalidOperationException"/>；
        /// 成功调用一次即交还会话所有权。
        /// </summary>
        GameplayResult CollectResult();
    }

    /// <summary>
    /// 局内确定性计时能力（可选扩展）：供"离散动作 + 局内倒计时/限时窗口"混合玩法实现
    /// （如扫雷 180s 限时、三消限时关、自走棋备战倒计时）。
    /// <para>
    /// <b>为什么留在内核而不是写在 MonoBehaviour.Update 里</b>：
    /// 倒计时归零触发超时结算属于玩法规则。通过 <see cref="IGameplaySession.Step"/> 确定性推进时间，
    /// 才能让纯 C# 无头测试与确定性回放完整覆盖超时分支，避免规则泄露到表现层。
    /// </para>
    /// </summary>
    public interface ITimedGameplaySession : IGameplaySession
    {
        /// <summary>本局已流逝的逻辑时间（秒）。</summary>
        float ElapsedSeconds { get; }

        /// <summary>本局时间上限（秒）；小于等于 0 表示无时间限制。</summary>
        float TimeLimitSeconds { get; }

        /// <summary>本局剩余时间（秒），无时间限制时返回 0。</summary>
        float RemainingSeconds { get; }

        /// <summary>是否已因倒计时归零触发超时。</summary>
        bool IsTimedOut { get; }

        /// <summary>是否暂停计时；暂停期间 <see cref="IGameplaySession.Step"/> 不累加 <see cref="ElapsedSeconds"/>。</summary>
        bool IsPaused { get; set; }
    }

    /// <summary>
    /// 零分配动作反馈源（可选扩展）：内核在执行一次操作或逻辑步后写入纯值结构体反馈，
    /// 表现层按 FIFO 拉取并驱动飘字、评级、音效与演出队列，无需靠轮询 <c>ReadView</c> 反推帧差。
    /// </summary>
    /// <typeparam name="TFeedback">单次反馈的值类型载荷。</typeparam>
    public interface IPresentationFeedbackSource<TFeedback>
        where TFeedback : struct
    {
        /// <summary>当前尚未被表现层消费的反馈条数。</summary>
        int PendingFeedbackCount { get; }

        /// <summary>拉取最早一条尚未消费的反馈；队列为空返回 <c>false</c>。</summary>
        bool TryDequeueFeedback(out TFeedback feedback);

        /// <summary>清空尚未消费的反馈（如重开或切场景时调用）。</summary>
        void ClearFeedback();
    }
}
