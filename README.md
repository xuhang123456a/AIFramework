# AIFramework

面向 AI 协作的 Unity 游戏开发框架。玩法规则用纯 C# 编写，可在命令行验证。Unity 负责装配、输入和表现，HybridCLR 加载热更代码，YooAsset 分发业务资源。

**当前处于框架底座研发期（研发期直接重构，不背历史兼容包袱；首个真机目标平台为 Android）。** 仓库目前同时包含三层内容：
- **框架核心原语**：`Contracts`、`Core`、`Kernel.*`、`Analyzer` 与切片/代码生成工具链。
- **Unity 适配与演示应用**：已在 `06A` 同程序集内拆清通用 `AIFrameworkUnityHost` 适配原语与 `AIFrameworkDemoCompositionRoot` 演示组合根；`AIFrameworkApp.EnsureMinimalHost` 支持零 Demo 依赖启动，竞技场奖励结算由 `ArenaDemoSettlement` 独立编排。
- **演示样例与离线桩**：全仓现有 18 个 `Feature.*` 切片（含竞技场、抽卡及 11 个 Unity 侧示例模块）以及位于 `Kernel.Turn` 的扫雷样例，均用于验证框架能力，不属于底座公共承诺；云存档已具备纯逻辑同步底座（`CloudSaveSyncClient`），但生产 HTTP 传输尚未实现，账号、云存档适配、IAP、社交、推送与排行榜当前均为本地离线模拟实现。

| 引用 | 用途 |
| --- | --- |
| `main` | 保留多引擎、多玩法兼容的引擎无关基线 |
| `unity-only` | 仅面向 Unity 引擎的框架底座研发主线，规范、CI 和计划以此分支为准 |
| `unity-stable-baseline`（Tag） | 冻结历史 Windows 全业务热更新基线 `3fc6c8d`，供回归对照 |

## 快速开始

在仓库根目录使用 PowerShell 7 和 .NET 10 SDK。离线验收不启动 Unity，首次运行可能下载 NuGet 包和 Luban。

```powershell
# 查看护盾切片的实现、依赖和验收入口
pwsh tools/slice-inspect.ps1 -Id HeroC_Shield
# 运行单切片验证 / 全仓离线验收 / 追加真 Unity 验证
pwsh tools/verify-slice.ps1 -Id HeroC_Shield
pwsh tools/verify-all.ps1
pwsh tools/verify-all.ps1 -Unity
```

Unity 工程说明见 [unity/README.md](unity/README.md)。早期 Windows 验证阶段曾用 IL2CPP 原母包验证过本地 HTTP 差异更新及回退内置包，**不代表当前 HEAD 或 Android 真机已完成发布验证**；详见 [资源与热更新规范](Doc/05_资源与热更新规范.md) 和 [测试与验收规范](Doc/06_测试与验收规范.md)。

## 定位代码和规范

修改前先读 [AGENTS.md](AGENTS.md)。当前两轨研发顺序（框架底座轨 vs 产品触发轨）见 [路线图](Doc/ROADMAP.md)。

| 要解决的问题 | 规范 | 代码入口 |
| --- | --- | --- |
| 当前底座必做项与延后项 | [路线图](Doc/ROADMAP.md) | 底座轨 `06A`～`07C` · 产品触发轨 `P1`～`P5` |
| 哪一层拥有规则和状态 | [总体架构](Doc/01_总体架构设计.md) | [契约](src/AIFramework.Contracts/) · [核心](src/AIFramework.Core/) |
| 确定性与实时内核约束 | [C# 编码](Doc/02_CSharp编码规范.md) | [实时内核](src/AIFramework.Kernel.Realtime/) · [回合内核](src/AIFramework.Kernel.Turn/) |
| 切片隔离、声明式装配与守卫 | [AI 友好工程](Doc/03_AI友好工程规范.md) | [切片](src/AIFramework.Features/) · [注册声明](src/Adapters/Registrations/) |
| 宿主、场景、生命周期和 UI | [Unity 工程](Doc/04_Unity工程规范.md) | [Unity 适配层](src/Adapters/AIFramework.Adapters.Unity/Runtime/) |
| 哪些改动需要重打母包 | [资源与热更新](Doc/05_资源与热更新规范.md) | [启动壳](src/Adapters/AIFramework.Boot.AOT/Runtime/) · [配置源](tables/) |
| 验证范围、闸门与交付证据 | [测试与验收](Doc/06_测试与验收规范.md) | [测试](tests/) · [验收脚本](tools/verify-all.ps1) |
