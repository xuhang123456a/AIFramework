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
function Test-AssetsFresh {
    param([string]$Project)
    $assetsPath = "artifacts/obj/$Project/project.assets.json"
    if (!(Test-Path -LiteralPath $assetsPath -PathType Leaf)) { return $false }
    $assetsTime = (Get-Item -LiteralPath $assetsPath).LastWriteTimeUtc
    foreach ($rootFile in @('Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'nuget.config', 'NuGet.Config', 'AIFramework.Pure.sln')) {
        if ((Test-Path -LiteralPath $rootFile -PathType Leaf) -and ((Get-Item -LiteralPath $rootFile).LastWriteTimeUtc -gt $assetsTime)) {
            return $false
        }
    }
    $newerProj = Get-ChildItem -Path @('src', 'tests') -Recurse -File -Filter '*.csproj' -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTimeUtc -gt $assetsTime } |
        Select-Object -First 1
    return $null -eq $newerProj
}

function Invoke-SliceTests {
    param([string]$Project, [string]$Filter, [string[]]$RequiredNamespaces = @())
    $output = Join-Path $results "$Project.trx"
    $testArgs = @('test', "tests/$Project/$Project.csproj", '--filter', $Filter, '-v', 'q', '--nologo', '--results-directory', $results, '--logger', "trx;LogFileName=$Project.trx")
    if (Test-AssetsFresh $Project) {
        $testArgs += '--no-restore'
    }
    & dotnet @testArgs
    $code = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $output)) { throw "测试未生成报告 $output" }
    [xml]$report = Get-Content -LiteralPath $output -Raw
    $counts = $report.TestRun.ResultSummary.Counters
    $all = @($report.TestRun.Results.UnitTestResult)
    $runs = @($all | Where-Object { $_.outcome -in 'Passed','Failed' })
    foreach ($run in $runs) { Write-Host "$($run.outcome) $($run.testName) $($run.duration)" }
    if ($code -or [int]$counts.failed -or [int]$counts.executed -lt 1 -or !$runs.Count) {
        throw "测试失败或零命中，查看堆栈与失败文件 $output"
    }
    $notExecuted = @($all | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Skipped' })
    if ($notExecuted.Count -or [int]$counts.notExecuted -or [int]$counts.inconclusive) {
        throw "测试存在未执行或跳过项（$($notExecuted.Count) 条），禁止绕过，查看 $output"
    }
    foreach ($ns in $RequiredNamespaces) {
        $passed = @($runs | Where-Object { $_.outcome -eq 'Passed' -and $_.testName.StartsWith($ns, [StringComparison]::Ordinal) })
        if ($passed.Count -lt 3) {
            throw "测试通过数不足 $ns：$($passed.Count) < 3，报告 $output"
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
        $changed += @(git -c core.quotepath=false diff --name-only HEAD -- | ForEach-Object { $_ -replace '\\', '/' })
        if ($LASTEXITCODE) { throw '无法读取变更范围' }
        $changed += @(git -c core.quotepath=false ls-files --others --exclude-standard | ForEach-Object { $_ -replace '\\', '/' })
        if ($LASTEXITCODE) { throw '无法读取新增文件' }
    } else { $Full = $true; Write-Host '无 Git 变更信息，扩大到离线全量。' }
    $changed = @($changed | Where-Object { $_ } | Sort-Object -Unique)
    if ($changed -match '^(unity/|src/Adapters/AIFramework\.(Adapters\.Unity|Boot\.AOT)/|.*\.prefab$)') {
        $Unity = $true
        Write-Host '涉及 Unity 代码或资源，扩大到场景和引擎测试。'
    }
    # 本切片自己的注册 JSON（命中 `$slice.Assembly`）留在局部验收；其余 src/Adapters 改动扩圈。
    $adapterOutside = @($changed | Where-Object { $_ -match '^src/Adapters/' -and $_ -notin @($slice.Assembly) })
    $foreignFeature = @($changed | Where-Object {
        $_ -match '^src/AIFramework\.Features/Interactions/' -or
        $_ -match '^tests/AIFramework\.Features\.Tests/Interactions/' -or
        ($_ -match '^src/AIFramework\.Features/(Feature\.[^/]+)/' -and $Matches[1] -ne "Feature.$($slice.Id)") -or
        ($_ -match '^tests/[^/]+/(Feature\.[^/]+)/' -and $Matches[1] -ne "Feature.$($slice.Id)")
    })
    if ($info.Unknown.Count -or ($slice.Tests -notmatch '^tests/AIFramework.Features.Tests/Feature\.') -or $adapterOutside.Count -or $foreignFeature.Count -or
        ($changed -match '^(src/AIFramework\.(Contracts|Core|Kernel\.|Analyzer)|tools/|tests/AIFramework.Features.Tests/Fakes/|Directory\.Build)')) {
        $Full = $true
        Write-Host "共享实现、额外测试、其他切片改动或未解析消息，扩大到离线全量。$($info.Unknown -join ', ')"
        if ($adapterOutside.Count) { Write-Host "其他适配层改动：$($adapterOutside -join ', ')" }
        if ($foreignFeature.Count) { Write-Host "其他切片或交互目录改动：$($foreignFeature -join ', ')" }
    }
    $tableOutside = @($changed | Where-Object { $_ -match '^tables/' -and $_ -notin @($slice.Data) })
    if ($tableOutside.Count) {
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
