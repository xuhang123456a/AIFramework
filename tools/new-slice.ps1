<#
.SYNOPSIS
    生成一个标准 AIFramework 业务切片骨架（Meta / Skill / Session 三种模板）。

.DESCRIPTION
    在 src/AIFramework.Features/Feature.<Name>/ 下生成带正确命名空间的模板文件与精简 CONTRACT.md，
    并在 tests/AIFramework.Features.Tests/Feature.<Name>/ 下生成对应的无头单测模板（含 3 个用例槽位）。
    禁止手工新建切片目录，一律走本脚本，避免命名空间拼错导致 Analyzer 漏检。

.PARAMETER RegisterProvider
    仅用于 Session。生成双宿主 Provider 注册声明、会话工厂与开局边界测试，不覆盖既有注册。

.PARAMETER Name
    切片名（Domain），只允许字母、数字与下划线，例如 DailySignIn、HeroC_Shield、BuildSim。

.PARAMETER Type
    Meta = 元玩法切片（State + Handler）；Skill = 强实时技能切片（Intent 驱动）；
    Session = 非战斗/持续行为会话切片（IGameplaySession + IGameplayStepContract，零战斗结果）。

.PARAMETER Force
    目标目录已存在时覆盖生成（默认拒绝并报错）。

.EXAMPLE
    pwsh tools/new-slice.ps1 -Name DailySignIn -Type Meta

.EXAMPLE
    pwsh tools/new-slice.ps1 -Name HeroD_Spear -Type Skill

.EXAMPLE
    pwsh tools/new-slice.ps1 -Name CampBuilder -Type Session
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]*$')]
    [string]$Name,

    [Parameter(Mandatory = $true)]
    [ValidateSet('Meta', 'Skill', 'Session')]
    [string]$Type,

    [switch]$Force,
    [switch]$RegisterProvider
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$sliceDir = Join-Path $repoRoot "src/AIFramework.Features/Feature.$Name"
$testDir = Join-Path $repoRoot "tests/AIFramework.Features.Tests/Feature.$Name"

if ($Name -in 'Interactions','Tests','Fakes') { throw "保留名称 $Name" }
if ($RegisterProvider) {
    if ($Type -ne 'Session') { throw '只有 Session 模板支持 -RegisterProvider。' }
    $registrationDir = Join-Path $repoRoot 'src/Adapters/Registrations'
    $registrationPath = Join-Path $registrationDir "$Name.json"
    if (Get-ChildItem -LiteralPath $registrationDir -Filter '*.json' | Where-Object { $_.BaseName -eq $Name }) {
        throw "注册 ID 已存在：$Name。请换用独立 ID，-Force 不覆盖公共注册。"
    }
}
if (((Test-Path $sliceDir) -or (Test-Path $testDir)) -and -not $Force) {
    throw "切片目录已存在：$sliceDir（如需覆盖请加 -Force）"
}

function Write-Utf8 {
    param([string]$Path, [string]$Content)
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Set-Content -LiteralPath $Path -Value $Content -Encoding utf8NoBOM
    # 业务代码同时由 Unity 作为本地包导入。只给新增文件分配 GUID，-Force 时保留旧引用。
    if ($dir -eq $sliceDir) {
        foreach ($asset in @($dir, $Path)) {
            if (!(Test-Path -LiteralPath "$asset.meta")) {
                $meta = @('fileFormatVersion: 2', "guid: $([guid]::NewGuid().ToString('N'))")
                if ($asset -eq $dir) { $meta += 'folderAsset: yes' }
                Set-Content -LiteralPath "$asset.meta" -Value $meta -Encoding utf8NoBOM
            }
        }
    }
    Write-Host "  + $Path"
}

$ns = "AIFramework.Features.$Name"

$contract = @"
# Feature.$Name 切片边界契约

## 1. 职责定位

- 说明本切片负责的行为与不负责的外部职责。
- 说明本切片写入的状态及其初始化、重置和释放时机。

## 2. 跨模块契约依赖

- 列出处理的命令、查询、事件、会话或只读阶段视图。
- 列出发出的命令、事件或意图，写明失败时哪些状态保持原值。
- 涉及背包扣款/发奖时声明通过 ``IInventoryTransaction`` 与 ``OperationId`` 提交。

## 3. 禁止事项

- 遵守 [AGENTS.md](../../../AGENTS.md) 强制边界与 [C# 编码规范](../../../Doc/02_CSharp编码规范.md)。
- 补充本切片特有的业务禁区（禁止重复抄写全局分析器条款）。

## 4. 验收命令

覆盖 1 条正常路径与至少 2 条边界反例（禁止 ``Skip`` 与恒真断言）：

``````powershell
pwsh tools/verify-slice.ps1 -Id $Name
``````
"@

if ($Type -eq 'Meta') {
    $state = @"
#nullable enable
namespace $ns
{
    /// <summary>本切片专属纯数据状态：只有字段，没有行为，可序列化。</summary>
    public sealed class ${Name}State
    {
        /// <summary>示例字段，按业务替换。</summary>
        public int Count { get; internal set; }
    }
}
"@

    $handler = @"
#nullable enable
using System;
using AIFramework.Contracts.Cqe;

namespace $ns
{
    /// <summary>本切片核心业务规则：只收发 CQE，不碰存储与 UI 控件。</summary>
    public sealed class ${Name}Handler
    {
        private readonly ICqeBus _bus;

        public ${Name}Handler(ICqeBus bus)
        {
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        }

        public ICqeBus Bus => _bus;

        public ${Name}State Snapshot { get; } = new ${Name}State();
    }
}
"@

    Write-Utf8 -Path (Join-Path $sliceDir 'CONTRACT.md') -Content $contract
    Write-Utf8 -Path (Join-Path $sliceDir "${Name}State.cs") -Content $state
    Write-Utf8 -Path (Join-Path $sliceDir "${Name}Handler.cs") -Content $handler
}
elseif ($Type -eq 'Skill') {
    $steps = @"
#nullable enable
using AIFramework.Contracts.Gameplay;

namespace $ns
{
    /// <summary>
    /// 强实时技能切片：只认句柄、标签与意图，禁止出现任何具体英雄类型判断。
    /// </summary>
    public sealed class ${Name}Steps : ISkillInteractionPhase
    {
        public void Execute(in PhaseContext context, IIntentWriter writer)
        {
            // 1. 用 context.Spatial.QueryProjectilesCircle(..., Span<ProjectileHandle>) 零分配取周边飞行物
            // 2. 读 context.Projectiles.TryGetProjectile 拿只读视图
            // 3. 按 GameplayTag 仲裁，向 writer.Submit(...) 提交意图
        }
    }
}
"@

    Write-Utf8 -Path (Join-Path $sliceDir 'CONTRACT.md') -Content $contract
    Write-Utf8 -Path (Join-Path $sliceDir "${Name}Steps.cs") -Content $steps
}
else {
    $session = @"
#nullable enable
using System;
using AIFramework.Contracts.Gameplay;

namespace $ns
{
    /// <summary>
    /// 非战斗/持续行为会话切片：实现通用会话与可变步长契约，结算不伪造 CombatOutcome。
    /// </summary>
    public sealed class ${Name}Session : IGameplaySession, IGameplayStepContract
    {
        private readonly GameSessionId _sessionId;
        private readonly GameplayCartridgeId _cartridgeId;
        private int _stepCount;
        private bool _collected;

        public ${Name}Session(
            in GameplayInitData init,
            GameSessionId sessionId = default,
            GameplayCartridgeId cartridgeId = default)
        {
            LevelId = init.LevelId;
            _sessionId = sessionId;
            _cartridgeId = cartridgeId.IsValid ? cartridgeId : new GameplayCartridgeId("$Name");
        }

        public int LevelId { get; }

        public GameplayStepMode StepMode => GameplayStepMode.Variable;

        public float FixedDeltaSeconds => 0f;

        public bool IsFinished { get; private set; }

        public void Step(float deltaSeconds)
        {
            if (deltaSeconds < 0f || float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "步长必须为非负有限数。");
            }

            if (IsFinished)
            {
                return;
            }

            _stepCount++;
        }

        public void Complete()
        {
            IsFinished = true;
        }

        public GameplayResult CollectResult()
        {
            if (!IsFinished || _collected)
            {
                throw new InvalidOperationException("会话未结束或已结算。");
            }

            _collected = true;
            return new GameplayResult(_sessionId, _cartridgeId, isVictory: true, _stepCount);
        }
    }
}
"@

    if ($RegisterProvider) {
        $contract = @"
# Feature.$Name 切片边界契约

## 1. 职责定位

可变步长会话。每局独立记录步数，显式 Complete 后允许收取一次结果。当前骨架不包含具体玩法判定，接入时同步替换完成条件与测试。

## 2. 跨模块契约依赖

通过 IGameplayCartridgeProvider 接收 GameplaySessionRequest。只接受 $Name 和空载荷，原样传递会话与卡带身份。错误请求抛 ArgumentException，不创建会话。

## 3. 禁止事项

不得缩窄会话 ID、伪造战斗结果或允许未完成及重复结算。拒绝负数及非有限步长，完成后不再累计步数。

## 4. 验收命令

覆盖身份透传、结算所有权、错误卡带和载荷。新增业务规则需补充对应反例。

    pwsh tools/verify-slice.ps1 -Id $Name
"@
        $session += @"

namespace $ns
{
    public sealed class ${Name}Provider : IGameplayCartridgeProvider
    {
        public GameplayCartridgeId Id => new GameplayCartridgeId("$Name");

        public IGameplaySession Create(in GameplaySessionRequest request)
        {
            if (request.CartridgeId != Id || request.Payload != null)
                throw new ArgumentException("卡带 $Name 的标识或开局载荷无效。", nameof(request));

            return new ${Name}Session(request.Init, request.SessionId, request.CartridgeId);
        }
    }
}
"@
        $registration = [ordered]@{ Id = $Name; Kind = 'Provider'; Type = "$ns.${Name}Provider"; Slice = $Name }
        Write-Utf8 -Path $registrationPath -Content ($registration | ConvertTo-Json)
    }
    Write-Utf8 -Path (Join-Path $sliceDir 'CONTRACT.md') -Content $contract
    Write-Utf8 -Path (Join-Path $sliceDir "${Name}Session.cs") -Content $session
}

$test = @"
using Xunit;

namespace AIFramework.Features.Tests.$Name
{
    public sealed class ${Name}Tests
    {
        [Fact]
        public void NormalPath() => throw new System.NotImplementedException("SLICE_TODO 填写真实行为断言");

        [Fact]
        public void BoundaryOne() => throw new System.NotImplementedException("SLICE_TODO 填写真实行为断言");

        [Fact]
        public void BoundaryTwo() => throw new System.NotImplementedException("SLICE_TODO 填写真实行为断言");
    }
}
"@

if ($RegisterProvider) {
    $test = @"
using System;
using AIFramework.Contracts.Gameplay;
using $ns;
using Xunit;

namespace AIFramework.Features.Tests.$Name
{
    public sealed class ${Name}Tests
    {
        [Fact]
        public void Provider_PreservesFullSessionIdentityAndCollectsOnce()
        {
            var provider = new ${Name}Provider();
            var id = new GameSessionId(0x100000001UL);
            var request = new GameplaySessionRequest(provider.Id, new GameplayInitData(1, 7, 2), sessionId: id);
            var session = Assert.IsType<${Name}Session>(provider.Create(request));
            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
            session.Step(1f);
            session.Complete();
            var result = session.CollectResult();
            Assert.Equal(id, result.SessionId);
            Assert.Equal(provider.Id, result.CartridgeId);
            Assert.Equal(1, result.StepCount);
            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
        }

        [Fact]
        public void Provider_RejectsForeignCartridge()
        {
            var provider = new ${Name}Provider();
            var request = new GameplaySessionRequest(new GameplayCartridgeId("$Name.Other"), new GameplayInitData(1, 7, 2));
            Assert.Throws<ArgumentException>(() => provider.Create(request));
        }

        [Fact]
        public void Provider_RejectsUnexpectedPayload()
        {
            var provider = new ${Name}Provider();
            var request = new GameplaySessionRequest(provider.Id, new GameplayInitData(1, 7, 2), new object());
            Assert.Throws<ArgumentException>(() => provider.Create(request));
        }
    }
}
"@
}
Write-Utf8 -Path (Join-Path $testDir "${Name}Tests.cs") -Content $test

Write-Host ''
Write-Host "切片已生成：$Type"
Write-Host "  实现：$sliceDir"
Write-Host "  测试：$testDir"
if ($RegisterProvider) { Write-Host '注册已声明，请运行 dotnet run --project tools/slicetool -- generate 重建双宿主。' }
Write-Host '下一步：填写 CONTRACT.md 契约 → 实现实际行为并补齐业务测试 → 跑 CONTRACT.md 里的验收命令。'
