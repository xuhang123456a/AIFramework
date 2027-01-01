# AIFramework

面向 AI 协作的 Unity 商业游戏研发底座。玩法规则用纯 C# 编写，脱离引擎即可秒级验证；Unity 负责装配、表现与资源生命周期，HybridCLR 承载代码热更，YooAsset 负责主包与按需分包分发。

**底座已彻底去示例化并完成冻结（原 18 个演示切片、Demo 6 场景与 7 个演示表工具已归档至本地 Git Tag `archive/pre-demo-purge`，外部真实双玩法与 Android ARM64 IL2CPP 真机热更验证统一由独立验证仓 `GameHub` 承担）。**

仓库当前仅包含三类正式资产：
- **五大必选底座 UPM 包**：`AIFramework.Contracts`、`AIFramework.Core`、`AIFramework.Adapters.Unity.Core`、`AIFramework.Boot.AOT`、`AIFramework.Boot.Editor`。
- **独立可选战斗包**：`AIFramework.Kernel.Realtime`（零分配六阶段实时仲裁，不污染默认 `Contracts`）。
- **编译期守卫与外部产品工具链**：`AIFramework.Analyzer`（`AIF001~AIF004`）、`tools/slicetool`（`product-init` / `product-doctor` / `product-check` / `product-generate` / `sync-analyzer` / `check-links`）与 `tools/tablegen`。

## 快速开始

在仓库根目录使用 PowerShell 7 和 .NET 10 SDK：

```powershell
# 全仓离线验收（编译 + 文档断链 + 纯逻辑/架构守卫测试 + 适配层形状编译）
pwsh tools/verify-all.ps1

# 追加真 Unity EditMode / PlayMode 验收
pwsh tools/verify-all.ps1 -Unity

# 初始化/体检新商业产品仓库
dotnet run --project tools/slicetool -- product-init --dir ../MyGame --name MyGame --framework .
dotnet run --project tools/slicetool -- sync-analyzer --config ../MyGame/aiframework.slices.json
dotnet run --project tools/slicetool -- product-doctor --config ../MyGame/aiframework.slices.json
```

Unity 宿主说明见 [unity/README.md](unity/README.md)，外部商业项目接入见 [外部产品接入指南](Doc/10_外部产品接入指南.md)。

## 定位代码和规范

修改前先读 [AGENTS.md](AGENTS.md)。演进路线见 [路线图](Doc/ROADMAP.md)。

| 要解决的问题 | 规范 | 代码入口 |
| --- | --- | --- |
| 底座边界与演进路线 | [路线图](Doc/ROADMAP.md) | 五大必选底座包 · 产品触发轨 `P1`～`P5` |
| 哪一层拥有规则和状态 | [总体架构](Doc/01_总体架构设计.md) | [契约](src/AIFramework.Contracts/) · [核心](src/AIFramework.Core/) |
| 确定性与实时内核约束 | [C# 编码](Doc/02_CSharp编码规范.md) | [实时内核](src/AIFramework.Kernel.Realtime/) · [分析器](src/AIFramework.Analyzer/) |
| 切片隔离与外部产品脚手架 | [AI 友好工程](Doc/03_AI友好工程规范.md) | [slicetool](tools/slicetool/) · [接入指南](Doc/10_外部产品接入指南.md) |
| 资源上下文、生命周期与 UI | [Unity 工程](Doc/04_Unity工程规范.md) | [Unity 通用底座](src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/) |
| 母包隔离、热更与按需分包 | [资源与热更新](Doc/05_资源与热更新规范.md) | [启动壳](src/Adapters/AIFramework.Boot.AOT/Runtime/) · [构建引擎](src/Adapters/AIFramework.Boot.Editor/Editor/) |
| 验证范围、闸门与交付证据 | [测试与验收](Doc/06_测试与验收规范.md) | [测试](tests/) · [验收脚本](tools/verify-all.ps1) |
