<#
.SYNOPSIS
    在副本工程中按显式目标平台构建 Player（Windows64 / Android），或导出对应平台的热更补丁。

.DESCRIPTION
    目标平台必须由 -Target 显式指定（默认 Windows64），不依赖编辑器当前活动平台：
      - Windows64：-buildTarget Win64，产物 Build/Windows（Mono）或 Build/Windows-IL2CPP（-Il2Cpp）。
      - Android：-buildTarget Android，仅支持 IL2CPP 母包，产物 Build/Android-IL2CPP/AIFramework.apk。

    母包构建成功后把 mother-meta.json 与 MotherProfile-<HotUpdateTarget>.json 同步到
    unity/Build/Mother/<Target>/，方便后续同母包补丁构建与故障矩阵复用；
    -PatchOnly / -YooPatch 必须能找到对应目标平台的母包档案（副本 Build/ 或仓库副本可复用）。
    远端补丁输出至 unity/Build/YooPatch/<Target>/DefaultPackage，按平台隔离、互不覆盖。

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Target Windows64

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Target Windows64 -Il2Cpp

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Target Android -Il2Cpp

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Target Windows64 -PatchOnly

.EXAMPLE
    pwsh unity/tools/build-player.ps1 -Target Android -YooPatch -PackageVersion 0.2.1
#>
[CmdletBinding()]
param(
    [string]$UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Unity.exe',
    [string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-scene-gen'),
    # 显式目标平台，绝不读取编辑器当前活动平台。
    [ValidateSet('Windows64', 'Android')]
    [string]$Target = 'Windows64',
    [switch]$Il2Cpp,
    # 兼容已有调用。构建默认只内置 BootScene。
    [switch]$MotherOnly,
    [switch]$PatchOnly,
    [switch]$YooPatch,
    [string]$PackageVersion = '',
    [switch]$AllowCleartextHttp
)

$ErrorActionPreference = 'Stop'
$buildTimer = [Diagnostics.Stopwatch]::StartNew()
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
if ($Target -eq 'Android' -and -not ($Il2Cpp -or $PatchOnly -or $YooPatch)) {
    throw 'Android 目标只支持 IL2CPP：请同时指定 -Il2Cpp（母包）、-PatchOnly 或 -YooPatch。'
}

# 显式平台映射表：Unity -buildTarget、环境变量、入口方法、产物与 Bundle 目录全部从这里派生。
$targetMap = @{
    Windows64 = @{
        UnityBuildTarget = 'Win64'
        HotUpdateTarget  = 'Windows64'
        BuildTargetDir   = 'StandaloneWindows64'
        MonoEntry        = 'AIFramework.Demo.Editor.BuildPlayer.BuildWindows'
        Il2CppEntry      = 'AIFramework.Demo.Editor.BuildPlayer.BuildWindowsIl2Cpp'
        MonoOutput       = 'Build/Windows/AIFramework.exe'
        Il2CppOutput     = 'Build/Windows-IL2CPP/AIFramework.exe'
        PatchEntry       = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportWindowsPatch'
        YooPatchEntry    = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportWindowsYooPatch'
    }
    Android = @{
        UnityBuildTarget = 'Android'
        HotUpdateTarget  = 'AndroidArm64'
        BuildTargetDir   = 'Android'
        MonoEntry        = ''
        Il2CppEntry      = 'AIFramework.Demo.Editor.BuildPlayer.BuildAndroidIl2Cpp'
        MonoOutput       = ''
        Il2CppOutput     = 'Build/Android-IL2CPP/AIFramework.apk'
        PatchEntry       = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportAndroidPatch'
        YooPatchEntry    = 'AIFramework.Demo.Editor.HybridClrBootstrap.ExportAndroidYooPatch'
    }
}
$targetInfo = $targetMap[$Target]

function Assert-LocalDirectory([string]$path) {
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (-not $item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "构建副本路径不是普通目录：$path"
        }
    }
}

function Get-FileSha256([string]$path) {
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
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
$isIl2CppBuild = -not $isPatchMode -and ($Il2Cpp -or $Target -eq 'Android')

if ($isPatchMode) {
    # 补丁必须绑定对应平台母包的档案：优先复用副本 Build/ 下的现有档案，否则从仓库 Mother/<Target>/ 复制。
    $profileName = "MotherProfile-$($targetInfo.HotUpdateTarget).json"
    $workProfile = Join-Path $workProject "Build/$profileName"
    $repoMotherDir = Join-Path $repoRoot "unity/Build/Mother/$Target"
    $repoProfile = Join-Path $repoMotherDir $profileName
    $repoMeta = Join-Path $repoMotherDir 'mother-meta.json'
    if (-not (Test-Path -LiteralPath $workProfile -PathType Leaf)) {
        if (-not (Test-Path -LiteralPath $repoProfile -PathType Leaf)) {
            throw "找不到 $Target 母包档案 $profileName（副本 Build/ 与仓库 unity/Build/Mother/$Target/ 均不存在）。请先执行 -Target $Target -Il2Cpp 构建母包。"
        }
        New-Item -ItemType Directory -Path (Join-Path $workProject 'Build') -Force | Out-Null
        Copy-Item -LiteralPath $repoProfile -Destination $workProfile -Force
        Write-Host "已复用仓库母包档案：$repoProfile"
    }

    if ((Test-Path -LiteralPath $repoMeta -PathType Leaf) -and (Test-Path -LiteralPath $workProfile -PathType Leaf)) {
        $meta = Get-Content -LiteralPath $repoMeta -Raw | ConvertFrom-Json
        $profile = Get-Content -LiteralPath $workProfile -Raw | ConvertFrom-Json
        if ($meta.motherId -ne $profile.motherId -or $meta.aotDigest -ne $profile.aotDigest) {
            throw "$Target 母包档案与 mother-meta.json 不一致（motherId/aotDigest 不匹配）：$repoMotherDir"
        }
    }
}

if ($YooPatch) {
    $entry = $targetInfo.YooPatchEntry
    $output = Join-Path $workProject "Build/HotUpdatePatch-$($targetInfo.HotUpdateTarget)/hotupdate-manifest.json"
    $logPath = Join-Path $WorkDir "build-yoo-patch-$Target.log"
    $expectedLog = "YooAsset 热更补丁包导出完成 target=$($targetInfo.HotUpdateTarget) "
} elseif ($PatchOnly) {
    $entry = $targetInfo.PatchEntry
    $output = Join-Path $workProject "Build/HotUpdatePatch-$($targetInfo.HotUpdateTarget)/hotupdate-manifest.json"
    $logPath = Join-Path $WorkDir "build-hot-update-patch-$Target.log"
    $expectedLog = "本地补丁已导出 target=$($targetInfo.HotUpdateTarget) "
} elseif ($isIl2CppBuild) {
    $entry = $targetInfo.Il2CppEntry
    $output = Join-Path $workProject $targetInfo.Il2CppOutput
    $logPath = Join-Path $WorkDir "build-player-il2cpp-$Target.log"
    $expectedLog = "出包成功 target=$($targetInfo.HotUpdateTarget) "
} else {
    $entry = $targetInfo.MonoEntry
    $output = Join-Path $workProject $targetInfo.MonoOutput
    $logPath = Join-Path $WorkDir "build-player-$Target.log"
    $expectedLog = '[Build] 出包成功'
}

if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
$arguments = @('-batchmode', '-nographics', '-quit', '-buildTarget', $targetInfo.UnityBuildTarget,
    '-projectPath', ('"{0}"' -f $workProject), '-executeMethod', $entry, '-logFile', ('"{0}"' -f $logPath))

$prevVersion = $env:AIFW_PACKAGE_VERSION
$prevBuildTarget = $env:AIFW_BUILD_TARGET
$prevJavaToolOptions = $env:JAVA_TOOL_OPTIONS
$prevAllowCleartext = $env:AIFW_ALLOW_CLEARTEXT_HTTP
try {
    $env:AIFW_BUILD_TARGET = $Target
    if ($AllowCleartextHttp) {
        $env:AIFW_ALLOW_CLEARTEXT_HTTP = '1'
    }
    if (-not [string]::IsNullOrWhiteSpace($PackageVersion)) {
        $env:AIFW_PACKAGE_VERSION = $PackageVersion.Trim()
    }
    if ($Target -eq 'Android' -and ($env:JAVA_TOOL_OPTIONS -notmatch 'https?\.proxyHost')) {
        try {
            $inet = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction Stop
            if ($inet.ProxyEnable -eq 1 -and -not [string]::IsNullOrWhiteSpace($inet.ProxyServer) -and $inet.ProxyServer -match '^([^:=;]+):(\d+)$') {
                $proxyHost = $Matches[1]
                $proxyPort = $Matches[2]
                $proxyOpts = "-Dhttp.proxyHost=$proxyHost -Dhttp.proxyPort=$proxyPort -Dhttps.proxyHost=$proxyHost -Dhttps.proxyPort=$proxyPort"
                $env:JAVA_TOOL_OPTIONS = if ([string]::IsNullOrWhiteSpace($prevJavaToolOptions)) { $proxyOpts } else { "$prevJavaToolOptions $proxyOpts" }
                Write-Host "检测到 Windows 系统代理，已为 Android Gradle JVM 注入 JAVA_TOOL_OPTIONS（${proxyHost}:${proxyPort}）。"
            }
        } catch {
            # 无代理设置或读取失败时忽略，沿用直连。
        }
    }

    Write-Host "在副本工程执行 $entry（target=$Target，Unity -buildTarget $($targetInfo.UnityBuildTarget)），日志 $logPath"
    $beforeEditor = $buildTimer.Elapsed.TotalSeconds
    $editor = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try { $editor.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
    $editor.WaitForExit()
    $afterEditor = $buildTimer.Elapsed.TotalSeconds
} finally {
    $env:AIFW_PACKAGE_VERSION = $prevVersion
    $env:AIFW_BUILD_TARGET = $prevBuildTarget
    $env:JAVA_TOOL_OPTIONS = $prevJavaToolOptions
    $env:AIFW_ALLOW_CLEARTEXT_HTTP = $prevAllowCleartext
}

$hasLog = Test-Path -LiteralPath $logPath -PathType Leaf
if ($editor.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $output -PathType Leaf) -or
    -not $hasLog -or -not (Select-String -LiteralPath $logPath -Pattern $expectedLog -SimpleMatch -Quiet)) {
    if ($hasLog) {
        Select-String -LiteralPath $logPath -Pattern 'error|Exception|Missing (Type|Method|Field|AOT Assembly):|\[Build\]|\[YooAsset\]|\[HybridCLR\]' |
            Select-Object -Last 20 | ForEach-Object { Write-Host $_.Line }
    }

    throw "Unity 构建失败（target=$Target，进程退出码 $($editor.ExitCode)）。日志 $logPath"
}

if ($isPatchMode -and (Select-String -LiteralPath $logPath -SimpleMatch '无法检查补丁兼容性' -Quiet)) {
    Write-Warning "未找到 $Target 母包裁剪程序集。本次未验证 AOT 兼容性，请使用目标母包的构建副本导出发布补丁。"
}

if (-not $isPatchMode -and $isIl2CppBuild) {
    # 母包构建完成：把 mother-meta.json 与 MotherProfile-<HotUpdateTarget>.json 同步到仓库 Mother/<Target>/。
    $metaSource = Join-Path (Split-Path -Parent $output) 'mother-meta.json'
    $profileSource = Join-Path $workProject "Build/MotherProfile-$($targetInfo.HotUpdateTarget).json"
    if (-not (Test-Path -LiteralPath $metaSource -PathType Leaf)) {
        throw "母包元数据缺失：$metaSource"
    }
    if (-not (Test-Path -LiteralPath $profileSource -PathType Leaf)) {
        throw "母包档案缺失：$profileSource"
    }

    $meta = Get-Content -LiteralPath $metaSource -Raw | ConvertFrom-Json
    $profile = Get-Content -LiteralPath $profileSource -Raw | ConvertFrom-Json
    $artifactSha = Get-FileSha256 -path $output
    if ($meta.artifactSha256 -cne $artifactSha) {
        throw "母包成品 SHA-256 与 mother-meta.json 不符（$artifactSha ≠ $($meta.artifactSha256)）：$output"
    }
    if ($meta.motherId -cne $profile.motherId -or $meta.aotDigest -cne $profile.aotDigest) {
        throw "mother-meta.json 与 MotherProfile-$($targetInfo.HotUpdateTarget).json 不一致：motherId/aotDigest 不匹配。"
    }

    if ($meta.target -cne $targetInfo.HotUpdateTarget -or $profile.target -cne $meta.target -or
        [string]::IsNullOrWhiteSpace($meta.motherId) -or [string]::IsNullOrWhiteSpace($meta.aotDigest) -or
        [string]::IsNullOrWhiteSpace($meta.version) -or $profile.version -cne $meta.version -or
        ($PackageVersion.Trim() -and $meta.version -cne $PackageVersion.Trim())) {
        throw "母包平台、标识、版本或摘要无效，未同步到仓库。"
    }

    $motherOut = Join-Path $repoRoot "unity/Build/Mother/$Target"
    New-Item -ItemType Directory -Path $motherOut -Force | Out-Null
    Copy-Item -LiteralPath $metaSource -Destination (Join-Path $motherOut 'mother-meta.json') -Force
    Copy-Item -LiteralPath $profileSource -Destination (Join-Path $motherOut "MotherProfile-$($targetInfo.HotUpdateTarget).json") -Force

    Write-Host "母包档案已同步：$motherOut（motherId=$($meta.motherId) aotDigest=$($meta.aotDigest) version=$($meta.version)）"
}

if ($YooPatch) {
    $bundlesRoot = Join-Path $workProject "Bundles/$($targetInfo.BuildTargetDir)/DefaultPackage"
    $result = Select-String -LiteralPath $logPath -Pattern "YooAsset 热更补丁包导出完成 target=$($targetInfo.HotUpdateTarget) v(\S+)" | Select-Object -Last 1
    if (!$result) { throw "未找到本次 YooAsset 构建版本（target=$($targetInfo.HotUpdateTarget)）。" }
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
    $patchOut = Join-Path $repoRoot "unity/Build/YooPatch/$Target/DefaultPackage"
    Assert-LocalDirectory $patchOut
    New-Item -ItemType Directory -Path $patchOut -Force | Out-Null
    & robocopy $packageDir $patchOut /MIR /XJ /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "复制 YooAsset 热更补丁失败（robocopy 退出码 $LASTEXITCODE）：$packageDir"
    }
    $global:LASTEXITCODE = 0
    Write-Host "YooAsset 远端热更补丁已输出：$patchOut（target=$Target，版本 $version）"
}

# 仅 Windows64 的 Mono 冒烟包回写收集规则；IL2CPP / 补丁副本的规则包含仅在构建期间存在的
# HotUpdateBytes 或补丁字节，绝不写回源仓库；也绝不回写 Assets/HotUpdateBytes 与 Assets/StreamingAssets/HotUpdate。
if (-not $isPatchMode -and -not $isIl2CppBuild -and $Target -eq 'Windows64') {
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

$totalSeconds = $buildTimer.Elapsed.TotalSeconds
Write-Host ('[BuildTiming] target={0} entry={1} prepare={2:F2}s editor={3:F2}s publish={4:F2}s total={5:F2}s' -f $Target, $entry, $beforeEditor, ($afterEditor - $beforeEditor), ($totalSeconds - $afterEditor), $totalSeconds)
Write-Host "构建成功 target=$Target $output"
