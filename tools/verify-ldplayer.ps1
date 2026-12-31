# 只使用已存在的专用实例。雷电 list2 第七列是虚拟机进程 PID。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ConsolePath,
    [string]$Name = 'AIFW-08',
    [string]$AdbPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe',
    [string]$WorkDirAndroid = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-06b2-android'),
    [string]$PatchRoot = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-07c-patches'),
    [switch]$CheckDeviceOnly,
    [switch]$SkipInstall
)
$ErrorActionPreference = 'Stop'
function Get-LdInstance {
    $rows = @(& $ConsolePath list2 | Where-Object { ($_ -split ',')[1] -ceq $Name })
    if ($LASTEXITCODE -ne 0 -or $rows.Count -ne 1) { throw "雷电实例名称缺失或不唯一：$Name" }
    $fields = $rows[0] -split ','
    if ($fields.Count -lt 7 -or $fields[0] -notmatch '^\d+$') { throw '无法确认雷电实例编号。' }
    return $fields
}
$instance = Get-LdInstance
$index = [int]$instance[0]
$port = 5555 + 2 * $index
$serial = "emulator-$($port - 1)"
if ($instance[5] -eq '-1') {
    & $ConsolePath launch --index $index
    if ($LASTEXITCODE) { throw "启动雷电失败：$Name" }
}
& $AdbPath start-server
if ($LASTEXITCODE) { throw '无法启动 adb。' }
$timer = [Diagnostics.Stopwatch]::StartNew()
do {
    $instance = Get-LdInstance
    if ([int]$instance[0] -ne $index) { throw '雷电实例编号已变化。' }
    if ($instance[4] -eq '1' -and [int]$instance[6] -gt 0) {
        $listener = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
        if ($listener -and $listener.OwningProcess -ne [int]$instance[6]) { throw "端口 $port 不属于目标实例。" }
        if ($listener -and (& $AdbPath -s $serial shell getprop sys.boot_completed 2>$null) -eq '1') { break }
    }
    if ($timer.Elapsed.TotalSeconds -gt 90) { throw "未能确认 $Name ($serial) 已就绪，请检查本地 ADB。" }
    Start-Sleep -Seconds 2
} while ($true)
Write-Host "雷电 $Name / $serial 就绪，等待 $([math]::Round($timer.Elapsed.TotalSeconds, 1)) 秒"
& "$PSScriptRoot/verify-07c-android-device.ps1" -Serial $serial -Emulator -AdbPath $AdbPath -WorkDirAndroid $WorkDirAndroid -PatchRoot $PatchRoot -CheckDeviceOnly:$CheckDeviceOnly -SkipInstall:$SkipInstall
