<#
.SYNOPSIS
    一条命令跑完 AIFramework 底座验证流水线（6 组铁闸）。

.DESCRIPTION
    按"越靠后越贵、越接近真机"的顺序执行，任一闸门失败立即停止：

      1/6 语言层：dotnet build（0 警告 0 错误，含 AIFramework.Analyzer 编译守卫）
      2/6 文档断链与工具检查：slicetool check-links
      3/6 纯逻辑与架构守卫测试：dotnet test（ArchTests + Analyzer 反例 + ExternalSliceToolTests + Core.Tests + TableGenTests）
      4/6 适配层形状：check-adapter-compile（Boot.AOT 零业务隔离 / IL2CPP / Boot.Editor / Unity.Core / Probe）
      5/6 真 Unity：EditMode 测试（需 -Unity 且未指定 -SkipUnityTests）
      6/6 真 Unity：PlayMode 测试（需 -Unity 且未指定 -SkipUnityTests）

.EXAMPLE
    pwsh tools/verify-all.ps1
    pwsh tools/verify-all.ps1 -Unity
#>
[CmdletBinding()]
param(
    [switch]$Unity,
    [switch]$SkipUnityTests,
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$results = New-Object System.Collections.Generic.List[string]
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

function Invoke-Gate {
    param(
        [string]$Name,
        [scriptblock]$Action
    )

    Write-Host ''
    Write-Host ("=== {0} ===" -f $Name) -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw ("闸门失败：{0}（退出码 {1}）" -f $Name, $LASTEXITCODE)
    }

    $results.Add("OK   " + $Name)
}

Invoke-Gate -Name '1/6 语言层：dotnet build' -Action {
    dotnet build AIFramework.Pure.sln -v q --nologo
}

Invoke-Gate -Name '2/6 文档断链检查：slicetool check-links' -Action {
    dotnet run --project tools/slicetool -- check-links
}

Invoke-Gate -Name '3/6 纯逻辑与架构守卫测试：dotnet test' -Action {
    $reportName = "base-$([guid]::NewGuid().ToString('N')).trx"
    dotnet test AIFramework.Pure.sln -v q --nologo --logger "trx;LogFileName=$reportName"
    if ($LASTEXITCODE) { throw '无头测试未通过' }
    $reportFiles = @(Get-ChildItem -Path tests -Recurse -Filter $reportName -File | Sort-Object FullName)
    if ($reportFiles.Count -eq 0) { throw "未找到任何 TRX 测试报告：$reportName" }
    $totalPassed = 0
    foreach ($file in $reportFiles) {
        [xml]$report = Get-Content -LiteralPath $file.FullName -Raw
        $trxResults = @($report.TestRun.Results.UnitTestResult)
        $counts = $report.TestRun.ResultSummary.Counters
        $badOutcomes = @($trxResults | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Skipped' -or $_.outcome -eq 'Inconclusive' -or $_.outcome -eq 'Failed' })
        if ($badOutcomes.Count -or [int]$counts.failed -or [int]$counts.notExecuted -or [int]$counts.inconclusive -or [int]$counts.error -or [int]$counts.aborted) {
            throw "存在失败、未执行或跳过用例（$($badOutcomes.Count) 条），查看 $($file.FullName)"
        }
        $totalPassed += [int]$counts.passed
    }
    if ($totalPassed -le 0) { throw '未命中任何测试用例' }
    Write-Host ("TRX 汇总通过：{0} 条（{1} 份报告，0 失败 0 跳过）" -f $totalPassed, $reportFiles.Count)
}

Invoke-Gate -Name '4/6 适配层形状：check-adapter-compile' -Action {
    pwsh -NoProfile -File unity/tools/check-adapter-compile.ps1
}

if ($Unity -and -not $SkipUnityTests) {
    if (-not (Test-Path $UnityPath)) {
        throw ("找不到 Unity 可执行文件：{0}（用 -UnityPath 指定）" -f $UnityPath)
    }

    Invoke-Gate -Name '5/6 真 Unity：EditMode 测试' -Action {
        pwsh -NoProfile -File unity/tools/run-unity-tests.ps1 -UnityPath $UnityPath -TestPlatform EditMode
    }

    Invoke-Gate -Name '6/6 真 Unity：PlayMode 测试' -Action {
        pwsh -NoProfile -File unity/tools/run-unity-tests.ps1 -UnityPath $UnityPath -TestPlatform PlayMode
    }
}

$stopwatch.Stop()

Write-Host ''
Write-Host '================ 验证结果 ================' -ForegroundColor Green
foreach ($line in $results) {
    Write-Host ("  " + $line) -ForegroundColor Green
}

Write-Host ("  总耗时：{0:N1} 秒" -f $stopwatch.Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host '全部闸门通过。' -ForegroundColor Green
