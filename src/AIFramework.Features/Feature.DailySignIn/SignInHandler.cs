#nullable enable
using System;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.DailySignIn
{
    /// <summary>
    /// 签到业务规则：唯一允许改写 <see cref="SignInState"/> 的地方。
    /// 跨天/跨周期判断全部集中在 <see cref="TodayDayIndex"/> 与 <see cref="NormalizeCycle"/>，
    /// 消息收发一律经注入的 <see cref="ICqeBus"/>，禁止直接改背包。
    /// </summary>
    public sealed class SignInHandler : ICommandHandler<ClaimDailySignInCommand>,
                                        ICommandHandler<RetroactiveSignInCommand>
    {
        /// <summary>周期长度（天）。</summary>
        private const int CycleLength = 7;

        /// <summary>签到发奖原因标签。</summary>
        private const int ClaimReasonTagId = 5001;

        /// <summary>补签消耗/发奖原因标签。</summary>
        private const int RetroactiveReasonTagId = 5002;

        /// <summary>补签卡道具 ID。</summary>
        private const int RetroactiveCardItemId = 9001;

        /// <summary>天序号纪元：2020-01-01 00:00:00 UTC。</summary>
        private static readonly DateTime DayEpoch = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly ITimeProvider _time;
        private readonly IInventoryTransaction _transaction;
        private readonly bool[] _claiming = new bool[CycleLength];
        private readonly SignInTables _tables;
        private readonly SignInState _state;

        public SignInHandler(ICqeBus bus, ITimeProvider time, IBinaryTableLoader loader, IInventoryTransaction transaction)
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            if (time == null)
            {
                throw new ArgumentNullException(nameof(time));
            }

            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            Bus = bus;
            _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
            _time = time;
            _tables = new SignInTables(loader);

            int today = TodayDayIndex;
            _state = new SignInState
            {
                CycleStartDayIndex = today,
                ClaimedCount = 0,
                LastClaimDayIndex = -1,
            };
        }

        /// <summary>构造时注入的总线；构造里不自动注册，需显式调用 <see cref="Register"/>。</summary>
        public ICqeBus Bus { get; }

        /// <summary>本切片子表，仅供同程序集内的 Presenter 读取展示数据。</summary>
        internal SignInTables Tables
        {
            get { return _tables; }
        }

        /// <summary>当前状态快照（活引用，测试只读）。</summary>
        public SignInState Snapshot
        {
            get { return _state; }
        }

        /// <summary>
        /// 今天的天序号：<c>(int)(time.UtcNow.Date - epoch).TotalDays</c>。
        /// 只走 <see cref="ITimeProvider"/>，测试可推进 mock 时间后重新断言。
        /// </summary>
        public int TodayDayIndex
        {
            get { return (int)(_time.UtcNow.Date - DayEpoch).TotalDays; }
        }

        /// <summary>注册两条命令处理器（构造里不自动注册，装配层负责调用）。</summary>
        public void Register(ICqeBus bus)
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            bus.RegisterCommandHandler<ClaimDailySignInCommand>(this);
            bus.RegisterCommandHandler<RetroactiveSignInCommand>(this);
        }

        /// <summary>领取当日奖励：跨周期先重置，随后做当日/满勤防重。</summary>
        public void Handle(in ClaimDailySignInCommand command)
        {
            int today = TodayDayIndex;
            Claim(today, today, false);
        }

        /// <summary>补签只能选择当前周期中不晚于今天的格子。</summary>
        public void Handle(in RetroactiveSignInCommand command)
        {
            Claim(command.DayIndex, TodayDayIndex, true);
        }

        private void Claim(int dayIndex, int today, bool retroactive)
        {
            NormalizeCycle(today);
            int cycle = _state.CycleStartDayIndex;
            if (dayIndex < cycle || dayIndex > today || _state.ClaimedCount >= CycleLength) return;
            int slot = dayIndex - cycle;
            if (slot >= CycleLength || _state.ClaimedDays[slot] || _claiming[slot]) return;

            // 查询、扣卡、发奖、广播均可同步回调，两条入口必须共享同一格的占用状态。
            _claiming[slot] = true;
            try
            {
                if (retroactive)
                {
                    InventorySnapshot inventory = Bus.Query<InventoryQueryRequest, InventorySnapshot>(
                        new InventoryQueryRequest(RetroactiveCardItemId));
                    if (inventory.Count <= 0 || cycle != _state.CycleStartDayIndex) return;
                }

                SignInRewardRow row = _tables.Get(slot + 1);
                // 签到状态仅驻留于当前会话，不写入无法与其同步恢复的持久回执。
                _transaction.Execute(OperationId.None, () =>
                {
                    if (retroactive)
                        Bus.Send(new ConsumeItemCommand(RetroactiveCardItemId, 1, RetroactiveReasonTagId));
                    Bus.Send(new GrantItemCommand(row.ItemId, row.ItemCount,
                        retroactive ? RetroactiveReasonTagId : ClaimReasonTagId));
                }, () =>
                {
                    if (cycle == _state.CycleStartDayIndex)
                    {
                        _state.ClaimedDays[slot] = true;
                        _state.ClaimedCount++;
                        if (!retroactive) _state.LastClaimDayIndex = dayIndex;
                    }
                    Bus.Publish(new DailySignInClaimedEvent(dayIndex, row.ItemId, row.ItemCount));
                });
            }
            finally
            {
                // 回调可能已推进下一周期，旧请求不能写入新周期的同号格子。
                if (cycle == _state.CycleStartDayIndex) _claiming[slot] = false;
            }
        }

        /// <summary>把周期起点前移到包含 <paramref name="dayIndex"/> 的周期，并清空本周期领取标记。</summary>
        private void NormalizeCycle(int dayIndex)
        {
            while (dayIndex >= _state.CycleStartDayIndex + CycleLength)
            {
                _state.CycleStartDayIndex += CycleLength;
                _state.ClaimedCount = 0;
                Array.Clear(_claiming, 0, _claiming.Length);
                Array.Clear(_state.ClaimedDays, 0, _state.ClaimedDays.Length);
            }
        }
    }
}
