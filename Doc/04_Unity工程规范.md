# Unity 工程规范

`unity/` 是框架底座的宿主与测试工程。共享源码以 [UPM 本地包](../unity/Packages/manifest.json) 引入，修改包源码时编辑 `src/` 下的原件。编辑器工具放 `Editor/` 或通过 `#if UNITY_EDITOR` 隔离，禁止将逻辑库复制到 `Assets/` 下维护第二份。

## 对象、资源与生命周期所有权矩阵

| 所有者 | 创建 / 借用来源 | 持有的资源与句柄 | 退出时的责任 |
| --- | --- | --- | --- |
| 产品组合根 / 壳 | 产品在热更入口或常驻对象中显式装配 | `GameplaySessionHost`、`UnityAssetRuntimeContext`、`YooAssetSubpackageLoader`、`MobileLifecycleMonitor` | 由产品外壳在 `OnDestroy` / 退场时统一 `Dispose()` |
| 会话 `Lease` | 由 `GameplaySessionHost.BeginOwned(...)` 签发 | 本次开局的纯逻辑会话 | 结算用 `Lease.EndAndCollect()`（失败仍有效）；放弃或销毁调用 `Lease.Dispose()`（幂等） |
| UI 窗口或池化对象 | `UIManager` / `GameObjectPool` | 本次展示的数据绑定、回调与控件状态 | `UIManager` 默认单实例防连点保护并在关闭时紧缩 `sortingOrder`；退场解绑事件并释放句柄 |
| 资源使用方 | 经注入的 `IUnityAssetProvider` / `IAsyncAssetLoader` 获取 | 对应的资产对象、YooAsset 句柄与释放责任 | 无论成功、失败、取消或切场景都须成对 `Release`；[ScopedUnityAssetProvider](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/ScopedUnityAssetProvider.cs) 将每次加载/实例化登记到 `AssetScope` 的 `AssetLease`，用于泄漏审计与逆序兜底归还 |

- 跨帧、异步加载、插件回调与场景切换时，必须检查取消令牌、对象存活和 `Lease.IsCurrent`。
- **资源运行时上下文：** YooAsset 正式包与编辑器预览差异统一由入口创建不可变 [UnityAssetRuntimeContext](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/UnityAssetRuntimeContext.cs) 注入，业务代码不得引入静态全局包切换开关。
- **移动生命周期监听：** 业务层可订阅 [MobileLifecycleMonitor](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/MobileLifecycleMonitor.cs) 的 `ApplicationPaused`、`ApplicationFocused` 与 `LowMemoryWarning` 事件（单订阅者异常隔离），低内存默认触发 `Resources.UnloadUnusedAssets()`。

## 规则与表现隔离

- `MonoBehaviour` 生命周期与协程仅用于输入采集、拖拽、动画、镜头和特效。禁止在视图脚本或通用适配层写入胜负、伤害、扣款或发奖规则。
- 有倒计时的离散玩法实现 `ITimedGameplaySession`，由 `Step(dt)` 推进；单向表现演出通过 `IPresentationFeedbackSource<T>` 与 `PresentationFeedbackBuffer<T>` 消费。
- 实时场景（选用可选包 `Kernel.Realtime` 时）将逻辑 `Vec2(X, Y)` 映射到 Unity XZ 平面；高频表现可复用 `GameObjectPool`。

## UI 绑定

Presenter、纯逻辑会话与值类型反馈队列属于纯逻辑层，业务条件在无头测试中验证。Unity 视图组件只负责序列化引用 Prefab 控件、展示状态与转发交互，并通过 Unity EditMode 守卫校验 Prefab 必填字段与零 `Missing Script`。

## 场景与资产

- `BootScene` 仅挂载纯 AOT `BootController`，禁止静态挂载任何热更程序集组件。
- 修改或移动资产时保留已有 `.meta` 和 GUID；新增资产须同步提交 `.meta`。
- 编辑器直接打开业务场景仅用于本地预览；发布包资源寻址、按需分包与母包边界见 [资源与热更新规范](05_资源与热更新规范.md)。
