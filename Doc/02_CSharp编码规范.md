# C# 编码规范

适用于框架的纯逻辑、适配层和测试。公共约束见 [AGENTS.md](../AGENTS.md)，编译参数以 [Directory.Build.props](../Directory.Build.props)、[Directory.Build.targets](../Directory.Build.targets) 和目标项目文件为准。

## 编译基线

| 范围 | 当前要求 |
| --- | --- |
| `Contracts`、`Core`、`Kernel.*`、`Features` | `netstandard2.1`、C# 9.0、可空检查启用。Unity 的 `.asmdef` 开启 `noEngineReferences` |
| `AIFramework.Analyzer` | `netstandard2.0`，以 Roslyn 分析器加载 |
| Console 与无头测试 | `net10.0`。工具项目的语言版本不能推导出 Unity 共享源码的可用语法 |

共享源码使用 `record` 或 `init` 前，核对 [IsExternalInit 垫片](../build/IsExternalInit.cs) 在相关目标中生效。保留 `TreatWarningsAsErrors`，不得关闭可空检查或批量抑制诊断以通过构建。输出统一留在 `artifacts/`，避免 Unity 将本地包的编译产物重复导入。

## 可读性与 API

- 新代码沿用所在项目的布局。类型、方法、公开成员用 `PascalCase`，接口用 `I` 前缀，局部变量和参数用 `camelCase`，私有实例字段用 `_camelCase`。不要因局部改动重排整份文件。
- 名称说明领域含义和单位。例如区分帧号、帧数、秒、毫秒和货币最小单位。使用表达身份的值句柄，避免用相同的整数参数混传单位和投射物。
- 默认收窄可见性。公开契约写清输入范围、所有权、失败方式、有效期和副作用。加入通用端口前先证明需求跨越了模块边界，避免把单个玩法的特殊字段放入公共上下文。
- 不可变快照与可变状态分开。只读接口不能泄露可写数组、集合或内部对象。适合按值传递的小数据优先用 `readonly struct`，热路径根据实际分配和复制成本选择 `in`、`Span<T>` 等形式。

## 输入、失败与确定性

- 缺少必需依赖、损坏的配置和不合法的初始化参数应尽早失败，诊断带上业务 ID、路径或字段名。合法空状态、余额不足和过期句柄按契约返回可判定的结果。禁止空 `catch`、静默吞错或用默认值掩盖坏数据。
- 状态写入前检查所有前置条件，失败路径验证余额、库存、冷却等是否保持约定值。避免将未提交的变更广播为成功事件。
- 可取消操作透传 `CancellationToken`。等待返回后重新检查取消状态与对象有效性。用 `finally` 或明确的释放路径归还句柄、移除订阅。外部调用失败时分清取消、可重试故障和永久错误。
- **引擎隔离（`AIF002`）**：纯逻辑不得引用 `UnityEngine`、`UnityEditor`、`Debug.Log`、`Time.deltaTime`、`PlayerPrefs` 或 Unity 协程。
- **确定性边界（`AIF003` 已全量自动拦截）**：用 `ITimeProvider`、`IRandomSource` 和显式步长控制时间与随机性。`AIF003` 自动拦截 `DateTime.Now`/`UtcNow`/`Today`、`DateTimeOffset.Now`/`UtcNow`、`Environment.TickCount`/`TickCount64`、`Random.Shared`、无参 `new System.Random()`、`Guid.NewGuid()` 与 `Stopwatch.StartNew()`/`GetTimestamp()`。
- 共享数学值使用 `Vec2`、`Vec3`、`Quat`。引擎边界通过 [UnityMathExtensions](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Math/UnityMathExtensions.cs) 转换。确定性逻辑显式指定同帧优先级和并列项顺序，避免依赖字典枚举、对象地址或场景扫描顺序。

## 实时内核约束（仅约束 `Kernel.Realtime`）

以下六阶段管线与零分配守卫属于当前实时内核 [BattleWorld.Step](../src/AIFramework.Kernel.Realtime/BattleWorld.cs) 的硬约束（详见 [管线实现](../src/AIFramework.Kernel.Realtime/BattleWorld.Pipeline.cs)），**不是要求所有新内核继承的通用框架模板**。

| 序号 | 方法 | 关注点 |
| --- | --- | --- |
| 1 | `StageInputCollect` | 收集本帧输入 |
| 2 | `StageBuffTick` | 推进持续效果 |
| 3 | `StageSkillTimeline` | 按技能时间轴提交意图 |
| 4 | `StageCollisionAndDamage` | 处理碰撞与伤害 |
| 5 | `StageMovementArbitration` | 仲裁移动 |
| 6 | `StageCleanupAndSnapshot` | 清理并生成快照 |

- **步长契约（固定步已落地，可变步序列记录待按品类补齐）**：会话通过 `IGameplayStepContract` 显式声明 `GameplayStepMode`（`Fixed` / `Variable`）与 `FixedDeltaSeconds`。固定步实时内核 `BattleWorld` 已在边界严格校验 `deltaSeconds == FixedDeltaSeconds` 并拒绝非法或任意变化步长；若后续引入依赖可变步长的回放品类，须显式记录步长序列以保证回放确定性。
- 阶段 3 按存活单位槽升序、装配列表下标升序调用，列表下标即技能槽。由技能根据持有者快照判断是否生效。阶段 4 首条有效反射意图获胜。仅实现 `ISkillInteractionPhase` 的行为必须无状态；存在可变字段时实现 `IStatefulSkillPhase`，建局按单位容量和技能槽创建独立实例，每次占槽时重置，禁止跨世代继承。运行时移除单位使用 `BattleWorld.DespawnUnit`，已提交的旧句柄不会命中新单位。
- 技能和 Buff 通过 [阶段契约](../src/AIFramework.Contracts/Gameplay/Phase.cs) 读取视图，向预分配缓冲提交 `Intent` 或 `Modifier`。使用 `GameplayTag`、`ProjectileHandle` 和 `IProjectileWorldReadView` 表达打断、免疫与反射。出伤和打断由纯数据 `FrameData` 驱动。例见 [护盾反射](../src/AIFramework.Features/Feature.HeroC_Shield/ShieldReflectSkillStep.cs)。
- 空间查询由调用方提供 `Span<THandle>`，返回有效数量，禁止在帧内返回新数组或 `List<T>`。缓冲有容量上限时明确截断、排序和溢出行为。
- 初始化或预热阶段分配容量。逐帧路径避免装箱、闭包、临时集合和字符串拼接。`ICausalLog` 使用数值标签、消息 ID、固定值结构体和定长环形缓冲，只在导出或断言时解析名字，禁止在热路径调用 `GetType().Name`。
- 预热后连续执行 1000 个有效逻辑帧，当前线程托管分配增量必须是 0 字节。验证方法和测量范围见 [测试与验收规范](06_测试与验收规范.md)。
