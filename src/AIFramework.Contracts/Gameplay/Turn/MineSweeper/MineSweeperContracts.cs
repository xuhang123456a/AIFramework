#nullable enable
namespace AIFramework.Contracts.Gameplay.Turn
{
    /// <summary>
    /// 扫雷单格呈现状态（供渲染层直接翻图，不含任何规则含义）。
    /// <para>
    /// <b>为什么把"是否踩雷"也做成公开状态</b>：结算画面需要把踩中的那颗雷与其它雷区分开，
    /// 若只暴露"已翻开/已插旗"，表现层就得自己反推哪颗是踩中的，等于在皮肤层重建规则。
    /// </para>
    /// </summary>
    public enum MineSweeperCellState : byte
    {
        /// <summary>未翻开、未插旗。</summary>
        Hidden = 0,

        /// <summary>已翻开的安全格（周围雷数见 <see cref="IMineSweeperReadView.GetNeighborMines"/>）。</summary>
        Revealed = 1,

        /// <summary>已插旗（玩家标记或道具自动标记，不代表一定是雷）。</summary>
        Flagged = 2,

        /// <summary>已翻开且是雷（本局已被踩中）。</summary>
        Exploded = 3
    }

    /// <summary>能量槽满时的掉落类型，表现层据此播对应特效。</summary>
    public enum MineSweeperDropKind : byte
    {
        /// <summary>尚未发生任何掉落。</summary>
        None = 0,

        /// <summary>掉落道具 A（扫描）。</summary>
        ItemA = 1,

        /// <summary>掉落道具 B（探测）。</summary>
        ItemB = 2,

        /// <summary>转为 +500 分（道具已满或超出掉落序列）。</summary>
        Score = 3,

        /// <summary>刚使用了道具 A（非能量掉落，仅用于驱动特效）。</summary>
        ScanUsed = 4,

        /// <summary>刚使用了道具 B。</summary>
        ProbeUsed = 5
    }

    /// <summary>
    /// 单次扫雷操作的精确反馈（纯值类型，零堆分配），供表现层播放飘字、评级、能量逐格推进与音效。
    /// </summary>
    public readonly struct MineSweeperActionFeedback
    {
        public static MineSweeperActionFeedback Empty
        {
            get { return default; }
        }

        public MineSweeperActionFeedback(
            int scoreDelta,
            int energyDelta,
            bool energyCleared,
            int newlyRevealedCount,
            int newlyExplodedCount,
            bool flaggedNow,
            int targetRow,
            int targetCol)
        {
            ScoreDelta = scoreDelta;
            EnergyDelta = energyDelta;
            EnergyCleared = energyCleared;
            NewlyRevealedCount = newlyRevealedCount;
            NewlyExplodedCount = newlyExplodedCount;
            FlaggedNow = flaggedNow;
            TargetRow = targetRow;
            TargetCol = targetCol;
        }

        /// <summary>本次操作实际生效分差（正=翻开得分，负=踩雷扣分；不含能量溢出 +500）。</summary>
        public int ScoreDelta { get; }

        /// <summary>本次翻开获得的原始能量点数。</summary>
        public int EnergyDelta { get; }

        /// <summary>本次是否因踩雷清空了能量槽。</summary>
        public bool EnergyCleared { get; }

        /// <summary>本次新翻开的安全格数量。</summary>
        public int NewlyRevealedCount { get; }

        /// <summary>本次新踩中的雷数量。</summary>
        public int NewlyExplodedCount { get; }

        /// <summary>若本次为插旗切换，true=插旗，false=拔旗。</summary>
        public bool FlaggedNow { get; }

        /// <summary>本次操作主目标行（如飘字/评级/探测命中格）。</summary>
        public int TargetRow { get; }

        /// <summary>本次操作主目标列。</summary>
        public int TargetCol { get; }
    }

    /// <summary>
    /// 扫雷只读视图：表现层只按它渲染，不得持有内核的棋盘数组。
    /// <para>
    /// <b>零分配约束</b>：所有成员均为属性或值类型返回值，严禁返回数组 / <c>List&lt;T&gt;</c> /
    /// <c>IEnumerable</c>——扫雷棋盘是 14×14，渲染层每帧全量刷新，一旦返回集合就会持续产生托管堆分配。
    /// </para>
    /// <para>坐标约定：<c>row</c> 自 0 向下，<c>col</c> 自 0 向右。</para>
    /// </summary>
    public interface IMineSweeperReadView
    {
        /// <summary>棋盘行数。</summary>
        int Rows { get; }

        /// <summary>棋盘列数。</summary>
        int Cols { get; }

        /// <summary>本局雷数。</summary>
        int MineCount { get; }

        /// <summary>已插旗数量（含插错的旗与道具自动标记的旗）。</summary>
        int FlagCount { get; }

        /// <summary>已翻开的安全格数量。</summary>
        int RevealedSafeCount { get; }

        /// <summary>安全格总数（<c>Rows * Cols - MineCount</c>）。</summary>
        int TotalSafeCount { get; }

        /// <summary>当前分数。</summary>
        int Score { get; }

        /// <summary>当前能量（满阈值触发掉落，阈值见内核规则常量）。</summary>
        int Energy { get; }

        /// <summary>本局是否已踩到过雷（踩雷不结束对局，只影响结算评价）。</summary>
        bool IsExploded { get; }

        /// <summary>是否所有安全格都已翻开（通关）。</summary>
        bool IsCleared { get; }

        /// <summary>取 (row, col) 的呈现状态；越界返回 <see cref="MineSweeperCellState.Hidden"/>。</summary>
        MineSweeperCellState GetCellState(int row, int col);

        /// <summary>
        /// 取 (row, col) 的周围雷数；仅对已翻开的安全格有意义，其余情况返回 0。
        /// 越界返回 0（调用方不必先判界）。
        /// </summary>
        int GetNeighborMines(int row, int col);

        /// <summary>
        /// (row, col) 是否被道具探测过。表现层据此画"已探测"高亮（原版 <c>IsCheck</c> 语义）。
        /// 越界返回 false。
        /// </summary>
        bool IsProbed(int row, int col);

        /// <summary>当前持有的道具 A（扫描）数量。</summary>
        int ItemACount { get; }

        /// <summary>当前持有的道具 B（探测）数量。</summary>
        int ItemBCount { get; }

        /// <summary>能量满阈值（表现层画进度条与显示 <c>当前/上限</c> 用）。</summary>
        int EnergyThreshold { get; }

        /// <summary>本局已踩中的雷数量。</summary>
        int ExplodedCount { get; }

        /// <summary>累计翻开安全格得分（结算面板 Base Score）。</summary>
        int RevealScore { get; }

        /// <summary>累计实际扣除的踩雷罚分（结算面板 Penalty）。</summary>
        int PenaltyScore { get; }

        /// <summary>最近一次成功操作的行为反馈。</summary>
        MineSweeperActionFeedback LastFeedback { get; }

        /// <summary>最近一次操作触发的能量满槽掉落次数。</summary>
        int LastDropCount { get; }

        /// <summary>读取最近一次操作的第 <paramref name="index"/> 个掉落类型；越界返回 <see cref="MineSweeperDropKind.None"/>。</summary>
        MineSweeperDropKind GetLastDrop(int index);
    }

    /// <summary>
    /// 扫雷输入端口：适配层只能提交意图，状态变更与判定全部由内核完成。
    /// <para>
    /// <b>所有 <c>Try*</c> 方法返回 <c>false</c> 时保证"零副作用"</b>：不扣分、不改格子、不推进统计，
    /// 表现层可以安全地把返回 <c>false</c> 当作"这一下没发生"来播无效音效。
    /// </para>
    /// </summary>
    public interface IMineSweeperInput
    {
        /// <summary>
        /// 立即按当前种子生成盘面并翻开起手安全区（0 分 0 能量）。若盘面已就绪直接返回 true。
        /// </summary>
        bool TryInitializeBoard();

        /// <summary>
        /// 翻开 (row, col)。踩雷<b>不会</b>结束对局，只翻出该雷、扣分并清空能量。
        /// </summary>
        /// <returns>成功翻开返回 true；越界 / 已翻开 / 已插旗 / 已通关返回 false。</returns>
        bool TryReveal(int row, int col);

        /// <summary>在 (row, col) 上切换插旗状态。</summary>
        /// <returns>成功切换返回 true；越界 / 已翻开 / 已通关 / 盘面未生成返回 false。</returns>
        bool TryToggleFlag(int row, int col);

        /// <summary>
        /// 和弦（chord）：在已翻开的数字格上，当周围旗数等于该数字时，一次性翻开其余所有未插旗邻居。
        /// <para>这是扫雷的标准快捷操作；插错旗导致踩雷时同样只扣分、不结束对局。</para>
        /// </summary>
        /// <returns>满足条件并执行返回 true；条件不满足 / 越界 / 已通关返回 false。</returns>
        bool TryChord(int row, int col);

        /// <summary>
        /// 使用道具 A（扫描）：以 (row, col) 为中心的十字范围内，雷自动插旗、安全格全部翻开，
        /// 并标记为"已探测"。
        /// </summary>
        /// <returns>次数不足 / 越界 / 目标格已翻开 / 已通关返回 false。</returns>
        bool TryUseScanItem(int row, int col);

        /// <summary>
        /// 使用道具 B（探测）：在所有尚未翻开且未插旗的雷中确定性地挑一颗自动插旗并标记"已探测"。
        /// </summary>
        /// <returns>次数不足 / 已无可探测的雷 / 已通关返回 false。</returns>
        bool TryUseProbeItem();

        /// <summary>重新开一局（沿用本会话的配置与种子）。</summary>
        void Reset();
    }

    /// <summary>
    /// 扫雷开局负载：通过 <see cref="GameplaySessionRequest.Payload"/> 传入，无需适配层引用内核具体类型。
    /// <para>
    /// <b>为什么配置走 Payload 而不是 Luban 表</b>：棋盘尺寸、雷数、安全区大小是"关卡参数"而非
    /// "运营数值"，客户端按关卡直接给即可；真要进运营配表，只需在装配层把表行转成这个对象。
    /// </para>
    /// </summary>
    public sealed class MineSweeperSetupPayload
    {
        /// <summary>默认棋盘行数。</summary>
        public const int DefaultRows = 14;

        /// <summary>默认棋盘列数。</summary>
        public const int DefaultCols = 14;

        /// <summary>默认雷数。</summary>
        public const int DefaultMines = 45;

        /// <summary>默认起手安全区大小。</summary>
        public const int DefaultSafeZoneSize = 6;

        /// <summary>默认限时（秒）；0 表示无时间限制（兼容纯逻辑无头测试）。</summary>
        public const float DefaultTimeLimitSeconds = 0f;

        public MineSweeperSetupPayload(
            int rows = DefaultRows,
            int cols = DefaultCols,
            int mineCount = DefaultMines,
            int safeZoneSize = DefaultSafeZoneSize,
            int seed = 0,
            int energyThreshold = DefaultEnergyThreshold,
            float timeLimitSeconds = DefaultTimeLimitSeconds)
        {
            Rows = rows;
            Cols = cols;
            MineCount = mineCount;
            SafeZoneSize = safeZoneSize;
            Seed = seed;
            EnergyThreshold = energyThreshold;
            TimeLimitSeconds = timeLimitSeconds > 0f ? timeLimitSeconds : 0f;
        }

        /// <summary>默认能量阈值（与原版 <c>GameConstants.DEFAULT_ENERGY_THRESHOLD</c> 一致）。</summary>
        public const int DefaultEnergyThreshold = 20;

        /// <summary>能量满阈值：每翻开这么多安全格触发一次掉落。</summary>
        public int EnergyThreshold { get; }

        /// <summary>本局时间上限（秒）；0 表示不限时。</summary>
        public float TimeLimitSeconds { get; }

        /// <summary>棋盘行数。</summary>
        public int Rows { get; }

        /// <summary>棋盘列数。</summary>
        public int Cols { get; }

        /// <summary>雷数。</summary>
        public int MineCount { get; }

        /// <summary>起手安全区格数（首次翻开的空白区规模）。</summary>
        public int SafeZoneSize { get; }

        /// <summary>随机种子；<c>0</c> 表示按会话 <see cref="GameplayInitData.RandomSeed"/> 取。</summary>
        public int Seed { get; }
    }
}
