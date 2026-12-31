# Feature.Arena 切片边界契约

## 1. 职责定位

竞技场玩法规则：布场、敌人行为树决策与位移意图、固定步长推进、波次节奏、胜利奖励计算与回放核对。
不含渲染表现、场景物理实现、背包存储实现、通用战斗内核状态存储以及宿主层的结算/事件编排。

## 2. 跨模块契约依赖

* **端口与视图（In）**：`IBinaryTableLoader`（加载波次表）、Contracts 中的只读战场视图、布场端口与意图通道；行为树配置由本切片提供，解释器由装配端注入。
* **纯逻辑输出（Out）**：`ArenaRules.Rewards` 仅在胜利时返回奖励清单（固定示例物品 `2001 × 1`，配置金币总和 >0 时追加 `MetaItemIds.Gold`）。实际背包事务提交、幂等去重与 `GameFinishedEvent` 广播由宿主装配层执行，不在本切片内直接调用。

## 3. 独立子表（Config）

* 表名 `TbArenaWave`：每波 `WaveSpec` 固定承载 `enemyCount`、`radius`、`spawnIntervalMs`、`enemyHp`（1..10000）、`enemySpeedPermille`（0..3000）与 `rewardGold`（>=0）。
* 布场与敌人决策必须真实使用配置值；波次表缺失或损坏按读取契约显式报错，不得静默吞错。

## 4. 核心规则

1. 主角以本波布场返回的句柄识别；主角阵亡判负，清空末波判胜；帧预算在各波间累计，预算耗尽且整局未胜判负。
2. 敌人弹伤害取 `Math.Max(14, enemyHp)`，确保护盾沿原射线反射后能一击清掉对应敌人（演示平衡规则）。
3. 通用战斗内核 `CollectResult` 不硬编码战利品；奖励规则统一归属 `ArenaRules.Rewards`。
4. 回放核对各逻辑步指纹与波次结果，支持局中前缀与完整对局；回放不返回胜利结算发奖，也不触发宿主结算流程。

## 5. 绝对禁区

* 遵守 [AGENTS.md](../../../AGENTS.md) 强制边界与 [C# 编码规范](../../../Doc/02_CSharp编码规范.md)。
* 禁止在规则层直接修改背包状态、直接依赖 `GameFinishedEvent` 或把奖励硬编码回 `Kernel.Realtime`。
* 禁止在回放路径触发结算或污染实战状态。

## 6. 验收命令

```powershell
pwsh tools/verify-slice.ps1 -Id Arena
```
