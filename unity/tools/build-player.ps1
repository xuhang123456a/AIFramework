<#
.SYNOPSIS
    在副本工程中构建 Windows Player 或导出热更补丁。

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Il2Cpp -MotherOnly

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -PatchOnly

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -YooPatch -PackageVersion 0.2.1
#>
[CmdletBinding()]
param(
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe',
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-scene-gen'),
    [switch]$Il2Cpp,
    [switch]$MotherOnly,
    [switch]$PatchOnly,
    [switch]$YooPatch,
    [string]$PackageVersion = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

# 找出"正在占用指定副本工程"的 Unity 编辑器进程。
# 判定依据是命令行里的 -projectPath：本机可能同时开着用户自己的编辑器工程，那些进程不能算、
# 更不能被等待或强杀。读不到命令行时保守按"可能是它"处理。
function Get-UnityPidsForProject {
    param([Parameter(Mandatory = $true)][string] $ProjectPath)

    $normalized = [IO.Path]::GetFullPath($ProjectPath).TrimEnd('\', '/')

    try {
        $procs = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='Unity.exe'" -ErrorAction Stop)
    } catch {
        return @(Get-Process -Name Unity -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    }

    $matched = @()
    foreach ($p in $procs) {
        $cmd = $p.CommandLine
        if ([string]::IsNullOrEmpty($cmd)) { $matched += $p.ProcessId; continue }
        if ($cmd.IndexOf($normalized, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $matched += $p.ProcessId }
    }

    return $matched
}

if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'AIFramework.Pure.sln'))) {
    throw '找不到 AIFramework.Pure.sln。'
}
if (-not (Test-Path -LiteralPath $UnityPath -PathType Leaf)) {
    throw "找不到 Unity 可执行文件：$UnityPath（用 -UnityPath 指定）"
}
$modeCount = @($Il2Cpp.IsPresent, $PatchOnly.IsPresent, $YooPatch.IsPresent) | Where-Object { $_ } | Measure-Object | Select-Object -ExpandProperty Count
if ($modeCount -gt 1) {
    throw '-Il2Cpp、-PatchOnly 与 -YooPatch 只能指定一个。'
}

function Assert-LocalDirectory([string]$path) {
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (-not $item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "构建副本路径不是普通目录：$path"
        }
    }
}

$WorkDir = [IO.Path]::GetFullPath($WorkDir).TrimEnd('\', '/')
if ($WorkDir -eq $repoRoot) { throw '构建副本目录不能是仓库根。' }
Assert-LocalDirectory $WorkDir
New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null
$workProject = Join-Path $WorkDir 'unity'
Assert-LocalDirectory $workProject

# 只有"真有编辑器进程占用该副本工程"才算冲突。
# 单看 Temp/UnityLockfile 存在会误判：编译失败 / Ctrl+C / 掉电之后 Unity 不会删这个文件，
# 它留在那里是垃圾而不是锁——此时进程数为 0，直接清掉继续构建。
$lockFile = Join-Path $workProject 'Temp/UnityLockfile'
$holders = @(Get-UnityPidsForProject $workProject)
if ($holders.Count -gt 0) {
    throw "副本工程正被 Unity 进程占用（PID: $($holders -join ', ')）：$workProject。请关闭该编辑器后重试。"
}
if (Test-Path -LiteralPath $lockFile) {
    Remove-Item -LiteralPath $lockFile -Force -ErrorAction SilentlyContinue
    Write-Host "已清理上次异常退出残留的工程锁：$lockFile"
}

foreach ($relative in @('src', 'unity/Assets', 'unity/Packages', 'unity/ProjectSettings')) {
    $destination = Join-Path $WorkDir $relative
    Assert-LocalDirectory $destination
    & robocopy (Join-Path $repoRoot $relative) $destination /MIR /XJ /NFL /NDL /NJH /NJS /NP /XD obj bin artifacts | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "复制 $relative 失败（robocopy 退出码 $LASTEXITCODE）。"
    }
}

$isPatchMode = $PatchOnly -or $YooPatch
if ($YooPatch) {
    $entry = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportYooAssetHotUpdatePatch'
    $output = Join-Path $workProject 'Build/HotUpdatePatch/hotupdate-manifest.json'
    $logPath = Join-Path $WorkDir 'build-yoo-patch.log'
    $expectedLog = 'YooAsset 热更补丁包导出完成'
} elseif ($PatchOnly) {
    $entry = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportWindowsPatch'
    $output = Join-Path $workProject 'Build/HotUpdatePatch/hotupdate-manifest.json'
    $logPath = Join-Path $WorkDir 'build-hot-update-patch.log'
    $expectedLog = '本地补丁已导出'
} elseif ($Il2Cpp -or $env:AIFW_IL2CPP -eq '1') {
    $entry = 'AIFramework.Demo.Editor.BuildPlayer.BuildWindowsIl2Cpp'
    $output = Join-Path $workProject 'Build/Windows-IL2CPP/AIFramework.exe'
    $logPath = Join-Path $WorkDir 'build-player-il2cpp.log'
    $expectedLog = '[Build] 出包成功'
} else {
    $entry = 'AIFramework.Demo.Editor.BuildPlayer.BuildWindows'
    $output = Join-Path $workProject 'Build/Windows/AIFramework.exe'
    $logPath = Join-Path $WorkDir 'build-player.log'
    $expectedLog = '[Build] 出包成功'
}

if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
$arguments = @('-batchmode', '-nographics', '-quit', '-buildTarget', 'Win64',
    '-projectPath', ('"{0}"' -f $workProject), '-executeMethod', $entry, '-logFile', ('"{0}"' -f $logPath))

$prevMother = $env:AIFW_HOTUPDATE_MOTHER
$prevVersion = $env:AIFW_PACKAGE_VERSION
try {
    if ($MotherOnly) {
        $env:AIFW_HOTUPDATE_MOTHER = '1'
    }
    if (-not [string]::IsNullOrWhiteSpace($PackageVersion)) {
        $env:AIFW_PACKAGE_VERSION = $PackageVersion.Trim()
    }

    Write-Host "在副本工程执行 $entry，日志 $logPath"
    $editor = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $editor.WaitForExit()
} finally {
    $env:AIFW_HOTUPDATE_MOTHER = $prevMother
    $env:AIFW_PACKAGE_VERSION = $prevVersion
}

$hasLog = Test-Path -LiteralPath $logPath -PathType Leaf
if ($editor.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $output -PathType Leaf) -or
    -not $hasLog -or -not (Select-String -LiteralPath $logPath -Pattern $expectedLog -SimpleMatch -Quiet)) {
    if ($hasLog) {
        Select-String -LiteralPath $logPath -Pattern 'error|Exception|Missing (Type|Method|Field|AOT Assembly):|\[Build\]|\[YooAsset\]|\[HybridCLR\]' |
            Select-Object -Last 20 | ForEach-Object { Write-Host $_.Line }
    }

    throw "Unity 构建失败（进程退出码 $($editor.ExitCode)）。日志 $logPath"
}

if ($isPatchMode -and (Select-String -LiteralPath $logPath -SimpleMatch '无法检查补丁兼容性' -Quiet)) {
    Write-Warning '未找到 Windows 母包裁剪程序集。本次未验证 AOT 兼容性，请使用目标母包的构建副本导出发布补丁。'
}

if ($YooPatch) {
    $bundlesRoot = Join-Path $workProject 'Bundles/StandaloneWindows64/DefaultPackage'
    $result = Select-String -LiteralPath $logPath -Pattern 'YooAsset 热更补丁包导出完成 v(\S+)' | Select-Object -Last 1
    if (!$result) { throw '未找到本次 YooAsset 构建版本。' }
    $version = $result.Matches[0].Groups[1].Value
    if ($version -notmatch '^[a-zA-Z0-9][a-zA-Z0-9._+-]*$') { throw "无效的构建版本：$version" }
    $packageDir = Join-Path $bundlesRoot $version
    Assert-LocalDirectory $packageDir
    foreach ($name in 'DefaultPackage.version', "DefaultPackage_$version.bytes", "DefaultPackage_$version.hash") {
        $path = Join-Path $packageDir $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "补丁产物缺失或为空：$path"
        }
    }
    if ((Get-Content -LiteralPath (Join-Path $packageDir 'DefaultPackage.version') -Raw).Trim() -cne $version) {
        throw "补丁版本文件与构建版本不符：$version"
    }
    $patchOut = Join-Path $repoRoot 'unity/Build/YooPatch/DefaultPackage'
    Assert-LocalDirectory $patchOut
    New-Item -ItemType Directory -Path $patchOut -Force | Out-Null
    & robocopy $packageDir $patchOut /MIR /XJ /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "复制 YooAsset 热更补丁失败（robocopy 退出码 $LASTEXITCODE）：$packageDir"
    }
    $global:LASTEXITCODE = 0
    Write-Host "YooAsset 远端热更补丁已输出：$patchOut（版本 $version）"
}

# IL2CPP 副本的规则包含仅在构建期间存在的 HotUpdateBytes，不得写回源工程。
if (-not $isPatchMode -and !$Il2Cpp -and $env:AIFW_IL2CPP -ne '1') {
    $settingDir = Join-Path $workProject 'Assets/AIFrameworkDemo'
    $settingTarget = Join-Path $repoRoot 'unity/Assets/AIFrameworkDemo'
    New-Item -ItemType Directory -Path $settingTarget -Force | Out-Null

    foreach ($name in @('AssetBundleCollectorSetting.asset', 'AssetBundleCollectorSetting.asset.meta')) {
        $from = Join-Path $settingDir $name
        if (Test-Path -LiteralPath $from) {
            Copy-Item -LiteralPath $from -Destination (Join-Path $settingTarget $name) -Force
        }
    }

    $global:LASTEXITCODE = 0
    Write-Host "收集规则已回写仓库（二进制资源包不入库）。"
}

Write-Host "构建成功 $output"
