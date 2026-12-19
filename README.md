# AIFramework

> **一句话**：**Unity-First（Unity + HybridCLR）+ 纯 C# 核心逻辑**的游戏框架 —— 一套 CQE 契约 + 两套开放式扩展玩法内核（回合 / 实时，通过 `IGameplayCartridgeRegistry` 注册）+ 一组互不引用的业务切片 + `IFrameworkModule` 可插拔装配 + 脚本生成的 Unity 演示场景；
> `AIFramework.Adapters.Console` 定位为离线无头 CI / 冒烟验收宿主，与 Unity 共享同一份 `StreamingAssets` 二进制表与纯 C# 核心。
>
> `unity-next` 是多品类共用的研发分支，`unity-stable-baseline` 保留全业务热更新验收基线。玩法按需选择会话、存档和结算能力。发布包内的业务配置、场景和资源由 YooAsset 加载，StreamingAssets 下的表是构建输入和离线验收数据。详见[改造方案与批次记录](Doc/10_AI友好与多品类玩法扩展改造方案.md)。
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

# 6) 构建 HybridCLR 母包，或为同一母包导出本地补丁
pwsh unity/tools/build-player.ps1 -Il2Cpp
pwsh unity/tools/build-player.ps1 -PatchOnly

# 7) 修改 tables/ 后导出至 unity/Assets/StreamingAssets/AIFrameworkDemo 并重新生成 Tb*Reader.g.cs
pwsh tools/export-tables.ps1
```

> 闸门的层号与耗时以 `tools/verify-all.ps1` 自身打印为准；它跑哪些层、为什么这么设计，见 [§3.4](#34-tools--验证与生成工具)。

## 三、仓库结构

按文件浏览器顺序（目录在前，各自按名排序）：

```text
AIFramework/
├── .github/                          GitHub Actions 工作流（详见 3.1）
├── artifacts/                        构建产物统一出口，不入库（详见 3.2）
├── build/                            netstandard2.1 的 IsExternalInit 垫片，由 Directory.Build.targets 链接进工程
├── Doc/                              架构总纲 / 切片规范 / 玩法卡带索引 / HybridCLR 方案 / 路线图 / 验证证据
├── src/                              纯逻辑源码 + 两个适配层（详见 3.3）
│   ├── Adapters/
│   │   ├── AIFramework.Adapters.Console/   离线无头验收 / CI 冒烟壳（链接共享 Unity StreamingAssets .bin）
│   │   ├── AIFramework.Adapters.Unity/     热更表现与装配层（HotUpdateEntry / YooAsset 适配 / 场景绑定 / Binder）
│   │   └── AIFramework.Boot.AOT/           极薄 AOT 启动壳（BootScene / YooAsset 更新 / HybridCLR 加载）
│   ├── AIFramework.Analyzer/         编译守卫 AIF001~AIF004
│   ├── AIFramework.Contracts/        契约：CQE、Tag、数学、Session、端口、回放、服务端口
│   ├── AIFramework.Core/             CQE 总线、因果环形日志、会话宿主、红点、存档、回放、校验台账
│   ├── AIFramework.Features/         业务切片：每个切片一个 Feature.<Name>/ + 60 行 CONTRACT.md
│   ├── AIFramework.Kernel.Realtime/  实时固定帧管线（6 阶段、零 GC、护盾反射、出界回收）
│   └── AIFramework.Kernel.Turn/      回合卡带：基础回合卡带 + 扫雷完整样板（MineSweeper，支持 ITimedGameplaySession）
│                                     （早期多品类占位演示已归档至 Git tag archive/multi-genre-showcase）
├── tables/                           配置表源 JSON，经 Luban 导出为 .bin
├── tests/                            纯逻辑测试 + ArchTests 架构守卫 + Unity EditMode/PlayMode 测试
├── tools/                            验证与生成工具（详见 3.4）
├── unity/                            Unity 工程（完整可打开；场景与脚本都在这里）
├── .gitignore                        忽略构建产物、IDE 文件、Unity 缓存
├── AGENTS.md                         工程宪法：分层拓扑、红线、AI 施工流，改代码前必读
├── AIFramework.Pure.sln              纯逻辑解决方案（不含 Unity 侧）
├── Directory.Build.props             全局编译基线（LangVersion 9 / Nullable / 警告即错误）+ 产物重定向
├── Directory.Build.targets           按目标框架追加编译项（目前只有那个垫片）
└── README.md                         本文件
```

### 3.1 `.github/` —— CI 流水线

| 文件 | 作用 | 触发条件 |
|---|---|---|
| `workflows/ci.yml` | **纯逻辑闸门**：装 .NET SDK → build → test → 生成物/配置表/各体检工具 → 适配层形状校验。无需 Unity 授权。 | `push` 到 main/master、`pull_request`、手动 |
| `workflows/unity-gated.yml` | **Unity 闸门**：场景生成 + EditMode + PlayMode + 出包。 | 仅手动，且需仓库变量 `UNITY_CI_ENABLED == 'true'` |

`unity-gated.yml` 默认不跑的原因写在它自己的文件头：Unity 需要授权（托管 runner 上没有 license）、一次跑 20~40 分钟。启用方式有两种——配 `UNITY_LICENSE` / `UNITY_EMAIL` / `UNITY_PASSWORD` 走 game-ci，或改 `runs-on` 用装了 Unity 的自建 runner。

### 3.2 `artifacts/` —— 构建产物，不入库，可随时删

`dotnet build` 的 `bin/`、`obj/` 全部落在这里，由 `Directory.Build.props` 强制重定向：

```xml
<BaseIntermediateOutputPath>…/artifacts/obj/$(MSBuildProjectName)/</BaseIntermediateOutputPath>
<BaseOutputPath>…/artifacts/bin/$(MSBuildProjectName)/</BaseOutputPath>
```

**为什么必须重定向**：Unity 会把本地 `file:` 包目录（`src/AIFramework.*`）里的所有文件当资源导入。若 `bin/`、`obj/` 留在各工程目录下，Unity 会重复导入编译产物，可能报重复程序集。

| 情况 | 说明 |
|---|---|
| 是否入库 | **否**，`.gitignore` 整目录忽略（`git ls-files artifacts` 返回 0） |
| 能否删除 | **能**，整目录删掉即可，下次 `dotnet build` 自动重建 |
| 体积 | 会涨到上百 MB，属正常；不定期清理不影响任何闸门 |
| 其他内容 | 历史上手工验证留下的 `tablegen-tamper/`、`tablegen-verify/`（`tablegen --out` 产物）与若干调试 `.log`，都是可丢弃的 |

### 3.3 `src/` —— 分层与依赖方向

依赖是**单向平行**的：`Core`、`Kernel.*`、`Features` 都只依赖 `Contracts`，彼此不可见；`Adapters.Unity` 与上述 5 个纯逻辑程序集整体纳入 HybridCLR 热更，由纯 AOT 壳 `Boot.AOT` 在完成 YooAsset 资源包更新与 HybridCLR DLL 加载后通过反射启动。越界由 `AIFramework.Analyzer` 与 `TopologyTests` 拦截（`AIF001`~`AIF004` + AOT 零反向引用）。

```text
[AIFramework.Boot.AOT]（纯 AOT 启动壳 + YooAsset + HybridCLR，零引用以下程序集）
         ┄┄┄ 反射调用 HotUpdateEntry.StartAsync ┄┄┄
[Contracts]  ←  Core / Kernel.Turn / Kernel.Realtime / Features   （5 个纯逻辑热更 DLL）
                     ↑
              [Adapters.Unity]（第 6 个热更 DLL：表现与装配）
                 (Console 壳仅作离线无头验收)
```

`src/` 下 5 个纯逻辑程序集锁 `netstandard2.1` + `LangVersion 9`，零引擎引用，可直接编译进 Unity 与 HybridCLR 热更 DLL；`Adapters.Unity` 以 `file:` 包形式被 `unity/Packages/manifest.json` 引用。

**一个玩法横跨 4 层，用同名子目录镜像**：`MineSweeper/` 会同时出现在 `Contracts/Gameplay/Turn/`、`Kernel.Turn/`、`Adapters/.../Runtime/Battle/`、`tests/Core.Tests/Kernel/` 下，搜索一个玩法时结果按层聚成几坨而不是散在各处。命名空间保持层内扁平（不随目录加深），因此加玩法目录不影响外部 `using`。为什么不能做成"一个玩法一个物理文件夹"，见 [Doc/09](Doc/09_玩法目录归并方案.md)。

### 3.4 `tools/` —— 验证与生成工具

| 工具 | 作用 |
|---|---|
| `verify-all.ps1` | **本地提交前体检**，一条命令跑完全部离线闸门（详见下方） |
| `slice-inspect.ps1 HeroC_Shield -Expand` | 从 ID、文件路径或类型名查实现、契约、表、生成物、消息关系与测试 |
| `verify-slice.ps1 Gacha` | 执行切片及关联测试，校验 TRX 命中数。涉及共享实现时扩大验收 |
| `dotnet run --project tools/slicetool -- generate` | 修改 `src/Adapters/Registrations/*.json` 后重建 Unity 和 Console 静态装配代码 |
| `new-slice.ps1` | 脚手架：生成标准切片目录、命名空间模板、`CONTRACT.md` 占位与测试壳 |
| `viewgen` | `*.bindings.json` → `I<Panel>View.g.cs` + `<Panel>ViewBinder.g.cs`，`--all` 全仓校验 |
| `export-tables.ps1` | Luban 从 `tables/*.json` 导出 `.bin` 至 `StreamingAssets/AIFrameworkDemo` 并生成/校验 `Tb*Reader.g.cs` |
| `tablecheck` / `loccheck` / `opcheck` / `wavecheck` / `locconvert` / `skillcheck` / `analyticscheck` | 各类数据体检：数值不变量、本地化完整性、排期冲突、波次节奏、技能表、埋点契约 |

**`verify-all.ps1` 干什么**：按"越靠后越贵"的顺序跑完全部**不需要 Unity**的闸门，任一层失败立即中止并打印失败层名。

```powershell
pwsh tools/verify-all.ps1            # 离线闸门（编译/测试/生成物/数据体检/适配层形状）
pwsh tools/verify-all.ps1 -Unity     # 追加真 Unity 层：场景生成 + EditMode + PlayMode
```

- **通过判据只有一条**：退出码 `0` 且末尾打印「全部闸门通过」。CI 也靠退出码判定。
- **它跑什么**：`dotnet build` → `dotnet test` → `viewgen --all` → `export-tables.ps1 -Check` → 各体检工具 → `check-adapter-compile.ps1` → 可选的真 Unity 层。
- **它和 CI 的关系**：`ci.yml` 直接调用 `pwsh tools/verify-all.ps1`，本地与 CI 共享同一份闸门清单，不再重复维护。
- **它跑不了的**：渲染观感、UI 布局、手感、动画时序——这些只能人眼验收。

`pwsh tools/export-tables.ps1 -Check` 使用 Luban `aifw-bin` 目标重新生成配置表，再逐字节核对唯一数据源 `unity/Assets/StreamingAssets/AIFrameworkDemo/*.bin`（Console 通过 `.csproj` 链接共享同份字节），同时执行 `tablegen --check-code` 校验强类型 `Tb*Reader.g.cs` 一致性。首次运行下载并校验固定版本的发行包。已有本地 Luban 时可传 `-LubanDll`。

## 四、核心设计决策（为什么这么定）

| 决策 | 理由 |
|---|---|
| **AOT 与全量热更边界** | `Boot.AOT`（含 YooAsset/HybridCLR 壳）零引用业务；`Contracts` 到 `Adapters.Unity` 全部 6 个程序集均支持热更 |
| **YooAsset 2.3.19 管线** | 业务场景、配置表、音频、UI、特效和 6 个热更 DLL 统一发布到 `DefaultPackage`。构建时核对资源地址，Windows 母包仅内置启动场景和离线所需的首版资源包。 |
| **Unity-First + Pure C# 核心保留** | 放弃多引擎同步交付负担，保留 `netstandard2.1` 零引擎引用核心层以换取毫秒级 `dotnet test` 与 AI 零编辑器迭代 |
| 开放式卡带与模块注册 | 新增玩法通过 `IGameplayCartridgeRegistry`（`GameplayCartridgeId`）注册，外围切片支持 `IFrameworkModule`，无需修改核心枚举或宿主 |
| 异步端口 + Unity 引擎辅助 | 字节级异步走 `IAsyncAssetLoader` / `IAsyncBinaryTableLoader`，Unity 对象加载/实例化走 `IUnityAssetProvider`，向量转换走 `UnityMathExtensions` |
| 零 GC 实时管线 & CQE 退订 | `Span<T>` 端口 + 预分配槽位 + 零分配 `ICqeBus.Unsubscribe` / `CqeEventSubscription<TEvent>`；连续 `Step()` 零堆增量 |
| 视图与配置表双生成链 | `*.bindings.json` → View 代码生成；`tables/*.json` → Luban `.bin` + `tablegen --gen-code` 生成 `Tb*Reader.g.cs`（共用 `BinaryTableReader`） |
| 演示场景脚本化 + 真实玩法兼容 Prefab | 早期多品类演示场景通过 `generate-scenes.ps1` 自动化生成以便无人值守验证；真实商业玩法（如扫雷）直接使用美术 Prefab 与正常 Unity 场景工作流，不强制代码拼场景 |

## 五、文档索引

| 文档 | 内容 |
|---|---|
| [Doc/01 总体架构设计总纲](Doc/01_AIFramework总体架构设计总纲.md) | 分层、拓扑、红线 |
| [Doc/02 切片工程规范与验证流](Doc/02_AI切片工程规范与验证流.md) | 目录树、CONTRACT 模板、验证流水线与已知边界 |
| [Doc/06 玩法卡带索引](Doc/06_玩法卡带索引.md) | 卡带 / 切片 / 场景对照表与"再加一个玩法"清单 |
| [Doc/07 HybridCLR 接入方案](Doc/07_HybridCLR接入方案.md) | 热更边界、接入步骤、验证清单、风险 |
| [Doc/ROADMAP](Doc/ROADMAP.md) | 分层无限队列与每轮里程碑 |
| [Doc/08 当前状态与验证证据](Doc/08_当前状态与验证证据.md) | 怎么自己复跑出证据，以及已知未验证项 |
| [Doc/09 玩法目录归并方案](Doc/09_玩法目录归并方案.md) | 玩法跨 4 层的同名镜像目录方案、为什么不合并程序集、两处 Core 越界整改与执行结果 |

## 六、已知边界（诚实记录）

- **Unity 观感未人眼验收**：脚本生成演示场景使用默认字体与基础布局，中文/符号字形是否缺字需真机确认。
- **Unity 音频听感待验收**。自动化测试检查音频采样和播放请求，仍需在目标设备确认听感。
- **远端校验端口未接真实 HTTP**：`IMatchValidator` 的 HTTP 未接线，Unity 侧远端一律返回 `Unavailable`。
- **平台验证范围**。当前构建工具面向 Windows IL2CPP，移动端与正式 CDN 需单独验收。母包与补丁构建命令、资源目录和寻址规则见 [Doc/07](Doc/07_HybridCLR接入方案.md)。
- **云存档未接真实 HTTP**：`ICloudSaveService` 与合并策略已完成并有覆盖测试，但 Unity 侧是离线模拟（`persistentDataPath/cloudsaves` 文件镜像），远端接口未接线。
- **帧耗时基线是"整帧间隔"**，不是"本组件耗时"；`GC.GetAllocatedBytesForCurrentThread` 在 IL2CPP 上待真机确认。
