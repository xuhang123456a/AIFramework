# Feature.Inventory 切片边界契约

## 1. 职责定位

背包账本的唯一写入点：受理发放/消耗/交换指令、校验参数与余额、维护 `itemId → count` 账本与已提交交易编号，
并以只读快照对外提供数量。持久化与离线补发由宿主或服务端实现；本切片不含堆叠上限、品质与过期。

## 2. 跨模块契约依赖（唯一合法入口）

* **处理指令（In）**：`GrantItemCommand`、`ConsumeItemCommand`（只用 `ItemId`/`Count`，原因标签原样透传不解析）
* **交换（In）**：`ExchangeItemsCommand` 同时校验余额和容量，成功后一次提交扣除与到账。拒绝时保持两侧余额并静默返回。
* **交换成功（Out）**：`ItemsExchangedEvent`，与扣除和发放事件均在提交之后广播。
* **处理查询（In）**：`InventoryQueryRequest`（实现 `IInventoryQuery`）→ 返回 `InventorySnapshot`
* **广播事件（Out）**：`ItemGrantedEvent`、`ItemConsumedEvent`、`ItemChangeRejectedEvent`（原因取 `MetaReasonTags.NotEnoughItem` / `MetaReasonTags.InvalidRequest`）
* **端口依赖（In）**：仅 `AIFramework.Contracts.Cqe.ICqeBus`，由装配入口经 `Register` 注入；持久化经 `RestoreOnce` 注入委托
* **不发出**：不发 `GrantItemCommand` / `ConsumeItemCommand` / `RedDotDeltaCommand`，本切片是它们的终端消费者

## 3. 事务与恢复

* `RestoreOnce(items, receipts, persist)`：只在首次装配、尚未写入时调用一次，之后调用抛 `InvalidOperationException`。
  条目须 `itemId > 0`、`count > 0` 且不重复，交易编号非空不重复，否则抛 `InvalidDataException` 且不部分恢复。
* `Execute(operationId, commands, committed)`：实现 `IInventoryTransaction` 并暂存整批命令。任一命令被拒绝则整批不提交，
  广播拒绝事件并返回 `false`；成功则先落盘再切账本、按序广播背包事件，最后调用 `committed` 并返回 `true`。
  空批次但带 `operationId` 时仍写回执并调用 `committed` 一次；重复编号直接返回 `false`，不执行命令也不回调。
* `operationId.IsDefined` 为真时记入已提交集合；重复调用直接返回 `false`，不执行命令也不调用回调，重启后仍有效。
* 落盘抛异常时不切换内存账本、不广播成功事件、不记录回执；异常向上传播给宿主，调用方可用同一编号重试。

## 4. 独立子表（Config）

无。Phase 1 不读任何配置表；道具 ID 由调用方传入或引用 `MetaItemIds`，本切片内禁止写魔法数字。

## 5. 绝对禁区

* 禁止引用或 `using` 任何其他 `AIFramework.Features.*` 命名空间（AIF001）。
* 禁止引用 `AIFramework.Core`、`AIFramework.Kernel.*`、`AIFramework.Adapters.*`（AIF004）。
* 禁止 `UnityEngine` / 协程 / `DateTime.Now` / `DateTime.UtcNow` / 无参 `new Random()`（AIF002、AIF003）。
* 禁止 LINQ、文件级 namespace、global using（`LangVersion=9.0`）。
* 禁止业务拒绝抛异常：参数非法/余额不足/溢出只发 `ItemChangeRejectedEvent`；仅交易编号空白、重复恢复与落盘失败允许抛。
* 禁止在 `Handle` 内再发 `GrantItemCommand` / `ConsumeItemCommand`（自激循环），也不得直接改他切片状态。
* 禁止把 0 数量条目留在账本里；`Snapshot()` 必须按 `ItemId` 升序、稳定、不含 0 数量条目。
* 禁止暴露可写账本：`Snapshot()` 每次返回新数组，调用方修改不影响内部状态。
* `Seed` 仅供演示/测试注入初始账本，生产装配禁止调用；`RestoreOnce` 之后禁止 `Seed`。

## 6. 验收命令

```
pwsh tools/verify-slice.ps1 -Id Inventory
```
