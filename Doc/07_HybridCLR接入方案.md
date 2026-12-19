# HybridCLR + YooAsset 热更与资源架构方案

## 一、程序集切分与依赖边界（AOT vs HotUpdate）

为了使**全部框架核心、玩法卡带、业务切片、UI ViewBinder、场景控制器与异步适配端口均可热更**，工程在 Unity 侧强制划分极薄 AOT 启动壳与 6 个拓扑有序的热更程序集：

| 层级 | 程序集 | 热更？ | `noEngineReferences` | 职责 |
|---|---|---|---|---|
| **AOT 启动壳** | `AIFramework.Boot.AOT` | ❌ 主包 | `false` | `BootScene`、`BootController`、YooAsset 初始化更新、HybridCLR 加载与反射启动 `HotUpdateEntry`；**零引用任何 `AIFramework.*` 程序集** |
| **AOT 第三方** | `HybridCLR.Runtime` / `YooAsset` | ❌ 主包 | `false` | 热更运行库、资源包下载与加载运行时 |
| **热更·纯逻辑 1** | `AIFramework.Contracts` | ✅ 热更 | `true` | CQE 契约、Tag、数学值类型、`ISpatialQuery`、玩法与服务端口接口 |
| **热更·纯逻辑 2** | `AIFramework.Core` | ✅ 热更 | `true` | `CqeBus`、`GameplayCartridgeRegistry`、`FrameworkModuleHost`、因果日志、存档、回放 |
| **热更·纯逻辑 3** | `AIFramework.Kernel.Turn` | ✅ 热更 | `true` | 回合与状态流玩法卡带（卡牌/三消/推箱子/战棋/肉鸽等） |
| **热更·纯逻辑 4** | `AIFramework.Kernel.Realtime` | ✅ 热更 | `true` | 强实时 6 阶段固定帧战斗管线（零 GC） |
| **热更·纯逻辑 5** | `AIFramework.Features` | ✅ 热更 | `true` | 全部业务切片、`Presenter` 与 `Tb*Reader.g.cs` |
| **热更·表现层 6** | `AIFramework.Adapters.Unity` | ✅ 热更 | `false` | `HotUpdateEntry`、`AIFrameworkUnityHost`、`YooAssetProvider`、`YooAssetRawFileLoader`、全部 `ViewBinder.g.cs` 与玩法/UI `Controller` |
| **演示工程壳** | `AIFramework.Demo` | ❌ 主包 | `false` | 占位/工程目录宿主，不保留任何对热更程序集的静态引用 |

### 强制防线（已由 `check-adapter-compile.ps1` 与 `AIFramework.ArchTests` 自动拦截）
1. **AOT 零反向静态引用**：`AIFramework.Boot.AOT.asmdef` 与 `AIFrameworkDemo.asmdef` 绝对禁止引用任何 `AIFramework.*` 热更程序集；违者立即被 `TopologyTests` 与四工程隔离编不过当场拦截。
2. **严格拓扑加载序**：`HotUpdatePackage.HotUpdateAssemblies` 固定按以下顺序加载，无任何循环依赖：
   1. `AIFramework.Contracts`
   2. `AIFramework.Core`
   3. `AIFramework.Kernel.Turn`
   4. `AIFramework.Kernel.Realtime`
   5. `AIFramework.Features`
   6. `AIFramework.Adapters.Unity`
3. **`BootScene.unity` 纯净守卫**：`BootScene` 只挂载 `AIFramework.Boot.AOT.BootController`；`QualityTierAutoAdapter` 与全部业务/表现组件均由 `HotUpdateEntry.StartAsync` 动态挂载或随 YooAsset 热更场景加载。

---

## 二、启动与热更执行链路

1. **资源更新（`YooAssetPatchPipeline`）**：
   - `YooAssets.Initialize()` → `CreatePackage("DefaultPackage")` → `InitializeAsync(...)`（`Auto` 在编辑器走 `EditorSimulateMode`，配置 `HostServerUrl` 走 `HostPlayMode`，否则走 `OfflinePlayMode` / `WebPlayMode`）。
   - 依次执行 `RequestPackageVersionAsync()` → `UpdatePackageManifestAsync(version)` → `CreateResourceDownloader()` 下载差异资源包。
2. **代码热更（`HybridClrAssemblyLoader`）**：
   - 支持命令行覆盖：`-aifw-no-hot-update` 跳过外部补丁加载；`-aifw-hot-update-dir <dir>` 优先读取本地 QA 调试补丁目录。
   - 否则从 YooAsset TextAsset 管线（`HotUpdate/hotupdate-manifest.json`，未打进 YooAsset 时自动回退 `StreamingAssets/HotUpdate` + Android/WebGL `UnityWebRequest`）读取热更清单。
   - 先注入裁剪后 AOT 补充元数据（`HotUpdate/AOT/*.dll.bytes` → `RuntimeApi.LoadMetadataForAOTAssembly(..., HomologousImageMode.SuperSet)`），再按拓扑序校验 SHA-256 与长度并执行 `Assembly.Load`。
3. **反射移交控制权（`HotUpdateEntry.StartAsync`）**：
   - 由 `AIFramework.Adapters.Unity.HotUpdateEntry.StartAsync(packageName, nextScene, useYooAsset, ct)` 完成 `Contracts` + `Core` 自检、激活 `UnityAssetRuntime`（使 `AIFrameworkUnityHost`、`YooAssetProvider`、`YooAssetRawFileLoader` 与 `UnitySceneDirector` 只使用当前 YooAsset 包）、挂载 `QualityTierAutoAdapter` 并加载首个热更场景 `LobbyScene`。

---

## 三、离线与真机验证项

### 已落地并可脱离 Unity 秒级验收的部分
- `unity/tools/check-adapter-compile.ps1`：按四工程 DAG（`UnityShims` → `Boot.AOT` 与 `Adapters.Unity` 平行隔离 → `Demo.Editor`）执行真编译器检查（0 警告 0 错误）。
- `AIFramework.ArchTests.TopologyTests`：编译期/文件级检查 `AIFramework.Boot.AOT.asmdef`、`AIFrameworkDemo.asmdef`、`AIFramework.Adapters.Unity.asmdef` 与 `HybridCLRSettings.asset` 的 6 程序集顺序。
- `AIFramework.Adapters.Tests.HotUpdatePackageTests`：验证 `hotupdate-manifest.json` 序列化/解析、6 DLL 完整校验、字节篡改与拓扑顺序拦截。

### 业务资源发布约定

Windows 母包只在场景列表中保留 `BootScene`。为了支持首次离线启动，母包自带一份可替换的 `StreamingAssets/yoo/DefaultPackage`。远端更新失败时启动壳重新挂载整个内置包。运行中的业务资源缺失时不会逐个混用旧包、Resources 或散装表。编辑器直接打开业务场景时可用 AssetDatabase 和导表源调试，经过 BootScene 时使用 YooAsset。

| 资源 | 源文件示例 | 运行时地址 |
| --- | --- | --- |
| 业务场景 | `Assets/AIFrameworkDemo/Scenes/ArenaScene.unity` | `ArenaScene` |
| 配置表 | `Assets/StreamingAssets/AIFrameworkDemo/TbArenaWave.bin` | `AIFrameworkDemo/TbArenaWave.bin`，表加载器传 `TbArenaWave` |
| 音频 | `Assets/Business/Audio/1001.wav` | `Audio/1001` |
| UI | `Assets/Business/UI/Shop.prefab` 或 `Assets/AIFrameworkDemo/Prefabs/Shop.prefab` | `UI/Shop`，同一地址只保留一个文件 |
| 特效 | `Assets/Business/Vfx/999.prefab` | `Vfx/999` |
| 其它业务文件 | `Assets/Business/Puzzle/puzzle-demo.json` | `Puzzle/puzzle-demo` |
| 扫雷 | `Assets/AIFrameworkDemo/MineSweeper/anm/GoodEffect.anim` | `MineSweeper/anm/GoodEffect.anim`，保留扩展名以区分同名资源 |

导表工具和 Console 共用原有的二进制表。构建时自动把表同步为 `Assets/BusinessTables/*.bin.bytes`，按表分包，并从 Windows 成品移除散装副本。无需手改生成目录。资源构建会核对清单中的物理路径和逻辑地址，发现漏收资源即失败。Unity 内置组件和 TMP 默认设置等引擎依赖仍由母包提供，业务字体与材质放入业务目录或作为场景、预制体依赖发布。

### Windows IL2CPP 母包与远端更新

使用同一个构建副本保留母包裁剪后的 AOT 元数据。以下版本号仅作示例，每次发布使用新版本号。

```powershell
pwsh tools/export-tables.ps1
pwsh unity/tools/build-player.ps1 -WorkDir D:/aifw-build -Il2Cpp

# 修改业务资源或代码后，配置表有变化时先重新导表
pwsh unity/tools/build-player.ps1 -WorkDir D:/aifw-build -YooPatch -PackageVersion 0.2.1
```

将 `unity/Build/YooPatch/DefaultPackage` 中的文件放入版本服务目录，先发布 bundle 和清单，最后更新 `DefaultPackage.version`。用 `AIFramework.exe -aifw-host-url <目录URL>` 冷启动验证。仅本地验证 DLL 时使用 `-PatchOnly`。加 `-aifw-no-hot-update` 可验证母包自带版本。资源包版本与代码中的 `HotUpdateEntry.Version` 独立，验收时同时核对清单、业务数据和场景。
