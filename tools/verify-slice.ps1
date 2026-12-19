<#
.SYNOPSIS
    按切片运行有实际命中数的无头测试。公共代码、未知影响和引擎变更扩大验收。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][Alias('Path','Symbol')][string]$Id,
    [switch]$Full,
    [switch]$Unity
)
$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
function Invoke-SliceTests {
    param([string]$Project, [string]$Filter, [string[]]$RequiredNamespaces = @())
    $output = Join-Path $results "$Project.trx"
    dotnet test "tests/$Project/$Project.csproj" --filter $Filter -v q --nologo --results-directory $results --logger "trx;LogFileName=$Project.trx"
    $code = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $output)) { throw "测试未生成报告 $output" }
    [xml]$report = Get-Content -LiteralPath $output -Raw
    $counts = $report.TestRun.ResultSummary.Counters
    $runs = @($report.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -in 'Passed','Failed' })
    foreach ($run in $runs) { Write-Host "$($run.outcome) $($run.testName) $($run.duration)" }
    if ($code -or [int]$counts.failed -or [int]$counts.executed -lt 1 -or !$runs.Count) {
        throw "测试失败或零命中，查看堆栈与失败文件 $output"
    }
    foreach ($ns in $RequiredNamespaces) {
        if (!($runs | Where-Object { $_.testName.StartsWith($ns, [StringComparison]::Ordinal) })) {
            throw "测试零命中 $ns $output"
        }
    }
    Write-Host "实际执行 $($counts.executed) 例，报告 $output"
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $info = & "$PSScriptRoot/slice-inspect.ps1" -Id $Id | ConvertFrom-Json
    $slice = $info.Slice
    $results = Join-Path (Get-Location) "artifacts/slices/$($slice.Id)/$([guid]::NewGuid().ToString('N'))"
    $changed = @()
    if (Test-Path .git) {
        $changed += git -c core.quotepath=false diff --name-only HEAD --
        if ($LASTEXITCODE) { throw '无法读取变更范围' }
        $changed += git -c core.quotepath=false ls-files --others --exclude-standard
        if ($LASTEXITCODE) { throw '无法读取新增文件' }
    } else { $Full = $true; Write-Host '无 Git 变更信息，扩大到离线全量。' }
    if ($changed -match '^(unity/|src/Adapters/AIFramework\.(Adapters\.Unity|Boot\.AOT)/|.*\.prefab$)') {
        $Unity = $true
        Write-Host '涉及 Unity 代码或资源，扩大到场景和引擎测试。'
    }
    if ($info.Unknown.Count -or ($slice.Tests -notmatch '^tests/AIFramework.Features.Tests/Feature\.') -or
        ($changed -match '^(src/AIFramework\.(Contracts|Core|Kernel\.|Analyzer)|src/Adapters/|tools/|tests/AIFramework.Features.Tests/Fakes/|Directory\.Build)')) {
        $Full = $true
        Write-Host "共享实现、额外测试或未解析消息，扩大到离线全量。$($info.Unknown -join ', ')"
    }
    if ($changed -match '^tables/' -and ($changed -match '^tables/' | Where-Object { $_ -notin $slice.Data })) {
        Write-Host '涉及本切片之外的配置表，扩大到离线全量。'
        $Full = $true
    }
    $ids = @($slice.Id) + @($slice.Consumers) + @($slice.Producers)
    if ($ids.Count -gt 1) { Write-Host "按 CQE 生产与消费关系覆盖 $($ids -join ', ')" }
    $namespaces = @($ids | ForEach-Object { "AIFramework.Features.Tests.$_." })
    $filter = ($namespaces | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
    Invoke-SliceTests 'AIFramework.Features.Tests' $filter $namespaces
    if ($slice.Realtime) {
        Write-Host '实时玩法追加固定帧、仲裁、回放及预热后 1000 帧零分配测试。'
        Invoke-SliceTests 'AIFramework.Core.Tests' 'FullyQualifiedName~BattleWorld|FullyQualifiedName~Replay'
    }
    if ($Full -or $Unity) {
        pwsh -NoProfile -NonInteractive -File tools/verify-all.ps1 -Unity:$Unity
        if ($LASTEXITCODE) { throw '扩大验收失败' }
    } else {
        if ($slice.Data -match '\.bindings\.json$') {
            dotnet run --project tools/viewgen -- --all
            if ($LASTEXITCODE) { throw 'UI 绑定不一致' }
        }
        if ($slice.Data -match '^tables/') {
            dotnet run --project tools/tablegen -- --check-code
            if ($LASTEXITCODE) { throw '表读取器不一致' }
            pwsh -NoProfile -NonInteractive -File tools/export-tables.ps1 -Check
            if ($LASTEXITCODE) { throw '配置数据不一致' }
        }
    }
    Write-Host "通过 $($slice.Id)，耗时 $($timer.Elapsed)。"
} finally { Pop-Location }
