<#
.SYNOPSIS
    生成一个标准 AIFramework 业务切片骨架（Meta / Skill / Session 三种模板）。

.DESCRIPTION
    在 src/AIFramework.Features/Feature.<Name>/ 下生成带正确命名空间的模板文件与精简 CONTRACT.md，
    并在 tests/AIFramework.Features.Tests/Feature.<Name>/ 下生成对应的无头单测模板（含 3 个用例槽位）。
    禁止手工新建切片目录，一律走本脚本，避免命名空间拼错导致 Analyzer 漏检。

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

    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$sliceDir = Join-Path $repoRoot "src/AIFramework.Features/Feature.$Name"
$testDir = Join-Path $repoRoot "tests/AIFramework.Features.Tests/Feature.$Name"

if ($Name -in 'Interactions','Tests','Fakes') { throw "保留名称 $Name" }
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

```powershell
pwsh tools/verify-slice.ps1 -Id $Name
```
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

Write-Utf8 -Path (Join-Path $testDir "${Name}Tests.cs") -Content $test

Write-Host ''
Write-Host "切片已生成：$Type"
Write-Host "  实现：$sliceDir"
Write-Host "  测试：$testDir"
Write-Host '下一步：填写 CONTRACT.md 契约 → 只在上述两个目录内写代码 → 补齐至少 3 条真实测试 → 跑 CONTRACT.md 里的验收命令。'
