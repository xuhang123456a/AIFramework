<#
.SYNOPSIS
    在副本工程中构建 Windows Player 或导出热更补丁。

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Il2Cpp

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -PatchOnly
#>
[CmdletBinding()]
param(
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe',
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-scene-gen'),
    [switch]$Il2Cpp,
    [switch]$PatchOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'AIFramework.Pure.sln'))) {
    throw '找不到 AIFramework.Pure.sln。'
}
if (-not (Test-Path -LiteralPath $UnityPath -PathType Leaf)) {
    throw "找不到 Unity 可执行文件：$UnityPath（用 -UnityPath 指定）"
}
if ($Il2Cpp -and $PatchOnly) {
    throw '-Il2Cpp 与 -PatchOnly 只能指定一个。'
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
if (Test-Path -LiteralPath (Join-Path $workProject 'Temp/UnityLockfile')) {
    throw "副本工程正在使用或上次未正常退出：$workProject"
}

foreach ($relative in @('src', 'unity/Assets', 'unity/Packages', 'unity/ProjectSettings')) {
    $destination = Join-Path $WorkDir $relative
    Assert-LocalDirectory $destination
    & robocopy (Join-Path $repoRoot $relative) $destination /MIR /XJ /NFL /NDL /NJH /NJS /NP /XD obj bin artifacts | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "复制 $relative 失败（robocopy 退出码 $LASTEXITCODE）。"
    }
}

if ($PatchOnly) {
    $entry = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportWindowsPatch'
    $output = Join-Path $workProject 'Build/HotUpdatePatch/AIFramework.HotUpdate.dll.bytes'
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
Write-Host "在副本工程执行 $entry，日志 $logPath"
$editor = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
$editor.WaitForExit()
$hasLog = Test-Path -LiteralPath $logPath -PathType Leaf
if ($editor.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $output -PathType Leaf) -or
    -not $hasLog -or -not (Select-String -LiteralPath $logPath -Pattern $expectedLog -SimpleMatch -Quiet)) {
    if ($hasLog) {
        Select-String -LiteralPath $logPath -Pattern 'error|Exception|\[Build\]' |
            Select-Object -Last 20 | ForEach-Object { Write-Host $_.Line }
    }

    throw "Unity 构建失败（进程退出码 $($editor.ExitCode)）。日志 $logPath"
}

Write-Host "构建成功 $output"
