# 框架研发路线图

**轨 1（框架底座必做轨 `06A`～`07C`）已全部落地并达成底座冻结线；可据此接入首个 Android 商业项目，后续按产品需求进入轨 2（`P1`～`P5`）。** 路线分为**轨 1（框架底座必做轨）**和**轨 2（产品触发轨）**。底座冻结前不批量实现玩法或内容切片；研发期发现公共契约或宿主边界问题**直接重构，不做双轨兼容**。这里的候选方案不自动授予修改公共契约的权限，修改 `Contracts` 前仍须按 [AGENTS.md](../AGENTS.md) 评审确认。

## 已落地的基础（01～07C）

| 批次 | 当前结果 | 证据 |
| --- | --- | --- |
| 01 | 确立 Unity-only 多品类定位，建立护盾、竞技场、抽卡样例 | 提交 `31bc980` |
| 02 | 切片索引、目录与命名空间检查、局部命中验证、脚手架占位拦截 | [切片工具](../tools/slicetool/)、[验收入口](../tools/verify-slice.ps1) |
| 03 | 独立声明生成两端卡带与技能装配，保留 Unity 可选模块安装顺序 | [声明](../src/Adapters/Registrations/)、[生成器测试](../tests/AIFramework.ArchTests/SliceToolTests.cs) |
| 03B | 收敛工程规范，区分现行约束、具体实现与待验证能力 | [README](../README.md)、[AGENTS](../AGENTS.md) |
| 04A | 多持有者技能与局内状态按世界/单位世代隔离，逐帧指纹与 1000 帧零分配 | [管线](../src/AIFramework.Kernel.Realtime/BattleWorld.Pipeline.cs)、[多持有者测试](../tests/AIFramework.Adapters.Tests/BattleWorldSkillTests.cs) |
| 04B | 会话 `Lease` 所有权、独立回放物理场景与 20 次 PlayMode 资源基线回归 | [会话测试](../tests/AIFramework.Core.Tests/Gameplay/GameplaySessionHostTests.cs)、[PlayMode 验收](../unity/Assets/Tests/PlayMode/ArenaReplayTests.cs) |
| 05 / 05B | 背包检查点唯一写入、竞技场波次与奖励归属、扫雷纯逻辑结算、抽卡批量事务与跨重启幂等 | [InventoryCheckpoint](../src/AIFramework.Core/Save/InventoryCheckpoint.cs)、[事务测试](../tests/AIFramework.Features.Tests/Feature.Gacha/GachaTransactionTests.cs)、[存储测试](../tests/AIFramework.Adapters.Tests/StorageTests.cs) |
| 06A | `06A-1`、`06A-2`、`06A-3` 全部落地：AI 友好守卫收口、公共契约去战斗绑定、通用宿主与 Demo 组合根拆分、资源运行时上下文与作用域账本 | [架构守卫](../tests/AIFramework.ArchTests/TopologyTests.cs)、[通用宿主](../src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkUnityHost.cs)、[Demo 组合根](../src/Adapters/AIFramework.Adapters.Unity/Runtime/Demo/AIFrameworkDemoCompositionRoot.cs)、[资源上下文](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/UnityAssetRuntimeContext.cs) |
| 06B | `06B-1` 与 `06B-2` 全部落地：极薄并行/故障注入/1-10-100 扩展实证、防变砖两阶段启动协议 v2、Windows64/Android 显式多平台构建、10 组 Windows64 真实 IL2CPP Player 故障矩阵与真实 Android ARM64 IL2CPP APK/补丁校验 | [扩展实证脚本](../tools/verify-06b-scale.ps1)、[防变砖守卫](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootHealthGuard.cs)、[多平台构建](../unity/tools/build-player.ps1)、[补丁矩阵脚本](../tools/verify-06b-patch-matrix.ps1) |
| 07A | 最小关联诊断与日志落地：`CorrelationId`/`ICorrelationContext`/`IDiagnosticLogger`、`PrivacyRedactor` 脱敏、定长环形缓冲、错误聚合关联及 Unity/Console 全链路接线 | [诊断契约](../src/AIFramework.Contracts/Services/DiagnosticsContracts.cs)、[环形日志](../src/AIFramework.Core/Services/StructuredDiagnosticLogger.cs)、[隐私脱敏](../src/AIFramework.Core/Services/PrivacyRedactor.cs)、[关联测试](../tests/AIFramework.Core.Tests/Services/DiagnosticsCorrelationTests.cs) |
| 07B | 最小 HTTP 传输与请求治理落地：`IHttpTransport`/`IHttpRawTransport`、`GovernedHttpTransport`（超时/退避重试/幂等键复用/401 单次刷新/响应上限/取消/脱敏）、Console `HttpClient` 与 Unity `UnityWebRequest` 实现及本地 TCP 故障注入测试 | [HTTP 契约](../src/AIFramework.Contracts/Services/HttpTransportContracts.cs)、[治理层](../src/AIFramework.Core/Services/GovernedHttpTransport.cs)、[Console 实现](../src/Adapters/AIFramework.Adapters.Console/Http/HttpClientRawTransport.cs)、[Unity 实现](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Http/UnityWebRequestRawTransport.cs)、[故障注入测试](../tests/AIFramework.Adapters.Tests/HttpTransportFaultTests.cs) |
| 07C | Android 真机技术风险尖峰通过（Xiaomi `2407FRK8EC` / Android 17 API 37 / `arm64-v8a`）：9/9 真机场景全绿，验证 AOT+6 段 HybridCLR、YooAsset 远端补丁/503 回退/崩溃隔离与 `0.2.2` 恢复、`07B` 真实 HTTP 治理与流式截断、前后台/`lowMemory`/存储权限，并回修 HybridCLR 热更层隐藏 `ACCESS_NETWORK_STATE` 的 AOT 权限缺陷 | [真机验收脚本](../tools/verify-07c-android-device.ps1)、[启动控制器](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootController.cs)、[移动生命周期监控](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/MobileLifecycleMonitor.cs) |

Tag `unity-stable-baseline`（`3fc6c8d`）保留历史 Windows 热更新对照；早期 Windows 验证阶段曾用原母包验证过本地 HTTP `0.2.3` 补丁、六个热更程序集加载与内置包回退，仅代表当时 Windows 验证环境。

---

## 轨 1：框架底座必做轨（底座冻结线）

依赖关系：`06A → 06B → {07A → 07B, 07C}`（其中 `07C` 依赖 `06B`，且其 HTTP 真机联通验收项依赖 `07B` 传输实现就绪）。全部完成并通过底座冻结门禁后，即可接入首个 Android 商业项目。

### 06A 底座边界重构与 AI 守卫修补（已落地）

- **进入条件**：阶段 0 文档真源收口完成；改动 `Contracts` 前先单开契约评审确认。
- **核心任务（直接重构，不做兼容）**：
  1. **拆清通用适配原语与 Demo 应用组合根（`06A-3` 已落地）**：通用 `AIFrameworkUnityHost` 不再引用 `ArenaRules`、`SettleRealtime` 或 `AIFrameworkDemoCompositionRoot`；Demo 专用的本地 Mock 平台服务默认值、内置卡带与 11 个示例模块由 `AIFrameworkDemoCompositionRoot` 显式装配，竞技场奖励发放与背包事务编排迁至 `ArenaDemoSettlement`；新项目可通过 `AIFrameworkApp.EnsureMinimalHost` 零 Demo 启动。资源来源已改为宿主注入的 `UnityAssetRuntimeContext`，旧 `UnityAssetRuntime` 可变静态开关已移除，`IUnityAssetProvider` 加载与实例化由 `AssetScope`/`AssetLease` 记账。（`FrameworkModuleHost` 安装失败作用域回滚已在 `06A-2` 落地。）
  2. **重构公共契约去战斗绑定（`06A-2` 已落地）**：移除 `GameplayKernelType`/`IGameplayKernelFactory`，解耦通用 `GameplayResult` 与可选 `CombatOutcome`；新增 `IGameplayStepContract` 并由 `BattleWorld` 在边界锁定固定步长；引入确定性 `GameSessionId` 作用域标识透传至 `Lease`/`GameplayResult`/`GameFinishedEvent`；将 `OperationId` 与 `IInventoryTransaction` 正式纳入 `Contracts`。
  3. **封口 AI 友好守卫与局部快反馈（`06A-1` 已落地）**：修正 `verify-slice.ps1` 扩圈与 `Unknown` 范围；扩充 `AIF003` 全量覆盖非确定性 API；封口 `slice.json` 归属检查；补齐 `CONTRACT.md` 结构、最低用例底线、禁 `Skip`/恒真断言、组合根手写重复安装拦截与 `MarkdownLinks` 断链守卫。
- **退出证据**：最小无 Demo 场景启动测试通过；重构后全部纯逻辑、架构、EditMode/PlayMode 测试零错误零警告；上述守卫均有正反例测试锁定。
- **可推翻条件**：若契约评审确认某项重构会引发过高非预期返工，经开发者确认后拆分为 `06A-1`（宿主/守卫）与 `06A-2`（Contracts 重构）。

### 06B 扩展成本实测与热更故障矩阵（已落地）

- **进入条件**：`06A` 守卫与边界落地，局部 `verify-slice` 恢复快速反馈。
- **核心任务**：
  1. **最小无内容夹具与并行实证（`06B-1` 已落地）**：已在隔离副本脚本 [verify-06b-scale.ps1](../tools/verify-06b-scale.ps1) 中完成 3 组极薄契约夹具（技能 `Bench_SkillDash`、持续会话 `Bench_ContinuousBuild`、多阶段状态机 `Bench_MultiStage`，零 `Contracts` 改动，每片 4 个必要手写文件：实现/测试/`CONTRACT.md`/注册 JSON），实证手写文件 0 重叠、正向与反向合并生成两端 `Builtins.g.cs` 逐字节一致；12 项故障注入与配置驱动回归全部命中拦截。
  2. **1 / 10 / 100 切片扩展成本测量（`06B-1` 已落地）**：在隔离副本实测 `N=1/10/100`（总切片 19/28/118，以 `N=10` 为基线）：优化 `Boundaries.cs` 预解析复用、`slice-inspect.ps1` 输入指纹缓存与 `verify-slice.ps1` 条件 `--no-restore` 后，`N=100` 的 `SliceTool.dll check` 从 `18.90s` 降至 `7.79s`（100/10 比 `1.21×`），`verify-slice` 10 次热增量中位数从 `29.21s` 降至 `12.22s`（相对 `N=10` 的 `11.40s` 仅 `1.07×`，低于 `1.5×` 参考线），热增量编译稳定在 `5.3s～8.1s`、单切片过滤测试稳定在 `2.8s～3.2s`，改本切片注册 JSON 均未触发 `Full` 扩圈。结论：单 `AIFramework.Features` 程序集可支撑百级切片，**不拆分业务程序集、不改动 6 段 AOT 热更清单**；常数耗时主要来自 `.NET`/VSTest 进程启动与 MSBuild 调度。
  3. **热更事务化启动与补丁故障矩阵自动化（`06B-2` 已落地）**：落地 [BootHealthGuard](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootHealthGuard.cs)、[BootHealthStore](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootHealthStore.cs) 与 [HotUpdatePackage](../src/Adapters/AIFramework.Boot.AOT/Runtime/HotUpdatePackage.cs) 协议 v2，并消除 `YooAssetBuildPipeline`/`HybridClrBootstrap`/`BuildPlayer` 对 `activeBuildTarget` 的隐式依赖；经 [verify-06b-patch-matrix.ps1](../tools/verify-06b-patch-matrix.ps1) 实测通过 10 项真实 Windows64 IL2CPP Player 场景（离线、远端 `0.2.1`、主站 503 切备用站、30% 截断、404/篡改清单回退、激活崩溃 `Pending` 留存 → 下次冷启动 0 HTTP 请求强制内置隔离 → 再次启动跳过下载 → `0.2.2` 解除停更），并完成真实 Android ARM64 IL2CPP + HybridCLR + YooAsset 母包 APK（`mother-androidarm64-8d95d2f1674a`，0 裸 `.bin` 表）与 Android 补丁 `0.2.1` 构建及 ZIP 清单验收。本次改动涉及 `Boot.AOT` 协议与入口签名，已同步重打母包。
- **退出证据**：扩展成本实测报告、故障注入记录、自动化补丁矩阵运行报告全部落盘可复核。
- **可推翻条件**：若实测证明单程序集在 100 切片下编译/增量超标，则立项调整程序集切分并同步评估 AOT 热更清单影响。

### 07A 最小关联诊断与日志（原 09A 前移，已落地）

- **进入条件**：`06A` 会话与事务标识确立（可与 `06B` 后半段衔接）。
- **核心任务（已落地）**：已建立 `CorrelationId`、`ICorrelationContext`（`AsyncLocal` + 确定性单调序号，零 `AIF003` 违规）、`IDiagnosticLogger` / `StructuredDiagnosticLogger`（定长本地环形缓冲）、`PrivacyRedactor`（凭据/JWT/敏感头/邮箱/长数字脱敏）与 `ErrorReportEntry.CorrelationId` 关联，并贯穿接入 `CqeBus`、`InventoryHandler`（`OperationId`）、`GameplaySessionHost`（`GameSessionId`）、`ErrorReportAggregator` 及 Unity/Console 宿主。**不包含**远程配置与灰度开关。
- **退出证据**：单次失败链路可凭同一 `CorrelationId` 贯通追踪，脱敏反例、环形缓冲覆盖边界与事务/会话测试全通过（见 [DiagnosticsCorrelationTests](../tests/AIFramework.Core.Tests/Services/DiagnosticsCorrelationTests.cs)、[InventoryDiagnosticsTests](../tests/AIFramework.Features.Tests/Feature.Inventory/InventoryDiagnosticsTests.cs)）。

### 07B 最小网络传输与请求治理（原 07A，已落地）

- **进入条件**：`07A` 关联日志就绪。
- **核心任务（已落地）**：已在 `Contracts` 定义最小通用 HTTP 请求/响应端口（[HttpTransportContracts](../src/AIFramework.Contracts/Services/HttpTransportContracts.cs)：方法、路径、头、超时、取消、响应体上限、`CorrelationId`、幂等键 `OperationId`、协议版本与稳定 `HttpErrorKind` 枚举，不向业务泄漏传输库异常）；在 `Core` 落地 [GovernedHttpTransport](../src/AIFramework.Core/Services/GovernedHttpTransport.cs) 与内存桩 [MockHttpRawTransport](../src/AIFramework.Core/Services/MockHttpTransport.cs)；在 Console（[HttpClientRawTransport](../src/Adapters/AIFramework.Adapters.Console/Http/HttpClientRawTransport.cs)）与 Unity（[UnityWebRequestRawTransport](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Http/UnityWebRequestRawTransport.cs)，全 `async Task` 零协程）分别提供真实传输实现并挂接 `AIFrameworkUnityHost.Http`。业务服务端同步端点仍归 `P1` 按首个产品需求触发。
- **退出证据**：[GovernedHttpTransportTests](../tests/AIFramework.Core.Tests/Services/GovernedHttpTransportTests.cs) 与本地回环 TCP 故障注入服务器测试 [HttpTransportFaultTests](../tests/AIFramework.Adapters.Tests/HttpTransportFaultTests.cs) 全绿，实测覆盖 401 单次刷新、403/409 不重试、5xx/超时退避重试复用同一幂等键与 `CorrelationId`、无幂等键 POST 不重试、响应体超限拦截、TCP 半截响应拒绝、取消立即停止与敏感头脱敏。
- **可推翻条件**：若首个产品需要长连接推送/弱网双工，则在 `07B` 完成后按协议需求追加 WebSocket 传输端口，不提前做大而全协议栈。

### 07C Android 技术风险尖峰（已落地）

- **进入条件**：`06B` 热更启动协议就绪（解除原 08 与 11 的逆序依赖）；其中“最小 HTTP 请求联通”验收项等待 `07B` 最小传输实现就绪。
- **核心任务（已落地）**：以下为 07C 首轮验收的历史数据，07D 重打母包后以 07D 记录为准。首轮 Android ARM64 IL2CPP 母包（`motherId=mother-androidarm64-1bcce4c3a65f`，`aotDigest=1BCCE4C3A65F7EBB1717CB43EEA89EDC14DDE56EBAFE7EFE81C957BD05BEB0DE`，APK SHA-256 `ff8c753d2a887506752c870649e2bb3e292dd9af52ce691e5dd52363389c7ebe`，内置版本 `0.2.0`），在真机 **Xiaomi `2407FRK8EC`（Android 17 / API 37 / `arm64-v8a`）** 经 [verify-07c-android-device.ps1](../tools/verify-07c-android-device.ps1) 完成 9/9 真机场景实测：
  - `A0` 权限审计：`android.permission.INTERNET` 与 `android.permission.ACCESS_NETWORK_STATE` 均已授予；
  - `A1` 与 `A1-Life`：离线冷启 `3.41s` 进入 `LobbyScene`（`jar:file://` 锚点 + 6 段 HybridCLR 热更 DLL + `STORAGE_PROBE ok=True`），`dumpsys meminfo` 采样 `TOTAL PSS 249,058 KB / Native Heap 21,667 KB`；前后台切换（`PAUSE paused=True/False`）与 `am send-trim-memory RUNNING_LOW` 触发 `Application.lowMemory` 回调且进程存活（PID 不变、零崩溃）；
  - `A2`：YooAsset 远端补丁 `0.2.1` 下载激活，并经 `adb reverse` 实测 `07B` `UnityWebRequestRawTransport` + `GovernedHttpTransport`（503 退避重试复用同一 `Idempotency-Key` 与 `X-Correlation-Id`、流式 `BoundedDownloadHandler` 在 ARM64 HybridCLR 下拦截超限响应返回 `ResponseTooLarge` 且 0 字节、敏感 `Authorization` 头在 `07A` 诊断链中完全脱敏）；
  - `A3` 与 `A4a`～`A4d`：远端 503 自动回退内置 `0.2.0`；激活崩溃留存 `Pending` → 下次冷启动 0 HTTP 强制内置并隔离 `0.2.1` → 再次启动命中 `QUARANTINED_SKIP`（0 `.bundle` 下载）→ 发版 `0.2.2` 解除停更并完成 Android 文件系统多次 `File.Replace` 账本替换。
- **真机暴露并回修的底座缺陷**：首轮真机实测暴露 `Application.internetReachability` 仅存在于热更程序集 `AIFramework.Adapters.Unity.dll` 时，Unity Android 清单生成器不会注入 `ACCESS_NETWORK_STATE` 权限，导致真机联网状态下 `UnityConnectivityProbe` 恒判 `Offline`。已在 `Boot.AOT` 的 [BootController](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootController.cs) 冷启动路径显式读取 `Application.internetReachability`（自动触发权限声明），并在 `A0` 权限审计中固化防回归；本次 AOT 改动已同步重打 Android 母包与补丁并复测全绿。
- **退出证据**：真机自动化验收脚本 [verify-07c-android-device.ps1](../tools/verify-07c-android-device.ps1)（9/9 PASS）与完整运行报告（本机落盘 `artifacts/reports/07C-android-device-report.md`，`artifacts/` 默认不入库）。

### 07D 底座正式收口（已完成）

- 已审查启动和激活失败路径。启动锁不可用、自动启动目标为空或启动异常未被恢复时，Player 记录 `BOOT_ABORT` 并退出。正常生命周期取消仍允许结束启动任务。
- 重打 Windows64 和 Android ARM64 母包。Windows 离线场景先模拟锁文件不可创建，检查退出码后再正常启动。Android 验收核对母包档案、本地 APK 和设备安装包的 SHA-256，并在 A4a 检查进程自行退出。
- 两路独立复审提出的扩展风险留到 08 验证，包括每个宿主只有一个活动会话，以及玩法专属载荷在运行期才检查类型。暂不扩大公共契约。

#### 07D 复测记录

基线为 `unity-only` 的 `91981db` 加本次收口变更。使用 Unity 6000.3.21f1，内置版本 `0.2.0`，配套补丁 `0.2.1` 和 `0.2.2`。原始报告在本机 `artifacts/reports/`，不入库。

- `pwsh tools/verify-06b-patch-matrix.ps1 -ReportPath artifacts/reports/07D-matrix.md` 验证两端母包与补丁，Windows64 10/10 通过，锁故障退出码 1。Windows 的 GameAssembly.dll SHA-256 为 `F4390E2D364E82E8E68EC739463A1E13842303AEC76060BB843589DF86134CE5`。
- Android 另用 `build-player.ps1 -Target Android -YooPatch -PackageVersion 0.2.2` 在同一副本导出第二版补丁。母包 `mother-androidarm64-c0b0e6f0f770`，APK SHA-256 为 `f715d62c0c643f3121c9c9e8755ff986fd70f144cb4549cd76c25cbfd29ce49c`。
- Xiaomi 2407FRK8EC，Android 17。首轮后台注入未观察到低内存回调。改为前台注入并按日志标记验证回调及后续暂停、恢复顺序，`verify-07c-android-device.ps1 -SkipInstall` 连续两轮 9/9 通过（`07D-android.md`、`07D-repeat.md`）。未证明后台注入必然触发回调，未覆盖多机型。
- `pwsh tools/verify-all.ps1 -Unity` 覆盖离线测试、场景生成、EditMode 和 PlayMode。编辑器预览实例化已补取消和非法资源键反例。

### 底座冻结门禁（轨 1 已达成）

1. `06A`～`07C` 每一项退出证据均已落盘并可复核；
2. 根目录 `pwsh tools/verify-all.ps1 -Unity` 零错误、零代码警告、全量通过；
3. `07C` Android 真机尖峰 9/9 验证项全部通过且暴露缺陷已回修并复测通过。

---

## 08 真实业务扩展性验证（进行中）

在 `v0.1.0-foundation` 基线上验证研发效率与扩展成本。08.0 已接入构建分段计时和[雷电模拟器回归](06_测试与验收规范.md)，并将母包档案同步移到产物校验之后。进一步构建优化已暂停。

### 08A 多玩法和运营活动抽样审计

只读核对 xShell 的三个玩法接入提交（`5d701ce7`、`73bd8a0b`、`38c314cb`）。三者均修改了玩法配置、编辑器分包、资源替换、数据定义、玩法定义、结算服务和 UI 注册这七处公共文件。结算服务按具体结果类型分支。共同修改文件数衡量潜在冲突范围，不能当作实际冲突次数。

| 证据与风险 | 框架验证方向 |
| --- | --- |
| 多个玩法共享创建入口。工厂可能重入同一宿主、在回调中销毁宿主或返回空对象 | 已在 [宿主测试](../tests/AIFramework.Core.Tests/Gameplay/GameplaySessionHostTests.cs) 复现并拦截三种失败。不同宿主继续独立运行 |
| 结算和 UI 注册随玩法增加而修改 | 08B 纯逻辑夹具已覆盖两类独立载荷、注册、进入、结算、释放、重开和迟到回调。宿主检查结算归属，生成器拒绝错误开局载荷，Console 和 Unity 均验证失败后可重开。未改 Contracts |
| 会员活动由大厅配置、服务端状态、弹窗条件和领奖刷新共同驱动。入口和窗口可能在回包前失效 | 08C 已验证排期回调重入、同封邮件重复领取与删除。[组合夹具](../tests/AIFramework.Features.Tests/Feature.ActivitySchedule/ActivityPopupFlowTests.cs) 覆盖排队过期、轮换后重新开放、销毁后迟到回调。只验证本地行为，不承诺服务端发奖幂等或真实 UI 接入 |
| 玩法资源同时涉及分包和资源替换 | 08D 已验证对象池借出归属、窗口异步加载和关闭时的释放顺序。默认包已检查资源地址冲突、清单缺项和移除残留。EditMode 扫描业务预制体（含停用节点）的缺失脚本和失效对象引用。该检查不判定空字段是否业务必填 |
| 三个玩法对公共文件有相同写入需求 | 08E 两个隔离夹具已验证独立写入、双向合并与双宿主运行，见下文 |

抽样结论只覆盖源码和提交记录，未运行外部项目。后续用原创最小夹具复现工程问题，不引入产品专用字段或统一结算流程。

### 08E 并行接入实测

以 `6f2b0f8` 为基线，本机两个 DeepSeek V4.1 渠道独立编写计分与路线会话夹具，各 4 个手写文件（实现、契约卡、测试、注册），路径重叠 0。夹具和组合探针只放在临时副本。主控修正了三处问题：会话身份被缩窄、可空详情直接强转、默认步数与穿行次数混用。首次合并编译失败，不能据此声称无人干预即可通过。

两个独立副本按相反顺序逐项加入夹具，每次重新生成并检查，两端注册代码各自哈希一致。每个副本均通过 8 项夹具测试、118 项契约文档与切片工具测试、1 项 Console 组合测试和 1 项 Unity EditMode 组合测试。组合测试交替开局三次，核对错误载荷拒绝、结果归属、专属详情及迟到租约失效。此实验未覆盖并行修改同一场景或资源包。

根据实验补充 [Session 注册模板](03_AI友好工程规范.md)。独立副本生成一个会话后，3 项模板测试和 118 项架构检查通过，重复 ID 与不适用的模板类型均在写入前拒绝。

## 09 真实项目适用性评估

[09A～09D 首轮评估](09_真实项目适用性评估.md) 对照多玩法接入、活动、网络与资源维护记录。随后以独立外部多玩法仓 `GameHub` 为真实接入探针，完成四项底座反哺加固（零 `Contracts` 改动）：`Boot.AOT` 参数化与 `IBootProgressView`/`BootStatusOverlay` 进度重试钩子、拆离 `AIFramework.Adapters.Unity.Core`（含 `AIFrameworkCoreHost`、`OnDemandPackageGate`、`YooAssetSubpackageLoader`）与 `AIFramework.Boot.Editor`（`HotUpdateBuildEngine`，并由框架自身 `HybridClrBootstrap` 自举复用）、以及 `slicetool product-check/product-generate --config` 外部产品守卫。详见 [外部产品接入指南](10_外部产品接入指南.md)。

## 轨 2：产品触发轨（底座冻结后按需开启）

以下能力不属于通用底座强制项，底座期**不提前开发**，由首个真实项目需求或实测门槛触发：

| 轨道 | 内容 | 触发条件 |
| --- | --- | --- |
| **P1 服务端权威资产与云存档**（原 07B） | 背包/奖励/购买服务端对账与 outbox、`ICloudSaveService` 真实同步与并发版本冲突裁决 | 首个产品确定“离线优先”还是“服务端权威”及具体后端协议后触发 |
| **P2 对局与房间同步**（原 07C） | 最小房间/准备/结算/断线重连契约、帧同步或状态快照同步与服务端独立校验器 | 首个联网多人玩法确定同步模型后触发；禁止塞进单机玩法必经路径 |
| **P3 平台 SDK 适配**（原 08） | 真实账号登录、IAP 沙盒/补单、广告、社交、推送 SDK 接入与真机验收 | `07C` Android 母包就绪且产品确定具体渠道/SDK 后触发；底座期仅维持端口的失败/取消/未接线/重复回调语义 |
| **P4 远程配置与按标签分包**（原 09B / 06.4） | 版本化远程配置与灰度回退；YooAsset 按标签按需下载 | 有线上调参需求，或实测首包/独占资源体积超标后触发 |
| **P5 商业玩法生产与商店发布**（原 10 / 11） | 正式经营/多阶段等业务玩法生产、多设备兼容矩阵与正式商店提审发布 | 底座冻结后，进入首个 Android 商业项目生产期触发 |

## 暂缓事项

暂缓批量生产玩法、统一全游戏万能存档模型、每品类一个独立内核、每玩法一个 DLL、提前接入具体厂商 SDK 与通用多人大世界服务端。先用最小夹具证明底座缺口，再决定是否扩展公共契约。
