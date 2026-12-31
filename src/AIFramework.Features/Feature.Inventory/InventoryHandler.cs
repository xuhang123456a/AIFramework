#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Services;

namespace AIFramework.Features.Inventory
{
    /// <summary>
    /// 背包账本：唯一允许改写 <c>itemId → count</c> 的地方。
    /// <para>
    /// 写操作只来自 <see cref="GrantItemCommand"/> / <see cref="ConsumeItemCommand"/> / <see cref="ExchangeItemsCommand"/>，
    /// 读操作只来自 <see cref="InventoryQueryRequest"/>、<see cref="InventoryListQueryRequest"/> 与 <see cref="Snapshot"/>。
    /// 业务拒绝保持账本不变并广播 <see cref="ItemChangeRejectedEvent"/>；跨多条指令的业务经 <see cref="Execute"/>
    /// 原子提交，并在切换账本前完成持久化。
    /// </para>
    /// </summary>
    public sealed class InventoryHandler
        : ICommandHandler<GrantItemCommand>,
          ICommandHandler<ConsumeItemCommand>,
          ICommandHandler<ExchangeItemsCommand>,
          IQueryHandler<InventoryQueryRequest, InventorySnapshot>,
          IQueryHandler<InventoryListQueryRequest, InventoryListSnapshot>,
          IInventoryTransaction
    {
        /// <summary>空账本快照的共享实例：高频轮询时避免反复分配零长度数组。</summary>
        private static readonly InventoryEntry[] EmptyEntries = Array.Empty<InventoryEntry>();

        private readonly IDiagnosticLogger? _diagnostics;
        private Dictionary<int, int> _counts;
        private HashSet<string> _receipts = new HashSet<string>(StringComparer.Ordinal);
        private Action<InventoryEntrySnapshot[], string[]>? _persist;
        private Batch? _pending;
        private bool _started;
        private ICqeBus? _bus;

        /// <summary>创建空账本；构造里不注册总线，注册只发生在 <see cref="Register"/>。</summary>
        public InventoryHandler(IDiagnosticLogger? diagnostics = null)
        {
            _diagnostics = diagnostics;
            _counts = new Dictionary<int, int>();
        }

        /// <summary>
        /// 注册发放、消耗、交换命令及背包查询。
        /// 重复注册由总线抛 <see cref="InvalidOperationException"/>，本切片不吞异常。
        /// </summary>
        /// <param name="bus">装配入口注入的总线。</param>
        public void Register(ICqeBus bus)
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            // 先把三条处理器挂稳再记总线：注册冲突抛出时保持"未接入总线"的原状态，避免半接入。
            bus.RegisterCommandHandler<GrantItemCommand>(this);
            bus.RegisterCommandHandler<ConsumeItemCommand>(this);
            bus.RegisterCommandHandler<ExchangeItemsCommand>(this);
            bus.RegisterQueryHandler<InventoryQueryRequest, InventorySnapshot>(this);
            bus.RegisterQueryHandler<InventoryListQueryRequest, InventoryListSnapshot>(this);
            _bus = bus;
        }

        private sealed class Batch
        {
            internal readonly Dictionary<int, int> Counts;
            internal readonly List<Action> Events = new List<Action>();
            internal ItemChangeRejectedEvent? Rejection;
            internal bool Failed;

            internal Batch(Dictionary<int, int> counts) => Counts = new Dictionary<int, int>(counts);
            internal int Balance(int id) => Counts.TryGetValue(id, out int count) ? count : 0;

            internal void Set(int id, int count)
            {
                if (count == 0) Counts.Remove(id);
                else Counts[id] = count;
            }
        }

        /// <summary>首次装配时从检查点恢复账本与交易回执；之后再次调用抛 <see cref="InvalidOperationException"/>。</summary>
        public void RestoreOnce(InventoryEntrySnapshot[] items, string[] receipts, Action<InventoryEntrySnapshot[], string[]> persist)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (receipts == null) throw new ArgumentNullException(nameof(receipts));
            if (_started || _pending != null) throw new InvalidOperationException("背包已经初始化或发生写入。");
            var restored = new Dictionary<int, int>();
            foreach (var item in items)
            {
                if (item.ItemId <= 0 || item.Count <= 0 || !restored.TryAdd(item.ItemId, item.Count))
                    throw new InvalidDataException("非法或重复背包条目：" + item.ItemId);
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in receipts)
            {
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) throw new InvalidDataException("非法或重复交易编号。");
            }
            _persist = persist ?? throw new ArgumentNullException(nameof(persist));
            _counts = restored;
            _receipts = seen;
            _started = true;
        }

        /// <summary>
        /// 在单个背包事务中执行一批指令：拒绝或落盘失败时整体不提交；成功时先持久化，再切换账本并广播事件。
        /// 已定义 <paramref name="operationId"/> 提交后成为持久化回执，重复调用直接返回 <c>false</c>。
        /// </summary>
        public bool Execute(OperationId operationId, Action commands, Action committed)
        {
            if (commands == null) throw new ArgumentNullException(nameof(commands));
            if (committed == null) throw new ArgumentNullException(nameof(committed));
            if (_pending != null) throw new InvalidOperationException("不支持嵌套背包交易。");
            if (operationId.IsDefined && _receipts.Contains(operationId.Value!))
            {
                TryLogDiagnostic(DiagnosticLogLevel.Info, "tx.replay", "duplicate operation skipped", operationId);
                return false;
            }

            var batch = new Batch(_counts);
            bool committedBatch = false;
            _pending = batch;
            try
            {
                commands();
                if (!batch.Failed && (batch.Events.Count != 0 || operationId.IsDefined))
                {
                    Commit(batch, operationId.Value);
                    committedBatch = true;
                }
            }
            catch (Exception error)
            {
                TryLogDiagnostic(DiagnosticLogLevel.Error, "tx.error", error.Message, operationId);
                throw;
            }
            finally
            {
                _pending = null;
            }
            if (batch.Rejection.HasValue) Publish(batch.Rejection.Value);
            if (!committedBatch)
            {
                if (batch.Failed)
                {
                    TryLogDiagnostic(DiagnosticLogLevel.Warning, "tx.rollback", "batch rejected", operationId);
                }

                return false;
            }

            try
            {
                Exception? firstError = null;
                foreach (Action notify in batch.Events)
                {
                    try { notify(); }
                    catch (Exception error) { firstError ??= error; }
                }
                if (firstError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
            }
            finally
            {
                committed();
                TryLogDiagnostic(DiagnosticLogLevel.Info, "tx.commit", "events=" + batch.Events.Count, operationId);
            }
            return true;
        }

        private void TryLogDiagnostic(DiagnosticLogLevel level, string code, string message, OperationId operationId)
        {
            IDiagnosticLogger? diagnostics = _diagnostics;
            if (diagnostics == null)
            {
                return;
            }

            try
            {
                diagnostics.Log(level, "Inventory", code, message, operationId: operationId);
            }
            catch (Exception)
            {
                // 诊断日志异常绝不得破坏已提交的背包事务或覆盖原始业务异常。
            }
        }

        private void Commit(Batch batch, string? operationId)
        {
            var receipts = _receipts;
            if (operationId != null) receipts = new HashSet<string>(_receipts, StringComparer.Ordinal) { operationId };
            if (_persist != null)
            {
                var ids = new string[receipts.Count];
                receipts.CopyTo(ids);
                Array.Sort(ids, StringComparer.Ordinal);
                _persist(ToSnapshot(batch.Counts), ids);
            }
            _counts = batch.Counts;
            _receipts = receipts;
            _started = true;
        }

        private void Stage(Action<Batch> change)
        {
            if (_pending != null) change(_pending);
            else Execute(OperationId.None, () => change(_pending!), () => { });
        }

        public void Handle(in GrantItemCommand command)
        {
            var grant = command;
            Stage(batch =>
            {
                int current = batch.Balance(grant.ItemId);
                if (grant.ItemId <= 0 || grant.Count <= 0 || grant.Count > int.MaxValue - current)
                {
                    batch.Failed = true;
                    batch.Rejection = new ItemChangeRejectedEvent(grant.ItemId, grant.Count, MetaReasonTags.InvalidRequest);
                    return;
                }
                batch.Set(grant.ItemId, current + grant.Count);
                batch.Events.Add(() => Publish(new ItemGrantedEvent(grant.ItemId, grant.Count)));
            });
        }

        public void Handle(in ConsumeItemCommand command)
        {
            var cost = command;
            Stage(batch =>
            {
                int current = batch.Balance(cost.ItemId);
                bool invalid = cost.ItemId <= 0 || cost.Count <= 0;
                if (invalid || current < cost.Count)
                {
                    batch.Failed = true;
                    batch.Rejection = new ItemChangeRejectedEvent(cost.ItemId, cost.Count,
                        invalid ? MetaReasonTags.InvalidRequest : MetaReasonTags.NotEnoughItem);
                    return;
                }
                batch.Set(cost.ItemId, current - cost.Count);
                batch.Events.Add(() => Publish(new ItemConsumedEvent(cost.ItemId, cost.Count)));
            });
        }

        public void Handle(in ExchangeItemsCommand command)
        {
            var exchange = command;
            Stage(batch =>
            {
                int funds = batch.Balance(exchange.CostItemId);
                if (exchange.CostItemId <= 0 || exchange.CostCount <= 0 || exchange.GrantItemId <= 0
                    || exchange.GrantCount <= 0 || funds < exchange.CostCount)
                {
                    batch.Failed = true;
                    return;
                }
                batch.Set(exchange.CostItemId, funds - exchange.CostCount);
                int beforeGrant = batch.Balance(exchange.GrantItemId);
                if (exchange.GrantCount > int.MaxValue - beforeGrant)
                {
                    batch.Failed = true;
                    return;
                }
                batch.Set(exchange.GrantItemId, beforeGrant + exchange.GrantCount);
                batch.Events.Add(() => Publish(new ItemConsumedEvent(exchange.CostItemId, exchange.CostCount)));
                batch.Events.Add(() => Publish(new ItemGrantedEvent(exchange.GrantItemId, exchange.GrantCount)));
                batch.Events.Add(() => Publish(new ItemsExchangedEvent(exchange)));
            });
        }

        private static InventoryEntrySnapshot[] ToSnapshot(Dictionary<int, int> counts)
        {
            var ids = new int[counts.Count];
            counts.Keys.CopyTo(ids, 0);
            Array.Sort(ids);
            var items = new InventoryEntrySnapshot[ids.Length];
            for (int index = 0; index < ids.Length; index++)
                items[index] = new InventoryEntrySnapshot(ids[index], counts[ids[index]]);
            return items;
        }

        /// <summary>只读查询：未持有的道具返回数量 0 的快照，任何输入都不抛异常。</summary>
        /// <param name="query">查询请求。</param>
        /// <returns>该道具的当前数量快照。</returns>
        public InventorySnapshot Handle(in InventoryQueryRequest query)
        {
            return new InventorySnapshot(query.ItemId, GetCount(query.ItemId));
        }

        /// <summary>整包查询：背包 UI 一次拿全，按 ItemId 升序。</summary>
        /// <param name="query">空请求体。</param>
        /// <returns>整包快照（无道具时返回空数组）。</returns>
        public InventoryListSnapshot Handle(in InventoryListQueryRequest query)
        {
            return new InventoryListSnapshot(ToSnapshot(_counts));
        }

        /// <summary>取某道具的持有数量；未持有或 ID 非法一律返回 0。</summary>
        /// <param name="itemId">道具 ID。</param>
        /// <returns>持有数量，恒为非负数。</returns>
        public int GetCount(int itemId)
        {
            if (itemId <= 0)
            {
                return 0;
            }

            return _counts.TryGetValue(itemId, out int count) ? count : 0;
        }

        /// <summary>
        /// 账本只读快照：按 <see cref="InventoryEntry.ItemId"/> 升序、不含 0 数量条目、每次返回独立数组。
        /// 调用方改返回值不影响内部账本，顺序只由 ItemId 决定（不泄漏字典枚举顺序）。
        /// </summary>
        /// <returns>升序排列的只读条目列表，空账本返回零长度列表。</returns>
        public IReadOnlyList<InventoryEntry> Snapshot()
        {
            if (_counts.Count == 0)
            {
                return EmptyEntries;
            }

            int[] itemIds = new int[_counts.Count];
            _counts.Keys.CopyTo(itemIds, 0);
            Array.Sort(itemIds);

            InventoryEntry[] entries = new InventoryEntry[itemIds.Length];
            for (int i = 0; i < itemIds.Length; i++)
            {
                int itemId = itemIds[i];
                entries[i] = new InventoryEntry(itemId, _counts[itemId]);
            }

            return entries;
        }

        /// <summary>
        /// 仅供演示/测试注入初始账本：<paramref name="count"/> 大于 0 时覆盖为指定数量，
        /// 小于等于 0 时删除该条目；<paramref name="itemId"/> 非法时静默忽略。生产装配禁止调用。
        /// </summary>
        /// <param name="itemId">道具 ID。</param>
        /// <param name="count">注入数量。</param>
        public void Seed(int itemId, int count)
        {
            if (itemId <= 0)
            {
                return;
            }

            if (_persist != null || _pending != null) throw new InvalidOperationException("已装配的背包禁止 Seed。");
            _started = true;
            SetCount(itemId, count);
        }

        private void SetCount(int itemId, int count)
        {
            if (count <= 0)
            {
                _counts.Remove(itemId);
                return;
            }

            _counts[itemId] = count;
        }

        /// <summary>统一出口：未接入总线时静默丢弃，已接入则原样广播。</summary>
        /// <typeparam name="TEvent">事件类型。</typeparam>
        /// <param name="evt">事件内容。</param>
        private void Publish<TEvent>(in TEvent evt)
            where TEvent : struct, IEvent
        {
            ICqeBus? bus = _bus;
            if (bus == null)
            {
                return;
            }

            bus.Publish(in evt);
        }
    }
}
