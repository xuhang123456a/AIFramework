# AIFramework

面向 AI 协作的 Unity 游戏开发框架。玩法规则用纯 C# 编写，可在命令行验证。Unity 负责装配、输入和表现，HybridCLR 加载热更代码，YooAsset 分发业务资源。

**当前处于框架研发期。** 竞技场、扫雷和抽卡分别用于检验实时战斗、离散规则和业务协作。不同玩法按需选择会话、存档和结算。背包存档只在交易提交时写入，抽卡与奖励通过背包事务原子提交；竞技场可保留实战并独立重推回放。通用多世界调度和生产网络模块尚未实现。

| 引用 | 用途 |
| --- | --- |
| `main` | 保留多引擎、多玩法兼容的引擎无关基线 |
| `unity-only` | 仅面向 Unity 引擎的多品类研发主线，规范和计划以此分支为准 |
| `unity-stable-baseline`（Tag） | 冻结全业务热更新基线 `3fc6c8d`，供回归对照 |

## 开始验证

在仓库根目录使用 PowerShell 7 和 .NET 10 SDK。离线验收不启动 Unity，首次运行仍可能下载 NuGet 包和 Luban。

```powershell
# 查看护盾切片的实现、依赖和验收入口
pwsh tools/slice-inspect.ps1 -Id HeroC_Shield

# 运行切片和相关测试
pwsh tools/verify-slice.ps1 -Id HeroC_Shield

# 运行全仓离线验收
pwsh tools/verify-all.ps1
```

Unity 工程位于 [unity/](unity/README.md)。编辑器版本见 [ProjectVersion.txt](unity/ProjectSettings/ProjectVersion.txt)，包版本见 [manifest.json](unity/Packages/manifest.json)。从 `BootScene` 进入验证启动流程。直接预览业务场景会跳过启动流程。

```powershell
# 追加场景生成、EditMode 和 PlayMode。场景生成会写回工程
pwsh tools/verify-all.ps1 -Unity
```

Windows IL2CPP 原母包已验证本地 HTTP 差异更新和服务不可用时回到内置包。补丁验收独立于上面的命令。移动端、正式 CDN 和人工视听体验仍需单独验证。

## 定位代码和规范

修改前先读 [AGENTS.md](AGENTS.md)。当前研发顺序和未解决问题见 [路线图](Doc/ROADMAP.md)。

| 要解决的问题 | 规范 | 代码入口 |
| --- | --- | --- |
| 哪一层拥有规则和状态 | [总体架构](Doc/01_总体架构设计.md) | [契约](src/AIFramework.Contracts/) · [核心](src/AIFramework.Core/) |
| 固定帧如何保持确定性 | [C# 编码](Doc/02_CSharp编码规范.md) | [实时内核](src/AIFramework.Kernel.Realtime/) · [回合内核](src/AIFramework.Kernel.Turn/) |
| 如何控制单次修改范围 | [AI 友好工程](Doc/03_AI友好工程规范.md) | [切片](src/AIFramework.Features/) · [注册声明](src/Adapters/Registrations/) |
| 谁持有宿主、场景和 UI | [Unity 工程](Doc/04_Unity工程规范.md) | [Unity 适配层](src/Adapters/AIFramework.Adapters.Unity/Runtime/) |
| 哪些改动需要重打母包 | [资源与热更新](Doc/05_资源与热更新规范.md) | [启动壳](src/Adapters/AIFramework.Boot.AOT/Runtime/) · [配置源](tables/) |
| 如何判断验证是否充分 | [测试与验收](Doc/06_测试与验收规范.md) | [测试](tests/) · [验收脚本](tools/verify-all.ps1) |
