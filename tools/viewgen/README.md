# UI 绑定生成器

[Unity 工程规范](../../Doc/04_Unity工程规范.md) 规定 Presenter、接口与 Binder 的边界。正式输入位于切片目录，见 [签到描述](../../src/AIFramework.Features/Feature.DailySignIn/SignIn.bindings.json)。根字段 `panel` 和 `viewNamespace` 决定接口名与命名空间，`bindings` 中的 `name` 必须唯一。

## 从 Unity 导出

在面板根设置 `UIViewDescriptor.viewNamespace`。`panelName` 留空时使用根对象名去掉末尾的 `Panel`。子节点的 `UIBindNode` 指定 `semanticName`、`kind` 和 `target`。

菜单 `AIFramework/导出 UI 绑定描述` 使用选中的面板，未选中时扫描当前场景。导出器收集未激活节点并按语义名排序。重名、面板名无效或控件类型错误时先修复标注。暂存目录为 `unity/Assets/AIFrameworkDemo/Bindings/`。

| `kind` | 控件目标 | 接口语义 |
| --- | --- | --- |
| `Event` | `Button` | 无参事件 |
| `EventWithInt` | `Button` | 整数事件，`parameter` 默认 `dayIndex` |
| `Text` | `Text` | 显示字符串 |
| `Number` | `Text` | 显示整数 |
| `List` | `Transform` 或 `RectTransform` | 显示只读列表，`itemType` 必填 |
| `Visible` | 目标节点 | 控制可见性 |

导出器先查切片内的同名描述，再查暂存目录，按语义名继承 `itemType`、`parameter` 和说明。首次加入列表时先提供元素类型。核对暂存结果后更新正式描述。

## 生成和校验

从仓库根目录运行。第一条重建 [接口](../../src/AIFramework.Features/Feature.DailySignIn/ISignInView.g.cs) 和 [Binder](../../src/Adapters/AIFramework.Adapters.Unity/Runtime/Views/SignInViewBinder.g.cs)，后两条只检查。

```powershell
dotnet run --project tools/viewgen -- src/AIFramework.Features/Feature.DailySignIn/SignIn.bindings.json
dotnet run --project tools/viewgen -- src/AIFramework.Features/Feature.DailySignIn/SignIn.bindings.json --check
dotnet run --project tools/viewgen -- --all
```

按钮通过 `Raise<Name>` 转发，列表项通过 `OnBind<Name>Item` 等分部方法绑定。自定义表现写在手写分部文件。生成一致性通过后仍需检查真实控件引用、事件转发和列表复用。
