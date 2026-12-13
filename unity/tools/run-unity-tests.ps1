<#
.SYNOPSIS
    在没有"独占工程"的 Unity Editor 时，离屏跑 Unity EditMode 测试。

.DESCRIPTION
    与 generate-scenes.ps1 同源：把仓库复制到临时目录（保留 Library 增量导入），
    在副本里执行 `Unity -batchmode -runTests -testPlatform EditMode`，把结果 XML 解析成
    通过/失败数并打印失败用例名。

    为什么要这么绕：Unity 同一工程同时只能被一个进程打开；用户开着编辑器时直接对
    `unity/` 跑 batchmode 会被 abort。副本方案让"真 Unity 测试"也能进日常流程。

.NOTES
    需要已激活的 Unity 编辑器与副本工程里已安装 com.unity.test-framework（manifest 已声明）。

.EXAMPLE
    pwsh unity/tools/run-unity-tests.ps1
    pwsh unity/tools/run-unity-tests.ps1 -TestPlatform PlayMode
#>
[CmdletBinding()]
param(
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe',
    [string]$WorkDir = (Join-Path ([System.IO.Path]::GetTempPath()) 'aifw-scene-gen'),
    [ValidateSet('EditMode', 'PlayMode')]
    [string]$TestPlatform = 'EditMode',
    [string]$Filter = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path (Join-Path $repoRoot 'AIFramework.Pure.sln'))) {
    throw "请在仓库根目录执行：找不到 AIFramework.Pure.sln"
}

if (-not (Test-Path $UnityPath)) {
    throw "找不到 Unity 可执行文件：$UnityPath（用 -UnityPath 指定）"
}

$workProject = Join-Path $WorkDir 'unity'
if (-not (Test-Path $workProject)) {
    throw "副本工程不存在：$WorkDir。请先跑一次 pwsh unity/tools/generate-scenes.ps1 建立副本。"
}

# 找出"正在占用指定副本工程"的 Unity 编辑器进程。
# 判定依据是命令行里的 -projectPath（而不是进程名）：本机可能同时开着用户自己的编辑器工程，
# 那些进程不能算、更不能被等待或强杀。
# 用 CIM 读命令行需要权限；读不到时退回"按进程名判定"，宁可多等也不误杀。
function Get-UnityPidsForProject {
    param([Parameter(Mandatory = $true)][string] $ProjectPath)

    $normalized = [System.IO.Path]::GetFullPath($ProjectPath).TrimEnd('\', '/')

    try {
        $procs = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='Unity.exe'" -ErrorAction Stop)
    } catch {
        return @(Get-Process -Name Unity -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    }

    $matched = @()
    foreach ($p in $procs) {
        $cmd = $p.CommandLine
        if ([string]::IsNullOrEmpty($cmd)) {
            # 命令行不可读（权限/已退出）：无法判定归属，保守地按"可能是它"处理。
            $matched += $p.ProcessId
            continue
        }

        if ($cmd.IndexOf($normalized, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            $matched += $p.ProcessId
        }
    }

    return $matched
}

function Sync-Sources {
    $pairs = @(
        @{ Src = 'src'; Dst = Join-Path $WorkDir 'src'; Exclude = @('obj', 'bin', 'artifacts') },
        @{ Src = 'unity/Assets'; Dst = Join-Path $WorkDir 'unity/Assets'; Exclude = @() },
        @{ Src = 'unity/Packages'; Dst = Join-Path $WorkDir 'unity/Packages'; Exclude = @() },
        @{ Src = 'unity/ProjectSettings'; Dst = Join-Path $WorkDir 'unity/ProjectSettings'; Exclude = @() }
    )

    foreach ($pair in $pairs) {
        $args = @((Join-Path $repoRoot $pair.Src), $pair.Dst, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
        if ($pair.Exclude.Count -gt 0) {
            $args += '/XD'
            $args += $pair.Exclude
        }

        & robocopy @args | Out-Null
        if ($LASTEXITCODE -ge 8) {
            throw "复制失败（robocopy 退出码 $LASTEXITCODE）：$($pair.Src)"
        }
    }

    $global:LASTEXITCODE = 0
}

Sync-Sources

$resultsPath = Join-Path $WorkDir ("test-results-$TestPlatform.xml")
$logPath = Join-Path $WorkDir ("tests-$TestPlatform.log")
foreach ($path in @($resultsPath, $logPath)) {
    if (Test-Path $path) {
        Remove-Item -LiteralPath $path -Force
    }
}

$unityArgs = @(
    '-batchmode', '-nographics',
    '-projectPath', $workProject,
    '-runTests', '-testPlatform', $TestPlatform,
    '-testResults', $resultsPath,
    '-logFile', $logPath
)

if ($Filter) {
    $unityArgs += @('-testFilter', $Filter)
}

# 清理上次异常退出残留的工程锁：Unity 崩溃时不会删 Temp/UnityLockfile，
# 下一次 batchmode 会误报"另一个实例已打开该工程"。
$staleLock = Join-Path $workProject 'Temp/UnityLockfile'
if (Test-Path $staleLock) {
    Remove-Item -LiteralPath $staleLock -Force -ErrorAction SilentlyContinue
}
Write-Host "在副本工程里跑 $TestPlatform 测试…"

# Unity.exe 是"启动器"：`& $UnityPath` 会立刻返回，真正的编辑器进程在后台跑并把日志异步写出。
# 因此不能靠调用返回值判断结束，只能按"占用副本工程的编辑器进程"跟踪。
& $UnityPath @unityArgs

$deadline = (Get-Date).AddMinutes(20)
while ((Get-Date) -lt $deadline -and -not (Test-Path $resultsPath)) {
    Start-Sleep -Seconds 3
}

if (-not (Test-Path $resultsPath)) {
    if (Test-Path $logPath) {
        Select-String -Path $logPath -Pattern 'error CS|Exception|Aborting' | Select-Object -First 15 | ForEach-Object { Write-Host $_.Line }
    }

    throw "等待测试结果超时。日志：$logPath"
}

# 结果文件落盘 ≠ 编辑器进程退出：实测关停（Cleanup mono / 释放 Library）还要十几秒。
# 不等它退干净就返回，下一次 batchmode 会以
# "It looks like another Unity instance is running with this project open" abort。
# verify-all.ps1 里 EditMode → PlayMode 是连续两次调用，必然撞上，所以这一步不能省。
$exitDeadline = (Get-Date).AddMinutes(5)
while ($true) {
    $holders = @(Get-UnityPidsForProject $workProject)
    if ($holders.Count -eq 0) {
        break
    }

    if ((Get-Date) -ge $exitDeadline) {
        $pidList = $holders -join ', '
        & taskkill /PID ($holders -join ' ') /F 2>&1 | Out-Null
        throw "Unity 结果已写出但编辑器进程 5 分钟内未退出（PID: $pidList）；已强制结束并放弃本次结果。日志：$logPath"
    }

    Start-Sleep -Seconds 2
}

# 进程已干净退出；若 Unity 异常退出留下锁文件，清掉以免污染下一次调用。
if (Test-Path $staleLock) {
    Remove-Item -LiteralPath $staleLock -Force -ErrorAction SilentlyContinue
}

[xml]$results = $null
$run = $null
# 结果文件在 Unity 退出瞬间可能还没写完（或还停在旧内容），解析失败时给两次重试机会。
for ($attempt = 0; $attempt -lt 3; $attempt++) {
    try {
        [xml]$candidate = Get-Content -LiteralPath $resultsPath -Raw
        if ($null -ne $candidate.'test-run') {
            $results = $candidate
            $run = $candidate.'test-run'
            break
        }
    } catch {
        Write-Host ("测试结果文件尚未写完（第 " + ($attempt + 1) + " 次）：" + $_.Exception.Message)
    }

    Start-Sleep -Seconds 3
}

if ($null -eq $run) {
    throw "测试结果文件格式异常：$resultsPath"
}

$total = $run.total
$passed = $run.passed
$failed = $run.failed
$skipped = $run.skipped

Write-Host ("测试结果：总计 $total，通过 $passed，失败 $failed，跳过 $skipped（$TestPlatform）")

if ([int]$failed -gt 0) {
    Write-Host '—— 失败用例 ——'
    $failedCases = $results.SelectNodes("//test-case[@result='Failed']")
    foreach ($case in $failedCases) {
        Write-Host ("  ✗ " + $case.name)
        $message = $case.SelectSingleNode('failure/message')
        if ($message -and $message.InnerText) {
            Write-Host ("      " + ($message.InnerText.Trim() -split "`n")[0])
        }
    }

    throw "Unity $TestPlatform 测试失败：$failed 个用例不通过（结果：$resultsPath）"
}

Write-Host "Unity $TestPlatform 测试全部通过。"
