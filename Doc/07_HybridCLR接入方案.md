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
   - 否则从 YooAsset `RawFile` 管线（`HotUpdate/hotupdate-manifest.json`，未打进 YooAsset 时自动回退 `StreamingAssets/HotUpdate` + Android/WebGL `UnityWebRequest`）读取热更清单。
   - 先注入裁剪后 AOT 补充元数据（`HotUpdate/AOT/*.dll.bytes` → `RuntimeApi.LoadMetadataForAOTAssembly(..., HomologousImageMode.SuperSet)`），再按拓扑序校验 SHA-256 与长度并执行 `Assembly.Load`。
3. **反射移交控制权（`HotUpdateEntry.StartAsync`）**：
   - 由 `AIFramework.Adapters.Unity.HotUpdateEntry.StartAsync(packageName, nextScene, useYooAsset, ct)` 完成 `Contracts` + `Core` 自检、激活 `UnityAssetRuntime`（使 `AIFrameworkUnityHost`、`YooAssetProvider`、`YooAssetRawFileLoader` 与 `UnitySceneDirector` 自动优先使用 YooAsset）、挂载 `QualityTierAutoAdapter` 并加载首个热更场景 `LobbyScene`。

---

## 三、离线与真机验证项

### 已落地并可脱离 Unity 秒级验收的部分
- `unity/tools/check-adapter-compile.ps1`：按四工程 DAG（`UnityShims` → `Boot.AOT` 与 `Adapters.Unity` 平行隔离 → `Demo.Editor`）执行真编译器检查（0 警告 0 错误）。
- `AIFramework.ArchTests.TopologyTests`：编译期/文件级检查 `AIFramework.Boot.AOT.asmdef`、`AIFrameworkDemo.asmdef`、`AIFramework.Adapters.Unity.asmdef` 与 `HybridCLRSettings.asset` 的 6 程序集顺序。
- `AIFramework.Adapters.Tests.HotUpdatePackageTests`：验证 `hotupdate-manifest.json` 序列化/解析、6 DLL 完整校验、字节篡改与拓扑顺序拦截。

### 需在已装 Unity + IL2CPP 模块环境下完成的收尾动作
1. 在 Unity Package Manager 拉取 `com.tuyoogame.yooasset` (`v2.3.19`)，使用 YooAsset AssetBundle Collector 配置至少一个 `DefaultPackage`（纳入热更场景、预制体、配置表 `.bin` 以及菜单 `AIFramework/HybridCLR/同步热更 DLL 到 YooAsset 目录` 生成的 `Assets/HotUpdateBytes/` 原生文件）。
2. 执行 `AIFramework/HybridCLR/安装并自检` 与 `AIFramework/HybridCLR/配置热更程序集`。
3. 安装对应 Unity 版本的 **Windows IL2CPP Support**（或目标平台 IL2CPP 模块）后执行：
   ```powershell
   # 仅含 BootScene.unity 的纯母包（业务场景全部走 YooAsset 热更下载）
   $env:AIFW_HOTUPDATE_MOTHER = '1'
   pwsh unity/tools/build-player.ps1 -Il2Cpp

   # 单独导出全部 6 个热更 DLL + 清单补丁
   pwsh unity/tools/build-player.ps1 -PatchOnly
   ```
4. 真机验证：检查 AOT 泛型（`ICqeBus.Query<TQuery, TResult>`、`Span<T>`、`async Task`）桥接是否无 `ExecutionEngineException`、替换补丁版本后 `HotUpdateEntry.Version` 生效，以及热更场景/UI 预制体资源热替换闭环。
