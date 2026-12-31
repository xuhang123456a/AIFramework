# 框架研发路线图

**下一批为 06。** 先量化验证成本与发布可靠性，再进入真实网络和平台 SDK。这里的候选方案和验收目标不授予修改公共契约的权限，现行约束见 [AGENTS.md](../AGENTS.md)。

## 已落地的基础

| 批次 | 当前结果 | 证据 |
| --- | --- | --- |
| 01 | 统一多品类框架定位，建立护盾、竞技场、抽卡样例，固定三个现存局限 | 提交 `31bc980`，下方列出对应测试 |
| 02 | 切片索引、目录与命名空间检查、局部命中验证、脚手架占位拦截 | [切片工具](../tools/slicetool/) 和 [验收入口](../tools/verify-slice.ps1) |
| 03 | 独立声明生成两端卡带和技能装配，保留 Unity 可选模块的安装顺序与失败策略 | [声明](../src/Adapters/Registrations/) 和 [生成器测试](../tests/AIFramework.ArchTests/SliceToolTests.cs) |
| 03B | 收敛工程规范，明确现行约束、具体实现和待验证能力 | [仓库入口](../README.md) 和 [工程约束](../AGENTS.md) |

Tag `unity-stable-baseline`（`3fc6c8d`）保留 Windows 热更新对照。`unity-only`（原 `unity-next`）在 `7632673` 对应阶段用原母包验证过本地 HTTP 的 `0.2.3` 资源补丁、六个热更程序集加载及服务不可用时回到内置包。这些证据只覆盖当时的 Windows 验证环境。

## 04A 多持有者技能与局内状态

[内核](../src/AIFramework.Kernel.Realtime/BattleWorld.Pipeline.cs) 按单位槽、技能槽执行，局内可变状态按世界和单位世代隔离。见 [阶段约束](02_CSharp编码规范.md) 和 [多持有者集成测试](../tests/AIFramework.Adapters.Tests/BattleWorldSkillTests.cs)。测试覆盖不同生成顺序、同帧争用、7/8/9 目标、槽位复用、同一工厂交错推进、逐帧指纹和 1000 帧分配。独立位移技能通过已有意图接入。

## 04B 会话和资源归属

- [会话回归测试](../tests/AIFramework.Core.Tests/Gameplay/GameplaySessionHostTests.cs) 覆盖过期回调、重复释放、工厂复用同一对象、结算异常及宿主关闭。Unity 场景使用独立开局凭据，两个宿主的工厂不再保留 `LastRealtime`。
- [竞技场](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Battle/Arena/ArenaController.cs) 在独立物理场景按录制步长同步重推，分离随机流、技能、敌人决策和碰撞体映射。局中回放只读已录前缀，保留实战进度，不结算或发奖。[假时钟样例](../tests/AIFramework.Adapters.Tests/BattleWorldSkillTests.cs) 覆盖持续建造在临时战斗期间继续和暂停两种策略。
- [PlayMode 验收](../unity/Assets/Tests/PlayMode/ArenaReplayTests.cs) 连续加载、回放并卸载竞技场 20 次。预热 4 条共享音频，订阅数以入场前为准。检查会话、场景、碰撞体、音频加载任务、窗口、音源和特效占用，输出 `[04B]` 托管内存及 Unity 总分配采样。仅覆盖编辑器预览，不能据此推断 Player 的 YooAsset 句柄或长期内存稳定性。

## 05 业务状态与规则归属

已落地：业务规则和场景表现分离，背包写入统一收口，并保留可无头复跑的回归证据。

| 改造 | 落地结果与证据 |
| --- | --- |
| [大厅](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Lobby/LobbyController.cs) 与背包 | 新增 `InventoryHandler.RestoreOnce`、`ExecuteBatch` 与 [InventoryCheckpoint](../src/AIFramework.Core/Save/InventoryCheckpoint.cs)，持久化只在背包提交时写入，进入大厅不再重放旧快照覆盖新余额。覆盖初始 1000 金币、消耗 100、重启恢复、金币扣到 0、旧 v1/v2 裸快照迁移、坏档拒绝覆盖和重复恢复。[用例](../tests/AIFramework.Adapters.Tests/StorageTests.cs) |
| [竞技场](../src/AIFramework.Features/Feature.Arena/ArenaRules.cs) 与奖励 | `WaveSpec` 显式承载 `enemyHp`、`enemySpeedPermille`、`rewardGold`，布场和敌人决策真实使用配置值。`ArenaRules.Rewards` 负责胜利奖励，`BattleWorld.CollectResult` 不再硬编码 `2001 × 1`。结算经背包事务按 `operationId` 幂等提交并发布 `GameFinishedEvent`。[规则测试](../tests/AIFramework.Features.Tests/Feature.Arena/ArenaRulesTests.cs) 与 [PlayMode 回放测试](../unity/Assets/Tests/PlayMode/ArenaReplayTests.cs) |
| [扫雷](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Battle/MineSweeper/MineSweeperBootstrap.cs) | 计分公式迁入纯逻辑 `MineSweeperSettlement`（通关、踩雷、时间、能量、未用道具），场景只负责演出。`FinishRound` 与 `NotifyOnce` 保证每局只通知一次，覆盖胜利、踩雷、超时和回放。[内核测试](../tests/AIFramework.Core.Tests/Kernel/MineSweeper/MineSweeperTests.cs) |

## 05B 事务与幂等

- [抽卡](../src/AIFramework.Features/Feature.Gacha/GachaHandler.cs) 支持由装配层注入背包事务入口：扣费与全部发货在同一批次提交，任一指令拒绝或落盘失败时整批回滚，不更新 `LastResult`、保底计数或广播 `GachaDrawnEvent`。`GachaTables` 拒绝 `itemId <= 0`。提供 `TryDraw(count, operationId)` 供需要跨重启幂等的调用方使用，交易编号随背包检查点落盘。
- Unity 与 Console 装配均注入 `InventoryHandler.ExecuteBatch`；`DrawGachaCommand` 与 `Contracts` 未扩展。[联调用例](../tests/AIFramework.Features.Tests/Feature.Gacha/GachaTransactionTests.cs) 覆盖单抽、十连、发货溢出回滚、落盘失败和重复编号；[跨重启用例](../tests/AIFramework.Adapters.Tests/GachaCheckpointTests.cs) 覆盖持久化交易编号。
- 当前边界：普通 UI 通过 `DrawGachaCommand` 抽卡时不携带交易编号，只保证单次原子提交；需要防重试/跨重启幂等时由调用方使用 `TryDraw`。事务失败不会回退随机源状态；失败原因是落盘或背包拒绝，业务余额、物品、事件与抽卡状态保持不变。

## 06 验证扩展成本与发布可靠性

1. 用已有契约分别新增一个独立技能和一个持续行为。检查双方手写文件不重叠，任意合并顺序都能重建注册、编译和测试。注入同品类互引、目录伪装、缺测试、重复注册和读表成功但行为未变的错误，确认有对应失败证据。
2. 用隔离副本模拟 1、10、100 个无关切片。固定机器与缓存，分别测冷编译、增量编译、测试执行和命令总耗时。试行目标为普通技能必要手写文件不超过 8 份，热增量命令 10 次中位数不超过 5 秒，100 个样本时不超过基线的 1.5 倍。先测量再决定是否调整工具或程序集。
3. 将 [补丁验证矩阵](06_测试与验收规范.md) 自动化，固定母包，隔离缓存、存档和探针。补充主备站、截断、不兼容母包、代码启动失败及下次启动恢复。记录平台、母包标识、裁剪元数据、资源与代码版本、表结构和差异文件。
4. 先量化首包、首次进入和共享依赖，再决定是否试行按标签下载。验证进入一个玩法不会下载另一个玩法的独占内容，已安装内容在离线时按产品策略运行。

## 07 网络与同步

当前状态：框架已有部分离线契约与纯逻辑底座（`ICloudTransport`、`CloudSaveSyncClient`、`CloudSaveMerger`、`MockGateway`、`PurchaseReconciler`、`ILeaderboardServer` 等），但**没有生产网络模块**。Unity/Console 的云存档、商店、排行榜、社交和推送仍是本地假实现或离线镜像，没有真实 HTTP/WebSocket 传输、鉴权刷新、服务端权威资产、房间或对局同步。

### 07A 传输与请求治理

- 在 `Contracts` 定义通用请求/响应端口：方法、路径、头、超时、取消、最大响应体、请求编号与幂等键；错误映射统一复用 `CloudTransportError` 之类稳定枚举，不把 `HttpRequestException` 漏进业务切片。
- 适配层分别提供 Console 本地 HTTP 与 Unity 传输实现；统一处理超时、重试退避、取消、鉴权刷新、序列化版本、日志脱敏和离线判定。业务切片只依赖端口，不直接引用网络库。
- 验收：本地测试服务器注入 401/403/409/5xx、超时、截断、半截响应和重复请求；证明超时重试使用同一幂等键，不可重试错误不放大流量，取消后不再回调。保留 `MockGateway` 作为无头单元测试桩。

### 07B 服务端权威资产与云存档

- 背包/奖励/购买写操作提交服务端权威交易或对账，客户端本地账本只缓存已确认结果；发奖失败进入可重放 outbox，购买收据与 `PurchaseReconciler` 对齐，禁止只靠客户端 `InventoryHandler` 防刷。
- 云存档接入真实 `ICloudSaveService` 与版本冲突裁决：下载/合并/上传均有明确版本号，冲突不静默丢档，离线期间积累的变更在重连后按确定性顺序合并并回报冲突。
- 验收：双设备并发修改、先上传超时后重试、下载半截、版本冲突、500 重试、服务不可用回退本地档；所有分支核对本地/云端最终状态与审计记录。

### 07C 对局与房间同步

- 先明确目标品类需要的同步模型（回合制房间、实时帧同步或状态快照），再定义最小房间/成员/准备/开始/结算/断线重连契约。不得把房间塞进所有玩法的必经路径。
- 复用纯逻辑内核做确定性推演与回放校验；服务端权威或对局校验器独立于客户端实现。帧同步需要输入序号、确认窗口、丢包补发和无输入超时策略。
- 验收：双客户端脚本对同一对局得到一致最终状态与指纹；断线重连从快照恢复并续推；乱序、重放、缺帧和恶意输入被拒绝且不破坏已提交结果。

## 08 平台 SDK 适配

- 按端口接入真实登录/账号、IAP、广告、社交、推送等平台服务；业务切片继续只依赖 `Contracts`，禁止读取平台 SDK 类型。
- 统一 SDK 生命周期：初始化、前后台切换、权限与隐私同意、登录过期刷新、支付回调补单、失败重试与降级。编辑器/Console 保留假实现与故障注入。
- 验收：每个端口有成功、用户取消、网络失败、重复回调和权限拒绝用例；真机验证完成一笔沙盒支付、一次登录刷新、一次前后台切换和一次推送注册，并记录平台与 SDK 版本。

## 09 可观测与远程配置

- 统一结构化日志、错误聚合、关键业务埋点和关联编号（请求/交易/对局/会话），让一次失败能从 UI 追到命令、事务和网络请求；保留本地环形缓冲与隐私脱敏。
- 远程配置/灰度开关只经版本化契约下发，具备默认值、字段校验、缓存与拉取失败回退；业务切片读取配置快照，不直接发网络请求。
- 验收：注入坏配置、缺字段、超时和旧缓存，证明回退到已声明默认值且可观测；确认埋点事件契约与隐私开关一致，不记录敏感字段。

## 10 多品类与团队协作验证

- 用现有能力组合新增至少一个非战斗品类（例如经营/合成类）与一个带局次的多阶段玩法，验证它们不迫使内核枚举、Contracts 或宿主膨胀。
- 记录新增切片的手写文件数、契约改动数、编译与测试耗时、跨切片影响面；目标与 06 的测量口径一致，并附合并顺序与失败反例证据。
- 若必须新增跨模块消息，先按 [AGENTS.md](../AGENTS.md) 说明发送方、接收方、语义和兼容影响，再修改 `Contracts`。

## 11 移动端与发布验证

- 固定 Android/iOS 母包与 HybridCLR 裁剪元数据，验证 AOT、热更程序集加载、YooAsset CDN 下载、断网恢复与低存储空间回退。
- 覆盖移动生命周期（切后台、来电、低内存、弱网、时区/语言变化）和启动/内存预算；记录设备、系统版本、母包标识、资源与代码版本。
- 将补丁故障矩阵、真机冒烟和商店包校验纳入发布清单；编辑器与 Windows 验证不能替代真机证据。

## 暂缓事项

暂缓批量生产玩法、统一存档和结算模型、每品类一个内核或每玩法一个 DLL。先用样例证明具体缺口。持续建造样例只能验证时钟和所有权隔离。生产级多人同步、持续世界服务端、大地图承载、真实云存档和远端对局校验仍需各自的实现与验证。
