# Unity 工程规范

`unity/` 是宿主工程。共享源码以 [UPM 本地包](../unity/Packages/manifest.json) 引入，修改包源码时编辑 `src/` 下的原件。编辑器工具放 `Editor/` 或通过 `#if UNITY_EDITOR` 隔离。禁止将逻辑库复制到 `Assets/` 下维护第二份。

## 对象归属与生命周期

| 所有者 | 创建或借用 | 退出时的责任 |
| --- | --- | --- |
| [AIFrameworkApp](../src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkApp.cs) | 通过 `DontDestroyOnLoad` 持有唯一 `AIFrameworkUnityHost` | 负责宿主生命周期，常驻根传入全局音频、特效服务 |
| 场景控制器 | 通过 `AIFrameworkApp.EnsureHost()` 借用宿主 | 释放本场景的会话、UI 绑定、订阅、任务和资源，禁止调用 `host.Dispose()` |
| UI 或池化对象 | 取得本次展示所需的引用 | 归还前取消旧回调，复位可见性、数据和交互状态，解绑本次注册的事件 |
| 资源使用方 | 通过资源端口获取对象或句柄 | 明确借用与持有，确保失败、取消、场景退出都能匹配释放 |

跨帧、异步加载和场景切换时，检查取消令牌、对象是否存活和结果归属。短生命周期订阅方只移除自己注册的委托。不得在输入派发中销毁仍参与派发的容器。

场景用 `Sessions.BeginOwned` 开局。异步回调捕获开局时的 `Lease`，返回主线程后先检查它的 `IsCurrent`，不能重新读取可能已指向新局的字段。过期结果只清理本次取得的资源。结算使用 `Lease.EndAndCollect()`，失败时凭据仍有效。放弃、切换或销毁时调用 `Lease.Dispose()`，重复释放无副作用。禁止场景释放共享的 `Sessions` 宿主。见 [04B](ROADMAP.md#04b-会话和资源归属)。

## 规则与表现

- `MonoBehaviour` 生命周期与协程可用于输入采集、拖拽、动画、镜头和特效。将输入转换为明确意图，读取规则结果再播放表现。禁止在场景脚本中新增伤害、胜负、扣款或发奖规则。
- 有倒计时的离散玩法实现 `ITimedGameplaySession`，由 `Step(dt)` 推进。暂停规则、超时判定和回放一致性在纯逻辑中验证。演出可用 `IPresentationFeedbackSource<T>`、`PresentationFeedbackBuffer<T>` 与 `PresentationRunner`。
- 实时场景将逻辑 `Vec2(X, Y)` 映射到 Unity 的 XZ 平面。先建立战局再绑定碰撞体与句柄，销毁或入池前注销映射。物理查询提供候选，仲裁规则留在内核。高频表现可复用 `ComponentPool<T>` 或 `GameObjectPool`。
- 必需组件缺失应指出场景、对象或字段。明确多场景并存时的输入和音频归属。当前独立业务场景应有一个有效 `AudioListener`，叠加测试不能留有上一场景的 `EventSystem`。

背包账本只由 `InventoryHandler` 写入，存档检查点由宿主在装配时恢复并注入。场景不得在进入或离开时把旧快照重新灌回账本，也不得直接写存档文件。抽卡、结算发奖等跨多条背包指令的业务必须经 `ExecuteBatch` 提交，并带稳定的交易编号用于幂等；写盘失败时不得广播成功事件或提交业务切片状态。

## UI 绑定

Presenter 和 View 接口属于 Features 切片，业务条件在无头测试中验证。Unity 的 ViewBinder 只负责显示和转发事件，禁止写业务分支。调度层通过视图接口刷新，避免直接操作子节点。

1. 面板根使用 `UIViewDescriptor`，控件以 `UIBindNode` 标记，`semanticName` 在面板内唯一。选择 `AIFramework/导出 UI 绑定描述` 后核对暂存文件。未激活节点也参与导出。
2. [UIBindExporter](../unity/Assets/AIFrameworkDemo/Editor/Tools/UIBindExporter.cs) 写入 `Assets/AIFrameworkDemo/Bindings/`。检查语义和参数后，将正式描述保存在切片的 `<Panel>.bindings.json`。列表元素类型等无法从控件推断的字段要明确提供。
3. 用 [viewgen](../tools/viewgen/README.md) 同步生成切片的 `I<Panel>View.g.cs` 和 Unity 的 `<Panel>ViewBinder.g.cs`。不要手改生成物。验收同时覆盖 Presenter 行为、生成一致性和实际场景绑定。

## 场景和资产

- [场景构建器](../unity/Assets/AIFrameworkDemo/Editor/Gameplay/) 控制演示场景的可再生结构。修改生成场景要同步修改构建器，重新生成并检查差异。`BootScene` 仅负责启动，不能静态挂载热更组件。
- 允许直接编辑 `.prefab` YAML。修改前保护未提交内容，保留已有 `.meta` 和 GUID，核对 `fileID`、脚本引用和序列化字段。移动资产时连同元数据一起移动。新增资产提交对应元数据。
- [场景生成脚本](../unity/tools/generate-scenes.ps1) 在副本中运行并将结果写回来源工程。开始前核对未保存场景和本地改动，必要时对隔离副本执行全量验证。生成后检查丢脚本、字段丢失、构建顺序和目标场景行为。
- 编辑器直接打开业务场景允许使用预览资源。非编辑器资源路径、YooAsset 寻址和母包边界见 [资源与热更新规范](05_资源与热更新规范.md)。
