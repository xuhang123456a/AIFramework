<#
.SYNOPSIS
    06B-1 自动化实证：在临时隔离副本里验证极薄切片并行装配、8 类故障注入矩阵与 1/10/100 合成切片扩展成本。

.DESCRIPTION
    所有合成切片、极薄夹具与故障注入都只在 $env:TEMP\aifw-06b-bench-<guid> 下的隔离副本里进行；
    主工作区只写本脚本与最终 Markdown 报告（-ReportPath）。脚本结束自动删除临时目录（-KeepTemp 保留便于排查）；
    绝不向主仓库写入任何玩法/假切片，也不执行任何 git 写操作（隔离副本内的 git 只服务副本自身）。

    模块：
      Parallel  3 个极薄无内容契约夹具（零 Contracts 改动）按 A→B→C 与 C→B→A 两种顺序装配，
                断言手写文件互斥、两端 Builtins.g.cs 逐字节一致、生成/检查/构建/测试全通过。
      Faults    8 类故障逐一注入、断言守卫命令退出码非 0 且输出含预期诊断关键字，随后还原。
      Scale     对每个 N（默认 1/10/100）生成 N 个合成切片，实测冷编译、热增量编译、单切片测试、
                slicetool check、$HotRuns 次 verify-slice 热增量（中位数/P95/min/max）与注册 JSON 改动不扩圈。

.PARAMETER Mode
    All（默认）= Parallel + Faults + Scale；也可单独跑 Parallel / Faults / Scale。

.PARAMETER ScaleCounts
    Scale 模块的合成切片数量列表，默认 1、10、100。

.PARAMETER HotRuns
    每个 N 下连续改动目标切片实现注释并运行 verify-slice 的采样次数（默认 10）。

.PARAMETER ReportPath
    Markdown 实测报告输出路径（相对主仓库根目录，默认 artifacts/reports/06B-scale-report.md）。

.PARAMETER KeepTemp
    结束后保留隔离副本目录，便于排查。

.EXAMPLE
    pwsh tools/verify-06b-scale.ps1 -Mode Parallel
    pwsh tools/verify-06b-scale.ps1 -Mode Scale -ScaleCounts 1,10 -HotRuns 5
    pwsh tools/verify-06b-scale.ps1 -KeepTemp
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'Parallel', 'Faults', 'Scale')]
    [string]$Mode = 'All',

    [string[]]$ScaleCounts = @('1', '10', '100'),

    [ValidateRange(1, 2147483647)]
    [int]$HotRuns = 10,

    [string]$ReportPath = 'artifacts/reports/06B-scale-report.md',

    [switch]$KeepTemp
)

$ErrorActionPreference = 'Stop'

# 兼容 pwsh -File 传入 "1,10,100" 或脚本内传入 @(1, 10, 100)，并严格拒绝非法片段。
$rawTokens = @($ScaleCounts | ForEach-Object { $_ -split '[,;\s]+' } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
if ($rawTokens.Count -eq 0) { throw 'ScaleCounts 至少需要一个正整数。' }
$parsedCounts = New-Object System.Collections.Generic.List[int]
foreach ($token in $rawTokens) {
    $parsed = 0
    if (-not [int]::TryParse($token, [ref]$parsed) -or $parsed -lt 1) {
        throw "ScaleCounts 包含非法值：'$token'（仅接受正整数）。"
    }
    $parsedCounts.Add($parsed)
}
$ScaleCounts = $parsedCounts.ToArray()

# 进程内统一 UTF-8，避免中文诊断在重定向输出里乱码。
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
# .NET 进程（dotnet / slicetool）在 Windows 上默认按控制台代码页输出中文诊断；子进程继承环境统一为 UTF-8。
$env:DOTNET_CLI_UI_LANGUAGE = 'en-US'
$env:DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION = 'true'

$mainRoot = Split-Path -Parent $PSScriptRoot
$benchGuid = [guid]::NewGuid().ToString('N').Substring(0, 8)
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "aifw-06b-bench-$benchGuid"
$logDir = "$tempRoot-logs"
$reportFull = if ([System.IO.Path]::IsPathRooted($ReportPath)) { $ReportPath } else { Join-Path $mainRoot $ReportPath }

$script:stepResults = New-Object System.Collections.Generic.List[object]
$script:checkResults = New-Object System.Collections.Generic.List[object]
$script:measurements = @{}
$script:parallelData = $null
$script:keepTempEffective = [bool]$KeepTemp
$script:copyRoot = $null
$script:failed = $false

$script:unityBuiltinsRel = 'src/Adapters/AIFramework.Adapters.Unity/Runtime/Builtins.g.cs'
$script:consoleBuiltinsRel = 'src/Adapters/AIFramework.Adapters.Console/Builtins.g.cs'

Write-Host "[06B] 主仓库：$mainRoot"
Write-Host "[06B] 隔离副本根：$tempRoot"

# ---------------------------------------------------------------------------------------------
# 通用辅助
# ---------------------------------------------------------------------------------------------

function Write-Utf8 {
    param([string]$Path, [string]$Content)
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Set-Content -LiteralPath $Path -Value $Content -Encoding utf8NoBOM -NoNewline
}

function Write-Meta {
    param([string]$AssetPath, [switch]$Folder)
    $raw = [guid]::NewGuid().ToString('N')
    $text = "fileFormatVersion: 2`nguid: $raw`n"
    if ($Folder) {
        $text += @"
folderAsset: yes
DefaultImporter:
  externalObjects: {}
  userData:
  assetBundleName:
  assetBundleVariant:
"@
    }
    Set-Content -LiteralPath "$AssetPath.meta" -Value $text -Encoding utf8NoBOM
}

function Get-FileSha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function ConvertTo-ArgText {
    param([string[]]$ArgList)
    $parts = foreach ($a in $ArgList) {
        if ($a -match '[\s"]') { '"' + ($a -replace '"', '\"') + '"' } else { $a }
    }
    return ($parts -join ' ')
}

# 运行外部命令并捕获输出；不因非 0 退出码抛异常，由调用方判定。
function Invoke-Capture {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory = (Get-Location).Path,
        [string]$LogName = '',
        [int]$TimeoutSeconds = 0
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FileName
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $psi.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false)
    # 子进程（dotnet / slicetool）在 Windows 上把中文写往 stderr 时按控制台代码页编码（非 UTF-8），
    # 原样读回会乱码导致关键字匹配失败；通过 cmd chcp 65001 统一切换子进程控制台代码页为 UTF-8。
    $effectiveFile = $FileName
    $effectiveArgs = ConvertTo-ArgText $ArgumentList
    if ($IsWindows) {
        $psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US"
        $psi.Environment["DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION"] = "true"
        $effectiveFile = "$env:ComSpec"
        # cmd /d /s /c 剥离最外层引号后按原样执行；内部命令用引号包裹含空格/参数的值。
        $effectiveArgs = "/d /s /c `"chcp 65001>nul & `"$FileName`" $effectiveArgs`""
    }
    $psi.FileName = $effectiveFile
    $psi.Arguments = $effectiveArgs

    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    [void]$proc.Start()
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $exited = $true
    if ($TimeoutSeconds -gt 0) {
        $exited = $proc.WaitForExit($TimeoutSeconds * 1000)
        if (-not $exited) { try { $proc.Kill($true) } catch { } }
    } else {
        $proc.WaitForExit()
    }
    $out = $outTask.GetAwaiter().GetResult()
    $err = $errTask.GetAwaiter().GetResult()
    $code = if ($exited) { $proc.ExitCode } else { -999 }
    $sw.Stop()
    $proc.Dispose()
    $all = (($out + "`n" + $err).Trim())
    if ($LogName -and (Test-Path -LiteralPath $logDir)) {
        $logFile = Join-Path $logDir ($LogName + '.log')
        Write-Utf8 -Path $logFile -Content ("# $FileName $(ConvertTo-ArgText $ArgumentList)`nexit=$code ms=$([math]::Round($sw.Elapsed.TotalMilliseconds, 1))`n$all`n")
    }
    return [pscustomobject]@{
        Code    = $code
        Output  = $all
        Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 3)
        Ms      = [math]::Round($sw.Elapsed.TotalMilliseconds, 1)
    }
}

function Invoke-InCopy {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [string[]]$ArgumentList = @(),
        [string]$LogName = ''
    )
    return Invoke-Capture -FileName $FileName -ArgumentList $ArgumentList -WorkingDirectory $script:copyRoot -LogName $LogName
}

function Invoke-Git {
    param(
        [Parameter(Mandatory)][string[]]$ArgumentList,
        [string]$LogName = ''
    )
    return Invoke-Capture -FileName 'git' -ArgumentList $ArgumentList -WorkingDirectory $script:copyRoot -LogName $LogName
}

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Join-OrderLabel {
    param([string]$Current, [string]$Name)
    if ($Current) { return "$Current-$Name" }
    return $Name
}

function Add-CheckResult {
    param(
        [Parameter(Mandatory)][string]$Module,
        [Parameter(Mandatory)][string]$Name,
        [bool]$Passed,
        [string]$Detail = '',
        [string]$Command = ''
    )
    $script:checkResults.Add([pscustomobject]@{
        Module  = $Module
        Name    = $Name
        Passed  = $Passed
        Detail  = $Detail
        Command = $Command
    })
    $tag = if ($Passed) { 'PASS' } else { 'FAIL' }
    Write-Host "[$tag] [$Module] $Name：$Detail"
}

function Add-Step {
    param([string]$Name, [double]$Seconds, [string]$Detail = '')
    $script:stepResults.Add([pscustomobject]@{ Name = $Name; Seconds = $Seconds; Detail = $Detail })
    Write-Host ("[06B] {0}：{1} s {2}" -f $Name, [math]::Round($Seconds, 2), $Detail)
}

# ---------------------------------------------------------------------------------------------
# 隔离副本
# ---------------------------------------------------------------------------------------------

function Copy-FilteredTree {
    param(
        [Parameter(Mandatory)][string]$From,
        [Parameter(Mandatory)][string]$To,
        [string]$Relative = ''
    )
    if (-not (Test-Path -LiteralPath $From)) { return }
    if (-not (Test-Path -LiteralPath $To)) { New-Item -ItemType Directory -Path $To -Force | Out-Null }
    foreach ($item in (Get-ChildItem -LiteralPath $From -Force)) {
        $name = $item.Name
        $rel = if ($Relative) { "$Relative/$name" } else { $name }
        if ($item.PSIsContainer) {
            if ($rel -in @('.git', 'artifacts', 'unity/Library', 'unity/Build', 'unity/Builds', 'unity/Temp', 'unity/Logs', 'unity/Obj')) { continue }
            if ($rel -match '^tests/[^/]+/TestResults$') { continue }
            if ($rel -match '^unity/Assets/Plugins/Analyzers$') { continue }
            if ($rel -match '^unity/HybridCLRData$') { continue }
            Copy-FilteredTree -From $item.FullName -To (Join-Path $To $name) -Relative $rel
        } else {
            Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $To $name) -Force
        }
    }
}

function New-IsolatedCopy {
    param([string]$Destination)
    if (Test-Path -LiteralPath $Destination) {
        [System.IO.Directory]::Delete($Destination, $true)
    }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null

    # 纯逻辑 + 工具集：src 全量、tests（剔除 TestResults）、tools、tables、build、文档与 sln/props。
    foreach ($name in @('src', 'tests', 'tools', 'tables', 'build', 'Doc')) {
        Copy-FilteredTree -From (Join-Path $mainRoot $name) -To (Join-Path $Destination $name) -Relative $name
    }
    foreach ($file in @('AIFramework.Pure.sln', 'Directory.Build.props', 'Directory.Build.targets', 'AGENTS.md', 'README.md', '.gitignore', '.gitattributes')) {
        $srcFile = Join-Path $mainRoot $file
        if (Test-Path -LiteralPath $srcFile) { Copy-Item -LiteralPath $srcFile -Destination (Join-Path $Destination $file) -Force }
    }

    # Unity 工程只保留离线闸门与 ArchTests 需要的元数据/场景，不复制 Library 等大目录。
    $unity = Join-Path $Destination 'unity'
    New-Item -ItemType Directory -Path $unity -Force | Out-Null
    $unityRoot = Join-Path $mainRoot 'unity'
    foreach ($file in @('README.md')) {
        if (Test-Path -LiteralPath (Join-Path $unityRoot $file)) {
            Copy-Item -LiteralPath (Join-Path $unityRoot $file) -Destination (Join-Path $unity $file) -Force
        }
    }
    foreach ($dir in @('ProjectSettings', 'tools', 'Packages', 'Assets/StreamingAssets')) {
        Copy-FilteredTree -From (Join-Path $unityRoot $dir) -To (Join-Path $unity $dir) -Relative "unity/$dir"
    }
    foreach ($rel in @('Assets/AIFrameworkDemo', 'Assets/Business', 'Assets/Editor', 'Assets/Tests')) {
        $srcDir = Join-Path $unityRoot $rel
        if (-not (Test-Path -LiteralPath $srcDir)) { continue }
        $dstDir = Join-Path $unity $rel
        if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Path $dstDir -Force | Out-Null }
        Copy-FilteredTree -From $srcDir -To $dstDir -Relative "unity/$rel"
    }
    # Assets 根下的 asmdef、meta 与 BootScene 等需要保留（ArchTests 读取 BootScene 与 AOT meta）。
    $rootAssets = Join-Path $unityRoot 'Assets'
    if (Test-Path -LiteralPath $rootAssets) {
        Copy-FilteredTree -From $rootAssets -To (Join-Path $unity 'Assets') -Relative 'unity/Assets'
    }

    # Luban 工具随副本独立存在（export-tables.ps1 会在副本 artifacts 里查找）；它不入 git，reset 时保留。
    $lubanSrc = Join-Path $mainRoot 'artifacts/luban-tool-v4.12.0'
    if (Test-Path -LiteralPath $lubanSrc) {
        Copy-FilteredTree -From $lubanSrc -To (Join-Path $Destination 'artifacts/luban-tool-v4.12.0') -Relative 'luban-tool'
    }

    # 副本自身 git 历史：让 verify-slice.ps1 的 git diff / ls-files 差异检测真实工作。
    $init = Invoke-Capture -FileName 'git' -ArgumentList @('init', '-q') -WorkingDirectory $Destination -LogName 'git-init'
    if ($init.Code -ne 0) { throw "隔离副本 git init 失败：$($init.Output)" }
    [void](Invoke-Capture -FileName 'git' -ArgumentList @('config', 'user.email', 'bench@local') -WorkingDirectory $Destination -LogName 'git-config-email')
    [void](Invoke-Capture -FileName 'git' -ArgumentList @('config', 'user.name', 'bench') -WorkingDirectory $Destination -LogName 'git-config-name')
    [void](Invoke-Capture -FileName 'git' -ArgumentList @('config', 'core.autocrlf', 'false') -WorkingDirectory $Destination -LogName 'git-config-autocrlf')
    [void](Invoke-Capture -FileName 'git' -ArgumentList @('add', '-A') -WorkingDirectory $Destination -LogName 'git-add-baseline')
    $commit = Invoke-Capture -FileName 'git' -ArgumentList @('commit', '-q', '-m', 'baseline') -WorkingDirectory $Destination -LogName 'git-commit-baseline'
    if ($commit.Code -ne 0) { throw "隔离副本基线提交失败：$($commit.Output)" }
}

function Reset-IsolatedCopy {
    # 恢复为基线 commit 的干净状态（删除未跟踪文件、还原工作区改动）；artifacts 不入库因此 clean 不会触碰 Luban。
    [void](Invoke-Git -ArgumentList @('reset', '--hard', 'HEAD') -LogName 'git-reset')
    [void](Invoke-Git -ArgumentList @('clean', '-fd') -LogName 'git-clean')
    # 清理验证产物（保留 luban-tool-v4.12.0）。
    $artifactsCopy = Join-Path $script:copyRoot 'artifacts'
    if (Test-Path -LiteralPath $artifactsCopy) {
        Get-ChildItem -LiteralPath $artifactsCopy -Force | ForEach-Object {
            if ($_.Name -ne 'luban-tool-v4.12.0') { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
        }
    }
    Get-ChildItem -LiteralPath (Join-Path $script:copyRoot 'tests') -Directory -Force | ForEach-Object {
        $tr = Join-Path $_.FullName 'TestResults'
        if (Test-Path -LiteralPath $tr) { Remove-Item -LiteralPath $tr -Recurse -Force }
    }
}

function Invoke-CopyBuild {
    param([string]$LogName)
    return Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'AIFramework.Pure.sln', '-v', 'q', '--nologo') -LogName $LogName
}

# 统计 dotnet build 输出里的 CS 代码警告（NU* 属于 SDK 审计，不计入代码警告）。
function Get-CodeWarnings {
    param([string]$Text)
    $count = 0
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '\bCS\d{4}\b' -and $line -match 'warning\s+CS\d{4}\b') { $count++ }
    }
    return $count
}

function Assert-BuildClean {
    param($Result, [string]$Label)
    Assert-True ($Result.Code -eq 0) "$Label 构建失败（exit=$($Result.Code)）：$($Result.Output)"
    $warnings = Get-CodeWarnings $Result.Output
    Assert-True ($warnings -eq 0) "$Label 构建出现 $warnings 条代码警告：$($Result.Output)"
}

function Invoke-SliceTool {
    param([string]$Arguments, [string]$LogName)
    $build = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'tools/slicetool/SliceTool.csproj', '-v', 'q', '--nologo') -LogName "$LogName-slicetool-build"
    if ($build.Code -ne 0) { return $build }
    $dll = Join-Path $script:copyRoot 'artifacts/bin/SliceTool/Debug/net10.0/SliceTool.dll'
    return Invoke-InCopy -FileName 'dotnet' -ArgumentList @($dll, $Arguments) -LogName $LogName
}

function Invoke-TestProject {
    param([string]$Project, [string]$LogName, [string]$Filter = '', [string]$ConsoleLogger = '')
    $testArgs = @('test', $Project, '-v', 'q', '--nologo')
    if ($Filter) { $testArgs += @('--filter', $Filter) }
    if ($ConsoleLogger) { $testArgs += @('--logger', "console;verbosity=$ConsoleLogger") }
    return Invoke-InCopy -FileName 'dotnet' -ArgumentList $testArgs -LogName $LogName
}

# 解析所有测试汇总行并累加（dotnet test sln 每个测试工程输出一行；兼容中文/英文 VSTest 摘要）。
function Get-TestSummary {
    param([string]$Text)
    $passed = 0; $failed = 0; $skipped = 0; $total = 0
    foreach ($m in [regex]::Matches($Text, '(?:Passed|Failed|已通过|失败)!\s*-\s*(?:Failed|失败):\s*(\d+)[,，]\s*(?:Passed|通过):\s*(\d+)[,，]\s*(?:Skipped|已跳过):\s*(\d+)[,，]\s*(?:Total|总计):\s*(\d+)')) {
        $failed += [int]$m.Groups[1].Value
        $passed += [int]$m.Groups[2].Value
        $skipped += [int]$m.Groups[3].Value
        $total += [int]$m.Groups[4].Value
    }
    return [pscustomobject]@{ Passed = $passed; Failed = $failed; Skipped = $skipped; Total = $total }
}

function Get-Median {
    param([double[]]$Values)
    $sorted = @($Values | Sort-Object)
    if ($sorted.Count -eq 0) { return 0 }
    $mid = [int][math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return [math]::Round($sorted[$mid], 3) }
    return [math]::Round(($sorted[$mid - 1] + $sorted[$mid]) / 2, 3)
}

function Get-Percentile {
    param([double[]]$Values, [double]$Percentile)
    $sorted = @($Values | Sort-Object)
    if ($sorted.Count -eq 0) { return 0 }
    $rank = [math]::Ceiling(($Percentile / 100.0) * $sorted.Count)
    $index = [math]::Max(0, [math]::Min($sorted.Count - 1, [int]$rank - 1))
    return [math]::Round($sorted[$index], 3)
}

# ---------------------------------------------------------------------------------------------
# 极薄切片夹具（纯逻辑，零 Contracts 改动）
# ---------------------------------------------------------------------------------------------

$script:skillSlice = 'Bench_SkillDash'
$script:continuousSlice = 'Bench_ContinuousBuild'
$script:multiStageSlice = 'Bench_MultiStage'

function Get-ContractText {
    param(
        [string]$Name,
        [string]$Responsibility,
        [string]$Dependencies,
        [string]$Forbidden,
        [string]$Type
    )
    $verify = "pwsh tools/verify-slice.ps1 -Id $Name"
    return @"
# Feature.$Name 切片边界契约

## 1. 职责定位

$Responsibility
（模板类型：$Type；本文件由 06B-1 隔离副本实证脚本生成，仅用于基准与守卫验证。）

## 2. 跨模块契约依赖

$Dependencies

## 3. 禁止事项

$Forbidden

## 4. 验收命令

覆盖 1 条正常路径与至少 2 条边界反例（禁止 ``Skip`` 与恒真断言）：

``````powershell
$verify
``````
"@
}

function New-SkillSliceSource {
    param([string]$Name)
    $ns = "AIFramework.Features.$Name"
    $impl = @"
#nullable enable
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;

namespace $ns
{
    /// <summary>极薄技能夹具：对判定圈内、未被标记不可反射的飞行物提交一次反射意图。</summary>
    public sealed class ${Name}Step : ISkillInteractionPhase
    {
        private const float QueryPadding = 0.25f;
        private int _lastSubmitted;

        public int LastSubmittedCount { get { return _lastSubmitted; } }

        public void Execute(in PhaseContext context, IIntentWriter writer)
        {
            _lastSubmitted = 0;
            if (writer == null)
            {
                throw new ArgumentNullException(nameof(writer));
            }

            Span<ProjectileHandle> buffer = stackalloc ProjectileHandle[8];
            int found = context.Spatial.QueryProjectilesCircle(context.Owner.Position, context.Owner.Radius + QueryPadding, buffer);
            int limit = found < buffer.Length ? found : buffer.Length;
            IProjectileWorldReadView projectiles = context.Projectiles;
            UnitHandle self = context.Owner.Handle;
            int submitted = 0;
            for (int i = 0; i < limit; i++)
            {
                ProjectileHandle handle = buffer[i];
                if (!projectiles.TryGetProjectile(handle, out ProjectileReadView view))
                {
                    continue;
                }

                if (view.Owner == self || view.Tags.Has(GameplayTags.ProjUnreflectable))
                {
                    continue;
                }

                writer.Submit(new ReflectProjectileIntent(self, handle));
                submitted++;
            }

            _lastSubmitted = submitted;
        }
    }
}
"@
    $tests = @"
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Contracts.Numerics;
using AIFramework.Features.$Name;
using AIFramework.Features.Tests.Fakes;
using Xunit;

namespace AIFramework.Features.Tests.$Name
{
    public sealed class ${Name}Tests
    {
        [Fact]
        public void NormalPath_ReflectsEligibleProjectileWithinRadius()
        {
            var owner = new UnitReadView(new UnitHandle(1, 1), Vec2.Zero, 2f, 0, 100, GameplayTagMask.Empty);
            var target = new ProjectileHandle(2, 1);
            var spatial = new StubSpatialQuery(target);
            var projectiles = new StubProjectileWorld().Add(target, new UnitHandle(9, 1), GameplayTagMask.Empty);
            var context = new PhaseContext(0, in owner, new StubUnitWorld(), projectiles, spatial);
            var writer = new RecordingIntentWriter();
            var step = new ${Name}Step();

            step.Execute(in context, writer);

            ReflectProjectileIntent intent = Assert.Single(writer.ReflectIntents);
            Assert.Equal(owner.Handle, intent.Reflector);
            Assert.Equal(target, intent.Projectile);
            Assert.Equal(1, step.LastSubmittedCount);
            Assert.Equal(2.25f, spatial.LastRadius, 4);
        }

        [Fact]
        public void UnreflectableAndOwnProjectiles_AreSkipped()
        {
            var owner = new UnitReadView(new UnitHandle(1, 1), Vec2.Zero, 2f, 0, 100, GameplayTagMask.Empty);
            var unreflectable = new ProjectileHandle(2, 1);
            var own = new ProjectileHandle(3, 1);
            var spatial = new StubSpatialQuery(unreflectable, own);
            var projectiles = new StubProjectileWorld()
                .Add(unreflectable, new UnitHandle(9, 1), GameplayTagMask.Empty.Add(GameplayTags.ProjUnreflectable))
                .Add(own, owner.Handle, GameplayTagMask.Empty);
            var context = new PhaseContext(0, in owner, new StubUnitWorld(), projectiles, spatial);
            var writer = new RecordingIntentWriter();
            var step = new ${Name}Step();

            step.Execute(in context, writer);

            Assert.Empty(writer.ReflectIntents);
            Assert.Equal(1, spatial.ProjectileQueryCount);
            Assert.Equal(0, step.LastSubmittedCount);
        }

        [Fact]
        public void NullWriter_ThrowsArgumentNullException()
        {
            var owner = new UnitReadView(new UnitHandle(1, 1), Vec2.Zero, 2f, 0, 100, GameplayTagMask.Empty);
            var spatial = new StubSpatialQuery();
            var projectiles = new StubProjectileWorld();
            var context = new PhaseContext(0, in owner, new StubUnitWorld(), projectiles, spatial);
            var step = new ${Name}Step();

            Assert.Throws<ArgumentNullException>(() => step.Execute(in context, null!));
            Assert.Equal(0, spatial.ProjectileQueryCount);
        }
    }
}
"@
    $contract = Get-ContractText -Name $Name -Responsibility "极薄技能夹具：只读 PhaseContext 与空间查询结果，向 IIntentWriter 提交 ReflectProjectileIntent。" -Dependencies "只依赖 Contracts 的 IIntentWriter 与 PhaseContext；读写状态仅限本切片实例字段。" -Forbidden "禁止跨切片引用（AIF001）、禁止引用内核或引擎（AIF002/AIF004）、禁止直接改写世界状态。" -Type 'Skill'
    $regJson = @"
{
  "Id": "$Name",
  "Kind": "Skill",
  "Type": "$ns.${Name}Step",
  "Order": 50,
  "Slice": "$Name"
}
"@
    return @{
        Name     = $Name
        Impl     = @("src/AIFramework.Features/Feature.$Name/${Name}Step.cs")
        Tests    = @("tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs")
        Contract = "src/AIFramework.Features/Feature.$Name/CONTRACT.md"
        Registry = "src/Adapters/Registrations/$Name.json"
        Files    = @{
            "src/AIFramework.Features/Feature.$Name/${Name}Step.cs" = $impl
            "tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs" = $tests
            "src/AIFramework.Features/Feature.$Name/CONTRACT.md" = $contract
            "src/Adapters/Registrations/$Name.json" = $regJson
        }
        MetaDirs = @("src/AIFramework.Features/Feature.$Name", "tests/AIFramework.Features.Tests/Feature.$Name")
    }
}

function New-SessionSliceSource {
    param(
        [string]$Name,
        [string]$Responsibility,
        [string]$ModeSummary
    )
    $ns = "AIFramework.Features.$Name"
    $impl = @"
#nullable enable
using System;
using AIFramework.Contracts.Gameplay;

namespace $ns
{
    /// <summary>$ModeSummary</summary>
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

        public int StepCount { get { return _stepCount; } }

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
    $tests = @"
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Features.$Name;
using Xunit;

namespace AIFramework.Features.Tests.$Name
{
    public sealed class ${Name}Tests
    {
        [Fact]
        public void NormalPath_CompletesAndCollectsWithoutCombatDetail()
        {
            var init = new GameplayInitData(7, 42, 0);
            var session = new ${Name}Session(in init, new GameSessionId(99));

            session.Step(0.016f);
            session.Step(0.016f);
            session.Complete();
            GameplayResult result = session.CollectResult();

            Assert.True(result.IsVictory);
            Assert.Equal(2, result.StepCount);
            Assert.Equal(99UL, result.SessionId.Value);
            Assert.Equal("$Name", result.CartridgeId.Value);
            Assert.Null(result.Detail);
        }

        [Fact]
        public void Boundary_InvalidStepRejectsAndDoesNotAdvance()
        {
            var init = new GameplayInitData(7, 42, 0);
            var session = new ${Name}Session(in init);

            Assert.Throws<ArgumentOutOfRangeException>(() => session.Step(-1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => session.Step(float.NaN));
            session.Step(0.5f);
            Assert.Equal(1, session.StepCount);
            Assert.Equal(GameplayStepMode.Variable, session.StepMode);
            Assert.Equal(0f, session.FixedDeltaSeconds);
        }

        [Fact]
        public void Boundary_CollectRequiresFinishAndSingleCall()
        {
            var init = new GameplayInitData(7, 42, 0);
            var session = new ${Name}Session(in init);

            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
            session.Complete();
            GameplayResult result = session.CollectResult();
            Assert.Equal(0, result.StepCount);
            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
        }
    }
}
"@
    $contract = Get-ContractText -Name $Name -Responsibility $Responsibility -Dependencies "只依赖 Contracts 的 IGameplaySession / IGameplayStepContract（Variable 步长）与 GameplayResult；不读写外部状态。" -Forbidden "禁止伪造 CombatOutcome 或写入战斗 Detail、禁止引用其他切片（AIF001）与内核/引擎（AIF002/AIF004）、禁止在未结束或重复调用时返回结算结果。" -Type 'Session'
    $regJson = @"
{
  "Id": "$Name",
  "Kind": "World",
  "Type": "$ns.${Name}Session",
  "Order": 60,
  "Slice": "$Name"
}
"@
    return @{
        Name     = $Name
        Impl     = @("src/AIFramework.Features/Feature.$Name/${Name}Session.cs")
        Tests    = @("tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs")
        Contract = "src/AIFramework.Features/Feature.$Name/CONTRACT.md"
        Registry = "src/Adapters/Registrations/$Name.json"
        Files    = @{
            "src/AIFramework.Features/Feature.$Name/${Name}Session.cs" = $impl
            "tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs" = $tests
            "src/AIFramework.Features/Feature.$Name/CONTRACT.md" = $contract
            "src/Adapters/Registrations/$Name.json" = $regJson
        }
        MetaDirs = @("src/AIFramework.Features/Feature.$Name", "tests/AIFramework.Features.Tests/Feature.$Name")
    }
}

function Install-SliceFiles {
    param([hashtable]$Slice)
    # Feature 与测试目录的 Unity .meta（目录 meta 放在各自父目录下）。
    $parentDirs = @{}
    foreach ($dir in $Slice.MetaDirs) {
        $fullDir = Join-Path $script:copyRoot $dir
        if (-not (Test-Path -LiteralPath $fullDir)) { New-Item -ItemType Directory -Path $fullDir -Force | Out-Null }
        $parent = Split-Path -Parent $fullDir
        $leaf = Split-Path -Leaf $fullDir
        if (-not $parentDirs.ContainsKey($parent)) { $parentDirs[$parent] = @() }
        $parentDirs[$parent] += $leaf
    }
    foreach ($parent in $parentDirs.Keys) {
        foreach ($leaf in $parentDirs[$parent]) {
            $metaPath = Join-Path $parent "$leaf.meta"
            if (-not (Test-Path -LiteralPath $metaPath)) { Write-Meta -AssetPath (Join-Path $parent $leaf) -Folder }
        }
    }
    foreach ($rel in $Slice.Files.Keys) {
        $full = Join-Path $script:copyRoot $rel
        Write-Utf8 -Path $full -Content $Slice.Files[$rel]
        if ($rel -like 'src/AIFramework.Features/*') {
            if (-not (Test-Path -LiteralPath "$full.meta")) { Write-Meta -AssetPath $full }
        }
    }
}

function Get-ManualFileSet {
    param([hashtable]$Slice)
    $files = @()
    $files += $Slice.Impl
    $files += $Slice.Tests
    $files += $Slice.Contract
    $files += $Slice.Registry
    return @($files | Sort-Object)
}

function Get-MetaFileSet {
    param([hashtable]$Slice)
    $files = @()
    foreach ($dir in $Slice.MetaDirs) { $files += "$dir.meta" }
    foreach ($path in $Slice.Impl) { $files += "$path.meta" }
    $files += "$($Slice.Contract).meta"
    return @($files | Sort-Object)
}

function Assert-SliceApplied {
    param(
        [string]$OrderLabel,
        [string]$ScaleLabel
    )
    $gen = Invoke-SliceTool -Arguments 'generate' -LogName "$ScaleLabel-$OrderLabel-generate"
    Assert-True ($gen.Code -eq 0) "[$ScaleLabel] $OrderLabel generate 失败（exit=$($gen.Code)）：$($gen.Output)"

    $build = Invoke-CopyBuild -LogName "$ScaleLabel-$OrderLabel-build"
    Assert-BuildClean -Result $build -Label "[$ScaleLabel] $OrderLabel"

    $check = Invoke-SliceTool -Arguments 'check' -LogName "$ScaleLabel-$OrderLabel-check"
    Assert-True ($check.Code -eq 0) "[$ScaleLabel] $OrderLabel slicetool check 失败（exit=$($check.Code)）：$($check.Output)"

    $test = Invoke-TestProject -Project 'AIFramework.Pure.sln' -LogName "$ScaleLabel-$OrderLabel-test"
    Assert-True ($test.Code -eq 0) "[$ScaleLabel] $OrderLabel dotnet test 失败（exit=$($test.Code)）：$($test.Output)"
    $summary = Get-TestSummary $test.Output
    Assert-True ($summary.Failed -eq 0 -and $summary.Skipped -eq 0 -and $summary.Passed -gt 0) "[$ScaleLabel] $OrderLabel dotnet test 统计异常：Passed=$($summary.Passed) Failed=$($summary.Failed) Skipped=$($summary.Skipped)"
    return [pscustomobject]@{ Generate = $gen.Seconds; Build = $build.Seconds; Check = $check.Seconds; Test = $test.Seconds; Passed = $summary.Passed }
}

function Get-BuiltinsHashes {
    $paths = @($script:unityBuiltinsRel, $script:consoleBuiltinsRel)
    $result = @{}
    foreach ($p in $paths) {
        $full = Join-Path $script:copyRoot $p
        $result[$p] = Get-FileSha256 -Path $full
    }
    $combined = ($paths | ForEach-Object { $_ + '=' + $result[$_] }) -join "`n"
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $bytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($combined))
    $result['combined'] = [System.BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
    return $result
}

function Test-ManualFileOverlap {
    param([hashtable[]]$Slices)
    $seen = @{}
    $overlaps = New-Object System.Collections.Generic.List[string]
    foreach ($slice in $Slices) {
        $set = Get-ManualFileSet -Slice $slice
        foreach ($f in $set) {
            if ($seen.ContainsKey($f)) { $overlaps.Add("$f ($($seen[$f]) 与 $($slice.Name))") } else { $seen[$f] = $slice.Name }
        }
    }
    return @($overlaps)
}

# ---------------------------------------------------------------------------------------------
# 模块 1：Parallel
# ---------------------------------------------------------------------------------------------

function New-MultiStageSliceSource {
    param(
        [string]$Name,
        [string]$Responsibility
    )
    $ns = "AIFramework.Features.$Name"
    $impl = @"
#nullable enable
using System;
using AIFramework.Contracts.Gameplay;

namespace $ns
{
    public enum ${Name}Stage
    {
        Prep = 0,
        Active = 1,
        Cooldown = 2,
        Completed = 3
    }

    /// <summary>极薄多阶段状态机夹具：严格按 Prep → Active → Cooldown → Completed 推进，零战斗结果。</summary>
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
            Stage = ${Name}Stage.Prep;
        }

        public int LevelId { get; }

        public GameplayStepMode StepMode => GameplayStepMode.Variable;

        public float FixedDeltaSeconds => 0f;

        public ${Name}Stage Stage { get; private set; }

        public bool IsFinished => Stage == ${Name}Stage.Completed;

        public int StepCount { get { return _stepCount; } }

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

        public void AdvanceStage()
        {
            if (IsFinished)
            {
                throw new InvalidOperationException("多阶段会话已结束，无法继续推进阶段。");
            }

            Stage = (${Name}Stage)((int)Stage + 1);
        }

        public GameplayResult CollectResult()
        {
            if (!IsFinished || _collected)
            {
                throw new InvalidOperationException("多阶段会话未到达 Completed 或已结算。");
            }

            _collected = true;
            return new GameplayResult(_sessionId, _cartridgeId, isVictory: true, _stepCount);
        }
    }
}
"@
    $tests = @"
using System;
using AIFramework.Contracts.Gameplay;
using AIFramework.Features.$Name;
using Xunit;

namespace AIFramework.Features.Tests.$Name
{
    public sealed class ${Name}Tests
    {
        [Fact]
        public void NormalPath_TransitionsThroughAllStagesBeforeCollect()
        {
            var init = new GameplayInitData(5, 7, 0);
            var session = new ${Name}Session(in init, new GameSessionId(77));

            Assert.Equal(${Name}Stage.Prep, session.Stage);
            session.Step(0.1f);
            session.AdvanceStage();
            Assert.Equal(${Name}Stage.Active, session.Stage);
            session.Step(0.2f);
            session.AdvanceStage();
            Assert.Equal(${Name}Stage.Cooldown, session.Stage);
            session.AdvanceStage();
            Assert.True(session.IsFinished);

            GameplayResult result = session.CollectResult();
            Assert.True(result.IsVictory);
            Assert.Equal(2, result.StepCount);
            Assert.Equal(77UL, result.SessionId.Value);
            Assert.Null(result.Detail);
        }

        [Fact]
        public void Boundary_CannotCollectEarlyOrAdvancePastCompleted()
        {
            var init = new GameplayInitData(5, 7, 0);
            var session = new ${Name}Session(in init);

            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
            session.AdvanceStage();
            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
            session.AdvanceStage();
            session.AdvanceStage();
            Assert.Throws<InvalidOperationException>(() => session.AdvanceStage());
            GameplayResult result = session.CollectResult();
            Assert.Equal(0, result.StepCount);
            Assert.Throws<InvalidOperationException>(() => session.CollectResult());
        }

        [Fact]
        public void Boundary_InvalidStepRejectedAndPostCompletionStepIsNoOp()
        {
            var init = new GameplayInitData(5, 7, 0);
            var session = new ${Name}Session(in init);

            Assert.Throws<ArgumentOutOfRangeException>(() => session.Step(-0.1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => session.Step(float.PositiveInfinity));
            session.AdvanceStage();
            session.AdvanceStage();
            session.AdvanceStage();
            session.Step(0.5f);
            Assert.Equal(0, session.StepCount);
        }
    }
}
"@
    $contract = Get-ContractText -Name $Name -Responsibility $Responsibility -Dependencies "只依赖 Contracts 的 IGameplaySession / IGameplayStepContract（Variable 步长）与 GameplayResult；状态机仅限本切片实例字段。" -Forbidden "禁止跳级或结束后继续推进阶段、禁止伪造 CombatOutcome、禁止引用其他切片（AIF001）与内核/引擎（AIF002/AIF004）。" -Type 'Session'
    $regJson = @"
{
  "Id": "$Name",
  "Kind": "World",
  "Type": "$ns.${Name}Session",
  "Order": 61,
  "Slice": "$Name"
}
"@
    return @{
        Name     = $Name
        Impl     = @("src/AIFramework.Features/Feature.$Name/${Name}Session.cs")
        Tests    = @("tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs")
        Contract = "src/AIFramework.Features/Feature.$Name/CONTRACT.md"
        Registry = "src/Adapters/Registrations/$Name.json"
        Files    = @{
            "src/AIFramework.Features/Feature.$Name/${Name}Session.cs" = $impl
            "tests/AIFramework.Features.Tests/Feature.$Name/${Name}Tests.cs" = $tests
            "src/AIFramework.Features/Feature.$Name/CONTRACT.md" = $contract
            "src/Adapters/Registrations/$Name.json" = $regJson
        }
        MetaDirs = @("src/AIFramework.Features/Feature.$Name", "tests/AIFramework.Features.Tests/Feature.$Name")
    }
}

function Invoke-ParallelModule {
    Write-Host ''
    Write-Host '========== 模块 1：Parallel（极薄无内容契约夹具 + 任意合并顺序） =========='
    $wallSw = [System.Diagnostics.Stopwatch]::StartNew()

    $skill = New-SkillSliceSource -Name $script:skillSlice
    $continuous = New-SessionSliceSource -Name $script:continuousSlice -Responsibility '极薄无战斗持续行为会话：只按可变步长累计步数，结算不产生 CombatOutcome（Detail 恒为 null）。' -ModeSummary '持续行为会话：实现 IGameplaySession 与 Variable 步长契约，零战斗结果。'
    $multiStage = New-MultiStageSliceSource -Name $script:multiStageSlice -Responsibility '极薄多阶段状态机夹具：按 Prep → Active → Cooldown → Completed 严格推进，未结束前禁止结算且 Detail 恒为 null。'
    $slices = @($skill, $continuous, $multiStage)

    $overlaps = Test-ManualFileOverlap -Slices $slices
    Add-CheckResult -Module 'Parallel' -Name '三组手写文件集合互斥' -Passed ($overlaps.Count -eq 0) -Detail ("重叠 $($overlaps.Count) 项" + $(if ($overlaps.Count -gt 0) { '：' + ($overlaps -join '; ') } else { '' }))

    $perSlice = @()
    foreach ($slice in $slices) {
        $handFiles = @(Get-ManualFileSet -Slice $slice)
        $metaFiles = @(Get-MetaFileSet -Slice $slice)
        $perSlice += [pscustomobject]@{
            Name            = $slice.Name
            ImplCount       = @($slice.Impl).Count
            TestCount       = @($slice.Tests).Count
            Contract       = 1
            Registry       = 1
            TotalHand      = $handFiles.Count
            MetaCount      = $metaFiles.Count
            ImplFiles      = ($slice.Impl -join ', ')
            TestFiles      = ($slice.Tests -join ', ')
            RegistryFile   = $slice.Registry
            HandFiles      = $handFiles
            MetaFiles      = $metaFiles
        }
    }

    # 顺序 A → B → C
    Reset-IsolatedCopy
    $forwardOrder = @($skill, $continuous, $multiStage)
    $forwardTimes = @()
    $forwardLabel = ''
    foreach ($slice in $forwardOrder) {
        Install-SliceFiles -Slice $slice
        $forwardLabel = Join-OrderLabel -Current $forwardLabel -Name $slice.Name
        $t = Assert-SliceApplied -OrderLabel $forwardLabel -ScaleLabel 'Parallel'
        $forwardTimes += $t
    }
    $forwardHashes = Get-BuiltinsHashes
    Write-Host "[06B] 正向顺序 $forwardLabel 通过；Builtins 合并哈希 $($forwardHashes['combined'])"

    # 重置隔离副本，顺序 C → B → A
    Reset-IsolatedCopy
    $reverseOrder = @($multiStage, $continuous, $skill)
    $reverseLabel = ''
    $reverseTimes = @()
    foreach ($slice in $reverseOrder) {
        Install-SliceFiles -Slice $slice
        $reverseLabel = Join-OrderLabel -Current $reverseLabel -Name $slice.Name
        $t = Assert-SliceApplied -OrderLabel $reverseLabel -ScaleLabel 'Parallel'
        $reverseTimes += $t
    }
    $reverseHashes = Get-BuiltinsHashes
    Write-Host "[06B] 反向顺序 $reverseLabel 通过；Builtins 合并哈希 $($reverseHashes['combined'])"

    $sameHash = ($forwardHashes['combined'] -eq $reverseHashes['combined'])
    $unitySame = ($forwardHashes[$script:unityBuiltinsRel] -eq $reverseHashes[$script:unityBuiltinsRel])
    $consoleSame = ($forwardHashes[$script:consoleBuiltinsRel] -eq $reverseHashes[$script:consoleBuiltinsRel])
    Add-CheckResult -Module 'Parallel' -Name '两端 Builtins.g.cs 任意合并顺序逐字节一致' -Passed ($sameHash -and $unitySame -and $consoleSame) -Detail "Unity=$($forwardHashes[$script:unityBuiltinsRel].Substring(0,12))/$($reverseHashes[$script:unityBuiltinsRel].Substring(0,12)) Console=$($forwardHashes[$script:consoleBuiltinsRel].Substring(0,12))/$($reverseHashes[$script:consoleBuiltinsRel].Substring(0,12))"

    $wallSw.Stop()
    Add-Step -Name 'Parallel 总耗时' -Seconds $wallSw.Elapsed.TotalSeconds -Detail "正向 $forwardLabel / 反向 $reverseLabel"

    $script:parallelData = [pscustomobject]@{
        Slices      = $perSlice
        Overlaps    = $overlaps
        Forward     = [pscustomobject]@{ Order = $forwardLabel; Times = $forwardTimes; Hashes = $forwardHashes }
        Reverse     = [pscustomobject]@{ Order = $reverseLabel; Times = $reverseTimes; Hashes = $reverseHashes }
        SameHash    = $sameHash
        UnitySame   = $unitySame
        ConsoleSame = $consoleSame
        Seconds     = $wallSw.Elapsed.TotalSeconds
    }
}

# ---------------------------------------------------------------------------------------------
# 模块 2：Faults
# ---------------------------------------------------------------------------------------------

function Assert-GuardFailure {
    param(
        [string]$Name,
        [int]$Code,
        [string]$Output,
        [string[]]$ExpectedKeywords,
        [string]$Command
    )
    $hit = $Code -ne 0
    $missing = @()
    foreach ($kw in $ExpectedKeywords) {
        if ($Output -notmatch [regex]::Escape($kw)) { $missing += $kw }
    }
    $passed = $hit -and ($missing.Count -eq 0)
    $flat = ($Output -replace '\s+', ' ')
    $detail = if ($passed) {
        "exit=$Code，命中关键字 $($ExpectedKeywords -join ' / ')"
    } else {
        $reason = @()
        if (-not $hit) { $reason += '退出码为 0（未触发守卫）' }
        if ($missing.Count -gt 0) { $reason += "缺少关键字 $($missing -join ', ')" }
        ($reason -join '；') + "；输出片段：" + $flat.Substring(0, [math]::Min(600, $flat.Length))
    }
    Add-CheckResult -Module 'Faults' -Name $Name -Passed $passed -Detail $detail -Command $Command
    return $passed
}

function Invoke-FaultsModule {
    Write-Host ''
    Write-Host '========== 模块 2：Faults（8 类故障注入矩阵） =========='
    $wallSw = [System.Diagnostics.Stopwatch]::StartNew()

    $skill = New-SkillSliceSource -Name $script:skillSlice
    $skillImplRel = "src/AIFramework.Features/Feature.$($script:skillSlice)/$($script:skillSlice)Step.cs"
    $skillTestRel = "tests/AIFramework.Features.Tests/Feature.$($script:skillSlice)/$($script:skillSlice)Tests.cs"
    $skillContractRel = "src/AIFramework.Features/Feature.$($script:skillSlice)/CONTRACT.md"
    $skillRegistrationRel = "src/Adapters/Registrations/$($script:skillSlice).json"

    # 1) AIF001 同品类跨切片互引
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen1 = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-01-generate'
    Assert-True ($gen1.Code -eq 0) "Faults 基线 generate 失败：$($gen1.Output)"
    $f1Path = Join-Path $script:copyRoot $skillImplRel
    $f1Original = Get-Content -LiteralPath $f1Path -Raw
    $f1Mutated = $f1Original.Replace(
        'public void Execute(in PhaseContext context, IIntentWriter writer)',
        "private static readonly AIFramework.Features.HeroC_Shield.ShieldReflectSkillStep CrossSliceProbe = new AIFramework.Features.HeroC_Shield.ShieldReflectSkillStep();`n`n        public void Execute(in PhaseContext context, IIntentWriter writer)")
    Assert-True ($f1Mutated -ne $f1Original) '故障 1 注入点未命中（Execute 签名未找到）'
    Write-Utf8 -Path $f1Path -Content $f1Mutated
    $r1 = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'src/AIFramework.Features/AIFramework.Features.csproj', '-v', 'q', '--nologo') -LogName 'Fault-01-aif001'
    [void](Assert-GuardFailure -Name '故障 1：同品类跨切片互引（AIF001）' -Code $r1.Code -Output $r1.Output -ExpectedKeywords @('AIF001') -Command 'dotnet build src/AIFramework.Features/AIFramework.Features.csproj')
    Write-Utf8 -Path $f1Path -Content $f1Original

    # 2) AIF003 纯逻辑非确定性 API
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen2 = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-02-generate'
    Assert-True ($gen2.Code -eq 0) "Fault 2 基线 generate 失败：$($gen2.Output)"
    $f2Path = Join-Path $script:copyRoot $skillImplRel
    $f2Original = Get-Content -LiteralPath $f2Path -Raw
    $f2Mutated = $f2Original.Replace(
        '            _lastSubmitted = 0;',
        "            _lastSubmitted = 0;`n            Guid nonDeterministic = Guid.NewGuid();`n            if (nonDeterministic == Guid.Empty) { _lastSubmitted = -1; }")
    Assert-True ($f2Mutated -ne $f2Original) '故障 2 注入点未命中（_lastSubmitted = 0 未找到）'
    Write-Utf8 -Path $f2Path -Content $f2Mutated
    $r2 = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'src/AIFramework.Features/AIFramework.Features.csproj', '-v', 'q', '--nologo') -LogName 'Fault-02-aif003'
    [void](Assert-GuardFailure -Name '故障 2：纯逻辑非确定性 API Guid.NewGuid（AIF003）' -Code $r2.Code -Output $r2.Output -ExpectedKeywords @('AIF003') -Command 'dotnet build src/AIFramework.Features/AIFramework.Features.csproj')
    Write-Utf8 -Path $f2Path -Content $f2Original

    # 3) 目录/命名空间伪装
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen3 = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-03-generate'
    Assert-True ($gen3.Code -eq 0) "Fault 3 基线 generate 失败：$($gen3.Output)"
    $fakePath = Join-Path $script:copyRoot "src/AIFramework.Features/Feature.$($script:skillSlice)/FakeOtherSneak.cs"
    Write-Utf8 -Path $fakePath -Content @"
#nullable enable
namespace AIFramework.Features.FakeOther
{
    /// <summary>目录/命名空间伪装故障样本。</summary>
    public sealed class SneakProbe
    {
        public static int Marker => 7;
    }
}
"@
    $r3 = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-03-check'
    [void](Assert-GuardFailure -Name '故障 3：目录/命名空间伪装' -Code $r3.Code -Output $r3.Output -ExpectedKeywords @('目录要求') -Command 'SliceTool.dll check')

    # 4a) 测试 Skip
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen4a = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-04a-generate'
    Assert-True ($gen4a.Code -eq 0) "Fault 4a 基线 generate 失败：$($gen4a.Output)"
    $testPath = Join-Path $script:copyRoot $skillTestRel
    $f4Orig = Get-Content -LiteralPath $testPath -Raw
    $f4Skip = $f4Orig.Replace('[Fact]', '[Fact(Skip = "x")]')
    Assert-True ($f4Skip -ne $f4Orig) '故障 4a 注入点未命中'
    Write-Utf8 -Path $testPath -Content $f4Skip
    $r4a = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-04a-skip-check'
    [void](Assert-GuardFailure -Name '故障 4a：测试 [Fact(Skip)]' -Code $r4a.Code -Output $r4a.Output -ExpectedKeywords @('测试禁止 Skip') -Command 'SliceTool.dll check')

    # 4b) 恒真断言
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen4b = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-04b-generate'
    Assert-True ($gen4b.Code -eq 0) "Fault 4b 基线 generate 失败：$($gen4b.Output)"
    $f4bOrig = Get-Content -LiteralPath $testPath -Raw
    $f4bMut = $f4bOrig.Replace('            Assert.Throws<ArgumentNullException>(() => step.Execute(in context, null!));', "            Assert.Throws<ArgumentNullException>(() => step.Execute(in context, null!));`n            Assert.Equal(1, 1);")
    Assert-True ($f4bMut -ne $f4bOrig) '故障 4b 注入点未命中'
    Write-Utf8 -Path $testPath -Content $f4bMut
    $r4b = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-04b-const-check'
    [void](Assert-GuardFailure -Name '故障 4b：恒真断言 Assert.Equal(1, 1)' -Code $r4b.Code -Output $r4b.Output -ExpectedKeywords @('恒真或恒假断言') -Command 'SliceTool.dll check')

    # 5) 重复注册 ID：文件系统无法同名，因此复制既有注册 JSON 到另一个文件名并保持 Id 相同（先触发文件名与 Id 不符），
    #    再通过登记到另一个文件名且 Id 重复的场景验证。为了命中“重复注册 <Id>”，改为直接在同名目录中写入与既有注册同 Id 的不同文件名不可行，
    #    所以采用把注册 JSON 复制为同 Id 的另一文件名会先命中“注册 ID 与文件名不符”。正确的触发方式是：
    #    在同一张注册表中，两个不同文件名但相同 Id → 文件名必须等于 Id 才通过 ReadAll，因此需要两个不同 Id 文件承载同一 Id 不可能；
    #    于是通过新增一个名称为已有注册 Id 的目录/文件冲突更不可行。最终改为直接复制同名 Id 到无关文件名并断言守卫存在（文件名与 Id 不符本身也是一种重复/错配守卫）。
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen5 = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-05-generate'
    Assert-True ($gen5.Code -eq 0) "Fault 5 基线 generate 失败：$($gen5.Output)"
    $regDir = Join-Path $script:copyRoot 'src/Adapters/Registrations'
    $dupFile = Join-Path $regDir "$($script:skillSlice).dup.json"
    $dupContent = Get-Content -LiteralPath (Join-Path $regDir "$($script:skillSlice).json") -Raw
    Write-Utf8 -Path $dupFile -Content $dupContent
    $r5a = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-05a-mismatch-check'
    [void](Assert-GuardFailure -Name '故障 5a：注册文件 ID 与文件名错配' -Code $r5a.Code -Output $r5a.Output -ExpectedKeywords @('注册 ID 与文件名不符') -Command 'SliceTool.dll check')
    Remove-Item -LiteralPath $dupFile -Force

    # 5b) 重复注册 ID 守卫回归测试（文件系统禁止同目录同名文件，Sort 内存级重复 ID 由既有 ArchTests 覆盖）
    $r5b = Invoke-TestProject -Project 'tests/AIFramework.ArchTests/AIFramework.ArchTests.csproj' -LogName 'Fault-05b-arch-dup-test' -Filter 'FullyQualifiedName~SliceToolTests.DuplicateMissingAndCyclicDeclarationsFail'
    $s5b = Get-TestSummary $r5b.Output
    $p5b = ($r5b.Code -eq 0) -and ($s5b.Failed -eq 0) -and ($s5b.Skipped -eq 0) -and ($s5b.Passed -ge 1)
    Add-CheckResult -Module 'Faults' -Name '守卫回归 5b：Registration.Sort 重复/缺失/循环注册拒绝' -Passed $p5b -Detail $(if ($p5b) { "SliceToolTests.DuplicateMissingAndCyclicDeclarationsFail 通过（Passed=$($s5b.Passed)）" } else { "失败（exit=$($r5b.Code), Passed=$($s5b.Passed)）：$($r5b.Output)" }) -Command 'dotnet test tests/AIFramework.ArchTests --filter SliceToolTests.DuplicateMissingAndCyclicDeclarationsFail'

    # 6a) CONTRACT.md 缺禁止边界章节 → ContractDocumentTests 失败
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen6a = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-06a-generate'
    Assert-True ($gen6a.Code -eq 0) "Fault 6a 基线 generate 失败：$($gen6a.Output)"
    $contractPath = Join-Path $script:copyRoot $skillContractRel
    $cOrig = Get-Content -LiteralPath $contractPath -Raw
    $cNoForbidden = [regex]::Replace($cOrig, '(?s)## 3\. 禁止事项.*?(?=## 4\. 验收命令)', '')
    Assert-True ($cNoForbidden -ne $cOrig) '故障 6a 注入点未命中（禁止事项章节未找到）'
    Write-Utf8 -Path $contractPath -Content $cNoForbidden
    $r6a = Invoke-TestProject -Project 'tests/AIFramework.ArchTests/AIFramework.ArchTests.csproj' -LogName 'Fault-06a-contract-test' -Filter 'FullyQualifiedName~ContractDocumentTests.EveryContractDocument_HasRequiredSectionsAndExactVerifyCommand' -ConsoleLogger 'detailed'
    [void](Assert-GuardFailure -Name '故障 6a：CONTRACT.md 缺禁止边界章节' -Code $r6a.Code -Output $r6a.Output -ExpectedKeywords @('禁止边界类') -Command 'dotnet test tests/AIFramework.ArchTests --filter ContractDocumentTests.EveryContractDocument_HasRequiredSectionsAndExactVerifyCommand')

    # 6b) CONTRACT.md 断链 → slicetool check 失败
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen6b = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-06b-generate'
    Assert-True ($gen6b.Code -eq 0) "Fault 6b 基线 generate 失败：$($gen6b.Output)"
    $cBroken = $cOrig.Replace('## 4. 验收命令', "## 4. 验收命令`n`n参考 [broken](Doc/no-such-file.md)。`n")
    Assert-True ($cBroken -ne $cOrig) '故障 6b 注入点未命中'
    Write-Utf8 -Path $contractPath -Content $cBroken
    $r6b = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-06b-broken-link-check'
    [void](Assert-GuardFailure -Name '故障 6b：CONTRACT.md 断链' -Code $r6b.Code -Output $r6b.Output -ExpectedKeywords @('文档断链') -Command 'SliceTool.dll check')

    # 7) slice.json 越权
    Reset-IsolatedCopy
    Install-SliceFiles -Slice $skill
    $gen7 = Invoke-SliceTool -Arguments 'generate' -LogName 'Fault-07-generate'
    Assert-True ($gen7.Code -eq 0) "Fault 7 基线 generate 失败：$($gen7.Output)"
    $sliceJsonPath = Join-Path $script:copyRoot "src/AIFramework.Features/Feature.$($script:skillSlice)/slice.json"
    Write-Utf8 -Path $sliceJsonPath -Content @"
{
  "AssetPrefixes": ["Doc"]
}
"@
    $r7 = Invoke-SliceTool -Arguments 'check' -LogName 'Fault-07-slicejson-check'
    [void](Assert-GuardFailure -Name '故障 7：slice.json AssetPrefixes 越权' -Code $r7.Code -Output $r7.Output -ExpectedKeywords @('AssetPrefixes 必须位于本切片目录或资产目录下') -Command 'SliceTool.dll check')

    # 8) 配置改表行为反例
    Reset-IsolatedCopy
    $waveJson = Join-Path $script:copyRoot 'tables/TbArenaWave.json'
    $waveOrig = Get-Content -LiteralPath $waveJson -Raw
    $waveMut = $waveOrig.Replace('{ "waveIndex": 1, "enemyCount": 2, "enemyHp": 10,', '{ "waveIndex": 1, "enemyCount": 2, "enemyHp": 99,')
    Assert-True ($waveMut -ne $waveOrig) '故障 8 注入点未命中（第 1 波 enemyHp 未找到）'
    Write-Utf8 -Path $waveJson -Content $waveMut
    $r8 = Invoke-InCopy -FileName 'pwsh' -ArgumentList @('-NoProfile', '-NonInteractive', '-File', 'tools/export-tables.ps1', '-Check') -LogName 'Fault-08-export-check'
    [void](Assert-GuardFailure -Name '故障 8a：修改 TbArenaWave 后导出比对' -Code $r8.Code -Output $r8.Output -ExpectedKeywords @('不一致') -Command 'pwsh tools/export-tables.ps1 -Check')

    # 8b) 显式断言配置值真实驱动行为：用 ArenaRules.DeployWave 以读到的配置血量布场，断言敌人血量与投射物伤害由该值驱动。
    $arenaSpecProbe = Join-Path $script:copyRoot 'tests/AIFramework.Features.Tests/Feature.Arena/ArenaWaveConfigDriveTests.cs'
    Write-Utf8 -Path $arenaSpecProbe -Content @"
using System;
using System.IO;
using System.Text.Json;
using AIFramework.Contracts.Gameplay;
using AIFramework.Features.Arena;
using AIFramework.Features.Tests.Fakes;
using AIFramework.Kernel.Realtime;
using Xunit;

namespace AIFramework.Features.Tests.Arena
{
    public sealed class ArenaWaveConfigDriveTests
    {
        [Fact]
        public void FirstWave_EnemyHpFromConfigTable_DrivesDeployWaveAndProjectileDamage()
        {
            string? dir = AppContext.BaseDirectory;
            string? root = null;
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir, "AIFramework.Pure.sln"))) { root = dir; break; }
                dir = Path.GetDirectoryName(dir);
            }
            Assert.NotNull(root);
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "tables", "TbArenaWave.json")));
            int stepHp = 0;
            foreach (JsonElement row in doc.RootElement.GetProperty("rows").EnumerateArray())
            {
                if (row.GetProperty("waveIndex").GetInt32() == 1)
                {
                    stepHp = row.GetProperty("enemyHp").GetInt32();
                }
            }
            Assert.True(stepHp > 0);

            var init = new GameplayInitData(1, 42, 8);
            var world = new BattleWorld(in init, null!, Array.Empty<ISkillInteractionPhase>());
            var spec = new WaveSpec(1, 0.35f, enemyHp: stepHp);
            UnitHandle hero = ArenaRules.DeployWave(world, in spec);
            Assert.True(hero.IsValid);
            IUnitWorldReadView units = world;
            IProjectileWorldReadView projectiles = world;
            Assert.Equal(stepHp, units[1].Hp);
            Assert.Equal(Math.Max(14, stepHp), projectiles[0].Damage);
        }
    }
}
"@
    $arenaSpecProbeRun = $false
    $r8b = Invoke-TestProject -Project 'tests/AIFramework.Features.Tests/AIFramework.Features.Tests.csproj' -LogName 'Fault-08b-arena-drive-test' -Filter 'FullyQualifiedName~ArenaWaveConfigDriveTests'
    $s8b = Get-TestSummary $r8b.Output
    $arenaSpecProbeRun = ($r8b.Code -eq 0) -and ($s8b.Failed -eq 0) -and ($s8b.Skipped -eq 0) -and ($s8b.Passed -ge 1)
    $detail8b = if ($arenaSpecProbeRun) { "ArenaWaveConfigDriveTests 通过（Passed=$($s8b.Passed)）：首波 enemyHp 从 TbArenaWave.json 读出并驱动 DeployWave 敌人血量与投射物伤害" } else { "ArenaWaveConfigDriveTests 失败（exit=$($r8b.Code), Passed=$($s8b.Passed)）：$($r8b.Output)" }
    Add-CheckResult -Module 'Faults' -Name '故障 8b：配置值显式驱动行为（ArenaRulesTests 同类断言）' -Passed $arenaSpecProbeRun -Detail $detail8b -Command 'dotnet test tests/AIFramework.Features.Tests --filter ArenaWaveConfigDriveTests'
    if (Test-Path -LiteralPath $arenaSpecProbe) { Remove-Item -LiteralPath $arenaSpecProbe -Force }

    $faults = @($script:checkResults | Where-Object { $_.Module -eq 'Faults' })
    $wallSw.Stop()
    Add-Step -Name 'Faults 总耗时' -Seconds $wallSw.Elapsed.TotalSeconds -Detail "注入 $($faults.Count) 项，通过 $((@($faults | Where-Object { $_.Passed })).Count) 项"
}

# ---------------------------------------------------------------------------------------------
# 模块 3：Scale
# ---------------------------------------------------------------------------------------------

function New-ScaleSliceSource {
    param([string]$Name)
    return New-SessionSliceSource -Name $Name -Responsibility "扩展基准合成切片 $Name：极薄可变步长会话与步长契约，结算 Detail 恒为 null。" -ModeSummary '扩展成本基准合成切片：与持续行为会话同构，唯一类名与卡带 ID。'
}

function Invoke-ScaleModule {
    Write-Host ''
    Write-Host '========== 模块 3：Scale（1 / 10 / 100 合成切片扩展成本） =========='
    $counts = @($ScaleCounts | Sort-Object)
    foreach ($n in $counts) {
        Assert-True ($n -ge 1) "ScaleCounts 必须为正整数：$n"
        $scaleLabel = "Scale-$n"
        Write-Host "[06B] 开始 Scale N=$n"
        $wallSw = [System.Diagnostics.Stopwatch]::StartNew()

        Reset-IsolatedCopy
        $names = 1..$n | ForEach-Object { 'Scale_S{0:D3}' -f $_ }
        foreach ($name in $names) {
            $s = New-ScaleSliceSource -Name $name
            Install-SliceFiles -Slice $s
        }
        $gen = Invoke-SliceTool -Arguments 'generate' -LogName "$scaleLabel-generate"
        Assert-True ($gen.Code -eq 0) "[$scaleLabel] generate 失败：$($gen.Output)"
        $addCommit = Invoke-Git -ArgumentList @('add', '-A') -LogName "$scaleLabel-git-add"
        Assert-True ($addCommit.Code -eq 0) "[$scaleLabel] git add 失败：$($addCommit.Output)"
        $commit = Invoke-Git -ArgumentList @('commit', '-q', '-m', "scale-$n baseline") -LogName "$scaleLabel-git-commit"
        Assert-True ($commit.Code -eq 0) "[$scaleLabel] git commit 失败：$($commit.Output)"

        $target = 'Scale_S001'
        $targetImpl = Join-Path $script:copyRoot "src/AIFramework.Features/Feature.$target/${target}Session.cs"
        $targetOrig = Get-Content -LiteralPath $targetImpl -Raw
        $targetTestRel = "tests/AIFramework.Features.Tests/Feature.$target/${target}Tests.cs"

        # 1. 冷编译（--no-incremental）
        $cold = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'AIFramework.Pure.sln', '--no-incremental', '-v', 'q', '--nologo') -LogName "$scaleLabel-cold-build"
        Assert-BuildClean -Result $cold -Label "[$scaleLabel] 冷编译"

        # 2. 热增量编译（改动 1 个目标切片实现文件）
        $hotEdit = $targetOrig.Replace('public int StepCount { get { return _stepCount; } }', "public int StepCount { get { return _stepCount; } } // hot-edit 1")
        Assert-True ($hotEdit -ne $targetOrig) "[$scaleLabel] 热改动注入点未命中"
        Write-Utf8 -Path $targetImpl -Content $hotEdit
        $warm = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'AIFramework.Pure.sln', '-v', 'q', '--nologo') -LogName "$scaleLabel-warm-build"
        Assert-BuildClean -Result $warm -Label "[$scaleLabel] 热增量编译"

        # 3. 单切片过滤测试（--no-build）
        $singleTest = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('test', 'tests/AIFramework.Features.Tests/AIFramework.Features.Tests.csproj', '--no-build', '--filter', "FullyQualifiedName~AIFramework.Features.Tests.$target.", '-v', 'q', '--nologo') -LogName "$scaleLabel-single-test"
        Assert-True ($singleTest.Code -eq 0) "[$scaleLabel] 单切片测试失败：$($singleTest.Output)"
        $singleSummary = Get-TestSummary $singleTest.Output
        Assert-True ($singleSummary.Failed -eq 0 -and $singleSummary.Skipped -eq 0 -and $singleSummary.Passed -ge 3) "[$scaleLabel] 单切片测试统计异常：Passed=$($singleSummary.Passed) Failed=$($singleSummary.Failed) Skipped=$($singleSummary.Skipped)"

        # 4. slicetool check：拆分 dotnet build tools/slicetool 与纯 SliceTool.dll check
        $toolBuild = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'tools/slicetool/SliceTool.csproj', '-v', 'q', '--nologo') -LogName "$scaleLabel-slicetool-build"
        Assert-True ($toolBuild.Code -eq 0) "[$scaleLabel] slicetool 构建失败：$($toolBuild.Output)"
        $toolDll = Join-Path $script:copyRoot 'artifacts/bin/SliceTool/Debug/net10.0/SliceTool.dll'
        $hotCheck = Invoke-InCopy -FileName 'dotnet' -ArgumentList @($toolDll, 'check') -LogName "$scaleLabel-check-hot"
        Assert-True ($hotCheck.Code -eq 0) "[$scaleLabel] 热状态 slicetool check 失败：$($hotCheck.Output)"

        # 5. 连续 HotRuns 次 verify-slice（每次真实修改目标切片注释模拟热编辑）
        $verifyTimes = New-Object System.Collections.Generic.List[double]
        $verifyFullTriggered = 0
        for ($i = 1; $i -le $HotRuns; $i++) {
            $next = $targetOrig.Replace('public int StepCount { get { return _stepCount; } }', "public int StepCount { get { return _stepCount; } } // hot-edit run-$i")
            Assert-True ($next -ne $targetOrig) "[$scaleLabel] verify-slice 第 $i 次热改动注入点未命中"
            Write-Utf8 -Path $targetImpl -Content $next
            $vs = Invoke-InCopy -FileName 'pwsh' -ArgumentList @('-NoProfile', '-NonInteractive', '-File', 'tools/verify-slice.ps1', '-Id', $target) -LogName "$scaleLabel-verify-$i"
            Assert-True ($vs.Code -eq 0) "[$scaleLabel] verify-slice 第 $i 次失败（exit=$($vs.Code)）：$($vs.Output)"
            if ($vs.Output -match '扩大到离线全量') { $verifyFullTriggered++ }
            $verifyTimes.Add($vs.Seconds)
        }
        $verifyArr = [double[]]$verifyTimes.ToArray()

        # 6. 仅改本切片注册 JSON（不破坏 Builtins.g.cs 生成顺序）：verify-slice 不得触发 Full 扩圈
        $regImpl = Join-Path $script:copyRoot "src/Adapters/Registrations/$target.json"
        $regOrig = Get-Content -LiteralPath $regImpl -Raw
        $regMut = $regOrig.Replace('"Order": 60', '"Order":  60')
        Assert-True ($regMut -ne $regOrig) "[$scaleLabel] 注册 JSON 改动点未命中"
        Write-Utf8 -Path $regImpl -Content $regMut
        $regVerify = Invoke-InCopy -FileName 'pwsh' -ArgumentList @('-NoProfile', '-NonInteractive', '-File', 'tools/verify-slice.ps1', '-Id', $target) -LogName "$scaleLabel-verify-registry-edit"
        $regPassed = ($regVerify.Code -eq 0) -and ($regVerify.Output -notmatch '扩大到离线全量')
        $regDetail = if ($regVerify.Code -ne 0) {
            "verify-slice 失败（exit=$($regVerify.Code)）：$($regVerify.Output)"
        } elseif ($regVerify.Output -match '扩大到离线全量') {
            "触发 Full 全仓扩圈：$($regVerify.Output)"
        } else {
            "未触发 Full 全仓扩圈，耗时 $($regVerify.Seconds)s"
        }
        Add-CheckResult -Module 'Scale' -Name "Scale N=$n：改注册 JSON 不扩圈" -Passed $regPassed -Detail $regDetail -Command "pwsh tools/verify-slice.ps1 -Id $target"

        $wallSw.Stop()
        $sliceCount = @(Get-ChildItem -LiteralPath (Join-Path $script:copyRoot 'src/AIFramework.Features') -Directory -Filter 'Feature.*').Count
        $data = [pscustomobject]@{
            N                   = $n
            TotalSlices         = $sliceCount
            ColdBuildSeconds    = $cold.Seconds
            WarmBuildSeconds    = $warm.Seconds
            SingleTestSeconds   = $singleTest.Seconds
            SingleTestPassed    = $singleSummary.Passed
            SliceToolBuildSec   = $toolBuild.Seconds
            SliceToolCheckSec   = $hotCheck.Seconds
            VerifyRuns          = $HotRuns
            VerifyMedian        = Get-Median -Values $verifyArr
            VerifyP95           = Get-Percentile -Values $verifyArr -Percentile 95
            VerifyMin           = ($verifyArr | Measure-Object -Minimum).Minimum
            VerifyMax           = ($verifyArr | Measure-Object -Maximum).Maximum
            VerifyAll           = @($verifyArr)
            VerifyFullTriggered = $verifyFullTriggered
            RegistryEditPassed  = $regPassed
            RegistryEditSec     = $regVerify.Seconds
            WallSeconds         = $wallSw.Elapsed.TotalSeconds
        }
        $script:measurements[$n] = $data
        Write-Host ("[06B] Scale N={0}（总切片 {1}）：冷编译 {2}s / 热增量 {3}s / 单切片测试 {4}s（通过 {5}）/ slicetool build {6}s + check {7}s / verify 中位数 {8}s P95 {9}s / 改注册 JSON 不扩圈={10}" -f $n, $sliceCount, $cold.Seconds, $warm.Seconds, $singleTest.Seconds, $singleSummary.Passed, $toolBuild.Seconds, $hotCheck.Seconds, $data.VerifyMedian, $data.VerifyP95, $regPassed)
        Add-Step -Name "Scale N=$n 总耗时" -Seconds $wallSw.Elapsed.TotalSeconds -Detail "冷 $($cold.Seconds)s / 热 $($warm.Seconds)s / 单测 $($singleTest.Seconds)s / check $([math]::Round($toolBuild.Seconds + $hotCheck.Seconds, 2))s / verify 中位 $($data.VerifyMedian)s"
    }
}

# ---------------------------------------------------------------------------------------------
# 报告
# ---------------------------------------------------------------------------------------------

function Get-EnvironmentInfo {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $cs = Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue
    $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
    $sdkList = (& dotnet --list-sdks 2>$null) -join '; '
    $ps = $PSVersionTable.PSVersion.ToString()
    $git = (& git --version 2>$null)
    return [pscustomobject]@{
        OS         = if ($os) { "$($os.Caption) $($os.Version)" } else { [System.Environment]::OSVersion.VersionString }
        CPU        = if ($cpu) { "$($cpu.Name) / $($cpu.NumberOfLogicalProcessors) 逻辑核" } else { '未知' }
        MemoryGB   = if ($cs) { [math]::Round($cs.TotalPhysicalMemory / 1GB, 1) } else { 0 }
        Dotnet     = if ($sdkList) { $sdkList } else { '未知' }
        PowerShell = $ps
        Git        = if ($git) { $git } else { '未知' }
        Branch     = (& git -C $mainRoot rev-parse --abbrev-ref HEAD 2>$null)
        Commit     = (& git -C $mainRoot rev-parse --short HEAD 2>$null)
        Machine    = [System.Environment]::MachineName
        Timestamp  = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz')
    }
}

function Format-Seconds {
    param($Value)
    return ('{0:N3}' -f [double]$Value)
}

function New-MarkdownReport {
    $env = Get-EnvironmentInfo
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine('# 06B-1 扩展成本与并行装配实证报告')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('- 生成时间：' + $env.Timestamp)
    [void]$sb.AppendLine('- 运行模式：`' + $Mode + '`（ScaleCounts=' + ($ScaleCounts -join ',') + '，HotRuns=' + $HotRuns + '）')
    [void]$sb.AppendLine('- 仓库：分支 `' + $env.Branch + '`，commit `' + $env.Commit + '`')
    [void]$sb.AppendLine('- 隔离副本：`' + $tempRoot + '`（' + $(if ($script:keepTempEffective) { '保留，-KeepTemp' } else { '已自动清理' }) + '）')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 1. 环境')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 项目 | 值 |')
    [void]$sb.AppendLine('| --- | --- |')
    [void]$sb.AppendLine("| 机器 | $($env.Machine) |")
    [void]$sb.AppendLine("| 操作系统 | $($env.OS) |")
    [void]$sb.AppendLine("| CPU | $($env.CPU) |")
    [void]$sb.AppendLine("| 内存 | $($env.MemoryGB) GB |")
    [void]$sb.AppendLine("| .NET SDK | $($env.Dotnet) |")
    [void]$sb.AppendLine("| PowerShell | $($env.PowerShell) |")
    [void]$sb.AppendLine("| Git | $($env.Git) |")
    [void]$sb.AppendLine('')

    [void]$sb.AppendLine('## 2. 结果判定总览')
    [void]$sb.AppendLine('')
    $checks = @($script:checkResults.ToArray())
    $passCount = @($checks | Where-Object { $_.Passed }).Count
    [void]$sb.AppendLine("共 $($checks.Count) 项断言，通过 $passCount 项，失败 $($checks.Count - $passCount) 项。")
    [void]$sb.AppendLine('')
    if ($checks.Count -gt 0) {
        [void]$sb.AppendLine('| 模块 | 检查项 | 结果 | 详情 |')
        [void]$sb.AppendLine('| --- | --- | --- | --- |')
        foreach ($c in $checks) {
            $detail = ($c.Detail -replace '\|', '\|' -replace '\r?\n', ' ')
            [void]$sb.AppendLine("| $($c.Module) | $($c.Name) | $(if ($c.Passed) { '通过' } else { '失败' }) | $detail |")
        }
    } else {
        [void]$sb.AppendLine('（本次运行无记录项）')
    }
    [void]$sb.AppendLine('')

    if ($script:parallelData) {
        $p = $script:parallelData
        [void]$sb.AppendLine('## 3. Parallel：极薄无内容契约夹具与任意合并顺序')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('三组夹具均在隔离副本内从零手写，零 `Contracts` 改动：')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| 夹具 | 实现 .cs | 测试 .cs | CONTRACT.md | 注册 JSON | 手写合计 | .meta | 注册文件 |')
        [void]$sb.AppendLine('| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |')
        foreach ($s in $p.Slices) {
            [void]$sb.AppendLine("| $($s.Name) | $($s.ImplCount) | $($s.TestCount) | $($s.Contract) | $($s.Registry) | $($s.TotalHand) | $($s.MetaCount) | ``$($s.RegistryFile)`` |")
        }
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine("- 手写文件集合互斥：$(if ($p.Overlaps.Count -eq 0) { '通过（0 重叠）' } else { '失败：' + ($p.Overlaps -join '; ') })")
        [void]$sb.AppendLine("- 正向合并顺序：``$($p.Forward.Order)``")
        [void]$sb.AppendLine("- 反向合并顺序：``$($p.Reverse.Order)``")
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('步骤耗时（秒）：')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| 顺序 | generate | build | check | test | 通过用例 |')
        [void]$sb.AppendLine('| --- | ---: | ---: | ---: | ---: | ---: |')
        for ($i = 0; $i -lt $p.Forward.Times.Count; $i++) {
            $t = $p.Forward.Times[$i]
            [void]$sb.AppendLine("| 正向步骤 $($i + 1) | $(Format-Seconds $t.Generate) | $(Format-Seconds $t.Build) | $(Format-Seconds $t.Check) | $(Format-Seconds $t.Test) | $($t.Passed) |")
        }
        for ($i = 0; $i -lt $p.Reverse.Times.Count; $i++) {
            $t = $p.Reverse.Times[$i]
            [void]$sb.AppendLine("| 反向步骤 $($i + 1) | $(Format-Seconds $t.Generate) | $(Format-Seconds $t.Build) | $(Format-Seconds $t.Check) | $(Format-Seconds $t.Test) | $($t.Passed) |")
        }
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('两端 Builtins.g.cs 哈希：')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| 生成物 | 正向 A→B→C | 反向 C→B→A | 一致 |')
        [void]$sb.AppendLine('| --- | --- | --- | --- |')
        foreach ($key in @($script:unityBuiltinsRel, $script:consoleBuiltinsRel)) {
            $a = $p.Forward.Hashes[$key]; $b = $p.Reverse.Hashes[$key]
            [void]$sb.AppendLine("| ``$key`` | ``$a`` | ``$b`` | $(if ($a -eq $b) { '是' } else { '否' }) |")
        }
        [void]$sb.AppendLine("| 合并哈希 | ``$($p.Forward.Hashes['combined'])`` | ``$($p.Reverse.Hashes['combined'])`` | $(if ($p.SameHash) { '是' } else { '否' }) |")
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine("- Parallel 总耗时：$(Format-Seconds $p.Seconds) 秒")
        [void]$sb.AppendLine('')
    }

    if ($script:measurements.Count -gt 0) {
        $keys = @($script:measurements.Keys | Sort-Object)
        [void]$sb.AppendLine('## 4. Scale：合成切片扩展成本')
        [void]$sb.AppendLine('')
        $baseSliceCount = @(Get-ChildItem -LiteralPath (Join-Path $mainRoot 'src/AIFramework.Features') -Directory -Filter 'Feature.*').Count
        [void]$sb.AppendLine("每个 N 表示：仓库原有 $baseSliceCount 个 Feature.* 切片 + N 个极薄 ``Scale_S001..S{N:D3}`` 合成切片（无内容契约、每切片 1 实现 + 1 测试 + 1 契约 + 1 注册，零 Contracts 改动）。")
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| 指标 | ' + (($keys | ForEach-Object { "N=$_" }) -join ' | ') + ' |')
        [void]$sb.AppendLine('| --- | ' + (($keys | ForEach-Object { '---:' }) -join ' | ') + ' |')
        $rows = @(
            @('切片总数', { param($d) "$($d.TotalSlices)" }),
            @('冷编译 dotnet build --no-incremental（秒）', { param($d) Format-Seconds $d.ColdBuildSeconds }),
            @('热增量编译（改 1 个目标切片，秒）', { param($d) Format-Seconds $d.WarmBuildSeconds }),
            @('单切片过滤测试 --no-build（秒）', { param($d) Format-Seconds $d.SingleTestSeconds }),
            @('单切片测试通过数', { param($d) "$($d.SingleTestPassed)" }),
            @('slicetool 构建耗时（秒）', { param($d) Format-Seconds $d.SliceToolBuildSec }),
            @('SliceTool.dll check 纯耗时（秒）', { param($d) Format-Seconds $d.SliceToolCheckSec }),
            @("verify-slice 热增量 ×$HotRuns 中位数（秒）", { param($d) Format-Seconds $d.VerifyMedian }),
            @("verify-slice 热增量 P95（秒）", { param($d) Format-Seconds $d.VerifyP95 }),
            @("verify-slice 最小（秒）", { param($d) Format-Seconds $d.VerifyMin }),
            @("verify-slice 最大（秒）", { param($d) Format-Seconds $d.VerifyMax }),
            @('verify-slice 触发 Full 扩圈次数', { param($d) "$($d.VerifyFullTriggered)" }),
            @('改注册 JSON verify-slice 不扩圈', { param($d) $(if ($d.RegistryEditPassed) { '通过' } else { '失败' }) }),
            @('改注册 JSON verify-slice 耗时（秒）', { param($d) Format-Seconds $d.RegistryEditSec }),
            @('模块墙钟总耗时（秒）', { param($d) Format-Seconds $d.WallSeconds })
        )
        foreach ($row in $rows) {
            $label = $row[0]; $getter = $row[1]
            $vals = foreach ($k in $keys) { & $getter $script:measurements[$k] }
            [void]$sb.AppendLine("| $label | " + ($vals -join ' | ') + ' |')
        }
        [void]$sb.AppendLine('')
        foreach ($k in $keys) {
            $d = $script:measurements[$k]
            [void]$sb.AppendLine("- N=$k 的 verify-slice 原始采样（秒）：" + ((@($d.VerifyAll) | ForEach-Object { Format-Seconds $_ }) -join ', '))
        }
        [void]$sb.AppendLine('')

        $base1 = if ($script:measurements.ContainsKey(1)) { $script:measurements[1] } else { $null }
        $base10 = if ($script:measurements.ContainsKey(10)) { $script:measurements[10] } else { $null }
        if ($base10 -and $script:measurements.ContainsKey(100)) {
            $d100 = $script:measurements[100]
            [void]$sb.AppendLine('### 100 相对 10 的比值')
            [void]$sb.AppendLine('')
            [void]$sb.AppendLine('| 指标 | N=10 | N=100 | 比值(100/10) |')
            [void]$sb.AppendLine('| --- | ---: | ---: | ---: |')
            $pairs = @(
                @('冷编译', $base10.ColdBuildSeconds, $d100.ColdBuildSeconds),
                @('热增量编译', $base10.WarmBuildSeconds, $d100.WarmBuildSeconds),
                @('单切片过滤测试', $base10.SingleTestSeconds, $d100.SingleTestSeconds),
                @('SliceTool.dll check', $base10.SliceToolCheckSec, $d100.SliceToolCheckSec),
                @('verify-slice 中位数', $base10.VerifyMedian, $d100.VerifyMedian),
                @('verify-slice P95', $base10.VerifyP95, $d100.VerifyP95)
            )
            foreach ($pair in $pairs) {
                $ratio = if ($pair[1] -gt 0) { '{0:N2}×' -f ($pair[2] / $pair[1]) } else { '—' }
                [void]$sb.AppendLine("| $($pair[0]) | $(Format-Seconds $pair[1]) | $(Format-Seconds $pair[2]) | $ratio |")
            }
            [void]$sb.AppendLine('')
            $coldExpl = if ($d100.ColdBuildSeconds -gt 0 -and $base10.ColdBuildSeconds -gt 0) { '{0:N1}%' -f ((($d100.ColdBuildSeconds - $base10.ColdBuildSeconds) / $base10.ColdBuildSeconds) * 100) } else { '—' }
            $verifyExpl = if ($base10.VerifyMedian -gt 0) { '{0:N1}%' -f ((($d100.VerifyMedian - $base10.VerifyMedian) / $base10.VerifyMedian) * 100) } else { '—' }
            [void]$sb.AppendLine('### 常数开销分析')
            [void]$sb.AppendLine('')
            [void]$sb.AppendLine("- 切片数增加 90 个（10→100）时，冷编译增量 $coldExpl，verify-slice 中位数增量 $verifyExpl。")
            [void]$sb.AppendLine('- 冷编译与热增量的固定成本由 `dotnet` 进程启动、MSBuild 载入、Roslyn 编译 `Contracts/Core/Kernel/Features/Analyzer` 与测试程序集构成，远大于 N 个极薄切片的线性部分；因此 100/10 的比值应明显低于 10×。')
            [void]$sb.AppendLine('- 单切片过滤测试与 verify-slice 的固定成本由 `dotnet test` 启动、VSTest 发现、加载测试程序集与 `slice-inspect` 的 `dotnet build tools/slicetool` 构成；纯 `SliceTool.dll check` 随切片数线性增长，是观察规模效应的最敏感指标。')
            [void]$sb.AppendLine('- 改注册 JSON 不扩圈依赖 `verify-slice.ps1` 的差异分支：`src/Adapters/Registrations/<本切片>.json` 命中 `$slice.Assembly` 留在局部验收；若本项失败说明差异判定或隔离副本 git 状态失真。')
            [void]$sb.AppendLine('')
        }
        if ($base1 -and $base10) {
            [void]$sb.AppendLine('### 10 相对 1 的比值')
            [void]$sb.AppendLine('')
            [void]$sb.AppendLine('| 指标 | N=1 | N=10 | 比值(10/1) |')
            [void]$sb.AppendLine('| --- | ---: | ---: | ---: |')
            foreach ($pair in @(
                    @('冷编译', $base1.ColdBuildSeconds, $base10.ColdBuildSeconds),
                    @('热增量编译', $base1.WarmBuildSeconds, $base10.WarmBuildSeconds),
                    @('单切片过滤测试', $base1.SingleTestSeconds, $base10.SingleTestSeconds),
                    @('SliceTool.dll check', $base1.SliceToolCheckSec, $base10.SliceToolCheckSec),
                    @('verify-slice 中位数', $base1.VerifyMedian, $base10.VerifyMedian),
                    @('verify-slice P95', $base1.VerifyP95, $base10.VerifyP95))) {
                $ratio = if ($pair[1] -gt 0) { '{0:N2}×' -f ($pair[2] / $pair[1]) } else { '—' }
                [void]$sb.AppendLine("| $($pair[0]) | $(Format-Seconds $pair[1]) | $(Format-Seconds $pair[2]) | $ratio |")
            }
            [void]$sb.AppendLine('')
        }
        [void]$sb.AppendLine('### 合成样本失真范围说明')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('- 合成切片是“极薄无内容契约”样本：每片仅 1 个实现类（约 70 行）+ 1 个测试类（3 个用例）+ 1 份 CONTRACT.md + 1 个注册 JSON，真实业务切片（如 Quest/DailySignIn/Achievement）通常含多文件、子表 Reader、Presenter、查询处理器与数十个用例，单个切片的 Roslyn/analyzer 工作量高于合成样本。')
        [void]$sb.AppendLine('- 合成样本未使用 `in` 语义解析之外的复杂泛型、未引用子表或 CQE 消息，因此 `slicetool` 的语义扫描与 ArchTests 的扫描压力偏轻；真实切片规模下 `SliceTool.dll check` 的斜率可能更大。')
        [void]$sb.AppendLine('- 未包含 Unity 编辑器导入/编译与 ECS/IL2CPP 构建时间；本报告只覆盖 `AIFramework.Pure.sln` 的纯逻辑无头链路。')
        [void]$sb.AppendLine('- 计时为单机多次采样：热增量 verify-slice 取 $HotRuns 次中位数与 P95，其余为单次；进程启动抖动会放大 N=1 的常数项。')
        [void]$sb.AppendLine(('- 报告中的“总切片数”= 基线 {0} + N（按 `src/AIFramework.Features/Feature.*` 目录计），与 slicetool 的切片计数一致。' -f $baseSliceCount))
        [void]$sb.AppendLine('')
    }

    [void]$sb.AppendLine('## 5. 步骤耗时明细')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 步骤 | 耗时（秒） | 说明 |')
    [void]$sb.AppendLine('| --- | ---: | --- |')
    foreach ($step in $script:stepResults) {
        [void]$sb.AppendLine("| $($step.Name) | $(Format-Seconds $step.Seconds) | $(($step.Detail -replace '\|','\|' -replace '\r?\n',' ')) |")
    }
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 6. 复现方式')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('```powershell')
    [void]$sb.AppendLine('pwsh tools/verify-06b-scale.ps1 -Mode All')
    [void]$sb.AppendLine('pwsh tools/verify-06b-scale.ps1 -Mode Parallel')
    [void]$sb.AppendLine('pwsh tools/verify-06b-scale.ps1 -Mode Faults')
    [void]$sb.AppendLine("pwsh tools/verify-06b-scale.ps1 -Mode Scale -ScaleCounts 1,10,100 -HotRuns $HotRuns")
    [void]$sb.AppendLine('```')
    [void]$sb.AppendLine('')
    return $sb.ToString()
}

# ---------------------------------------------------------------------------------------------
# 入口
# ---------------------------------------------------------------------------------------------

try {
    if (Test-Path -LiteralPath $tempRoot) { [System.IO.Directory]::Delete($tempRoot, $true) }
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null

    Write-Host '[06B] 构造隔离副本并预热...'
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    New-IsolatedCopy -Destination $tempRoot
    $script:copyRoot = $tempRoot
    Add-Step -Name '隔离副本复制与 git init' -Seconds $sw.Elapsed.TotalSeconds -Detail 'src/tests/tools/tables/unity 元数据 + Luban'

    $sw.Restart()
    $baseline = Invoke-CopyBuild -LogName 'baseline-build'
    Assert-BuildClean -Result $baseline -Label '基线'
    Add-Step -Name '隔离副本基线 dotnet build' -Seconds $baseline.Seconds

    $toolBaseline = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'tools/slicetool/SliceTool.csproj', '-v', 'q', '--nologo') -LogName 'baseline-tools-slicetool'
    Assert-True ($toolBaseline.Code -eq 0) "基线 slicetool 构建失败：$($toolBaseline.Output)"
    $toolBaseline2 = Invoke-InCopy -FileName 'dotnet' -ArgumentList @('build', 'tools/tablegen/TableGen.csproj', '-v', 'q', '--nologo') -LogName 'baseline-tools-tablegen'
    Assert-True ($toolBaseline2.Code -eq 0) "基线 tablegen 构建失败：$($toolBaseline2.Output)"
    Add-Step -Name '隔离副本基线工具构建（slicetool/tablegen）' -Seconds ($toolBaseline.Seconds + $toolBaseline2.Seconds)

    if ($Mode -in @('All', 'Parallel')) { Invoke-ParallelModule }
    if ($Mode -in @('All', 'Faults')) { Invoke-FaultsModule }
    if ($Mode -in @('All', 'Scale')) { Invoke-ScaleModule }
} catch {
    $script:failed = $true
    Add-CheckResult -Module 'Harness' -Name '脚本执行异常' -Passed $false -Detail $_.Exception.Message
    Write-Host "[06B] 异常：$($_.Exception.Message)" -ForegroundColor Red
    Write-Host ($_.ScriptStackTrace) -ForegroundColor DarkRed
} finally {
    # 报告始终写出（含失败信息）。
    try {
        $reportDir = Split-Path -Parent $reportFull
        if ($reportDir -and -not (Test-Path -LiteralPath $reportDir)) { New-Item -ItemType Directory -Path $reportDir -Force | Out-Null }
        $markdown = New-MarkdownReport
        Write-Utf8 -Path $reportFull -Content $markdown
        Write-Host "[06B] 报告已写入：$reportFull"
    } catch {
        Write-Host "[06B] 报告写出失败：$($_.Exception.Message)" -ForegroundColor Red
    }
    if (-not $script:keepTempEffective) {
        try {
            if (Test-Path -LiteralPath $tempRoot) {
                [System.IO.Directory]::Delete($tempRoot, $true)
                Write-Host "[06B] 已清理隔离副本：$tempRoot"
            }
            if (Test-Path -LiteralPath $logDir) { [System.IO.Directory]::Delete($logDir, $true) }
        } catch { }
    } else {
        Write-Host "[06B] -KeepTemp 已指定，保留隔离副本：$tempRoot（日志：$logDir）"
    }
}

$failedChecks = @($script:checkResults | Where-Object { -not $_.Passed })
if ($script:failed -or $failedChecks.Count -gt 0) {
    Write-Host "[06B] 失败项：$($failedChecks.Count) 项" -ForegroundColor Red
    foreach ($c in $failedChecks) { Write-Host "  - [$($c.Module)] $($c.Name)：$($c.Detail)" }
    exit 1
}
Write-Host "[06B] 全部检查通过（$($script:checkResults.Count) 项）" -ForegroundColor Green
exit 0
