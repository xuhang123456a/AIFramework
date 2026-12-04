#nullable enable
using System;

namespace AIFramework.Contracts.Gameplay.Turn
{
    /// <summary>
    /// 三消结算评级（数值越大越好），与美术横幅一一对应：
    /// <c>Good</c> / <c>Great</c> / <c>Excellent</c> / <c>Amazing</c> / <c>Unbelievable</c>。
    /// <para>
    /// <b>为什么评级放契约而不是适配层自算</b>：评级是玩法反馈，直接影响奖励与手感口径；
    /// 若由皮肤层按连消数自行推断，换一套 UI 就可能出现"同一手牌两边显示不同评级"。
    /// 内核给出唯一口径，表现层只负责把枚举翻成贴图。
    /// </para>
    /// </summary>
    public enum Match3Rating
    {
        /// <summary>无评级（尚未发生任何一手有效消解，或已归零）。</summary>
        None = 0,

        /// <summary>1 级连消。</summary>
        Good = 1,

        /// <summary>2 级连消。</summary>
        Great = 2,

        /// <summary>3 级连消。</summary>
        Excellent = 3,

        /// <summary>4 级连消。</summary>
        Amazing = 4,

        /// <summary>5 级及以上连消。</summary>
        Unbelievable = 5
    }

    /// <summary>
    /// 三消只读视图：表现层只能看到这份快照，<b>不得</b>持有内核棋盘结构。
    /// <para>
    /// <b>零分配约束</b>：本接口所有成员都必须是属性或返回值类型的方法，
    /// 严禁返回数组 / <c>List&lt;T&gt;</c> / <c>IEnumerable</c>——皮肤层每帧读它，
    /// 一旦返回集合，8×8 棋盘就会在渲染路径上持续产生托管堆分配。
    /// </para>
    /// </summary>
    public interface IMatch3ReadView
    {
        /// <summary>棋盘宽（列数）。</summary>
        int Width { get; }

        /// <summary>棋盘高（行数）。</summary>
        int Height { get; }

        /// <summary>剩余步数。</summary>
        int MovesLeft { get; }

        /// <summary>当前分数。</summary>
        int Score { get; }

        /// <summary>目标分数。</summary>
        int TargetScore { get; }

        /// <summary>宝石颜色种类数：合法格值恒为 <c>1..ColorCount</c>，<c>0</c> 表示空位。</summary>
        int ColorCount { get; }

        /// <summary>
        /// 取 (x, y) 的宝石颜色 ID；越界或空位返回 <c>0</c>，<b>不抛异常</b>。
        /// <para>越界返回 0 而不是抛异常，是因为皮肤层会按矩形遍历，棋盘外扩一圈是常态。</para>
        /// </summary>
        /// <param name="x">列索引，<c>0..Width-1</c>。</param>
        /// <param name="y">行索引，<c>0..Height-1</c>（<c>0</c> 为最底行）。</param>
        /// <returns>颜色 ID，<c>0</c> 表示空位或越界。</returns>
        int GetGem(int x, int y);

        /// <summary>
        /// 取 (x, y) 的剩余冰层数；<c>0</c> 表示该格没有覆冰，越界同样返回 <c>0</c>。
        /// <para>
        /// <b>覆冰语义</b>：冰是<b>格子</b>的属性而非宝石的属性——它钉在原位不随重力下落。
        /// 带冰的格子被匹配到时只减一层冰、宝石本身不清除；冰层归零后该格恢复正常消除。
        /// </para>
        /// </summary>
        /// <param name="x">列索引。</param>
        /// <param name="y">行索引。</param>
        /// <returns>剩余冰层数。</returns>
        int GetIceLayers(int x, int y);

        /// <summary>最近一手有效交换触发到第几级连消（每次有效交换归零，每结算一级 +1）。</summary>
        int CascadeDepth { get; }

        /// <summary>本局累计清除格数（只统计真正被消掉的宝石，破冰不计入）。</summary>
        int ClearedCount { get; }

        /// <summary>当前棋盘上可形成三连的相邻交换数；<c>0</c> 即死局，需要洗牌。</summary>
        int AvailableMoveCount { get; }

        /// <summary>是否还有未结算完的级联：为真时输入被拒绝，表现层应播"消解中"状态。</summary>
        bool IsResolving { get; }

        /// <summary>
        /// 棋盘版本号：任何会改变格值的操作（交换/清除/重力/补格/洗牌）都会让它 +1。
        /// <para>
        /// <b>为什么需要版本号</b>：皮肤层每帧都读视图，若逐格比对 64 个颜色来找脏，
        /// 反而比直接重画更贵；用单调递增的版本号一次比较即可决定是否重画。
        /// </para>
        /// </summary>
        int BoardRevision { get; }

        /// <summary>最近一手有效交换的评级；尚未发生有效交换时为 <see cref="Match3Rating.None"/>。</summary>
        Match3Rating LastRating { get; }

        /// <summary>分数进度（<c>0..1000</c> 千分比，已达标恒为 <c>1000</c>），供进度条与评级横幅使用。</summary>
        int ProgressPermille { get; }
    }

    /// <summary>
    /// 三消输入端口：只表达玩家意图，<b>不复制</b>任何消除规则。
    /// <para>
    /// 相邻性、是否成三连、是否死局一律由内核判定；适配层把结果当唯一事实，
    /// 避免"客户端判一套、内核判另一套"后行为分叉。
    /// </para>
    /// </summary>
    public interface IMatch3Input
    {
        /// <summary>
        /// 交换相邻两格；越界 / 非相邻 / 级联未结算完 / 对局已结束 一律返回 <c>false</c>。
        /// 交换后构不成三连时<b>换回原样并返回 <c>false</c>，不消耗步数</b>。
        /// </summary>
        /// <param name="x1">第一格列索引。</param>
        /// <param name="y1">第一格行索引。</param>
        /// <param name="x2">第二格列索引。</param>
        /// <param name="y2">第二格行索引。</param>
        /// <returns>是否形成一次有效交换（有效才消耗步数）。</returns>
        bool TrySwap(int x1, int y1, int x2, int y2);

        /// <summary>
        /// 洗牌：重排全盘宝石以解开死局，<b>成功即消耗 1 步</b>。
        /// <para>
        /// 拒绝条件：对局已结束 / 级联未结算完 / 当前并非死局（<see cref="IMatch3ReadView.AvailableMoveCount"/> &gt; 0）。
        /// 只允许在死局时洗牌是刻意的——否则玩家可以靠洗牌无限刷局面，
        /// 而"死局才给洗"也是关卡可解性的兜底保证。
        /// </para>
        /// <para>
        /// 覆冰格与空位不参与重排（冰钉在格子上，空位由补格逻辑负责）。
        /// </para>
        /// </summary>
        /// <returns>是否真的洗了牌。</returns>
        bool TryShuffle();
    }
}
