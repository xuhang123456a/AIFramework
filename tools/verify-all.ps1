<#
.SYNOPSIS
    一条命令跑完 AIFramework 的验证流水线（14 组闸门 + 切片归属/注册检查）。

.DESCRIPTION
    按"越靠后越贵、越接近真机"的顺序执行，任一闸门失败立即停止并打印失败层：

      1/14  语言层：dotnet build（0 警告 0 错误）
            切片归属、依赖索引与双宿主注册一致性（slicetool check）
      2/14  纯逻辑测试：dotnet test（含 TRX 逐切片命中校验）
      3/14  生成物一致性：viewgen --all
      4/14  配置表读取器一致性：tablegen --check-code
      5/14  配置表一致性：Luban 导出比对
      6/14  数值体检：tablecheck
      7/14  本地化完整性：loccheck
      8/14  运营排期：opcheck
      9/14  波次节奏：wavecheck --check
     10/14  本地化转换：locconvert --check
     11/14  技能表：skillcheck --check
     12/14  埋点契约：analyticscheck --check
     13/14  适配层形状：check-adapter-compile
     14/14a 真 Unity：场景生成 + 装配校验（需 -Unity，结果回写来源工程）
     14/14b 真 Unity：EditMode 测试（需 -Unity 且未指定 -SkipUnityTests）
     14/14c 真 Unity：PlayMode 测试（需 -Unity 且未指定 -SkipUnityTests）

    第 14 组跑在临时副本工程里（robocopy /MIR + 保留 Library），场景生成结果会回写来源工程。
    用户开着 Unity 编辑器时也能跑，但**单机同一时间只应有一个 Unity batchmode**。

.NOTES
    - 默认只跑离线闸门（第 1～13 组）；发布或涉及 Unity 改动时加 `-Unity`。
    - 依赖已安装的 Unity 6000.3.21f1（可用 -UnityPath 覆盖）。

.EXAMPLE
    pwsh tools/verify-all.ps1
    pwsh tools/verify-all.ps1 -Unity
    pwsh tools/verify-all.ps1 -Unity -SkipUnityTests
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

Invoke-Gate -Name '1/14 语言层：dotnet build' -Action {
    dotnet build AIFramework.Pure.sln -v q --nologo
}

Invoke-Gate -Name '切片归属、依赖索引与双宿主注册一致性' -Action {
    dotnet run --project tools/slicetool -- check
}

Invoke-Gate -Name '2/14 纯逻辑测试：dotnet test' -Action {
    $reportName = "slices-$([guid]::NewGuid().ToString('N')).trx"
    dotnet test AIFramework.Pure.sln -v q --nologo --logger "trx;LogFileName=$reportName"
    if ($LASTEXITCODE) { throw '无头测试未通过' }
    $reportFiles = @(Get-ChildItem -Path tests -Recurse -Filter $reportName -File | Sort-Object FullName)
    if ($reportFiles.Count -eq 0) { throw "未找到任何 TRX 测试报告：$reportName" }
    $featuresPassed = $null
    foreach ($file in $reportFiles) {
        [xml]$report = Get-Content -LiteralPath $file.FullName -Raw
        $trxResults = @($report.TestRun.Results.UnitTestResult)
        $counts = $report.TestRun.ResultSummary.Counters
        $badOutcomes = @($trxResults | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Skipped' -or $_.outcome -eq 'Inconclusive' -or $_.outcome -eq 'Failed' })
        if ($badOutcomes.Count -or [int]$counts.failed -or [int]$counts.notExecuted -or [int]$counts.inconclusive -or [int]$counts.error -or [int]$counts.aborted) {
            throw "存在失败、未执行或跳过用例（$($badOutcomes.Count) 条），查看 $($file.FullName)"
        }
        if ($file.FullName.Replace('\', '/') -like '*/tests/AIFramework.Features.Tests/TestResults/*') {
            $featuresPassed = @($trxResults | Where-Object outcome -eq 'Passed')
        }
    }
    if ($null -eq $featuresPassed) { throw "缺少 Features 测试报告：$reportName" }
    foreach ($slice in (Get-Content artifacts/slices/index.json -Raw | ConvertFrom-Json)) {
        $prefix = "AIFramework.Features.Tests.$($slice.Id)."
        $slicePassed = @($featuresPassed | Where-Object { $_.testName.StartsWith($prefix, [StringComparison]::Ordinal) })
        if ($slicePassed.Count -lt 3) {
            throw "切片通过用例不足 $prefix：$($slicePassed.Count) < 3"
        }
    }
}

Invoke-Gate -Name '3/14 生成物一致性：viewgen --all' -Action {
    dotnet run --project tools/viewgen/ViewGen.csproj -- --all
}

Invoke-Gate -Name '4/14 配置表读取器一致性：tablegen --check-code' -Action {
    dotnet run --project tools/tablegen/TableGen.csproj -- --check-code
}

Invoke-Gate -Name '5/14 配置表一致性：Luban 导出比对' -Action {
    pwsh -NoProfile -File tools/export-tables.ps1 -Check
}

Invoke-Gate -Name '6/14 数值体检：tablecheck' -Action {
    dotnet run --project tools/tablecheck/TableCheck.csproj -- --tables tables
}

Invoke-Gate -Name '7/14 本地化完整性：loccheck' -Action {
    dotnet run --project tools/loccheck/LocCheck.csproj -- --tables tables
}

Invoke-Gate -Name '8/14 运营排期：opcheck' -Action {
    dotnet run --project tools/opcheck/OpCheck.csproj -- --tables tables
}

Invoke-Gate -Name '9/14 波次节奏：wavecheck --check' -Action {
    dotnet run --project tools/wavecheck/WaveCheck.csproj -- --tables tables --check
}

Invoke-Gate -Name '10/14 本地化转换：locconvert --check' -Action {
    dotnet run --project tools/locconvert/LocConvert.csproj -- --tables tables --check
}

Invoke-Gate -Name '11/14 技能表：skillcheck --check' -Action {
    dotnet run --project tools/skillcheck/SkillCheck.csproj -- --tables tables --check
}

Invoke-Gate -Name '12/14 埋点契约：analyticscheck --check' -Action {
    dotnet run --project tools/analyticscheck/AnalyticsCheck.csproj -- --repo . --check
}

Invoke-Gate -Name '13/14 适配层形状：check-adapter-compile' -Action {
    pwsh -NoProfile -File unity/tools/check-adapter-compile.ps1
}

if ($Unity) {
    if (-not (Test-Path $UnityPath)) {
        throw ("找不到 Unity 可执行文件：{0}（用 -UnityPath 指定）" -f $UnityPath)
    }

    Invoke-Gate -Name '14/14a 真 Unity：场景生成 + 装配校验' -Action {
        pwsh -NoProfile -File unity/tools/generate-scenes.ps1 -UnityPath $UnityPath
    }

    if (-not $SkipUnityTests) {
        Invoke-Gate -Name '14/14b 真 Unity：EditMode 测试' -Action {
            pwsh -NoProfile -File unity/tools/run-unity-tests.ps1 -UnityPath $UnityPath -TestPlatform EditMode
        }

        Invoke-Gate -Name '14/14c 真 Unity：PlayMode 测试' -Action {
            pwsh -NoProfile -File unity/tools/run-unity-tests.ps1 -UnityPath $UnityPath -TestPlatform PlayMode
        }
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
