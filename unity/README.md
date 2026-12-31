# Unity 宿主工程

从 Unity Hub 打开本目录。安装 [工程指定的编辑器版本](ProjectSettings/ProjectVersion.txt)，保留 [manifest.json](Packages/manifest.json) 指向的仓库内本地包。不要单独复制 `unity/` 作为完整项目。

## 场景入口（预览 vs 正式 Player）

| 入口场景 | 用途 | 编辑器预览 | 正式 Player |
| --- | --- | --- | --- |
| [BootScene](Assets/AIFrameworkDemo/Scenes/BootScene.unity) | 启动、更新检查并进入 `LobbyScene` | 可直接运行 | 唯一内置场景，经 YooAsset 加载业务场景 |
| [LobbyScene](Assets/AIFrameworkDemo/Scenes/LobbyScene.unity) | 签到、商店、任务、邮件和引导样例 | 走本地预览资源 | 仅由 `BootScene` 加载，不打进 Build Settings |
| [ArenaScene](Assets/AIFrameworkDemo/Scenes/ArenaScene.unity) | 波次、碰撞、反射和回放样例 | 走本地预览资源 | 仅由 `BootScene` 加载 |
| [MineSweeperScene](Assets/AIFrameworkDemo/Scenes/MineSweeperScene.unity) | 离散规则与倒计时样例 | 走本地预览资源 | 仅由 `BootScene` 加载 |
| [GachaScene](Assets/AIFrameworkDemo/Scenes/GachaScene.unity) | 抽卡、消耗与保底样例 | 走本地预览资源 | 仅由 `BootScene` 加载 |
| [DemoScene](Assets/AIFrameworkDemo/Scenes/DemoScene.unity) | 最小实时演示（见 [绑定说明](../src/Adapters/AIFramework.Adapters.Unity/Runtime/UnityBootstrapper.md)） | 走本地预览资源 | 仅由 `BootScene` 加载 |

编辑器直接进入业务场景会跳过 `BootScene` 启动流程并使用预览路径。`HybridCLRSettings.asset` 中 `enable` 默认关闭（`0`），仅在 IL2CPP 母包构建时由构建脚本临时开启。验证 HybridCLR 加载、差异下载或整包恢复需要真实 IL2CPP Player；首个目标真机平台为 Android，Windows 验证不能替代 Android 真机证据。范围与命令见 [资源与热更新规范](../Doc/05_资源与热更新规范.md)。

## 工程维护

从仓库根目录运行 `pwsh tools/verify-all.ps1 -Unity`。脚本会在临时副本执行场景生成与测试，但**场景生成结果会回写来源工程**，运行前请先保护未保存场景和未提交修改。规则见 [Unity 工程规范](../Doc/04_Unity工程规范.md)，测试证据见 [测试与验收规范](../Doc/06_测试与验收规范.md)。

.NET 离线构建已默认接入架构分析器（权威编译门禁）。Unity 编辑器内默认不安装该分析器，如需实时提示可使用 [setup-analyzer.ps1](tools/setup-analyzer.ps1) 配置 `RoslynAnalyzer` 标签，传 `-Remove` 移除。不要把分析器当作普通运行时插件。
