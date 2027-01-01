# Unity 宿主工程

从 Unity Hub 打开本目录。安装 [工程指定的编辑器版本](ProjectSettings/ProjectVersion.txt)，保留 [manifest.json](Packages/manifest.json) 指向的仓库内本地包。不要单独复制 `unity/` 作为完整项目。

## 工程定位

本工程仅作为 **AIFramework 底座的 Unity 编译、EditMode/PlayMode 测试与极简热更探针**（零业务、零 Demo 场景）：

- 极简热更探针：[ProbeHotUpdateEntry.cs](Assets/Probe/ProbeHotUpdateEntry.cs)（`AIFramework.Probe`，零引用 `Boot.AOT`），用于验证热更入口自检、场景加载、`commitHealthy` 与主包健康后清缓存。
- EditMode / PlayMode 测试：[Tests](Assets/Tests/)，覆盖 `UnityAssetRuntimeContext`、`AssetScope`/`AssetLease`、`YooAssetSubpackageLoader`、`BootStatusOverlay`、`BootController` 遥测、`MobileLifecycleMonitor`、`UIManager`、`SafeAreaFitter`、`GameObjectPool` 与 `Kernel.Realtime` 零分配。
- 真实双玩法（麻将 + 扫雷）+ Android ARM64 IL2CPP 母包、按需分包与远端增量热更验证统一由独立产品仓 `GameHub` 承担，详见 [外部产品接入指南](../Doc/10_外部产品接入指南.md)。

`HybridCLRSettings.asset` 中 `enable` 默认关闭（`0`），仅在 IL2CPP 母包构建时由 `HotUpdateBuildEngine` 临时开启。

## 工程维护

从仓库根目录运行 `pwsh tools/verify-all.ps1 -Unity`。脚本会在临时副本中执行 Unity EditMode 与 PlayMode 测试，不污染源工程。

.NET 离线构建已默认接入 `AIFramework.Analyzer`（权威编译门禁）。外部产品可通过 `slicetool sync-analyzer` 将分析器 DLL 同步至 `Assets/Plugins/Analyzers/`，由 `com.aiframework.boot.editor` 自动打上 `RoslynAnalyzer` 标签。
