#nullable enable
using System;
using System.IO;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.ActivitySchedule
{
    /// <summary>
    /// 活动排期行：纯数据，对应 <c>TbActivitySchedule</c> 的一行。
    /// <para>
    /// 时间窗口语义固定为**左闭右开** <c>[startUnixSeconds, endUnixSeconds)</c>：
    /// 活动在开始那一秒已经算开启，在结束那一秒已经算关闭（避免相邻两期活动在同一秒里同时开启）。
    /// </para>
    /// </summary>
    public readonly struct ActivityScheduleDef
    {
        public ActivityScheduleDef(
            int activityId,
            string name,
            int startUnixSeconds,
            int endUnixSeconds,
            int dailyResetHourUtc,
            int rotationGroup,
            int priority)
        {
            ActivityId = activityId;
            Name = name;
            StartUnixSeconds = startUnixSeconds;
            EndUnixSeconds = endUnixSeconds;
            DailyResetHourUtc = dailyResetHourUtc;
            RotationGroup = rotationGroup;
            Priority = priority;
        }

        /// <summary>活动 id（配置主键，恒为正，表内唯一）。</summary>
        public int ActivityId { get; }

        /// <summary>活动显示名（非空）。</summary>
        public string Name { get; }

        /// <summary>开启时刻（Unix 秒，UTC，左闭）。</summary>
        public int StartUnixSeconds { get; }

        /// <summary>关闭时刻（Unix 秒，UTC，右开）；恒大于 <see cref="StartUnixSeconds"/>。</summary>
        public int EndUnixSeconds { get; }

        /// <summary>每日重置小时（UTC，0..23）：玩家侧今天的重置在过该整点后才算到点。</summary>
        public int DailyResetHourUtc { get; }

        /// <summary>轮换组：同组内同一时刻只允许一个活动处于开启态。</summary>
        public int RotationGroup { get; }

        /// <summary>轮换优先级：同组竞争时越大越优先，相等则 <see cref="ActivityId"/> 小者优先。</summary>
        public int Priority { get; }
    }

    /// <summary>
    /// 本切片专属子表入口（<c>TbActivitySchedule</c>）。
    /// <para>
    /// 布局（小端，由 <c>tools/tablegen</c> 按 JSON 列顺序生成）：
    /// <c>[int32 rowCount]</c> + rowCount ×
    /// { <c>int32 activityId</c>; <c>[int32 nameLen]</c> + UTF-8 name;
    /// <c>int32 startUnixSeconds</c>; <c>int32 endUnixSeconds</c>; <c>int32 dailyResetHourUtc</c>;
    /// <c>int32 rotationGroup</c>; <c>int32 priority</c> }。
    /// </para>
    /// <para>
    /// 表缺失或校验不过一律显式抛异常，禁止静默按空表继续——"表没打进包"必须当场暴露；
    /// 而 0 行是合法配置（<see cref="Count"/> == 0），切片此时不开启任何活动、也不发事件。
    /// 列顺序即解析顺序，行顺序即快照与事件顺序（不排序、不去重后重排）。
    /// </para>
    /// </summary>
    public sealed class ActivityScheduleTables
    {
        /// <summary>子表名（与 <c>tables/TbActivitySchedule.json</c> 的 <c>table</c> 字段一致）。</summary>
        private const string TableNameValue = "TbActivitySchedule";

        /// <summary>每日重置小时下界（UTC）。</summary>
        private const int MinDailyResetHour = 0;

        /// <summary>每日重置小时上界（UTC）。</summary>
        private const int MaxDailyResetHour = 23;

        private readonly ActivityScheduleDef[] _rows;

        /// <summary>加载并解析 <c>TbActivitySchedule</c>；表缺失抛 <see cref="InvalidOperationException"/>，数据非法抛 <see cref="InvalidDataException"/>。</summary>
        /// <param name="loader">子表加载端口。</param>
        /// <exception cref="ArgumentNullException"><paramref name="loader"/> 为 <c>null</c>。</exception>
        /// <exception cref="InvalidOperationException">加载器返回 <c>null</c>，即子表缺失。</exception>
        /// <exception cref="InvalidDataException">截断、尾部残留、行数非法、id 非正或重复、名字为空、时间倒置、重置小时越界、轮换组为负。</exception>
        public ActivityScheduleTables(IBinaryTableLoader loader)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            byte[]? payload = loader.Load(TableNameValue);
            if (payload == null)
            {
                throw new InvalidOperationException("活动排期子表 '" + TableNameValue + "' 不存在，切片拒绝启用。");
            }

            _rows = Parse(payload);
        }

        /// <summary>子表行数（活动条数）；0 是合法配置。</summary>
        public int Count
        {
            get { return _rows.Length; }
        }

        /// <summary>按下标取行（行顺序 = 配置表行顺序）；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
        /// <param name="index">0 起行下标。</param>
        public ActivityScheduleDef Get(int index)
        {
            if (index < 0 || index >= _rows.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "活动排期子表下标越界，当前行数 " + _rows.Length + "。");
            }

            return _rows[index];
        }

        private static ActivityScheduleDef[] Parse(byte[] payload)
        {
            TbActivityScheduleRow[] rawRows = TbActivityScheduleReader.Parse(payload);
            ActivityScheduleDef[] rows = new ActivityScheduleDef[rawRows.Length];
            for (int i = 0; i < rawRows.Length; i++)
            {
                TbActivityScheduleRow raw = rawRows[i];
                int activityId = raw.ActivityId;
                string name = raw.Name;
                int startUnixSeconds = raw.StartUnixSeconds;
                int endUnixSeconds = raw.EndUnixSeconds;
                int dailyResetHourUtc = raw.DailyResetHourUtc;
                int rotationGroup = raw.RotationGroup;
                int priority = raw.Priority;

                if (activityId <= 0)
                {
                    throw new InvalidDataException(
                        "活动排期子表 activityId 必须为正，第 " + i + " 行实际为 " + activityId + "。");
                }

                for (int k = 0; k < i; k++)
                {
                    if (rows[k].ActivityId == activityId)
                    {
                        // 主键重复会让"打开集合"与事件无法一一对应：必须当成配置错误挡掉。
                        throw new InvalidDataException("活动排期子表 activityId 重复：" + activityId + "。");
                    }
                }

                if (name.Length == 0)
                {
                    throw new InvalidDataException(
                        "活动排期子表 name 不能为空，activityId " + activityId + "。");
                }

                if (endUnixSeconds <= startUnixSeconds)
                {
                    throw new InvalidDataException(
                        "活动排期子表时间窗口必须满足 endUnixSeconds > startUnixSeconds，activityId " + activityId
                        + " 实际为 [" + startUnixSeconds + ", " + endUnixSeconds + ")。");
                }

                if (dailyResetHourUtc < MinDailyResetHour || dailyResetHourUtc > MaxDailyResetHour)
                {
                    throw new InvalidDataException(
                        "活动排期子表 dailyResetHourUtc 必须在 " + MinDailyResetHour + ".." + MaxDailyResetHour
                        + "，activityId " + activityId + " 实际为 " + dailyResetHourUtc + "。");
                }

                if (rotationGroup < 0)
                {
                    throw new InvalidDataException(
                        "活动排期子表 rotationGroup 不能为负，activityId " + activityId
                        + " 实际为 " + rotationGroup + "。");
                }

                rows[i] = new ActivityScheduleDef(
                    activityId,
                    name,
                    startUnixSeconds,
                    endUnixSeconds,
                    dailyResetHourUtc,
                    rotationGroup,
                    priority);
            }

            return rows;
        }
    }
}
