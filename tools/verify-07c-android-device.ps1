<#
.SYNOPSIS
    07C Android 真机技术风险尖峰自动化验收脚本。

.DESCRIPTION
    可用 -Serial 指定设备。-CheckDeviceOnly 仅检查连接与设备信息，无需构建产物，不安装 APK。
    使用 adb + 本地回环故障/HTTP 服务器（经 adb reverse 映射），在真实 Android 设备上验证：
      A1  离线首次冷启（jar:file:// 母包锚点 + 6 段热更 DLL + LobbyScene + persistentDataPath File.Replace 权限探针）
          + 内存/启动耗时采样 + 前后台切换（PAUSE/FOCUS）+ 低内存 trim（am send-trim-memory）
      A2  YooAsset 远端补丁 0.2.1 下载激活 + 07B UnityWebRequestRawTransport/GovernedHttpTransport 实时连通探针
          （503 退避重试复用同一 Idempotency-Key 与 X-Correlation-Id、BoundedDownloadHandler 超限截断、07A 敏感头脱敏）
      A3  远端服务 503 不可用 → 自动回退内置包 0.2.0（零崩溃）
      A4a 激活崩溃（-aifw-simulate-activation-crash，Pending 落盘后异常退出）
      A4b 下次冷启动自动结算隔离 0.2.1 并强制内置（0 HTTP 请求）
      A4c 再次启动命中 QUARANTINED_SKIP（0 条 .bundle 下载）
      A4d 发布新版本 0.2.2 解除停更恢复远端更新（验证 Android 文件系统多次 File.Replace 账本落盘）
#>
[CmdletBinding()]
param(
    [string]$AdbPath = 'C:\Program Files\Unity\Hub\Editor\6000.3.21f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe',
    [string]$WorkDirAndroid = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-06b2-android'),
    [string]$PatchRoot = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-07c-patches'),
    [string]$PackageId = 'com.DefaultCompany.unity',
    [string]$Activity = 'com.unity3d.player.UnityPlayerGameActivity',
    [string]$ReportPath,
    [int]$BootTimeoutSeconds = 40,
    [switch]$SkipInstall,
    [string]$Serial = $env:ANDROID_SERIAL,
    [switch]$CheckDeviceOnly,
    [switch]$Emulator
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$repoRoot = Split-Path -Parent $PSScriptRoot

$apkPath = Join-Path $WorkDirAndroid 'unity\Build\Android-IL2CPP\AIFramework.apk'
$metaPath = Join-Path $WorkDirAndroid 'unity\Build\Android-IL2CPP\mother-meta.json'
$patch1Dir = Join-Path $PatchRoot '0.2.1'
$patch2Dir = Join-Path $PatchRoot '0.2.2'

if (-not (Test-Path -LiteralPath $AdbPath -PathType Leaf)) {
    throw "找不到 adb，请通过 -AdbPath 指定可执行文件：$AdbPath"
}

function Invoke-Adb {
    param([string[]]$ArgList, [switch]$AllowNonZero)
    if ($Serial -and $ArgList[0] -ne 'start-server') {
        $ArgList = @('-s', $Serial) + $ArgList
    }
    $out = & $AdbPath @ArgList 2>&1
    $code = $LASTEXITCODE
    if (-not $AllowNonZero -and $code -ne 0) {
        throw "adb $($ArgList -join ' ') 失败（exit=$code）：$($out -join "`n")"
    }
    return [pscustomobject]@{ Code = $code; Lines = @($out | ForEach-Object { $_.ToString() }); Text = (($out | ForEach-Object { $_.ToString() }) -join "`n") }
}

[void](Invoke-Adb @('start-server'))
$deviceSerial = ((Invoke-Adb @('get-serialno')).Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Last 1).Trim()
if (-not $deviceSerial -or $deviceSerial -eq 'unknown' -or ($Serial -and $Serial -cne $deviceSerial)) {
    throw "无法确认目标设备，请检查 adb devices -l 并指定 -Serial。"
}
# 安装、日志、反向端口及清理始终指向同一设备。
$Serial = $deviceSerial
if ((Invoke-Adb @('get-state')).Text.Trim() -ne 'device') { throw "目标设备未就绪：$Serial" }
$manufacturer = ((Invoke-Adb @('shell', 'getprop', 'ro.product.manufacturer')).Text).Trim()
$model = ((Invoke-Adb @('shell', 'getprop', 'ro.product.model')).Text).Trim()
$androidRelease = ((Invoke-Adb @('shell', 'getprop', 'ro.build.version.release')).Text).Trim()
$androidSdk = ((Invoke-Adb @('shell', 'getprop', 'ro.build.version.sdk')).Text).Trim()
$abi = ((Invoke-Adb @('shell', 'getprop', 'ro.product.cpu.abi')).Text).Trim()

$machine = (Invoke-Adb @('shell', 'uname', '-m')).Text.Trim()
$bridge = (Invoke-Adb @('shell', 'getprop', 'ro.dalvik.vm.native.bridge')).Text.Trim()
if (-not $Emulator -and ($Serial -like 'emulator-*' -or $abi -match '^x86' -or $machine -match '^(x86|i686)')) {
    throw '检测到模拟器或非 ARM 设备。请使用 -Emulator，不能计作 ARM64 真机验收。'
}
$kind = if ($Emulator) { '模拟器' } else { '真机' }
if (-not $ReportPath) {
    $ReportPath = if ($Emulator) { 'artifacts/reports/08-android-emulator-report.md' } else { 'artifacts/reports/07C-android-device-report.md' }
}
$reportFull = [IO.Path]::GetFullPath($ReportPath, $repoRoot)
if ($Emulator -and $reportFull -eq [IO.Path]::GetFullPath('artifacts/reports/07C-android-device-report.md', $repoRoot)) {
    throw '模拟器报告不能覆盖默认真机报告。'
}
Write-Host "[07C] ${kind}：$manufacturer $model (Android $androidRelease / API $androidSdk / $abi / serial=$deviceSerial)"
if ($CheckDeviceOnly) { return }

foreach ($required in @($apkPath, $metaPath, $patch1Dir, $patch2Dir)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "缺少必需文件或目录：$required"
    }
}

$motherMeta = Get-Content -LiteralPath $metaPath -Raw | ConvertFrom-Json
if ((Get-FileHash -LiteralPath $apkPath -Algorithm SHA256).Hash -ine $motherMeta.artifactSha256) {
    throw 'APK 与母包档案的 SHA-256 不一致。'
}

# 内嵌本地 TCP 服务器（同时支撑 YooAsset 补丁服务 + 07B HTTP 探针服务）
$serverSource = @'
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public sealed class AndroidSpikeRequest
{
    public string Method { get; set; }
    public string Path { get; set; }
    public int Status { get; set; }
    public Dictionary<string, string> Headers { get; set; }
}

public sealed class AndroidSpikeServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();
    private readonly ConcurrentQueue<AndroidSpikeRequest> _requests = new ConcurrentQueue<AndroidSpikeRequest>();
    private readonly Task _loop;
    private volatile string _mode = "status";
    private volatile int _statusCode = 503;
    private volatile string _rootDir = string.Empty;
    private int _retryProbeCounter;

    public int Port { get; }

    public AndroidSpikeServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptAsync);
    }

    public void ServeDirectory(string rootDir)
    {
        _rootDir = rootDir;
        _mode = "dir";
    }

    public void ReturnStatus(int code)
    {
        _statusCode = code;
        _mode = "status";
    }

    public void ServeHttpProbe()
    {
        Interlocked.Exchange(ref _retryProbeCounter, 0);
        _mode = "http-probe";
    }

    public void ResetRequests()
    {
        while (_requests.TryDequeue(out _)) { }
    }

    public AndroidSpikeRequest[] GetRequests()
    {
        return _requests.ToArray();
    }

    private async Task AcceptAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using (var stream = client.GetStream())
                {
                    var raw = new List<byte>(512);
                    var one = new byte[1];
                    while (raw.Count < 16384)
                    {
                        int n = await stream.ReadAsync(one, 0, 1, _cts.Token);
                        if (n == 0) break;
                        raw.Add(one[0]);
                        int c = raw.Count;
                        if (c >= 4 && raw[c - 4] == '\r' && raw[c - 3] == '\n' && raw[c - 2] == '\r' && raw[c - 1] == '\n')
                            break;
                    }
                    if (raw.Count == 0) return;

                    string head = Encoding.ASCII.GetString(raw.ToArray());
                    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;
                    string[] reqLine = lines[0].Split(' ');
                    string method = reqLine.Length > 0 ? reqLine[0] : "GET";
                    string path = reqLine.Length > 1 ? reqLine[1] : "/";
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);

                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0)
                            headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }

                    if (headers.TryGetValue("Content-Length", out string cl) && int.TryParse(cl, out int bodyLen) && bodyLen > 0)
                    {
                        var drain = new byte[Math.Min(bodyLen, 65536)];
                        int rem = bodyLen;
                        while (rem > 0)
                        {
                            int r = await stream.ReadAsync(drain, 0, Math.Min(rem, drain.Length), _cts.Token);
                            if (r <= 0) break;
                            rem -= r;
                        }
                    }

                    int respCode = 500;
                    byte[] respBody = Array.Empty<byte>();
                    string contentType = "application/octet-stream";

                    string mode = _mode;
                    if (mode == "status")
                    {
                        respCode = _statusCode;
                        respBody = Encoding.UTF8.GetBytes("status=" + respCode);
                        contentType = "text/plain";
                    }
                    else if (mode == "http-probe")
                    {
                        if (path == "/probe/retry")
                        {
                            int hit = Interlocked.Increment(ref _retryProbeCounter);
                            if (hit == 1)
                            {
                                respCode = 503;
                                respBody = Encoding.UTF8.GetBytes("{\"retry\":true}");
                            }
                            else
                            {
                                respCode = 200;
                                respBody = Encoding.UTF8.GetBytes("{\"ok\":true,\"attempt\":" + hit + "}");
                            }
                            contentType = "application/json";
                        }
                        else if (path == "/probe/oversize")
                        {
                            respCode = 200;
                            respBody = Encoding.ASCII.GetBytes(new string('Z', 1024));
                            contentType = "text/plain";
                        }
                        else
                        {
                            respCode = 404;
                            respBody = Encoding.UTF8.GetBytes("not found");
                            contentType = "text/plain";
                        }
                    }
                    else if (mode == "dir")
                    {
                        string rel = Uri.UnescapeDataString(path.TrimStart('/'));
                        if (rel.Contains(".."))
                        {
                            respCode = 403;
                        }
                        else
                        {
                            string full = Path.Combine(_rootDir, rel.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(full))
                            {
                                respCode = 200;
                                respBody = File.ReadAllBytes(full);
                            }
                            else
                            {
                                respCode = 404;
                            }
                        }
                    }

                    _requests.Enqueue(new AndroidSpikeRequest
                    {
                        Method = method,
                        Path = path,
                        Status = respCode,
                        Headers = headers
                    });

                    string reason = respCode == 200 ? "OK" : (respCode == 404 ? "Not Found" : (respCode == 503 ? "Service Unavailable" : "Error"));
                    string respHead = "HTTP/1.1 " + respCode + " " + reason
                        + "\r\nContent-Type: " + contentType
                        + "\r\nContent-Length: " + respBody.Length
                        + "\r\nConnection: close\r\n\r\n";
                    byte[] headBytes = Encoding.ASCII.GetBytes(respHead);
                    await stream.WriteAsync(headBytes, 0, headBytes.Length, _cts.Token);
                    if (respBody.Length > 0)
                        await stream.WriteAsync(respBody, 0, respBody.Length, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(500); } catch { }
        _cts.Dispose();
    }
}
'@

if (-not ('AndroidSpikeServer' -as [type])) {
    Add-Type -TypeDefinition $serverSource -Language CSharp
}

if (-not $SkipInstall) {
    Write-Host "[07C] 安装 APK：$apkPath"
    [void](Invoke-Adb @('install', '-r', $apkPath))
}

$installedPath = (Invoke-Adb @('shell', 'pm', 'path', $PackageId)).Text.Trim()
if ($installedPath -notmatch '^package:(/[^\s]+/base\.apk)$') { throw "无法定位单 APK 安装：$installedPath" }
$installedHash = (Invoke-Adb @('shell', 'sha256sum', $Matches[1])).Text.Split(' ')[0]
if ($installedHash -ine $motherMeta.artifactSha256) { throw '设备实际安装包与母包档案不一致。' }
$deviceFilesRoot = "/sdcard/Android/data/$PackageId/files"
$deviceBootDir = "$deviceFilesRoot/aifw-boot/v1"
$deviceArgsFile = "$deviceBootDir/boot-args.txt"
$deviceHealthDir = "$deviceBootDir/health"
$deviceYooCache = "$deviceFilesRoot/yoo"

function Get-LastMatchingLine {
    param([string]$Text, [string]$Pattern)
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $hit = ($Text -split "`n" | Where-Object { $_ -match $Pattern } | Select-Object -Last 1)
    if ($null -eq $hit) { return '' }
    return $hit.Trim()
}

function Ensure-AppOwnedBootDir {
    # Android 11-17 FUSE 下若先由 adb shell mkdir 创建目录，目录属主会是 shell，导致应用 UID 写入 health 子目录 EACCES。
    # 因此首次启动前先清掉 shell 目录并由应用自身完成一次默认启动，建出归属应用 UID 的 aifw-boot/v1/health。
    $ls = Invoke-Adb @('shell', 'ls', '-ld', $deviceBootDir) -AllowNonZero
    if ($ls.Code -eq 0 -and $ls.Text -notmatch '\bshell\b') {
        return
    }
    Write-Host '[07C] 预热启动一次，由应用自身创建归属应用 UID 的 aifw-boot/v1/health 目录...'
    [void](Invoke-Adb @('shell', 'am', 'force-stop', $PackageId) -AllowNonZero)
    [void](Invoke-Adb @('shell', 'rm', '-rf', "$deviceFilesRoot/aifw-boot", $deviceYooCache) -AllowNonZero)
    [void](Invoke-Adb @('logcat', '-c'))
    [void](Invoke-Adb @('shell', 'am', 'start', '-W', '-n', "$PackageId/$Activity"))
    $warm = Wait-ForLogPattern -Pattern 'PROBE_READY ' -TimeoutSeconds $BootTimeoutSeconds
    if (-not $warm.Matched) {
        throw "预热启动未出现 PROBE_READY，无法初始化应用目录：`n$($warm.Log)"
    }
    [void](Invoke-Adb @('shell', 'am', 'force-stop', $PackageId) -AllowNonZero)
}

function Set-DeviceBootArgs {
    param([string]$ArgsText)
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("aifw-boot-args-" + [guid]::NewGuid().ToString('N') + '.txt')
    try {
        [System.IO.File]::WriteAllText($tmp, $ArgsText, [System.Text.UTF8Encoding]::new($false))
        [void](Invoke-Adb @('push', $tmp, $deviceArgsFile))
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    }
}

function Reset-DeviceState {
    param([switch]$KeepHealth, [switch]$KeepYooCache)
    [void](Invoke-Adb @('shell', 'am', 'force-stop', $PackageId) -AllowNonZero)
    if (-not $KeepHealth) {
        [void](Invoke-Adb @('shell', 'rm', '-f', "$deviceHealthDir/ledger.json", "$deviceHealthDir/ledger.json.bak", "$deviceHealthDir/boot.lock") -AllowNonZero)
    }
    if (-not $KeepYooCache) {
        [void](Invoke-Adb @('shell', 'rm', '-rf', $deviceYooCache) -AllowNonZero)
    }
}

function Wait-ForLogPattern {
    param(
        [string]$Pattern,
        [int]$TimeoutSeconds = 35
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $text = ''
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $dump = Invoke-Adb @('logcat', '-d', '-s', 'Unity:V', 'AndroidRuntime:E', 'DEBUG:F') -AllowNonZero
        $text = $dump.Text
        if ($text -match $Pattern) {
            return [pscustomobject]@{ Matched = $true; ElapsedSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 2); Log = $text }
        }
        Start-Sleep -Milliseconds 400
    }
    return [pscustomobject]@{ Matched = $false; ElapsedSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 2); Log = $text }
}

function Launch-AppAndWait {
    param(
        [string]$WaitPattern,
        [int]$TimeoutSeconds = $BootTimeoutSeconds
    )
    [void](Invoke-Adb @('shell', 'am', 'force-stop', $PackageId) -AllowNonZero)
    Start-Sleep -Milliseconds 300
    [void](Invoke-Adb @('logcat', '-c'))
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    [void](Invoke-Adb @('shell', 'am', 'start', '-W', '-n', "$PackageId/$Activity"))
    $res = Wait-ForLogPattern -Pattern $WaitPattern -TimeoutSeconds $TimeoutSeconds
    $sw.Stop()
    return [pscustomobject]@{
        Matched        = $res.Matched
        ElapsedSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        Log            = $res.Log
    }
}

function Read-DeviceLedger {
    $res = Invoke-Adb @('shell', 'cat', "$deviceHealthDir/ledger.json") -AllowNonZero
    if ($res.Code -ne 0 -or [string]::IsNullOrWhiteSpace($res.Text)) { return $null }
    try { return ($res.Text | ConvertFrom-Json) } catch { return $null }
}

function Get-MemInfoSummary {
    $res = Invoke-Adb @('shell', 'dumpsys', 'meminfo', $PackageId) -AllowNonZero
    $total = ($res.Lines | Where-Object { $_ -match 'TOTAL PSS:' } | Select-Object -First 1)
    if (-not $total) { $total = ($res.Lines | Where-Object { $_ -match '^\s*TOTAL\s+\d+' } | Select-Object -First 1) }
    $native = ($res.Lines | Where-Object { $_ -match 'Native Heap' } | Select-Object -First 1)
    return ("{0} | {1}" -f ($total -replace '\s+', ' ').Trim(), ($native -replace '\s+', ' ').Trim())
}

$scenarios = New-Object System.Collections.Generic.List[object]
function Record-Scenario {
    param([string]$Id, [string]$Name, [bool]$Ok, [string]$Detail)
    $scenarios.Add([pscustomobject]@{ Id = $Id; Name = $Name; Ok = $Ok; Detail = $Detail })
    $tag = if ($Ok) { 'PASS' } else { 'FAIL' }
    Write-Host "  [$tag] $Id $Name — $Detail"
}

$ownedPorts = @()
$patchServer = [AndroidSpikeServer]::new()
$httpServer = [AndroidSpikeServer]::new()
$memSample = ''
$bootLatencySample = ''

try {
    Ensure-AppOwnedBootDir
    [void](Invoke-Adb @('reverse', '--no-rebind', 'tcp:18080', "tcp:$($patchServer.Port)"))
    $ownedPorts += 'tcp:18080'
    [void](Invoke-Adb @('reverse', '--no-rebind', 'tcp:18081', "tcp:$($httpServer.Port)"))
    $ownedPorts += 'tcp:18081'
    Write-Host "[07C] adb reverse 已就绪：18080 → $($patchServer.Port)（补丁站），18081 → $($httpServer.Port)（HTTP 探针站）"

    # ---- A0：校验 APK 权限清单（防 HybridCLR 热更层隐藏 ACCESS_NETWORK_STATE） ----
    $pkgDump = (Invoke-Adb @('shell', 'dumpsys', 'package', $PackageId)).Text
    $hasInternetPerm = ($pkgDump -match 'android\.permission\.INTERNET:\s*granted=true')
    $hasNetStatePerm = ($pkgDump -match 'android\.permission\.ACCESS_NETWORK_STATE:\s*granted=true')
    Record-Scenario 'A0' 'APK 权限审计（INTERNET + ACCESS_NETWORK_STATE）' ($hasInternetPerm -and $hasNetStatePerm) "INTERNET=$hasInternetPerm ACCESS_NETWORK_STATE=$hasNetStatePerm"

    # ---- A1：离线首次启动 + 持久化权限/File.Replace 探针 + 内存采样 + 前后台切换 + 低内存 ----
    Write-Host "`n=== A1：离线首次启动 + 生命周期 + 低内存 + 目录权限 ==="
    Reset-DeviceState
    Set-DeviceBootArgs '-aifw-no-hot-update -aifw-storage-probe'
    $r1 = Launch-AppAndWait -WaitPattern '\[AIFramework/Lifecycle\] STORAGE_PROBE '
    $pidBefore = ((Invoke-Adb @('shell', 'pidof', $PackageId) -AllowNonZero).Text).Trim()
    $memSample = Get-MemInfoSummary
    $bootLatencySample = "$($r1.ElapsedSeconds)s（含轮询误差 ±0.4s）"
    $probeLine1 = Get-LastMatchingLine -Text $r1.Log -Pattern 'PROBE_READY '
    $hybridLine1 = Get-LastMatchingLine -Text $r1.Log -Pattern '\[HybridCLR\] 热更程序集加载完成'
    $storageLine1 = Get-LastMatchingLine -Text $r1.Log -Pattern 'STORAGE_PROBE '
    $probeDirClean = ((Invoke-Adb @('shell', 'ls', "$deviceFilesRoot/aifw-probe") -AllowNonZero).Code -ne 0)
    $a1Ok = $r1.Matched -and
        ($hybridLine1 -match '共 6 个程序集') -and
        ($probeLine1 -match 'target=AndroidArm64') -and
        ($probeLine1 -match 'mode=Builtin') -and
        ($probeLine1 -match 'version=0\.2\.0') -and
        ($r1.Log -match '\[Lobby\] 装载完成') -and
        ($storageLine1 -match 'ok=True') -and
        $probeDirClean
    Record-Scenario 'A1' '离线冷启 + HybridCLR 6段加载 + LobbyScene + 存储权限/File.Replace' $a1Ok "耗时=$($r1.ElapsedSeconds)s; $hybridLine1; $probeLine1; $storageLine1; probeDirClean=$probeDirClean; $memSample"

    # 前后台切换与低内存回调验证（使用 HOME Intent，无需小米 USB 安全调试 INJECT_EVENTS 权限）
    # 前台注入，避免后台进程暂停后延迟分发。只接受本次标记之后的回调。
    $marker = "AIFW_TRIM_$pidBefore"
    [void](Invoke-Adb @('shell', 'log', '-t', 'Unity', $marker))
    [void](Invoke-Adb @('shell', 'am', 'send-trim-memory', $PackageId, 'RUNNING_LOW'))
    $lowMemWait = Wait-ForLogPattern -Pattern "(?s)$marker.*\[AIFramework/Lifecycle\] LOW_MEMORY" -TimeoutSeconds 10
    $lowMemLogged = $lowMemWait.Matched
    [void](Invoke-Adb @('shell', 'am', 'start', '-a', 'android.intent.action.MAIN', '-c', 'android.intent.category.HOME'))
    $pausePattern = "(?s)$marker.*\[AIFramework/Lifecycle\] PAUSE paused=True"
    $bgWait = Wait-ForLogPattern -Pattern $pausePattern -TimeoutSeconds 10
    [void](Invoke-Adb @('shell', 'am', 'start', '-n', "$PackageId/$Activity"))
    $fgWait = Wait-ForLogPattern -Pattern "$pausePattern.*\[AIFramework/Lifecycle\] PAUSE paused=False" -TimeoutSeconds 10
    $pidAfter = ((Invoke-Adb @('shell', 'pidof', $PackageId) -AllowNonZero).Text).Trim()
    $noCrash = (($r1.Log + $lowMemWait.Log + $bgWait.Log + $fgWait.Log) -notmatch 'FATAL EXCEPTION|SIGSEGV|SIGABRT')
    $a1LifeOk = $bgWait.Matched -and $fgWait.Matched -and $lowMemLogged -and $noCrash -and (-not [string]::IsNullOrWhiteSpace($pidAfter)) -and ($pidBefore -eq $pidAfter)
    Record-Scenario 'A1-Life' '前后台切换 + 低内存 trim + 进程存活' $a1LifeOk "pausedTrue=$($bgWait.Matched) pausedFalse=$($fgWait.Matched) lowMemoryCallback=$lowMemLogged pid=$pidBefore->$pidAfter noCrash=$noCrash"

    # ---- A2：YooAsset 远端补丁 0.2.1 + 07B HTTP 实时探针 ----
    Write-Host "`n=== A2：远端补丁 0.2.1 下载激活 + 07B 最小 HTTP 探针 ==="
    Reset-DeviceState
    $patchServer.ResetRequests()
    $patchServer.ServeDirectory($patch1Dir)
    $httpServer.ResetRequests()
    $httpServer.ServeHttpProbe()
    Set-DeviceBootArgs "-aifw-play-mode host -aifw-host-url http://127.0.0.1:18080 -aifw-http-probe-url http://127.0.0.1:18081"
    $r2 = Launch-AppAndWait -WaitPattern '\[AIFramework/HttpProbe\] RESULT '
    $probeLine2 = Get-LastMatchingLine -Text $r2.Log -Pattern 'PROBE_READY '
    $httpLine2 = Get-LastMatchingLine -Text $r2.Log -Pattern '\[AIFramework/HttpProbe\] RESULT '
    $patchReqs2 = @($patchServer.GetRequests())
    $httpReqs2 = @($httpServer.GetRequests())
    $retryHits = @($httpReqs2 | Where-Object { $_.Path -eq '/probe/retry' })
    $sameIdem = ($retryHits.Count -eq 2) -and ($retryHits[0].Headers['Idempotency-Key'] -ceq 'android-spike:1') -and ($retryHits[1].Headers['Idempotency-Key'] -ceq 'android-spike:1')
    $sameCid = ($retryHits.Count -eq 2) -and (-not [string]::IsNullOrWhiteSpace($retryHits[0].Headers['X-Correlation-Id'])) -and ($retryHits[0].Headers['X-Correlation-Id'] -ceq $retryHits[1].Headers['X-Correlation-Id'])
    $ledger2 = Read-DeviceLedger
    $a2Ok = $r2.Matched -and
        ($probeLine2 -match 'mode=Remote') -and
        ($probeLine2 -match 'version=0\.2\.1') -and
        ($httpLine2 -match 'retryOk=True') -and
        ($httpLine2 -match 'retryAttempts=2') -and
        ($httpLine2 -match 'oversizeKind=ResponseTooLarge') -and
        ($httpLine2 -match 'oversizeBodyLen=0') -and
        ($httpLine2 -match 'redacted=True') -and
        $sameIdem -and $sameCid -and
        ($null -ne $ledger2) -and ($ledger2.lastKnownGood.packageVersion -ceq '0.2.1') -and ($null -eq $ledger2.pending)
    Record-Scenario 'A2' '远端补丁 0.2.1 + 07B HTTP 治理联通' $a2Ok "patchReqs=$($patchReqs2.Count) httpReqs=$($httpReqs2.Count) sameIdem=$sameIdem sameCid=$sameCid; $httpLine2"

    # ---- A3：远端 503 不可用 → 回退内置包 0.2.0 ----
    Write-Host "`n=== A3：远端 503 不可用 → 回退内置包 0.2.0 ==="
    Reset-DeviceState
    $patchServer.ResetRequests()
    $patchServer.ReturnStatus(503)
    Set-DeviceBootArgs '-aifw-play-mode host -aifw-host-url http://127.0.0.1:18080'
    $r3 = Launch-AppAndWait -WaitPattern 'PROBE_READY '
    $probeLine3 = Get-LastMatchingLine -Text $r3.Log -Pattern 'PROBE_READY '
    $reqs3 = @($patchServer.GetRequests())
    $verHits3 = @($reqs3 | Where-Object { $_.Path -match 'DefaultPackage\.version$' })
    $a3Ok = $r3.Matched -and ($reqs3.Count -gt 0) -and ($verHits3.Count -gt 0) -and ($probeLine3 -match 'mode=Builtin') -and ($probeLine3 -match 'version=0\.2\.0')
    Record-Scenario 'A3' '远端 503 故障回退内置包 0.2.0' $a3Ok "reqs=$($reqs3.Count) versionHits=$($verHits3.Count); $probeLine3"

    # ---- A4a → A4b → A4c → A4d：激活崩溃 → 自动隔离 0-HTTP 回退 → 跳过下载 → 0.2.2 恢复 ----
    Write-Host "`n=== A4a：激活崩溃（Pending 落盘后退出） ==="
    Reset-DeviceState
    $patchServer.ResetRequests()
    $patchServer.ServeDirectory($patch1Dir)
    Set-DeviceBootArgs '-aifw-play-mode host -aifw-host-url http://127.0.0.1:18080 -aifw-simulate-activation-crash'
    $r4a = Launch-AppAndWait -WaitPattern 'ACTIVATION_FAILED '
    # 在下一次启动的 force-stop 之前确认进程已自行退出。ADB 断连不能算退出。
    $exitTimer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 300
        $pidCheck = Invoke-Adb @('shell', 'pidof', $PackageId) -AllowNonZero
        $exited = $pidCheck.Code -eq 1 -and [string]::IsNullOrWhiteSpace($pidCheck.Text)
    } while (-not $exited -and $exitTimer.Elapsed.TotalSeconds -lt 10)
    $ledger4a = Read-DeviceLedger
    $pending4a = if ($null -ne $ledger4a -and $null -ne $ledger4a.pending) { $ledger4a.pending.packageVersion } else { '<null>' }
    $a4aOk = $r4a.Matched -and $exited -and
        ($r4a.Log -match 'ACTIVATION_PENDING version=0\.2\.1') -and
        ($r4a.Log -notmatch 'PROBE_READY ') -and
        ($pending4a -ceq '0.2.1')
    Record-Scenario 'A4a' '激活崩溃后保留 Pending 并退出' $a4aOk "pending=$pending4a exited=$exited"

    Write-Host "`n=== A4b：下次冷启动自动隔离 0.2.1 并强制内置（0 HTTP 请求） ==="
    $patchServer.ResetRequests()
    $patchServer.ServeDirectory($patch1Dir)
    Set-DeviceBootArgs '-aifw-play-mode host -aifw-host-url http://127.0.0.1:18080'
    $r4b = Launch-AppAndWait -WaitPattern 'PROBE_READY '
    $probeLine4b = Get-LastMatchingLine -Text $r4b.Log -Pattern 'PROBE_READY '
    $reqs4b = @($patchServer.GetRequests())
    $ledger4b = Read-DeviceLedger
    $a4bOk = $r4b.Matched -and
        ($reqs4b.Count -eq 0) -and
        ($probeLine4b -match 'mode=Builtin') -and
        ($probeLine4b -match 'version=0\.2\.0') -and
        ($probeLine4b -match 'forcedBuiltin=True') -and
        ($probeLine4b -match 'reason=PreviousActivationFailed') -and
        ($probeLine4b -match 'quarantined=1') -and
        ($null -ne $ledger4b) -and ($null -eq $ledger4b.pending)
    Record-Scenario 'A4b' '冷启动自动隔离 0.2.1 + 0 HTTP 强制内置' $a4bOk "httpHits=$($reqs4b.Count); $probeLine4b"

    Write-Host "`n=== A4c：再次启动命中 QUARANTINED_SKIP（0 条 .bundle 下载） ==="
    $patchServer.ResetRequests()
    $patchServer.ServeDirectory($patch1Dir)
    $r4c = Launch-AppAndWait -WaitPattern 'PROBE_READY '
    $probeLine4c = Get-LastMatchingLine -Text $r4c.Log -Pattern 'PROBE_READY '
    $reqs4c = @($patchServer.GetRequests())
    $bundleHits4c = @($reqs4c | Where-Object { $_.Path -match '\.bundle$' })
    $a4cOk = $r4c.Matched -and
        ($r4c.Log -match 'QUARANTINED_SKIP version=0\.2\.1') -and
        ($bundleHits4c.Count -eq 0) -and
        ($probeLine4c -match 'mode=Builtin') -and
        ($probeLine4c -match 'version=0\.2\.0')
    Record-Scenario 'A4c' '再次启动跳过隔离版本下载（0 bundle）' $a4cOk "totalReqs=$($reqs4c.Count) bundleHits=$($bundleHits4c.Count); $probeLine4c"

    Write-Host "`n=== A4d：发布新版本 0.2.2 解除停更恢复远端更新 ==="
    $patchServer.ResetRequests()
    $patchServer.ServeDirectory($patch2Dir)
    $r4d = Launch-AppAndWait -WaitPattern 'PROBE_READY '
    $probeLine4d = Get-LastMatchingLine -Text $r4d.Log -Pattern 'PROBE_READY '
    $ledger4d = Read-DeviceLedger
    $lkg4d = if ($null -ne $ledger4d -and $null -ne $ledger4d.lastKnownGood) { $ledger4d.lastKnownGood.packageVersion } else { '<null>' }
    $a4dOk = $r4d.Matched -and
        ($probeLine4d -match 'mode=Remote') -and
        ($probeLine4d -match 'version=0\.2\.2') -and
        ($probeLine4d -match 'quarantined=1') -and
        ($lkg4d -ceq '0.2.2') -and ($null -eq $ledger4d.pending)
    Record-Scenario 'A4d' '发版 0.2.2 解除停更并完成 File.Replace 多次账本替换' $a4dOk "lastKnownGood=$lkg4d; $probeLine4d"
} finally {
    [void](Invoke-Adb @('shell', 'am', 'force-stop', $PackageId) -AllowNonZero)
    [void](Invoke-Adb @('shell', 'rm', '-f', $deviceArgsFile) -AllowNonZero)
    if ('tcp:18080' -in $ownedPorts) { [void](Invoke-Adb @('reverse', '--remove', 'tcp:18080') -AllowNonZero) }
    if ('tcp:18081' -in $ownedPorts) { [void](Invoke-Adb @('reverse', '--remove', 'tcp:18081') -AllowNonZero) }
    $patchServer.Dispose()
    $httpServer.Dispose()
}

$allPassed = (@($scenarios | Where-Object { -not $_.Ok }).Count -eq 0) -and (($scenarios.Id -join ',') -ceq 'A0,A1,A1-Life,A2,A3,A4a,A4b,A4c,A4d')
$commit = ((git -C $repoRoot rev-parse --short HEAD) 2>$null | Select-Object -First 1)
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("# Android ${kind}验收报告")
[void]$sb.AppendLine('')
[void]$sb.AppendLine("- 生成时间：$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')")
[void]$sb.AppendLine("- 仓库基线：分支 ``$(git -C $repoRoot branch --show-current)`` / commit ``$commit``")
[void]$sb.AppendLine("- 总体结果：$(if ($allPassed) { 'PASS' } else { 'FAIL' })")
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 设备与母包元数据')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| 项目 | 值 |')
[void]$sb.AppendLine('| --- | --- |')
[void]$sb.AppendLine("| 设备型号 | $manufacturer $model（serial: $deviceSerial） |")
[void]$sb.AppendLine("| 系统版本 / ABI | Android $androidRelease（API $androidSdk）/ $abi，内核 $machine，Native Bridge $bridge |")
[void]$sb.AppendLine("| 应用包名 / Activity | ``$PackageId`` / ``$Activity`` |")
[void]$sb.AppendLine("| 母包 ID（motherId） | ``$($motherMeta.motherId)`` |")
[void]$sb.AppendLine("| AOT 裁剪元数据摘要（aotDigest） | ``$($motherMeta.aotDigest)`` |")
[void]$sb.AppendLine("| APK SHA-256（artifactSha256） | ``$($motherMeta.artifactSha256)`` |")
[void]$sb.AppendLine("| 母包内置版本 / 测试补丁版本 | ``$($motherMeta.version)`` / ``0.2.1``、``0.2.2`` |")
[void]$sb.AppendLine("| 冷启动首场景耗时采样（A1） | $bootLatencySample |")
[void]$sb.AppendLine("| 内存采样（dumpsys meminfo） | $memSample |")
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 设备实测场景明细')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| 场景 | 验收项 | 结果 | 实测证据 |')
[void]$sb.AppendLine('| --- | --- | --- | --- |')
foreach ($s in $scenarios) {
    $safeDetail = ($s.Detail -replace '\|', '\|' -replace '\r?\n', ' ')
    [void]$sb.AppendLine("| $($s.Id) | $($s.Name) | $(if ($s.Ok) { 'PASS' } else { 'FAIL' }) | $safeDetail |")
}

$reportDir = Split-Path -Parent $reportFull
if (-not (Test-Path -LiteralPath $reportDir)) { New-Item -ItemType Directory -Path $reportDir -Force | Out-Null }
[System.IO.File]::WriteAllText($reportFull, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
Write-Host "`n[07C] ${kind}报告已写入：$reportFull"

if (-not $allPassed) {
    Write-Error "Android ${kind}验收存在失败项，详见报告。"
    exit 1
}
Write-Host "[07C] Android ${kind}验收全部通过！"
exit 0
