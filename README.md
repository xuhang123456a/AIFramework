# AIFramework

> **一句话**：引擎无关（纯 C#）的游戏框架 —— 一套 CQE 契约 + 两套玩法内核（回合 / 实时）+ 一组互不引用的业务切片 + 一套脚本生成的 Unity 演示场景；
> 所有玩法共用同一个总线/背包/红点/存档/因果日志，新增玩法不改其它模块。
>
> **状态不写死数字**（规模每轮都在长，写死了没人会回来改）：以命令实测为准——
> `pwsh tools/verify-all.ps1` 跑离线闸门，加 `-Unity` 追加真 Unity 的场景生成 + EditMode + PlayMode。
> 逐层证据与"哪些还没验"见 [Doc/08](Doc/08_当前状态与验证证据.md)。平台端口（IAP/广告/排行榜/云存档/埋点/推送契约）全部有假实现与无头测试。

---

## 一、这个仓库解决什么问题

1. **锁死修改爆炸半径** —— 业务拆成互不引用的自治切片（`AIF001` 编译期拦截跨切片引用）。
2. **上下文自洽** —— 每个切片 = 几个文件 + 60 行 `CONTRACT.md`，AI 不用通读全仓就能安全施工。
3. **脱离引擎毫秒级验收** —— 核心四层零引擎引用，`dotnet test` 秒级跑完；Unity 侧另有形状校验与真机测试。

## 二、一分钟上手

```powershell
# 1) 离线闸门（build → test → 生成物/配置表/数值/本地化等体检 → 形状校验），约一分钟量级
pwsh tools/verify-all.ps1

# 2) 全量验证（追加真 Unity：场景生成 + 装配校验 + EditMode + PlayMode），分钟级
pwsh tools/verify-all.ps1 -Unity

# 3) 命令行冒烟（签到/商店/任务/邮件/弹窗 + 各套卡带巡礼 + 音频/校验端口）
dotnet run --project src/Adapters/AIFramework.Adapters.Console/AIFramework.Adapters.Console.csproj

# 4) 打开 Unity 工程，打开 BootScene 点 Play（玩法场景都可从大厅进入）
#    unity/ 是完整工程；脚本都在"临时副本工程"里跑 batchmode，不影响正在用的编辑器

# 5) 出 Windows 冒烟包（产物在副本工程 Build/Windows 下，不进版本库）
pwsh unity/tools/build-player.ps1
```

> 闸门的**层号与耗时以 `tools/verify-all.ps1` 脚本自身打印为准**，本文不复述层数——工具链在加层，文档写死必然对不上。

## 三、目录地图

```
src/
  AIFramework.Contracts/      契约：CQE、Tag、数学、Session、端口、回放、服务端口
  AIFramework.Core/           CQE 总线、因果环形日志、会话宿主、红点、存档、回放、校验台账
  AIFramework.Kernel.Turn/    回合卡带：卡牌 / 三消 / 战棋 / 推箱子 / 俄罗斯方块 / 自走棋 /
                              跑酷 / 音游 / 平台跳跃 / 肉鸽卡牌 / 黑白棋 / 大富翁 / 视觉小说
  AIFramework.Kernel.Realtime/实时固定帧管线（6 阶段、零 GC、护盾反射、出界回收）
  AIFramework.Features/       业务切片（每个切片一个 Feature.<Name> 目录 + 60 行 CONTRACT.md），
                              清单见 Doc/06
  AIFramework.Analyzer/       编译守卫 AIF001~AIF004
  Adapters/Console/           无头适配（冒烟、卡带巡礼、E2E 场景、GM 控制台）
  Adapters/Unity/             引擎端口实现 + 场景绑定 + 视图 Binder（Unity 内嵌包）
unity/                        Unity 工程（场景 + 场景生成器 + Editor 流水线脚本）
tests/                        纯逻辑测试 + ArchTests 架构守卫 + Unity EditMode/PlayMode
tools/                        verify-all / new-slice / viewgen / tablegen 及各类体检工具
Doc/                          架构总纲 / 切片规范与验证流 / 玩法卡带索引 / HybridCLR 方案 / 路线图
```

> 目录树只列**职责**，不列条目数——具体有多少切片/场景/表，看 `Doc/06` 与 `tables/` 目录本身。

## 四、核心设计决策（为什么这么定）

| 决策 | 理由 |
|---|---|
| 少数物理程序集 + 平行依赖 `Contracts` | 兼容 Unity + HybridCLR 的极简程序集粒度，同时用 analyzer 挡住越界 |
| 玩法只加"卡带内容"，不加内核类型 | 回合内核已承载多套互不相同的规则（清单见 `Doc/06`）；新增玩法只写内容 + 场景，`GameplayKernelType` 只增不改 |
| 零 GC 实时管线 | `Span<T>` 端口 + 预分配槽位 + 定长缓冲；连续 `Step()` 的托管堆增量由测试断言为 0 |
| 一切跨系统通信走 CQE | 命令 / 查询 / 事件；切片之间零引用，适配层只做装配 |
| 视图契约由生成器产出 | `*.bindings.json` → `I<Panel>View.g.cs` + `<Panel>ViewBinder.g.cs`，禁止手写 |
| 场景全部脚本生成 | 场景 YAML 不进人工编辑，`generate-scenes.ps1` 离屏生成 + `SceneVerifier` 反射校验注入 |
| 配置表也走生成器 | `tables/*.json` → `tools/tablegen` → `.bin`（导出结果与手写夹具逐字节一致，`--check` 拦漂移） |

## 五、文档索引

| 文档 | 内容 |
|---|---|
| [Doc/01 总体架构设计总纲](Doc/01_AIFramework总体架构设计总纲.md) | 分层、拓扑、红线 |
| [Doc/02 切片工程规范与验证流](Doc/02_AI切片工程规范与验证流.md) | 目录树、CONTRACT 模板、验证流水线与已知边界 |
| [Doc/06 玩法卡带索引](Doc/06_玩法卡带索引.md) | 卡带 / 切片 / 场景对照表与"再加一个玩法"清单 |
| [Doc/07 HybridCLR 接入方案](Doc/07_HybridCLR接入方案.md) | 热更边界、接入步骤、验证清单、风险 |
| [Doc/ROADMAP](Doc/ROADMAP.md) | 分层无限队列与每轮里程碑 |
| [Doc/08 当前状态与验证证据](Doc/08_当前状态与验证证据.md) | 怎么自己复跑出证据，以及已知未验证项 |

## 六、已知边界（诚实记录）

- **Unity 观感未人眼验收**：字符网格用 `LegacyRuntime.ttf`（比例字体），列宽不严格对齐；中文/符号字形是否缺字需真机确认。
- **Unity 音频未真机听**：`IAudioService` 与 `AudioSource` 池只过了形状校验。
- **异步 PVP 的对手池由本地公式生成**（注释标明"真实环境由服务端下发"）；`IMatchValidator` 的 HTTP 未接线，Unity 侧远端一律返回 `Unavailable`。
- **HybridCLR 卡在出包环节**：包与安装态、热更程序集、`hotUpdateAssemblies`、`link.xml` 生成都已跑通，
  但本机 Editor 缺 IL2CPP 支持模块，`AIFW_IL2CPP=1` 出包报 `IL2CPP is not installed`；解除步骤见 Doc/07。
- **云存档未接真实 HTTP**：`ICloudSaveService` 与合并策略已完成并有覆盖测试，但 Unity 侧是离线模拟（`persistentDataPath/cloudsaves` 文件镜像），远端接口未接线。
- **帧耗时基线是"整帧间隔"**，不是"本组件耗时"；`GC.GetAllocatedBytesForCurrentThread` 在 IL2CPP 上待真机确认。
- **跑酷/平台跳跃的自动演示**：跑酷默认 autoPlay 永不撞死（内核只在碰撞时结束），要看结算需关掉 autoPlay 撞一次。
