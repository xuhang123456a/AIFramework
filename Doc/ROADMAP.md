# 框架研发路线图

**轨 1（框架底座必做轨 `06A`～`07D` + 底座彻底去示例化瘦身）已全部落地并完成冻结；独立外部双玩法验证仓 `GameHub` 已在 Android ARM64 IL2CPP 真机/雷电模拟器完成闭环验证，后续按商业产品需求进入轨 2（`P1`～`P5`）。**

## 已落地的基础（01～09）

| 批次 | 当前结果 | 证据 |
| --- | --- | --- |
| 01～05 | 确立 Unity-only 多品类底座定位、纯 C# 确定性与零分配 6 阶段实时战斗仲裁（示例切片已归档至 tag `archive/pre-demo-purge`） | [实时管线](../src/AIFramework.Kernel.Realtime/BattleWorld.Pipeline.cs)、[实时单测](../tests/AIFramework.Core.Tests/Kernel/BattleWorldTests.cs) |
| 06A～06B | 公共契约去战斗绑定、会话 `Lease` 单一所有权、不可变资源上下文与 `AssetScope`/`AssetLease`、防变砖两阶段启动协议 v2、10 场景热更故障矩阵 | [架构守卫](../tests/AIFramework.ArchTests/TopologyTests.cs)、[资源上下文](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Assets/UnityAssetRuntimeContext.cs)、[防变砖守卫](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootHealthGuard.cs)、[协议单测](../tests/AIFramework.Core.Tests/Boot/HotUpdatePackageTests.cs) |
| 07A | 最小关联诊断与脱敏日志：`CorrelationId`/`OperationId`/`ICorrelationContext`/`IDiagnosticLogger`、`PrivacyRedactor`、定长环形缓冲 | [诊断契约](../src/AIFramework.Contracts/Services/DiagnosticsContracts.cs)、[环形日志](../src/AIFramework.Core/Services/StructuredDiagnosticLogger.cs)、[隐私脱敏](../src/AIFramework.Core/Services/PrivacyRedactor.cs)、[关联测试](../tests/AIFramework.Core.Tests/Services/DiagnosticsCorrelationTests.cs) |
| 07B | 最小受治理 HTTP 传输：`IHttpTransport`/`IHttpRawTransport`、`GovernedHttpTransport`（超时/退避重试/幂等键复用/401 单次刷新/响应上限/取消/脱敏）与 Unity `UnityWebRequestRawTransport` | [HTTP 契约](../src/AIFramework.Contracts/Services/HttpTransportContracts.cs)、[治理层](../src/AIFramework.Core/Services/GovernedHttpTransport.cs)、[Unity 实现](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/Http/UnityWebRequestRawTransport.cs)、[单测](../tests/AIFramework.Core.Tests/Services/GovernedHttpTransportTests.cs) |
| 07C～07D | Android ARM64 真机尖峰通过（Xiaomi `2407FRK8EC` Android 17，9/9 场景全绿），回修 HybridCLR 热更层隐藏 `ACCESS_NETWORK_STATE` 的 AOT 权限缺陷并封口 `BOOT_ABORT` 退出路径 | [启动控制器](../src/Adapters/AIFramework.Boot.AOT/Runtime/BootController.cs)、[防变砖测试](../tests/AIFramework.Core.Tests/Boot/BootHealthGuardTests.cs)、[移动生命周期监控](../src/Adapters/AIFramework.Adapters.Unity.Core/Runtime/MobileLifecycleMonitor.cs) |
| 08～09 | 以独立外部双玩法仓 `GameHub`（原版麻将 + 原版扫雷）完成真实商业接入验证，反哺拆分 `com.aiframework.adapters.unity.core` 与 `com.aiframework.boot.editor`、落地 `YooAssetSubpackageLoader`（预检/去重/增量更新/健康后清缓存）、外部化 `AIFramework.Analyzer` 与 `slicetool`（`product-init`/`product-doctor`/`product-check`/`product-generate`/`sync-analyzer`） | [外部接入指南](10_外部产品接入指南.md)、[适用性评估](09_真实项目适用性评估.md)、[脚手架测试](../tests/AIFramework.ArchTests/ExternalSliceToolTests.cs) |
| 底座瘦身 | 彻底移除未接真 SDK 的纸面平台服务、万能宿主与内部 18 个演示切片/Demo 6 场景（归档至本地 tag `archive/pre-demo-purge`），将实时战斗契约迁出默认 `Contracts` 归入可选包 `Kernel.Realtime`，三大必选底座缩减 ~70% | [TopologyTests](../tests/AIFramework.ArchTests/TopologyTests.cs)、[验收脚本](../tools/verify-all.ps1) |

## 轨 2：产品触发轨（按商业产品需求开启）

以下能力不属于通用底座强制项，底座期**不提前预制纸面抽象**，待首个商业项目接通真实后端或 SDK 并跑通真机后再按需提炼：

| 轨道 | 内容 | 触发条件 |
| --- | --- | --- |
| **P1 服务端权威资产与云存档** | 背包/奖励/购买服务端对账、云存档同步与并发版本冲突裁决 | 首个产品确定后端协议与一致性模型后触发 |
| **P2 对局与房间同步** | 最小房间/准备/结算/断线重连契约、帧同步或状态快照同步 | 首个联网多人玩法确定同步模型后触发 |
| **P3 平台 SDK 适配** | 真实账号登录、Google Play / App Store 支付补单、聚合广告、FCM 推送、社交 SDK | 产品确定具体渠道与后端验签流程后直连实现，第二个产品复现再提炼 |
| **P4 远程配置与灰度** | 版本化远程配置与灰度回退 | 有线上动态调参需求后触发 |
| **P5 商业玩法生产与商店发布** | 多机型兼容矩阵与商店提审发布 | 进入商业项目生产期触发 |
