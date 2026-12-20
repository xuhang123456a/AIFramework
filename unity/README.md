# Unity 宿主工程

从 Unity Hub 打开本目录。安装 [工程指定的编辑器版本](ProjectSettings/ProjectVersion.txt)，保留 [manifest.json](Packages/manifest.json) 指向的仓库内本地包。不要单独复制 `unity/` 作为完整项目。

## 选择入口

| 要验证的行为 | 入口 |
| --- | --- |
| 启动和业务场景加载 | [BootScene](Assets/AIFrameworkDemo/Scenes/BootScene.unity) 进入大厅 |
| 签到、商店、任务、邮件和引导 | [LobbyScene](Assets/AIFrameworkDemo/Scenes/LobbyScene.unity) |
| 波次、碰撞、反射和回放 | [ArenaScene](Assets/AIFrameworkDemo/Scenes/ArenaScene.unity) |
| 离散规则与倒计时 | [MineSweeperScene](Assets/AIFrameworkDemo/Scenes/MineSweeperScene.unity) |
| 抽卡、消耗与保底 | [GachaScene](Assets/AIFrameworkDemo/Scenes/GachaScene.unity) |
| 最小实时演示 | [DemoScene](Assets/AIFrameworkDemo/Scenes/DemoScene.unity) 和 [绑定说明](../src/Adapters/AIFramework.Adapters.Unity/Runtime/UnityBootstrapper.md) |

编辑器直接进入业务场景会使用预览路径。验证 HybridCLR 加载、差异下载或整包恢复，需要真实的 IL2CPP Player。范围与命令见 [资源与热更新规范](../Doc/05_资源与热更新规范.md)。

## 工程维护

从仓库根目录运行 `pwsh tools/verify-all.ps1 -Unity`。脚本在副本执行，生成结果会写回来源工程。先保护未保存的场景和本地改动。规则见 [Unity 工程规范](../Doc/04_Unity工程规范.md)，测试证据见 [测试与验收规范](../Doc/06_测试与验收规范.md)。

.NET 构建已接入架构分析器。若还需要 Unity 编辑器内诊断，使用 [setup-analyzer.ps1](tools/setup-analyzer.ps1) 配置 `RoslynAnalyzer` 标签，传 `-Remove` 可移除该可选接入。不要把分析器当作普通运行时插件。
