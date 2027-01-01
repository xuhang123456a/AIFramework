# Unity 工程规范

`unity/` 是宿主工程。共享源码以 [UPM 本地包](../unity/Packages/manifest.json) 引入，修改包源码时编辑 `src/` 下的原件。编辑器工具放 `Editor/` 或通过 `#if UNITY_EDITOR` 隔离。禁止将逻辑库复制到 `Assets/` 下维护第二份。

## 对象、资源与生命周期所有权矩阵

| 所有者 | 创建 / 借用来源 | 持有的资源与句柄 | 退出时的责任 |
| --- | --- | --- | --- |
| [AIFrameworkApp](../src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkApp.cs) | 通过 `DontDestroyOnLoad` 持有唯一宿主 | 全局宿主、常驻音频/特效/诊断服务与资源运行时上下文 | 负责进程级宿主生命周期；仅由自身关闭释放 |
| 场景控制器 | 通过 `AIFrameworkApp.EnsureHost()` 借用宿主 | 本场景的会话 `Lease`、UI 绑定、事件订阅、异步任务与场景资源作用域 | 退出/销毁时全部归还，**禁止调用 `host.Dispose()`** |
| 会话 `Lease` | 由 `Sessions.BeginOwned(...)` 签发 | 本次开局的纯逻辑会话、独立物理/碰撞体映射与回放状态 | 结算用 `Lease.EndAndCollect()`（失败仍有效）；放弃或销毁调用 `Lease.Dispose()`（幂等） |
| UI 或池化对象 | 借用视图引用与对象池实例 | 本次展示的数据绑定、回调与控件状态 | 归还前取消旧回调、解绑事件并复位可见性与交互状态 |
| 资源使用方 | 经宿主注入的 `IUnityAssetProvider` / `IAsyncAssetLoader` 获取 | 对应的资产对象、YooAsset 句柄与释放责任 | 无论成功、失败、取消或切场景都须成对 `Release`；[ScopedUnityAssetProvider](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/ScopedUnityAssetProvider.cs) 将每次加载/实例化登记到宿主根级 `AssetScope` 的 `AssetLease`，`ActiveHandleCount` 用于泄漏审计，宿主 `Dispose` 逆序兜底释放尚未归还的句柄 |

- 跨帧、异步加载、插件回调与场景切换时，必须检查取消令牌、对象存活和结果归属；场景异步回调须捕获开局时的 `Lease` 并核对 `Lease.IsCurrent`，不得重读可能已指向新局的实例字段。短生命周期订阅方必须在销毁时注销自己注册的委托，不得在输入派发中销毁仍参与派发的容器。
- **资源运行时上下文：** YooAsset 正式包与编辑器预览之间的差异由启动入口创建 [UnityAssetRuntimeContext](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/UnityAssetRuntimeContext.cs) 并通过 [AIFrameworkHostOptions](../src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkHostOptions.cs) 注入；宿主按不可变 `IUnityAssetRuntimeContext` 创建资源加载器、场景加载器和 `IUnityAssetProvider`。旧 `UnityAssetRuntime` 静态入口已移除，业务场景与切片代码不得恢复静态包选择开关，也不得直接调用旧静态资源方法。

## 规则、表现与演示隔离

- `MonoBehaviour` 生命周期与协程仅用于输入采集、拖拽、动画、镜头和特效。将输入转为明确意图，读取规则结果再播放表现。禁止在场景脚本或通用适配层新增伤害、胜负、扣款或发奖规则。
- 有倒计时的离散玩法实现 `ITimedGameplaySession`，由 `Step(dt)` 推进。演出可用 `IPresentationFeedbackSource<T>`、`PresentationFeedbackBuffer<T>` 与 `PresentationRunner`。
- 实时场景将逻辑 `Vec2(X, Y)` 映射到 Unity XZ 平面。先建战局再绑定碰撞体与句柄，销毁或入池前注销映射。物理查询提供候选，仲裁规则留在内核。高频表现可复用 `ComponentPool<T>` 或 `GameObjectPool`。
- **场景一致性 QA 守则：** 无论经同步加载、YooAsset 加载还是预览入口进入，每个独立业务场景（`ArenaScene`/`LobbyScene`/`GachaScene`/`MineSweeperScene`/`DemoScene`）须各自提供 1 个有效 `AudioListener`（`BootScene` 不持有监听器；叠加测试加载业务场景时须禁用测试根监听器，保证运行时全局有效 `AudioListener` 数量为 1），叠加场景或测试不得残留上一场景的 `EventSystem`；必需组件缺失须明确指出场景、对象和字段名。
- 背包账本只由 `InventoryHandler` 写入，存档检查点由宿主在装配时恢复并注入。场景不得重放旧快照覆盖余额，也不得直接写存档文件。跨多条背包指令的业务须走事务批量提交并携带稳定交易编号；写盘失败不得广播成功事件。
- **底座与演示样例边界：** 通用 [AIFrameworkUnityHost](../src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkUnityHost.cs) 不得引用 `ArenaRules`、`SettleRealtime` 或 [AIFrameworkDemoCompositionRoot](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Demo/AIFrameworkDemoCompositionRoot.cs)。Demo 专用的本地 Mock 平台服务默认值、内置卡带与 11 个示例模块由该组合根显式装配；`AIFrameworkApp.EnsureMinimalHost` 提供零 Demo 启动路径，竞技场奖励发放与背包事务编排由 [ArenaDemoSettlement](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Demo/ArenaDemoSettlement.cs) 承担。`Adapters.Unity/Runtime` 内的 `Battle`、`Lobby`、`MineSweeperSupport` 及手写 `*Hud`（如含状态判定与文案分支的 `SignInHud`）仍属于演示样例代码，**不得作为通用框架适配层模式继续复制**。

## UI 绑定

Presenter 和 View 接口属于 `Features` 切片，业务条件在无头测试中验证。Unity 的 `ViewBinder` 只负责显示和转发事件，禁止写入业务状态判定或文案分支。调度层通过视图接口刷新，避免直接操作子节点。

1. 面板根使用 `UIViewDescriptor`，控件以 `UIBindNode` 标记，`semanticName` 在面板内唯一。选择 `AIFramework/导出 UI 绑定描述` 后核对暂存文件，未激活节点也参与导出。
2. [UIBindExporter](../unity/Assets/AIFrameworkDemo/Editor/Tools/UIBindExporter.cs) 写入 `Assets/AIFrameworkDemo/Bindings/`。核对语义和参数后，将正式描述保存在切片的 `<Panel>.bindings.json`。列表元素类型等无法推断的字段须显式提供。
3. 用 [viewgen](../tools/viewgen/README.md) 同步生成切片的 `I<Panel>View.g.cs` 和 Unity 的 `<Panel>ViewBinder.g.cs`。禁止手改生成物。验收同时覆盖 Presenter 行为、生成一致性和实际场景绑定。

## 场景和资产

- [场景构建器](../unity/Assets/AIFrameworkDemo/Editor/Gameplay/) 控制演示场景的可再生结构。修改生成场景须同步修改构建器、重新生成并核对差异。`BootScene` 仅负责启动，禁止静态挂载热更组件。
- 允许直接编辑 `.prefab` YAML。修改前保护未提交内容，保留已有 `.meta` 和 GUID，核对 `fileID`、脚本引用和序列化字段。移动资产连同 `.meta` 一起移动，新增资产提交对应 `.meta`。
- [场景生成脚本](../unity/tools/generate-scenes.ps1) 在副本运行并将结果**回写来源工程**。执行前保护未保存场景和本地改动；生成后检查丢脚本、字段丢失、构建顺序和目标场景行为。
- 编辑器直接打开业务场景仅用于预览。非编辑器资源路径、YooAsset 寻址和母包边界见 [资源与热更新规范](05_资源与热更新规范.md)。
