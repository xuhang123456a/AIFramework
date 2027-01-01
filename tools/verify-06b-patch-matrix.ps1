<#
.SYNOPSIS
    06B-2 自动化补丁故障矩阵与 Android APK 产物验收：
    驱动真实 Windows64 IL2CPP 母包（0.2.0）与两版远端补丁（0.2.1 / 0.2.2），
    通过本地回环可编程故障 HTTP 服务器注入 503 / 截断 / 篡改等故障，
    逐场景断言启动健康账本与探针输出；并验收 Android ARM64 IL2CPP 母包 APK 与 Android 补丁 ZIP 清单。

.DESCRIPTION
    脚本职责：
      1. 准备阶段：调用 unity/tools/build-player.ps1 构建 Windows64 IL2CPP 母包（0.2.0）与 0.2.1 / 0.2.2 YooAsset 补丁，
         校验 mother-meta.json 与成品 StreamingAssets（0 个裸 .bin 表、存在 HotUpdate/hotupdate-manifest.json）。
      2. 启动一个内嵌 C#（TcpListener，绑定 127.0.0.1:0 自动分配端口）编程故障 HTTP 服务器，支持：
         ServeDirectory（200 正常 + Content-Length / 404 缺失）、ReturnStatus（如 503）、
         TruncateMatching（宣称完整 Content-Length 但只写 keepRatio 字节即强制断连）、
         CorruptMatching（正常 200 但字节翻转，触发 YooAsset CRC 或 HotUpdatePackage SHA-256 预校验失败），
         并记录每条请求的 (Method, Path, Status, BytesSent, Mode) 供场景断言。
      3. 逐场景运行真实 Player（轮询日志出现 ``PROBE_READY `` 或进程退出；每场景独立 -aifw-health-dir 与独立 YooAsset 缓存）：
         1  离线首次启动（-aifw-no-hot-update）
         2  正常加载远端补丁 0.2.1
         3  主站 503 不可用 → 备用站 0.2.1 接管
         4  下载中途截断（0.2.2 .bundle 只吐 30%）→ 回退内置包
         5  远端清单 404 / 文件篡改 → 回退内置包
         6A 激活崩溃 → 6B 下次冷启动自动隔离并强制内置（0 网络请求）→ 6C 再次启动跳过下载（0 条 .bundle 请求）
         7  发布新版本 0.2.2 解除停更，恢复远端更新
      4. Android 阶段（默认执行；-SkipAndroidBuild 跳过）：构建 Android ARM64 IL2CPP 母包 0.2.0 与 Android 补丁 0.2.1，
         用 System.IO.Compression.ZipFile 实测 APK 内容（libil2cpp.so / libunity.so / BuildinCatalog.bytes /
         hotupdate-manifest.json 协议与母包档案一致 / 6 个热更 DLL / AOT 元数据 / 0 个裸 .bin 表）。
      5. 输出 Markdown 实证报告（-ReportPath）；任一断言失败仍写出报告并以非零退出码结束。

    脚本不执行任何 git 写操作、不修改仓库源文件；构建副本位于 -WorkDirWin / -WorkDirAndroid。

.PARAMETER WorkDirWin
    Windows64 构建副本根目录（其下 unity/Build/Windows-IL2CPP 为母包产物）。

.PARAMETER WorkDirAndroid
    Android 构建副本根目录（默认可能与 Windows64 隔离，脚本会独立构建 Android 母包与补丁）。

.PARAMETER SkipMotherBuild
    若指定且已有 Build/Windows-IL2CPP/AIFramework.exe 与 mother-meta.json，直接复用。

.PARAMETER SkipPatchBuild
    若指定且已有 0.2.1 与 0.2.2 YooAsset 补丁，直接复用。

.PARAMETER SkipAndroidBuild
    跳过 Android APK 与 Android 补丁构建及 ZIP 校验。

.PARAMETER AndroidOnly
    仅运行 Android APK + Android 补丁构建与 ZIP 校验。

.PARAMETER ReportPath
    Markdown 报告输出路径（相对仓库根目录，默认 artifacts/reports/06B-patch-matrix-report.md）。

.PARAMETER PlayerTimeoutSeconds
    单个 Player 场景的等待超时（秒，默认 45）。

.EXAMPLE
    pwsh tools/verify-06b-patch-matrix.ps1
    pwsh tools/verify-06b-patch-matrix.ps1 -SkipMotherBuild -SkipPatchBuild
    pwsh tools/verify-06b-patch-matrix.ps1 -AndroidOnly
#>
[CmdletBinding()]
param(
    [string]$WorkDirWin = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-06b2-win'),

    [string]$WorkDirAndroid = (Join-Path ([IO.Path]::GetTempPath()) 'aifw-06b2-android'),

    [switch]$SkipMotherBuild,

    [switch]$SkipPatchBuild,

    [switch]$SkipAndroidBuild,

    [switch]$AndroidOnly,

    [string]$ReportPath = 'artifacts/reports/06B-patch-matrix-report.md',

    [int]$PlayerTimeoutSeconds = 45
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'

$repoRoot = Split-Path -Parent $PSScriptRoot
$buildScript = Join-Path $repoRoot 'unity/tools/build-player.ps1'
$reportFull = if ([System.IO.Path]::IsPathRooted($ReportPath)) { $ReportPath } else { Join-Path $repoRoot $ReportPath }

$constantVsWin = '0.2.0'
$patchWin = '0.2.1'
$patchWin2 = '0.2.2'
$constantAndroid = '0.2.0'
$patchAndroid = '0.2.1'

$script:results = New-Object System.Collections.Generic.List[object]
$script:androidResults = New-Object System.Collections.Generic.List[object]
$script:metaWin = $null
$script:metaAndroid = $null
$script:warnings = New-Object System.Collections.Generic.List[string]
$script:startedAt = Get-Date
$script:server = $null
$script:flakyMain = $null
$script:flakyBackup = $null
$script:workRoot = $null
$script:playerProceeded = $true
$script:windowsProceeded = -not $AndroidOnly
$script:androidProceeded = -not $SkipAndroidBuild

# ---------------------------------------------------------------------------
# 通用工具
# ---------------------------------------------------------------------------

function Write-Step {
    param([string]$Message)
    Write-Host ("[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $Message) -ForegroundColor Cyan
}

function Write-Section {
    param([string]$Message)
    Write-Host ''
    Write-Host ("=== {0} ===" -f $Message) -ForegroundColor Yellow
}

function Get-FileSha256Lower {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Read-JsonFile {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    try {
        return (Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Assert-LocalDirectory {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (-not $item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "路径不是普通目录：$Path"
        }
    }
}

function Remove-DirectorySafe {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return }
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if ($item.PSIsContainer -and $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            # 绝不跨目录联接递归删除，只解除联接本身。
            [System.IO.Directory]::Delete($Path, $false)
            return
        }
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue
    } catch {
        $script:warnings.Add("清理目录失败：$Path（$($_.Exception.Message)）")
    }
}

function Invoke-BuildPlayer {
    param(
        [string]$WorkDir,
        [string]$Target,
        [string]$Mode,
        [string]$PackageVersion
    )

    $arguments = @('-NoProfile', '-File', $buildScript, '-WorkDir', $WorkDir, '-Target', $Target, '-PackageVersion', $PackageVersion)
    if ($Mode -eq 'Il2Cpp') { $arguments += '-Il2Cpp' }
    elseif ($Mode -eq 'YooPatch') { $arguments += '-YooPatch' }

    Write-Step ("调用构建：build-player.ps1 -Target {0} -{1} -PackageVersion {2}（WorkDir={3}）" -f $Target, $Mode, $PackageVersion, $WorkDir)
    $global:LASTEXITCODE = 0
    & pwsh @arguments
    if ($LASTEXITCODE -ne 0) {
        throw ("构建失败：target={0} mode={1} version={2}（退出码 {3}）" -f $Target, $Mode, $PackageVersion, $LASTEXITCODE)
    }
}

function New-ScenarioRecord {
    param([string]$Id, [string]$Name)
    return [PSCustomObject]@{
        Id                = $Id
        Name              = $Name
        Checks            = New-Object System.Collections.Generic.List[object]
        Passed            = $false
        RequestsSummary   = ''
        Probe             = ''
        Ledger            = ''
        ExitCode          = $null
        ReadyDetected     = $false
        TimedOut          = $false
        LogPath           = ''
        PlayerArgs        = ''
    }
}

function Add-Check {
    param(
        [object]$Record,
        [string]$Name,
        [bool]$Ok,
        [string]$Detail = ''
    )
    $Record.Checks.Add([PSCustomObject]@{ Name = $Name; Ok = $Ok; Detail = $Detail })
}

function Complete-Scenario {
    param([object]$Record)
    $all = $true
    foreach ($check in $Record.Checks) {
        if (-not $check.Ok) { $all = $false }
    }
    $Record.Passed = ($Record.Checks.Count -gt 0 -and $all)
    $script:results.Add($Record)
    if ($Record.Passed) {
        Write-Host ("  PASS {0} {1}" -f $Record.Id, $Record.Name) -ForegroundColor Green
    } else {
        Write-Host ("  FAIL {0} {1}" -f $Record.Id, $Record.Name) -ForegroundColor Red
        foreach ($check in $Record.Checks) {
            if (-not $check.Ok) { Write-Host ("       × {0} {1}" -f $check.Name, $check.Detail) -ForegroundColor Red }
        }
    }
    return $Record.Passed
}

function Get-ServerRequests {
    param([object]$ServerObject)
    if ($null -eq $ServerObject) { return @() }
    return @($ServerObject.GetRequests())
}

function Clear-RemoteCacheForVersions {
    param([string[]]$Versions)

    $folders = @(
        (Join-Path (Join-Path (Get-PersistentDataPath) 'yoo') 'DefaultPackage'),
        (Join-Path (Join-Path (Join-Path $script:playerDir 'AIFramework_Data') 'yoo') 'DefaultPackage')
    )
    foreach ($folder in $folders) {
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { continue }
        $files = @(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue)
        foreach ($file in $files) {
            foreach ($version in @($Versions)) {
                if ([string]::IsNullOrWhiteSpace($version)) { continue }
                if ($file.Name -like "*_$version.*") {
                    try { Remove-Item -LiteralPath $file.FullName -Force -ErrorAction SilentlyContinue } catch { }
                    break
                }
            }
        }
    }
}

function Clear-AllDefaultPackageCache {
    $persistent = Get-PersistentDataPath
    $packageRoot = Join-Path (Join-Path $persistent 'yoo') 'DefaultPackage'
    if (Test-Path -LiteralPath $packageRoot -PathType Container) {
        Remove-DirectorySafe -Path $packageRoot
    }
    $dataPackage = Join-Path (Join-Path (Join-Path $script:playerDir 'AIFramework_Data') 'yoo') 'DefaultPackage'
    if (Test-Path -LiteralPath $dataPackage -PathType Container) {
        Remove-DirectorySafe -Path $dataPackage
    }
}

function Get-LocalPathFromRequest {
    param([string]$RequestUrl)
    $value = $RequestUrl
    try {
        $uri = [Uri]$RequestUrl
        $value = $uri.AbsolutePath
    } catch {
        # 保持原样
    }
    $clean = $value.TrimStart('/')
    $decoded = [Uri]::UnescapeDataString($clean)
    return $decoded
}

function Get-ProbeLine {
    param([string]$LogText)
    $line = @()
    if ($LogText) {
        $line = @($LogText -split "`r?`n" | Where-Object { $_.Contains('PROBE_READY ') } | Select-Object -Last 1)
    }
    if ($line.Count -gt 0) { return [string]$line[0] }
    return ''
}

function Get-KeyValueMap {
    param([string]$Line)
    $map = @{}
    if ([string]::IsNullOrEmpty($Line)) { return $map }
    foreach ($match in [regex]::Matches($Line, '(\w+)=([^ ,]+)')) {
        $map[$match.Groups[1].Value] = $match.Groups[2].Value
    }
    return $map
}

function Get-KeyValueValue {
    param([hashtable]$Map, [string]$Key, [string]$Default = '')
    if ($Map.ContainsKey($Key)) { return [string]$Map[$Key] }
    return $Default
}

function Get-LedgerInfo {
    param([string]$LedgerPath)
    if (-not (Test-Path -LiteralPath $LedgerPath -PathType Leaf)) {
        return [PSCustomObject]@{ Exists = $false; Json = $null; Pending = $null; LastKnownGood = $null; Quarantined = @(); QuarantinedCount = 0; RemoteUpdatesDisabled = $null }
    }
    try {
        $json = Get-Content -LiteralPath $LedgerPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $quarantined = @()
        if ($json.quarantined) { $quarantined = @($json.quarantined) }
        return [PSCustomObject]@{
            Exists                = $true
            Json                  = $json
            Pending               = $json.pending
            LastKnownGood         = $json.lastKnownGood
            Quarantined           = $quarantined
            QuarantinedCount      = $quarantined.Count
            RemoteUpdatesDisabled = $json.remoteUpdatesDisabled
        }
    } catch {
        return [PSCustomObject]@{ Exists = $true; Json = $null; Pending = $null; LastKnownGood = $null; Quarantined = @(); QuarantinedCount = -1; RemoteUpdatesDisabled = $null; ParseError = $_.Exception.Message }
    }
}

function Get-LedgerSummary {
    param([object]$Info)
    if (-not $Info.Exists) { return 'ledger.json: <不存在>' }
    if ($null -eq $Info.Json) { return 'ledger.json: <解析失败>' }
    $pendingVer = '<null>'
    if ($null -ne $Info.Pending) { $pendingVer = [string]$Info.Pending.packageVersion }
    $lkgVer = '<null>'
    if ($null -ne $Info.LastKnownGood) { $lkgVer = [string]$Info.LastKnownGood.packageVersion }
    $qVersions = @($Info.Quarantined | ForEach-Object { [string]$_.packageVersion })
    return ("ledger.json: lastKnownGood={0} pending={1} quarantined=[{2}] remoteUpdatesDisabled={3}" -f $lkgVer, $pendingVer, ($qVersions -join ','), $Info.RemoteUpdatesDisabled)
}

function Get-QuarantinedVersions {
    param([object]$Info)
    if (-not $Info.Exists -or $null -eq $Info.Json) { return @() }
    return @($Info.Quarantined | ForEach-Object { [string]$_.packageVersion })
}

function Format-Requests {
    param([object[]]$Requests)
    if ($null -eq $Requests -or $Requests.Count -eq 0) { return '（0 条请求）' }
    $groups = $Requests | Group-Object -Property Mode, Status
    $parts = @()
    foreach ($group in $groups) { $parts += ("{0}×{1}" -f $group.Name, $group.Count) }
    return ("{0} 条：{1}" -f $Requests.Count, ($parts -join '；'))
}

function Get-BundleRequests {
    param([object[]]$Requests)
    if ($null -eq $Requests) { return @() }
    return @($Requests | Where-Object { $_.Path.EndsWith('.bundle', [System.StringComparison]::OrdinalIgnoreCase) })
}

# ---------------------------------------------------------------------------
# 1. 本地回环可编程故障 HTTP 服务器（内嵌 C#）
# ---------------------------------------------------------------------------

$serverSource = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

public sealed class FaultRequestRecord
{
    public string Method { get; set; }
    public string Path { get; set; }
    public int Status { get; set; }
    public long BytesSent { get; set; }
    public string Mode { get; set; }
}

public sealed class ProgrammableFaultHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly object _stateLock = new object();
    private readonly object _requestLock = new object();
    private readonly List<FaultRequestRecord> _requests = new List<FaultRequestRecord>();
    private volatile string _mode = "serve";
    private volatile string _rootDir = "";
    private int _statusCode = 503;
    private volatile string _matchSubstring = "";
    private double _keepRatio = 0.3;
    private volatile string _corruptSubstring = "";
    private volatile bool _running = true;
    private Thread _acceptThread;

    public int Port { get; private set; }
    public string BaseUrl { get; private set; }

    public ProgrammableFaultHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUrl = "http://127.0.0.1:" + Port;
        _acceptThread = new Thread(AcceptLoop);
        _acceptThread.IsBackground = true;
        _acceptThread.Start();
    }

    public void ServeDirectory(string rootDir)
    {
        lock (_stateLock)
        {
            _rootDir = string.IsNullOrEmpty(rootDir) ? "" : rootDir;
            _mode = "serve";
        }
    }

    public void ReturnStatus(int statusCode)
    {
        lock (_stateLock)
        {
            _statusCode = statusCode;
            _mode = "status";
        }
    }

    public void TruncateMatching(string rootDir, string suffixOrSubstring, double keepRatio)
    {
        lock (_stateLock)
        {
            _rootDir = string.IsNullOrEmpty(rootDir) ? "" : rootDir;
            _matchSubstring = suffixOrSubstring ?? "";
            _keepRatio = keepRatio < 0.0 ? 0.0 : (keepRatio > 1.0 ? 1.0 : keepRatio);
            _mode = "truncate";
        }
    }

    public void CorruptMatching(string rootDir, string suffixOrSubstring)
    {
        lock (_stateLock)
        {
            _rootDir = string.IsNullOrEmpty(rootDir) ? "" : rootDir;
            _corruptSubstring = suffixOrSubstring ?? "";
            _mode = "corrupt";
        }
    }

    public void ResetRequests()
    {
        lock (_requestLock)
        {
            _requests.Clear();
        }
    }

    public FaultRequestRecord[] GetRequests()
    {
        lock (_requestLock)
        {
            return _requests.ToArray();
        }
    }

    private FaultRequestRecord[] SnapshotRequests()
    {
        lock (_requestLock)
        {
            return _requests.ToArray();
        }
    }

    private void Record(string method, string path, int status, long bytes, string mode)
    {
        lock (_requestLock)
        {
            _requests.Add(new FaultRequestRecord
            {
                Method = method ?? "",
                Path = string.IsNullOrEmpty(path) ? "/" : path,
                Status = status,
                BytesSent = bytes,
                Mode = mode ?? ""
            });
        }
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch
            {
                break;
            }

            Thread worker = new Thread(() => HandleClient(client));
            worker.IsBackground = true;
            worker.Start();
        }
    }

    private void HandleClient(TcpClient client)
    {
        string method = "";
        string path = "/";
        try
        {
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 15000;
            using (NetworkStream stream = client.GetStream())
            {
                string requestLine = ReadLine(stream);
                if (string.IsNullOrEmpty(requestLine))
                {
                    client.Close();
                    return;
                }

                string[] parts = requestLine.Split(' ');
                if (parts.Length >= 2)
                {
                    method = parts[0].ToUpperInvariant();
                    path = parts[1];
                }

                while (true)
                {
                    string headerLine = ReadLine(stream);
                    if (string.IsNullOrEmpty(headerLine)) break;
                }

                path = path.Split('?')[0];
                if (string.IsNullOrEmpty(path)) path = "/";

                string mode = _mode;
                string rootDir = _rootDir;
                int statusCode = _statusCode;
                string matchSub = _matchSubstring;
                double keepRatio = _keepRatio;
                string corruptSub = _corruptSubstring;

                if (mode == "status")
                {
                    byte[] body = Encoding.UTF8.GetBytes("fault status " + statusCode);
                    WriteHead(stream, statusCode, "application/octet-stream", body.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush();
                    Record(method, path, statusCode, body.Length, mode);
                    return;
                }

                string relative = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string fullPath = string.IsNullOrEmpty(rootDir) ? "" : Path.GetFullPath(Path.Combine(rootDir, relative));
                string rootFull = "";
                if (!string.IsNullOrEmpty(rootDir)) rootFull = Path.GetFullPath(rootDir);

                if (string.IsNullOrEmpty(fullPath)
                    || string.IsNullOrEmpty(rootFull)
                    || !fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(fullPath))
                {
                    byte[] notFound = Encoding.UTF8.GetBytes("not found: " + path);
                    WriteHead(stream, 404, "text/plain; charset=utf-8", notFound.Length);
                    stream.Write(notFound, 0, notFound.Length);
                    stream.Flush();
                    Record(method, path, 404, notFound.Length, mode);
                    return;
                }

                bool matchesTruncate = mode == "truncate"
                    && (string.IsNullOrEmpty(matchSub) || path.EndsWith(matchSub, StringComparison.OrdinalIgnoreCase) || path.IndexOf(matchSub, StringComparison.OrdinalIgnoreCase) >= 0);
                bool matchesCorrupt = mode == "corrupt"
                    && (string.IsNullOrEmpty(corruptSub) || path.EndsWith(corruptSub, StringComparison.OrdinalIgnoreCase) || path.IndexOf(corruptSub, StringComparison.OrdinalIgnoreCase) >= 0);

                if (matchesTruncate)
                {
                    long length = new FileInfo(fullPath).Length;
                    long keepCount = (long)Math.Floor(length * keepRatio);
                    if (keepCount < 1) keepCount = Math.Min(1L, length);
                    WriteHead(stream, 200, "application/octet-stream", length);
                    long sent = 0;
                    try
                    {
                        using (FileStream file = File.OpenRead(fullPath))
                        {
                            byte[] buffer = new byte[16384];
                            while (sent < keepCount)
                            {
                                int want = (int)Math.Min(buffer.Length, keepCount - sent);
                                int read = file.Read(buffer, 0, want);
                                if (read <= 0) break;
                                stream.Write(buffer, 0, read);
                                sent += read;
                            }
                            stream.Flush();
                        }
                    }
                    catch
                    {
                        // 客户端已断开，按已发送字节记录。
                    }

                    string recordMode = "truncate";
                    Record(method, path, 200, sent, recordMode);
                    return;
                }

                if (matchesCorrupt)
                {
                    byte[] data = File.ReadAllBytes(fullPath);
                    if (data.Length > 0)
                    {
                        data[0] = (byte)(data[0] ^ 0xFF);
                        if (data.Length > 1) data[data.Length - 1] = (byte)(data[data.Length - 1] ^ 0xFF);
                    }

                    WriteHead(stream, 200, "application/octet-stream", data.Length);
                    stream.Write(data, 0, data.Length);
                    stream.Flush();
                    Record(method, path, 200, data.Length, "corrupt");
                    return;
                }

                {
                    byte[] data = File.ReadAllBytes(fullPath);
                    WriteHead(stream, 200, "application/octet-stream", data.Length);
                    stream.Write(data, 0, data.Length);
                    stream.Flush();
                    Record(method, path, 200, data.Length, "serve");
                }
            }
        }
        catch
        {
            try
            {
                Record(method, path, 0, 0, "error");
            }
            catch
            {
            }
        }
        finally
        {
            try { client.Close(); } catch { }
        }
    }

    private static void WriteHead(NetworkStream stream, int statusCode, string contentType, long contentLength)
    {
        string reason = statusCode == 200 ? "OK"
            : statusCode == 404 ? "Not Found"
            : statusCode == 503 ? "Service Unavailable"
            : statusCode == 500 ? "Internal Server Error"
            : "Response";
        StringBuilder head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(reason).Append("\r\n");
        head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        head.Append("Content-Length: ").Append(contentLength).Append("\r\n");
        head.Append("Connection: close\r\n");
        head.Append("\r\n");
        byte[] bytes = Encoding.ASCII.GetBytes(head.ToString());
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string ReadLine(NetworkStream stream)
    {
        List<byte> line = new List<byte>(256);
        while (true)
        {
            int value = stream.ReadByte();
            if (value < 0) break;
            if (value == '\n') break;
            if (value != '\r') line.Add((byte)value);
            if (line.Count > 16384) break;
        }
        return Encoding.ASCII.GetString(line.ToArray());
    }

    public void Dispose()
    {
        _running = false;
        try { _listener.Stop(); } catch { }
    }
}
'@

function Start-FaultServer {
    if (-not ('ProgrammableFaultHttpServer' -as [type])) {
        Add-Type -TypeDefinition $serverSource -Language CSharp
    }
    return New-Object ProgrammableFaultHttpServer
}

# ---------------------------------------------------------------------------
# 2. Player 运行器
# ---------------------------------------------------------------------------

function Get-PersistentDataPath {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA '..\LocalLow\DefaultCompany\unity'),
        (Join-Path $env:USERPROFILE 'AppData\LocalLow\DefaultCompany\unity')
    )
    $seen = New-Object System.Collections.Generic.HashSet[string]
    foreach ($candidate in $candidates) {
        $full = [IO.Path]::GetFullPath($candidate)
        if ($seen.Contains($full)) { continue }
        [void]$seen.Add($full)
        if (Test-Path -LiteralPath $full) { return $full }
    }
    return (Join-Path $env:LOCALAPPDATA '..\LocalLow\DefaultCompany\unity')
}

function Clear-YooAssetWindowsCache {
    if ($null -ne $script:playerProceeded -and -not $script:playerProceeded) { return }
    Clear-AllDefaultPackageCache
}

function Invoke-PlayerScenario {
    param(
        [string]$ScenarioId,
        [string]$HealthDir,
        [string[]]$ExtraArguments = @(),
        [int]$TimeoutSeconds = $PlayerTimeoutSeconds,
        [int]$SettleMilliseconds = 1500
    )

    $probe = [PSCustomObject]@{
        ExitCode      = $null
        ReadyDetected = $false
        TimedOut      = $false
        LogPath       = ''
        LogText       = ''
        ProbeLine     = ''
        PlayerArgs    = ''
    }

    if (-not (Test-Path -LiteralPath $script:playerExe -PathType Leaf)) {
        $probe.TimedOut = $false
        return $probe
    }

    $logDir = Join-Path $script:workRoot ("player-logs-" + $script:runId)
    New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    $logPath = Join-Path $logDir ("{0}.log" -f $ScenarioId)
    if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }

    $arguments = @('-batchmode', '-nographics', '-logFile', ('"{0}"' -f $logPath), '-aifw-health-dir', ('"{0}"' -f $HealthDir)) + $ExtraArguments
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $script:playerExe
    $startInfo.WorkingDirectory = $script:playerDir
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.Arguments = ($arguments -join ' ')

    try {
        $process = [System.Diagnostics.Process]::Start($startInfo)
    } catch {
        $probe.LogPath = $logPath
        $probe.PlayerArgs = $startInfo.Arguments
        return $probe
    }

    try {
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        $readyDetected = $false
        $timedOut = $false
        $exitCode = $null
        $lastReadyAt = $null

        while ($true) {
            $hasExited = $process.WaitForExit(200)
            if (-not $readyDetected) {
                if (Test-Path -LiteralPath $logPath -PathType Leaf) {
                    try {
                        $content = Get-Content -LiteralPath $logPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
                    } catch {
                        $content = ''
                    }
                    if ($content -and $content.Contains('PROBE_READY ')) {
                        $readyDetected = $true
                        $lastReadyAt = Get-Date
                    }
                }
            }

            if ($hasExited) {
                $exitCode = $process.ExitCode
                break
            }

            if ($readyDetected -and $lastReadyAt -and ((Get-Date) - $lastReadyAt).TotalMilliseconds -ge $SettleMilliseconds) {
                try { $process.Kill() } catch { }
                try { [void]$process.WaitForExit(3000) } catch { }
                $exitCode = -1
                break
            }

            if ((Get-Date) -ge $deadline) {
                $timedOut = $true
                try { $process.Kill() } catch { }
                try { [void]$process.WaitForExit(3000) } catch { }
                $exitCode = -1
                break
            }
        }

        Start-Sleep -Milliseconds 120
        $logText = ''
        if (Test-Path -LiteralPath $logPath -PathType Leaf) {
            try { $logText = Get-Content -LiteralPath $logPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue } catch { $logText = '' }
        }

        $probe.ExitCode = $exitCode
        $probe.ReadyDetected = $readyDetected -and (-not $timedOut)
        $probe.TimedOut = $timedOut
        $probe.LogPath = $logPath
        $probe.LogText = $logText
        $probe.ProbeLine = Get-ProbeLine $logText
        $probe.PlayerArgs = $startInfo.Arguments
        return $probe
    } finally {
        if ($null -ne $process -and -not $process.HasExited) {
            try { $process.Kill() } catch { }
        }
    }
}

# ---------------------------------------------------------------------------
# 3. YooAsset 补丁文件扫描（版本 -> 清单/哈希/bundle）
# ---------------------------------------------------------------------------

function Test-PatchOutputDirectory {
    param([string]$Directory, [string]$Version, [string]$Label)
    $ok = $true
    $detail = ''
    $versionFile = Join-Path $Directory 'DefaultPackage.version'
    $manifestFile = Join-Path $Directory "DefaultPackage_$Version.bytes"
    $hashFile = Join-Path $Directory "DefaultPackage_$Version.hash"
    $bundles = @(Get-ChildItem -LiteralPath $Directory -File -Filter '*.bundle' -ErrorAction SilentlyContinue)

    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) { $ok = $false; $detail += "缺少 DefaultPackage.version；" }
    else {
        $v = (Get-Content -LiteralPath $versionFile -Raw -Encoding UTF8).Trim()
        if ($v -cne $Version) { $ok = $false; $detail += "DefaultPackage.version=$v（期望 $Version）；" }
    }
    if (-not (Test-Path -LiteralPath $manifestFile -PathType Leaf) -or (Get-Item -LiteralPath $manifestFile).Length -le 0) { $ok = $false; $detail += "缺少或为空 DefaultPackage_$Version.bytes；" }
    if (-not (Test-Path -LiteralPath $hashFile -PathType Leaf) -or (Get-Item -LiteralPath $hashFile).Length -le 0) { $ok = $false; $detail += "缺少或为空 DefaultPackage_$Version.hash；" }
    if ($bundles.Count -le 0) { $ok = $false; $detail += '无 .bundle 文件；' }

    $countText = "{0} 个 .bundle" -f $bundles.Count
    if ($ok) { $detail = "版本 $Version，$countText" }
    return [PSCustomObject]@{ Label = $Label; Ok = $ok; Detail = ($detail.TrimEnd('；')); BundleCount = $bundles.Count }
}

# ---------------------------------------------------------------------------
# 4. Windows 阶段
# ---------------------------------------------------------------------------

function Test-WindowsMotherArtifacts {
    $script:playerDir = Join-Path $script:workProjectWin 'Build/Windows-IL2CPP'
    $script:playerExe = Join-Path $script:playerDir 'AIFramework.exe'
    $metaPath = Join-Path $script:playerDir 'mother-meta.json'
    $dataDir = Join-Path $script:playerDir 'AIFramework_Data'
    $rawTablesDir = Join-Path $dataDir 'StreamingAssets/AIFrameworkDemo'
    $hotUpdateManifest = Join-Path $dataDir 'StreamingAssets/HotUpdate/hotupdate-manifest.json'

    $rec = New-ScenarioRecord -Id 'PREP' -Name 'Windows64 母包 0.2.0 产物质检'

    Add-Check $rec 'AIFramework.exe 存在' (Test-Path -LiteralPath $script:playerExe -PathType Leaf) $script:playerExe
    Add-Check $rec 'mother-meta.json 存在' (Test-Path -LiteralPath $metaPath -PathType Leaf) $metaPath

    $meta = Read-JsonFile $metaPath
    $script:metaWin = $meta
    if ($null -eq $meta) {
        Add-Check $rec 'mother-meta.json 可解析' $false '解析失败或不存在'
    } else {
        Add-Check $rec 'target == Windows64' ([string]$meta.target -ceq 'Windows64') ("target=" + $meta.target)
        Add-Check $rec 'version == 0.2.0' ([string]$meta.version -ceq $constantVsWin) ("version=" + $meta.version)
        Add-Check $rec 'motherId 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.motherId)) ("motherId=" + $meta.motherId)
        Add-Check $rec 'aotDigest 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.aotDigest)) ("aotDigest=" + $meta.aotDigest)
        Add-Check $rec 'artifactSha256 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.artifactSha256)) ("artifactSha256=" + $meta.artifactSha256)
        if (-not [string]::IsNullOrWhiteSpace([string]$meta.artifactSha256)) {
            $actualSha = Get-FileSha256Lower $script:playerExe
            Add-Check $rec '成果 EXE SHA-256 与 mother-meta 一致' ($actualSha -ieq ([string]$meta.artifactSha256).ToLowerInvariant()) ("actual=$actualSha meta=$($meta.artifactSha256)")
        }
    }

    $rawBins = @()
    if (Test-Path -LiteralPath $rawTablesDir -PathType Container) {
        $rawBins = @(Get-ChildItem -LiteralPath $rawTablesDir -File -Filter '*.bin' -ErrorAction SilentlyContinue)
    }
    Add-Check $rec 'StreamingAssets/AIFrameworkDemo 下 0 个裸 .bin 表' ($rawBins.Count -eq 0) ("发现 {0} 个" -f $rawBins.Count)
    Add-Check $rec 'StreamingAssets/HotUpdate/hotupdate-manifest.json 存在' (Test-Path -LiteralPath $hotUpdateManifest -PathType Leaf) $hotUpdateManifest

    if (Test-Path -LiteralPath $hotUpdateManifest -PathType Leaf) {
        try {
            $hm = Get-Content -LiteralPath $hotUpdateManifest -Raw -Encoding UTF8 | ConvertFrom-Json
            Add-Check $rec '母包清单 protocolVersion == 2' ([int]$hm.protocolVersion -eq 2) ("protocolVersion=" + $hm.protocolVersion)
            Add-Check $rec '母包清单 target == Windows64' ([string]$hm.target -ceq 'Windows64') ("target=" + $hm.target)
            if ($null -ne $meta) {
                Add-Check $rec '母包清单 motherId 与 mother-meta 一致' ([string]$hm.motherId -ceq [string]$meta.motherId) ("manifest={0} meta={1}" -f $hm.motherId, $meta.motherId)
                Add-Check $rec '母包清单 aotDigest 与 mother-meta 一致' ([string]$hm.aotDigest -ieq [string]$meta.aotDigest) ("manifest={0} meta={1}" -f $hm.aotDigest, $meta.aotDigest)
            }
            $hotCount = 0
            if ($hm.hotUpdateAssemblies) { $hotCount = @($hm.hotUpdateAssemblies).Count }
            $aotCount = 0
            if ($hm.aotAssemblies) { $aotCount = @($hm.aotAssemblies).Count }
            Add-Check $rec '母包清单 hotUpdateAssemblies.Count == 7' ($hotCount -eq 7) ("Count=" + $hotCount)
            Add-Check $rec '母包清单 aotAssemblies.Count > 0' ($aotCount -gt 0) ("Count=" + $aotCount)
        } catch {
            Add-Check $rec '母包清单 JSON 可解析' $false $_.Exception.Message
        }
    }

    [void](Complete-Scenario $rec)
    return ($rec.Passed -and (Test-Path -LiteralPath $script:playerExe -PathType Leaf) -and ($null -ne $meta))
}

function Prepare-WindowsBuilds {
    $script:workProjectWin = Join-Path $WorkDirWin 'unity'
    Assert-LocalDirectory $WorkDirWin

    $metaPath = Join-Path $script:workProjectWin 'Build/Windows-IL2CPP/mother-meta.json'
    $exePath = Join-Path $script:workProjectWin 'Build/Windows-IL2CPP/AIFramework.exe'

    $needMotherBuild = $true
    if ($SkipMotherBuild) {
        if ((Test-Path -LiteralPath $exePath -PathType Leaf) -and (Test-Path -LiteralPath $metaPath -PathType Leaf)) {
            Write-Step '复用已有 Windows64 母包产物（-SkipMotherBuild）'
            $needMotherBuild = $false
        } else {
            $script:warnings.Add('-SkipMotherBuild 已指定，但缺少 Build/Windows-IL2CPP/AIFramework.exe 或 mother-meta.json，回退重新构建母包。')
        }
    }
    if ($needMotherBuild) {
        Invoke-BuildPlayer -WorkDir $WorkDirWin -Target 'Windows64' -Mode 'Il2Cpp' -PackageVersion $constantVsWin
    }

    $script:patchDir = Join-Path $script:workRoot ("patches-" + $script:runId)
    if ((Test-Path -LiteralPath $script:patchDir) -and (-not $SkipPatchBuild)) {
        Remove-DirectorySafe -Path $script:patchDir
    }
    New-Item -ItemType Directory -Path $script:patchDir -Force | Out-Null

    foreach ($ver in @($patchWin, $patchWin2)) {
        $destination = Join-Path $script:patchDir $ver
        $reuse = $false
        if ($SkipPatchBuild -and (Test-Path -LiteralPath (Join-Path $destination 'DefaultPackage.version') -PathType Leaf)) {
            $reuse = $true
        }
        if (-not $reuse) {
            Invoke-BuildPlayer -WorkDir $WorkDirWin -Target 'Windows64' -Mode 'YooPatch' -PackageVersion $ver
            $sourceYoo = Join-Path $script:workProjectWin ("Bundles/StandaloneWindows64/DefaultPackage/$ver")
            if (-not (Test-Path -LiteralPath $sourceYoo -PathType Container)) {
                throw "YooAsset 补丁输出目录缺失：$sourceYoo"
            }
            if (Test-Path -LiteralPath $destination) { Remove-DirectorySafe -Path $destination }
            New-Item -ItemType Directory -Path $destination -Force | Out-Null
            Copy-Item -Path (Join-Path $sourceYoo '*') -Destination $destination -Recurse -Force
            Write-Step ("已复制补丁 {0} → {1}（{2} 个 .bundle）" -f $ver, $destination, @(Get-ChildItem -LiteralPath $destination -Filter '*.bundle' -File).Count)
        } else {
            Write-Step ("复用已有补丁 {0}（-SkipPatchBuild）" -f $ver)
        }

        $check = Test-PatchOutputDirectory -Directory $destination -Version $ver -Label ("Win 补丁 " + $ver)
        if (-not $check.Ok) {
            throw ("补丁 {0} 校验失败：{1}" -f $ver, $check.Detail)
        }
    }
}

function Invoke-WindowsScenarios {
    $script:server = Start-FaultServer
    $script:flakyMain = Start-FaultServer
    $script:flakyBackup = Start-FaultServer
    Write-Step ("本地回环故障 HTTP 服务器已启动：主站 {0} / 备用站 {1}" -f $script:server.BaseUrl, $script:flakyMain.BaseUrl)

    $healthRoot = Join-Path $script:workRoot ("health-" + $script:runId)
    New-Item -ItemType Directory -Path $healthRoot -Force | Out-Null
    $patchDir = $script:patchDir
    $patch1 = Join-Path $patchDir $patchWin
    $patch2 = Join-Path $patchDir $patchWin2
    $main = $script:server.BaseUrl
    $backup = $script:flakyMain.BaseUrl

    try {
        # ---- 场景 1：离线首次启动 ----
        Write-Section '场景 1：离线首次启动（-aifw-no-hot-update）'
        $health1 = Join-Path $healthRoot 'health-1'
        Remove-DirectorySafe $health1
        # 用同名目录阻止创建锁文件，确认 Player 自行退出，移除故障后再正常冷启。
        $blockedLock = Join-Path $health1 'boot.lock'
        [void][IO.Directory]::CreateDirectory($blockedLock)
        try {
            $blocked = Invoke-PlayerScenario -ScenarioId 's1-lock' -HealthDir $health1 -ExtraArguments @('-aifw-no-hot-update')
        } finally {
            [IO.Directory]::Delete($blockedLock)
        }
        Clear-YooAssetWindowsCache
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch1)
        $probe1 = Invoke-PlayerScenario -ScenarioId 's1' -HealthDir $health1 -ExtraArguments @('-aifw-no-hot-update')
        $rec1 = New-ScenarioRecord -Id '1' -Name '离线首次启动（-aifw-no-hot-update）'
        Add-Check $rec1 '启动锁不可用时 BOOT_ABORT 且自行退出' (
            -not $blocked.TimedOut -and -not $blocked.ReadyDetected -and
            $blocked.ExitCode -eq 1 -and $blocked.LogText -match 'BOOT_ABORT 无法获取启动锁'
        ) ("ExitCode={0} Log={1}" -f $blocked.ExitCode, $blocked.LogPath)
        $rec1.Ledger = Get-LedgerSummary (Get-LedgerInfo (Join-Path $health1 'ledger.json'))
        $rec1.Probe = $probe1.ProbeLine
        $rec1.ExitCode = $probe1.ExitCode
        $rec1.ReadyDetected = $probe1.ReadyDetected
        $rec1.TimedOut = $probe1.TimedOut
        $rec1.LogPath = $probe1.LogPath
        $rec1.PlayerArgs = $probe1.PlayerArgs
        $map1 = Get-KeyValueMap $probe1.ProbeLine
        $req1 = @(Get-ServerRequests $script:server)
        $rec1.RequestsSummary = Format-Requests $req1
        Add-Check $rec1 'PROBE_READY 命中' $probe1.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe1.ReadyDetected, $probe1.TimedOut, $probe1.ExitCode)
        Add-Check $rec1 'mode=Builtin' ((Get-KeyValueValue $map1 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map1 'mode'))
        Add-Check $rec1 'version=0.2.0' ((Get-KeyValueValue $map1 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map1 'version'))
        Add-Check $rec1 'forcedBuiltin=False' ((Get-KeyValueValue $map1 'forcedBuiltin') -ceq 'False') ("forcedBuiltin=" + (Get-KeyValueValue $map1 'forcedBuiltin'))
        Add-Check $rec1 '日志无 ACTIVATION_FAILED' (-not ($probe1.LogText -and $probe1.LogText.Contains('ACTIVATION_FAILED'))) ''
        Add-Check $rec1 '日志无 Missing Script' (-not ($probe1.LogText -and $probe1.LogText.Contains('Missing Script'))) ''
        Add-Check $rec1 '离线模式无任何 HTTP 请求' ($req1.Count -eq 0) ("请求数=" + $req1.Count)
        [void](Complete-Scenario $rec1)

        # ---- 场景 2：正常加载远端补丁 0.2.1 ----
        Write-Section '场景 2：正常加载远端补丁 0.2.1'
        $health2 = Join-Path $healthRoot 'health-2'
        Remove-DirectorySafe $health2
        Clear-YooAssetWindowsCache
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch1)
        $probe2 = Invoke-PlayerScenario -ScenarioId 's2' -HealthDir $health2 -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec2 = New-ScenarioRecord -Id '2' -Name '正常加载远端补丁 0.2.1'
        $ledger2 = Get-LedgerInfo (Join-Path $health2 'ledger.json')
        $rec2.Ledger = Get-LedgerSummary $ledger2
        $rec2.Probe = $probe2.ProbeLine
        $rec2.ExitCode = $probe2.ExitCode
        $rec2.ReadyDetected = $probe2.ReadyDetected
        $rec2.TimedOut = $probe2.TimedOut
        $rec2.LogPath = $probe2.LogPath
        $rec2.PlayerArgs = $probe2.PlayerArgs
        $map2 = Get-KeyValueMap $probe2.ProbeLine
        $req2 = @(Get-ServerRequests $script:server)
        $rec2.RequestsSummary = Format-Requests $req2
        $versionReq2 = @($req2 | Where-Object { $_.Path -eq '/DefaultPackage.version' })
        Add-Check $rec2 'PROBE_READY 命中' $probe2.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe2.ReadyDetected, $probe2.TimedOut, $probe2.ExitCode)
        Add-Check $rec2 'HTTP 命中 DefaultPackage.version' ($versionReq2.Count -ge 1) ("count=" + $versionReq2.Count)
        Add-Check $rec2 'mode=Remote' ((Get-KeyValueValue $map2 'mode') -ceq 'Remote') ("mode=" + (Get-KeyValueValue $map2 'mode'))
        Add-Check $rec2 'version=0.2.1' ((Get-KeyValueValue $map2 'version') -ceq $patchWin) ("version=" + (Get-KeyValueValue $map2 'version'))
        $lkg2Ver = if ($null -ne $ledger2.LastKnownGood) { [string]$ledger2.LastKnownGood.packageVersion } else { '<null>' }
        Add-Check $rec2 'ledger.lastKnownGood.packageVersion == 0.2.1' ($lkg2Ver -ceq $patchWin) ("lastKnownGood=" + $lkg2Ver)
        Add-Check $rec2 'ledger.pending == null' ($null -eq $ledger2.Pending) ("pending=" + $(if ($null -eq $ledger2.Pending) { '<null>' } else { $ledger2.Pending.packageVersion }))
        [void](Complete-Scenario $rec2)
        # 清理：场景 2 成功加载会把 0.2.1 的 hash/manifest 留在缓存中，
        # 否则后续 404 场景会命中缓存而误判。
        Clear-AllDefaultPackageCache

        # ---- 场景 3：主站 503 不可用 → 备用站接管 ----
        Write-Section '场景 3：主站 503 不可用 → 备用站 0.2.1 接管'
        $health3 = Join-Path $healthRoot 'health-3'
        Remove-DirectorySafe $health3
        Clear-YooAssetWindowsCache
        $script:server.ResetRequests()
        $script:server.ReturnStatus(503)
        $script:flakyMain.ResetRequests()
        $script:flakyMain.ServeDirectory($patch1)
        $probe3 = Invoke-PlayerScenario -ScenarioId 's3' -HealthDir $health3 -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main, '-aifw-fallback-url', $backup)
        $rec3 = New-ScenarioRecord -Id '3' -Name '主站 503 → 备用站 0.2.1 接管'
        $ledger3 = Get-LedgerInfo (Join-Path $health3 'ledger.json')
        $rec3.Ledger = Get-LedgerSummary $ledger3
        $rec3.Probe = $probe3.ProbeLine
        $rec3.ExitCode = $probe3.ExitCode
        $rec3.ReadyDetected = $probe3.ReadyDetected
        $rec3.TimedOut = $probe3.TimedOut
        $rec3.LogPath = $probe3.LogPath
        $rec3.PlayerArgs = $probe3.PlayerArgs
        $map3 = Get-KeyValueMap $probe3.ProbeLine
        $req3Main = @(Get-ServerRequests $script:server)
        $req3Backup = @(Get-ServerRequests $script:flakyMain)
        $rec3.RequestsSummary = "主站 " + (Format-Requests $req3Main) + "；备用站 " + (Format-Requests $req3Backup)
        Add-Check $rec3 'PROBE_READY 命中' $probe3.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe3.ReadyDetected, $probe3.TimedOut, $probe3.ExitCode)
        Add-Check $rec3 '主站收到请求（503）' ($req3Main.Count -ge 1) ("主站请求数=" + $req3Main.Count)
        Add-Check $rec3 '备用站收到请求' ($req3Backup.Count -ge 1) ("备用站请求数=" + $req3Backup.Count)
        Add-Check $rec3 '备用站返回 DefaultPackage.version' (@($req3Backup | Where-Object { $_.Path -eq '/DefaultPackage.version' -and $_.Status -eq 200 }).Count -ge 1) ''
        Add-Check $rec3 'mode=Remote' ((Get-KeyValueValue $map3 'mode') -ceq 'Remote') ("mode=" + (Get-KeyValueValue $map3 'mode'))
        Add-Check $rec3 'version=0.2.1' ((Get-KeyValueValue $map3 'version') -ceq $patchWin) ("version=" + (Get-KeyValueValue $map3 'version'))
        [void](Complete-Scenario $rec3)

        # ---- 场景 4：下载中途截断 → 回退内置 ----
        Write-Section '场景 4：下载中途截断（.bundle 只吐 30%）→ 回退内置包'
        $health4 = Join-Path $healthRoot 'health-4'
        Remove-DirectorySafe $health4
        Clear-YooAssetWindowsCache
        $script:server.ResetRequests()
        $script:server.TruncateMatching($patch2, '.bundle', 0.3)
        $probe4 = Invoke-PlayerScenario -ScenarioId 's4' -HealthDir $health4 -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec4 = New-ScenarioRecord -Id '4' -Name '下载中途截断（0.2.2 .bundle 30%）→ 回退内置包'
        $ledger4 = Get-LedgerInfo (Join-Path $health4 'ledger.json')
        $rec4.Ledger = Get-LedgerSummary $ledger4
        $rec4.Probe = $probe4.ProbeLine
        $rec4.ExitCode = $probe4.ExitCode
        $rec4.ReadyDetected = $probe4.ReadyDetected
        $rec4.TimedOut = $probe4.TimedOut
        $rec4.LogPath = $probe4.LogPath
        $rec4.PlayerArgs = $probe4.PlayerArgs
        $map4 = Get-KeyValueMap $probe4.ProbeLine
        $req4 = @(Get-ServerRequests $script:server)
        $rec4.RequestsSummary = Format-Requests $req4
        $truncatedReq4 = @($req4 | Where-Object { $_.Mode -eq 'truncate' })
        Add-Check $rec4 'PROBE_READY 命中' $probe4.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe4.ReadyDetected, $probe4.TimedOut, $probe4.ExitCode)
        Add-Check $rec4 '主站收到 0.2.2 version 请求' (@($req4 | Where-Object { $_.Path -eq '/DefaultPackage.version' }).Count -ge 1) ''
        Add-Check $rec4 '存在被截断的 .bundle 请求' ($truncatedReq4.Count -ge 1) ("截断请求数=" + $truncatedReq4.Count)
        Add-Check $rec4 'mode=Builtin' ((Get-KeyValueValue $map4 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map4 'mode'))
        Add-Check $rec4 'version=0.2.0' ((Get-KeyValueValue $map4 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map4 'version'))
        Add-Check $rec4 'forcedBuiltin=False（非冷启动强制，仅回退）' ((Get-KeyValueValue $map4 'forcedBuiltin') -ceq 'False') ("forcedBuiltin=" + (Get-KeyValueValue $map4 'forcedBuiltin'))
        [void](Complete-Scenario $rec4)

        # ---- 场景 5：清单 404 / 清单篡改 → 回退内置 ----
        Write-Section '场景 5：远端清单 404 / 篡改 → 回退内置包'

        # 5a：清单 404（主站所有请求 404）
        $health5 = Join-Path $healthRoot 'health-5'
        Remove-DirectorySafe $health5
        Clear-YooAssetWindowsCache
        $script:server.ResetRequests()
        $script:server.ReturnStatus(404)
        $probe5 = Invoke-PlayerScenario -ScenarioId 's5' -HealthDir $health5 -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec5 = New-ScenarioRecord -Id '5' -Name '远端清单 404 → 回退内置包'
        $ledger5 = Get-LedgerInfo (Join-Path $health5 'ledger.json')
        $rec5.Ledger = Get-LedgerSummary $ledger5
        $rec5.Probe = $probe5.ProbeLine
        $rec5.ExitCode = $probe5.ExitCode
        $rec5.ReadyDetected = $probe5.ReadyDetected
        $rec5.TimedOut = $probe5.TimedOut
        $rec5.LogPath = $probe5.LogPath
        $rec5.PlayerArgs = $probe5.PlayerArgs
        $map5 = Get-KeyValueMap $probe5.ProbeLine
        $req5 = @(Get-ServerRequests $script:server)
        $rec5.RequestsSummary = Format-Requests $req5
        Add-Check $rec5 'PROBE_READY 命中' $probe5.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe5.ReadyDetected, $probe5.TimedOut, $probe5.ExitCode)
        Add-Check $rec5 '主站收到清单请求（404）' (@($req5 | Where-Object { $_.Path -eq '/DefaultPackage.version' -and $_.Status -eq 404 }).Count -ge 1) ("请求数=" + $req5.Count)
        Add-Check $rec5 'mode=Builtin' ((Get-KeyValueValue $map5 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map5 'mode'))
        Add-Check $rec5 'version=0.2.0' ((Get-KeyValueValue $map5 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map5 'version'))
        [void](Complete-Scenario $rec5)

        # 5b：清单 200 被篡改（.bytes 翻字节）→ 下载校验失败回退内置；无 .bundle 请求
        $health5b = Join-Path $healthRoot 'health-5b'
        Remove-DirectorySafe $health5b
        Clear-AllDefaultPackageCache
        Clear-RemoteCacheForVersions @($patchWin, $patchWin2)
        $script:server.ResetRequests()
        $script:server.CorruptMatching($patch2, 'DefaultPackage_0.2.2.bytes')
        $probe5b = Invoke-PlayerScenario -ScenarioId 's5b' -HealthDir $health5b -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec5b = New-ScenarioRecord -Id '5B' -Name '远端清单被篡改 → 回退内置包'
        $ledger5b = Get-LedgerInfo (Join-Path $health5b 'ledger.json')
        $rec5b.Ledger = Get-LedgerSummary $ledger5b
        $rec5b.Probe = $probe5b.ProbeLine
        $rec5b.ExitCode = $probe5b.ExitCode
        $rec5b.ReadyDetected = $probe5b.ReadyDetected
        $rec5b.TimedOut = $probe5b.TimedOut
        $rec5b.LogPath = $probe5b.LogPath
        $rec5b.PlayerArgs = $probe5b.PlayerArgs
        $map5b = Get-KeyValueMap $probe5b.ProbeLine
        $req5b = @(Get-ServerRequests $script:server)
        $rec5b.RequestsSummary = Format-Requests $req5b
        $corruptManifestReq5b = @($req5b | Where-Object { $_.Path -eq '/DefaultPackage_0.2.2.bytes' -and $_.Mode -eq 'corrupt' })
        Add-Check $rec5b 'PROBE_READY 命中' $probe5b.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe5b.ReadyDetected, $probe5b.TimedOut, $probe5b.ExitCode)
        Add-Check $rec5b '主站下发篡改后的清单 .bytes' ($corruptManifestReq5b.Count -ge 1) ("篡改请求数=" + $corruptManifestReq5b.Count)
        Add-Check $rec5b '无 .bundle 下载请求（清单校验即拒绝）' ((@(Get-BundleRequests $req5b)).Count -eq 0) ("bundle 请求数=" + (@(Get-BundleRequests $req5b)).Count)
        Add-Check $rec5b 'mode=Builtin' ((Get-KeyValueValue $map5b 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map5b 'mode'))
        Add-Check $rec5b 'version=0.2.0' ((Get-KeyValueValue $map5b 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map5b 'version'))
        [void](Complete-Scenario $rec5b)

        # ---- 场景 6A / 6B / 6C（共用同一健康目录 health-recovery）----
        $healthRecovery = Join-Path $healthRoot 'health-recovery'
        Remove-DirectorySafe $healthRecovery
        Clear-YooAssetWindowsCache
        Clear-RemoteCacheForVersions @($patchWin2)

        Write-Section '场景 6A：激活崩溃（-aifw-simulate-activation-crash）'
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch1)
        $probe6a = Invoke-PlayerScenario -ScenarioId 's6a' -HealthDir $healthRecovery -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main, '-aifw-simulate-activation-crash')
        $rec6a = New-ScenarioRecord -Id '6A' -Name '激活崩溃（Pending 落盘后崩溃）'
        $ledger6a = Get-LedgerInfo (Join-Path $healthRecovery 'ledger.json')
        $rec6a.Ledger = Get-LedgerSummary $ledger6a
        $rec6a.Probe = $probe6a.ProbeLine
        $rec6a.ExitCode = $probe6a.ExitCode
        $rec6a.ReadyDetected = $probe6a.ReadyDetected
        $rec6a.TimedOut = $probe6a.TimedOut
        $rec6a.LogPath = $probe6a.LogPath
        $rec6a.PlayerArgs = $probe6a.PlayerArgs
        $req6a = @(Get-ServerRequests $script:server)
        $rec6a.RequestsSummary = Format-Requests $req6a
        $pending6a = if ($null -ne $ledger6a.Pending) { [string]$ledger6a.Pending.packageVersion } else { '<null>' }
        Add-Check $rec6a '日志含 ACTIVATION_PENDING version=0.2.1' (($probe6a.LogText -and $probe6a.LogText.Contains('ACTIVATION_PENDING version=0.2.1'))) ''
        Add-Check $rec6a '日志含 ACTIVATION_FAILED' (($probe6a.LogText -and $probe6a.LogText.Contains('ACTIVATION_FAILED'))) ''
        Add-Check $rec6a '进程非零退出' (($null -ne $probe6a.ExitCode) -and ($probe6a.ExitCode -ne 0)) ("ExitCode=" + $probe6a.ExitCode)
        Add-Check $rec6a 'ledger.pending.packageVersion == 0.2.1（未被清除）' ($pending6a -ceq $patchWin) ("pending=" + $pending6a)
        Add-Check $rec6a '未出现 PROBE_READY' (-not $probe6a.ReadyDetected -and (-not ($probe6a.LogText -and $probe6a.LogText.Contains('PROBE_READY ')))) ''
        [void](Complete-Scenario $rec6a)

        Write-Section '场景 6B：下次冷启动自动隔离并强制内置（0 网络请求）'
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch1)
        $probe6b = Invoke-PlayerScenario -ScenarioId 's6b' -HealthDir $healthRecovery -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec6b = New-ScenarioRecord -Id '6B' -Name '冷启动隔离 0.2.1 并强制内置（0 HTTP 请求）'
        $ledger6b = Get-LedgerInfo (Join-Path $healthRecovery 'ledger.json')
        $rec6b.Ledger = Get-LedgerSummary $ledger6b
        $rec6b.Probe = $probe6b.ProbeLine
        $rec6b.ExitCode = $probe6b.ExitCode
        $rec6b.ReadyDetected = $probe6b.ReadyDetected
        $rec6b.TimedOut = $probe6b.TimedOut
        $rec6b.LogPath = $probe6b.LogPath
        $rec6b.PlayerArgs = $probe6b.PlayerArgs
        $map6b = Get-KeyValueMap $probe6b.ProbeLine
        $req6b = @(Get-ServerRequests $script:server)
        $rec6b.RequestsSummary = Format-Requests $req6b
        $pending6b = if ($null -ne $ledger6b.Pending) { [string]$ledger6b.Pending.packageVersion } else { '<null>' }
        $q6b = @(Get-QuarantinedVersions $ledger6b)
        Add-Check $rec6b 'PROBE_READY 命中' $probe6b.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe6b.ReadyDetected, $probe6b.TimedOut, $probe6b.ExitCode)
        Add-Check $rec6b '日志含冷启动裁决 PreviousActivationFailed' ($probe6b.LogText -and $probe6b.LogText.Contains('reason=PreviousActivationFailed')) ''
        Add-Check $rec6b '日志含 forceBuiltinOnly=True' ($probe6b.LogText -and $probe6b.LogText.Contains('forceBuiltinOnly=True')) ''
        Add-Check $rec6b '主站收到 0 条 HTTP 请求' ($req6b.Count -eq 0) ("请求数=" + $req6b.Count)
        Add-Check $rec6b 'mode=Builtin' ((Get-KeyValueValue $map6b 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map6b 'mode'))
        Add-Check $rec6b 'version=0.2.0' ((Get-KeyValueValue $map6b 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map6b 'version'))
        Add-Check $rec6b 'forcedBuiltin=True' ((Get-KeyValueValue $map6b 'forcedBuiltin') -ceq 'True') ("forcedBuiltin=" + (Get-KeyValueValue $map6b 'forcedBuiltin'))
        Add-Check $rec6b 'quarantined=1' ((Get-KeyValueValue $map6b 'quarantined') -ceq '1') ("quarantined=" + (Get-KeyValueValue $map6b 'quarantined'))
        Add-Check $rec6b 'ledger.pending == null' ($pending6b -ceq '<null>') ("pending=" + $pending6b)
        Add-Check $rec6b 'ledger.quarantined 含 0.2.1' ($q6b -contains $patchWin) ("quarantined=[" + ($q6b -join ',') + "]")
        [void](Complete-Scenario $rec6b)

        Write-Section '场景 6C：再次启动跳过下载（0 条 .bundle 请求）'
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch1)
        $probe6c = Invoke-PlayerScenario -ScenarioId 's6c' -HealthDir $healthRecovery -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec6c = New-ScenarioRecord -Id '6C' -Name '再次启动跳过隔离版本下载'
        $ledger6c = Get-LedgerInfo (Join-Path $healthRecovery 'ledger.json')
        $rec6c.Ledger = Get-LedgerSummary $ledger6c
        $rec6c.Probe = $probe6c.ProbeLine
        $rec6c.ExitCode = $probe6c.ExitCode
        $rec6c.ReadyDetected = $probe6c.ReadyDetected
        $rec6c.TimedOut = $probe6c.TimedOut
        $rec6c.LogPath = $probe6c.LogPath
        $rec6c.PlayerArgs = $probe6c.PlayerArgs
        $map6c = Get-KeyValueMap $probe6c.ProbeLine
        $req6c = @(Get-ServerRequests $script:server)
        $rec6c.RequestsSummary = Format-Requests $req6c
        $bundleReq6c = @(Get-BundleRequests $req6c)
        Add-Check $rec6c 'PROBE_READY 命中' $probe6c.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe6c.ReadyDetected, $probe6c.TimedOut, $probe6c.ExitCode)
        Add-Check $rec6c '日志含冷启动裁决 Normal' ($probe6c.LogText -and $probe6c.LogText.Contains('reason=Normal')) ''
        Add-Check $rec6c '主站仅收到 DefaultPackage.version 请求' (@($req6c | Where-Object { $_.Path -eq '/DefaultPackage.version' }).Count -ge 1 -and $req6c.Count -eq @($req6c | Where-Object { $_.Path -eq '/DefaultPackage.version' }).Count) (Format-Requests $req6c)
        Add-Check $rec6c '主站收到 0 条 .bundle 下载请求' ($bundleReq6c.Count -eq 0) ("bundle 请求数=" + $bundleReq6c.Count)
        Add-Check $rec6c '日志含 QUARANTINED_SKIP version=0.2.1' ($probe6c.LogText -and $probe6c.LogText.Contains('QUARANTINED_SKIP version=0.2.1')) ''
        Add-Check $rec6c 'mode=Builtin' ((Get-KeyValueValue $map6c 'mode') -ceq 'Builtin') ("mode=" + (Get-KeyValueValue $map6c 'mode'))
        Add-Check $rec6c 'version=0.2.0' ((Get-KeyValueValue $map6c 'version') -ceq $constantVsWin) ("version=" + (Get-KeyValueValue $map6c 'version'))
        [void](Complete-Scenario $rec6c)

        # ---- 场景 7：发布新版本 0.2.2 解除停更 ----
        Write-Section '场景 7：发布新版本 0.2.2 → 解除停更恢复远端更新'
        $script:server.ResetRequests()
        $script:server.ServeDirectory($patch2)
        $probe7 = Invoke-PlayerScenario -ScenarioId 's7' -HealthDir $healthRecovery -ExtraArguments @('-aifw-play-mode', 'host', '-aifw-host-url', $main)
        $rec7 = New-ScenarioRecord -Id '7' -Name '发布 0.2.2 解除停更恢复远端更新'
        $ledger7 = Get-LedgerInfo (Join-Path $healthRecovery 'ledger.json')
        $rec7.Ledger = Get-LedgerSummary $ledger7
        $rec7.Probe = $probe7.ProbeLine
        $rec7.ExitCode = $probe7.ExitCode
        $rec7.ReadyDetected = $probe7.ReadyDetected
        $rec7.TimedOut = $probe7.TimedOut
        $rec7.LogPath = $probe7.LogPath
        $rec7.PlayerArgs = $probe7.PlayerArgs
        $map7 = Get-KeyValueMap $probe7.ProbeLine
        $req7 = @(Get-ServerRequests $script:server)
        $rec7.RequestsSummary = Format-Requests $req7
        $lkg7Ver = if ($null -ne $ledger7.LastKnownGood) { [string]$ledger7.LastKnownGood.packageVersion } else { '<null>' }
        $pending7 = if ($null -ne $ledger7.Pending) { [string]$ledger7.Pending.packageVersion } else { '<null>' }
        Add-Check $rec7 'PROBE_READY 命中' $probe7.ReadyDetected ("ReadyDetected={0} TimedOut={1} ExitCode={2}" -f $probe7.ReadyDetected, $probe7.TimedOut, $probe7.ExitCode)
        Add-Check $rec7 'mode=Remote' ((Get-KeyValueValue $map7 'mode') -ceq 'Remote') ("mode=" + (Get-KeyValueValue $map7 'mode'))
        Add-Check $rec7 'version=0.2.2' ((Get-KeyValueValue $map7 'version') -ceq $patchWin2) ("version=" + (Get-KeyValueValue $map7 'version'))
        Add-Check $rec7 'quarantined=1' ((Get-KeyValueValue $map7 'quarantined') -ceq '1') ("quarantined=" + (Get-KeyValueValue $map7 'quarantined'))
        Add-Check $rec7 'ledger.lastKnownGood.packageVersion == 0.2.2' ($lkg7Ver -ceq $patchWin2) ("lastKnownGood=" + $lkg7Ver)
        Add-Check $rec7 'ledger.pending == null' ($pending7 -ceq '<null>') ("pending=" + $pending7)
        Add-Check $rec7 '主站收到 DefaultPackage.version 请求' (@($req7 | Where-Object { $_.Path -eq '/DefaultPackage.version' }).Count -ge 1) ''
        [void](Complete-Scenario $rec7)
    } finally {
        foreach ($srv in @($script:server, $script:flakyMain, $script:flakyBackup)) {
            if ($null -ne $srv) {
                try { $srv.Dispose() } catch { }
            }
        }
        $script:server = $null
        $script:flakyMain = $null
        $script:flakyBackup = $null
    }
}

# ---------------------------------------------------------------------------
# 5. Android 阶段
# ---------------------------------------------------------------------------

function Test-AndroidApkZip {
    param([string]$ApkPath, [string]$MetaPath)

    $list = New-Object System.Collections.Generic.List[object]

    function Add-ApkResult {
        param([string]$Name, [bool]$Ok, [string]$Detail = '')
        $list.Add([PSCustomObject]@{ Name = $Name; Ok = $Ok; Detail = $Detail })
    }

    Add-ApkResult 'APK 存在且非空' ((Test-Path -LiteralPath $ApkPath -PathType Leaf) -and ((Get-Item -LiteralPath $ApkPath).Length -gt 0)) $ApkPath
    $meta = Read-JsonFile $MetaPath
    if ($null -eq $meta) {
        Add-ApkResult 'mother-meta.json 存在且可解析' $false $MetaPath
        return $list
    }

    Add-ApkResult 'mother-meta target == AndroidArm64' ([string]$meta.target -ceq 'AndroidArm64') ("target=" + $meta.target)
    Add-ApkResult 'mother-meta version == 0.2.0' ([string]$meta.version -ceq $constantAndroid) ("version=" + $meta.version)
    Add-ApkResult 'mother-meta motherId 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.motherId)) ("motherId=" + $meta.motherId)
    Add-ApkResult 'mother-meta aotDigest 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.aotDigest)) ("aotDigest=" + $meta.aotDigest)
    Add-ApkResult 'mother-meta artifactSha256 非空' (-not [string]::IsNullOrWhiteSpace([string]$meta.artifactSha256)) ("artifactSha256=" + $meta.artifactSha256)

    if (-not (Test-Path -LiteralPath $ApkPath -PathType Leaf)) {
        return $list
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $zip = [System.IO.Compression.ZipFile]::OpenRead($ApkPath)
    try {
        $entries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        $entryMap = @{}
        foreach ($entriesItem in $entries) { $entryMap[$entriesItem.ToLowerInvariant()] = $entriesItem }

        $has = {
            param([string]$name)
            $entryMap.ContainsKey($name.ToLowerInvariant())
        }

        $addByName = {
            param([string]$name, [string]$expectedEntry)
            $ok = & $has $expectedEntry
            Add-ApkResult ("APK 含 " + $name) $ok $expectedEntry
        }

        & $addByName 'arm64 libil2cpp.so' 'lib/arm64-v8a/libil2cpp.so'
        & $addByName 'arm64 libunity.so' 'lib/arm64-v8a/libunity.so'
        & $addByName 'BuildinCatalog.bytes' 'assets/yoo/DefaultPackage/BuildinCatalog.bytes'

        $manifestEntry = 'assets/HotUpdate/hotupdate-manifest.json'
        $hasManifest = & $has $manifestEntry
        & $addByName '母包清单 hotupdate-manifest.json' $manifestEntry

        if ($hasManifest) {
            $actualName = $entryMap[$manifestEntry.ToLowerInvariant()]
            $entry = $zip.GetEntry($actualName)
            $reader = New-Object System.IO.StreamReader($entry.Open(), [System.Text.Encoding]::UTF8)
            try { $jsonText = $reader.ReadToEnd() } finally { $reader.Close() }
            try { $manifest = $jsonText | ConvertFrom-Json } catch { $manifest = $null }

            if ($null -eq $manifest) {
                Add-ApkResult 'APK 清单 JSON 可解析' $false $jsonText.Substring(0, [Math]::Min(120, $jsonText.Length))
            } else {
                Add-ApkResult 'APK 清单 protocolVersion == 2' ([int]$manifest.protocolVersion -eq 2) ("protocolVersion=" + $manifest.protocolVersion)
                Add-ApkResult 'APK 清单 target == AndroidArm64' ([string]$manifest.target -ceq 'AndroidArm64') ("target=" + $manifest.target)
                Add-ApkResult 'APK 清单 motherId 与 mother-meta 一致' ([string]$manifest.motherId -ceq [string]$meta.motherId) ("manifest={0} meta={1}" -f $manifest.motherId, $meta.motherId)
                Add-ApkResult 'APK 清单 aotDigest 与 mother-meta 一致' ([string]$manifest.aotDigest -ieq [string]$meta.aotDigest) ("manifest={0} meta={1}" -f $manifest.aotDigest, $meta.aotDigest)

                $aotCount = 0
                if ($manifest.aotAssemblies) { $aotCount = @($manifest.aotAssemblies).Count }
                $hotCount = 0
                if ($manifest.hotUpdateAssemblies) { $hotCount = @($manifest.hotUpdateAssemblies).Count }
                Add-ApkResult 'APK 清单 aotAssemblies.Count > 0' ($aotCount -gt 0) ("Count=" + $aotCount)
                Add-ApkResult 'APK 清单 hotUpdateAssemblies.Count == 7' ($hotCount -eq 7) ("Count=" + $hotCount)

                $expectedAssemblies = @(
                    'AIFramework.Contracts',
                    'AIFramework.Core',
                    'AIFramework.Kernel.Turn',
                    'AIFramework.Kernel.Realtime',
                    'AIFramework.Features',
                    'AIFramework.Adapters.Unity.Core',
                    'AIFramework.Adapters.Unity'
                )
                $missingHot = @()
                foreach ($assembly in $expectedAssemblies) {
                    $entryName = "assets/HotUpdate/$assembly.dll.bytes"
                    if (-not (& $has $entryName)) { $missingHot += $entryName }
                }
                Add-ApkResult 'APK 含全部 7 个热更 DLL.bytes' ($missingHot.Count -eq 0 -and $hotCount -eq 7) ("缺失=[{0}] 清单数={1}" -f ($missingHot -join ', '), $hotCount)

                $actualHotEntries = @($entries | Where-Object {
                    $_ -match '^assets/HotUpdate/AIFramework\.[^/]+\.dll\.bytes$' -and $_ -notmatch '^assets/HotUpdate/AOT/'
                })
                Add-ApkResult 'APK 热更 DLL.bytes 数量与清单一致' ($actualHotEntries.Count -eq $hotCount) ("APK 中 {0} 个，清单 {1} 个" -f $actualHotEntries.Count, $hotCount)

                $aotEntries = @($entries | Where-Object { $_ -match '^assets/HotUpdate/AOT/[^/]+\.dll\.bytes$' })
                Add-ApkResult 'APK 含 assets/HotUpdate/AOT/*.dll.bytes' ($aotEntries.Count -gt 0) ("AOT 条目数=" + $aotEntries.Count)
                if ($aotCount -gt 0) {
                    Add-ApkResult 'APK AOT 条目数量与清单一致' ($aotEntries.Count -eq $aotCount) ("APK 中 {0} 个，清单 {1} 个" -f $aotEntries.Count, $aotCount)
                }
            }
        }

        $rawBins = @($entries | Where-Object { $_ -match '^assets/AIFrameworkDemo/.*\.bin$' })
        Add-ApkResult 'APK 中 0 个裸配置表 assets/AIFrameworkDemo/*.bin' ($rawBins.Count -eq 0) ("发现 {0} 个" -f $rawBins.Count)
    } finally {
        $zip.Dispose()
    }

    return $list
}

function Invoke-AndroidChecks {
    $workProjectAndroid = Join-Path $WorkDirAndroid 'unity'
    Assert-LocalDirectory $WorkDirAndroid
    $apkPath = Join-Path $workProjectAndroid 'Build/Android-IL2CPP/AIFramework.apk'
    $metaPath = Join-Path $workProjectAndroid 'Build/Android-IL2CPP/mother-meta.json'

    $needMotherBuild = $true
    if ($SkipMotherBuild -and (Test-Path -LiteralPath $apkPath -PathType Leaf) -and (Test-Path -LiteralPath $metaPath -PathType Leaf)) {
        Write-Step '复用已有 Android APK 产物（-SkipMotherBuild）'
        $needMotherBuild = $false
    }
    if ($needMotherBuild) {
        Invoke-BuildPlayer -WorkDir $WorkDirAndroid -Target 'Android' -Mode 'Il2Cpp' -PackageVersion $constantAndroid
    }

    $script:metaAndroid = Read-JsonFile $metaPath
    $apkChecks = Test-AndroidApkZip -ApkPath $apkPath -MetaPath $metaPath
    foreach ($check in $apkChecks) { $script:androidResults.Add($check) }

    $needPatchBuild = $true
    $androidPatchDir = Join-Path $workProjectAndroid ("Bundles/Android/DefaultPackage/$patchAndroid")
    if ($SkipPatchBuild -and (Test-Path -LiteralPath (Join-Path $androidPatchDir 'DefaultPackage.version') -PathType Leaf)) {
        Write-Step '复用已有 Android 补丁产物（-SkipPatchBuild）'
        $needPatchBuild = $false
    }
    if ($needPatchBuild) {
        Invoke-BuildPlayer -WorkDir $WorkDirAndroid -Target 'Android' -Mode 'YooPatch' -PackageVersion $patchAndroid
    }

    $patchCheck = Test-PatchOutputDirectory -Directory $androidPatchDir -Version $patchAndroid -Label ("Android 补丁 " + $patchAndroid)
    $script:androidResults.Add([PSCustomObject]@{ Name = ("Android 补丁产物（{0}）" -f $patchAndroid); Ok = $patchCheck.Ok; Detail = ($patchCheck.Detail + "；" + $androidPatchDir) })
}

# ---------------------------------------------------------------------------
# 6. Markdown 报告
# ---------------------------------------------------------------------------

function Write-MatrixReport {
    $branch = ''
    $commit = ''
    $global:LASTEXITCODE = 0
    try {
        $branch = ((& git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null) | Out-String).Trim()
        $commit = ((& git -C $repoRoot rev-parse --short HEAD 2>$null) | Out-String).Trim()
        if ([string]::IsNullOrWhiteSpace($branch)) { $branch = '<unknown>' }
        if ([string]::IsNullOrWhiteSpace($commit)) { $commit = '<unknown>' }
    } catch {
        $branch = '<unknown>'
        $commit = '<unknown>'
    }

    $allPassed = $true
    foreach ($r in $script:results) { if (-not $r.Passed) { $allPassed = $false } }
    foreach ($r in $script:androidResults) { if (-not $r.Ok) { $allPassed = $false } }

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('# 06B-2 补丁故障矩阵与 Android APK 产物验收报告')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine("- 生成时间：$($script:startedAt.ToString('yyyy-MM-dd HH:mm:ss')) ~ $((Get-Date).ToString('HH:mm:ss'))")
    [void]$sb.AppendLine("- 分支：``$branch`` / commit：``$commit``")
    [void]$sb.AppendLine("- 总体结果：$(if ($allPassed) { 'PASS' } else { 'FAIL' })")
    [void]$sb.AppendLine("- 运行模式：AndroidOnly=$($AndroidOnly.IsPresent)，SkipMotherBuild=$($SkipMotherBuild.IsPresent)，SkipPatchBuild=$($SkipPatchBuild.IsPresent)，SkipAndroidBuild=$($SkipAndroidBuild.IsPresent)，PlayerTimeoutSeconds=$PlayerTimeoutSeconds")
    [void]$sb.AppendLine('')

    [void]$sb.AppendLine('## 母包元数据')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 平台 | version | motherId | aotDigest | artifactSha256 |')
    [void]$sb.AppendLine('| --- | --- | --- | --- | --- |')
    if ($null -ne $script:metaWin) {
        [void]$sb.AppendLine(("| Windows64 | {0} | {1} | {2} | {3} |" -f $script:metaWin.version, $script:metaWin.motherId, $script:metaWin.aotDigest, $script:metaWin.artifactSha256))
    } else {
        [void]$sb.AppendLine('| Windows64 | <未构建/跳过> | - | - | - |')
    }
    if ($null -ne $script:metaAndroid) {
        [void]$sb.AppendLine(("| AndroidArm64 | {0} | {1} | {2} | {3} |" -f $script:metaAndroid.version, $script:metaAndroid.motherId, $script:metaAndroid.aotDigest, $script:metaAndroid.artifactSha256))
    } else {
        [void]$sb.AppendLine('| AndroidArm64 | <未构建/跳过> | - | - | - |')
    }
    [void]$sb.AppendLine('')

    [void]$sb.AppendLine('## Windows64 补丁故障矩阵')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 场景 | 名称 | 结果 | 请求统计 | 探针输出 | ledger.json |')
    [void]$sb.AppendLine('| --- | --- | --- | --- | --- | --- |')
    foreach ($r in $script:results) {
        $probeText = if ($r.Probe) { $r.Probe } else { '（无 PROBE_READY）' }
        $probeText = $probeText.Replace('|', '\|')
        $reqText = if ($r.RequestsSummary) { $r.RequestsSummary } else { '-' }
        $reqText = $reqText.Replace('|', '\|')
        $ledgerText = if ($r.Ledger) { $r.Ledger } else { '-' }
        $ledgerText = $ledgerText.Replace('|', '\|')
        [void]$sb.AppendLine(("| {0} | {1} | {2} | {3} | {4} | {5} |" -f $r.Id, $r.Name, $(if ($r.Passed) { 'PASS' } else { 'FAIL' }), $reqText, $probeText, $ledgerText))
    }
    [void]$sb.AppendLine('')

    foreach ($r in $script:results) {
        [void]$sb.AppendLine(("### 场景 {0}：{1}" -f $r.Id, $r.Name))
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine("- 玩家参数：``$($r.PlayerArgs)``")
        [void]$sb.AppendLine("- 退出码：``$($r.ExitCode)``；ReadyDetected=``$($r.ReadyDetected)``；TimedOut=``$($r.TimedOut)``")
        [void]$sb.AppendLine("- 日志：``$($r.LogPath)``")
        foreach ($check in $r.Checks) {
            [void]$sb.AppendLine(("- {0} {1}{2}" -f $(if ($check.Ok) { 'OK' } else { 'FAIL' }), $check.Name, $(if ($check.Detail) { '（' + $check.Detail + '）' } else { '' })))
        }
        [void]$sb.AppendLine('')
    }

    if ($script:androidResults.Count -gt 0) {
        [void]$sb.AppendLine('## Android APK 与补丁产物验收')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| 检查项 | 结果 | 详情 |')
        [void]$sb.AppendLine('| --- | --- | --- |')
        foreach ($item in $script:androidResults) {
            $detail = ([string]$item.Detail).Replace('|', '\|')
            [void]$sb.AppendLine(("| {0} | {1} | {2} |" -f $item.Name, $(if ($item.Ok) { 'PASS' } else { 'FAIL' }), $detail))
        }
        [void]$sb.AppendLine('')
    } elseif ($SkipAndroidBuild) {
        [void]$sb.AppendLine('## Android APK 与补丁产物验收')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('已按 -SkipAndroidBuild 跳过。')
        [void]$sb.AppendLine('')
    }

    if ($script:warnings.Count -gt 0) {
        [void]$sb.AppendLine('## 告警')
        [void]$sb.AppendLine('')
        foreach ($warning in $script:warnings) {
            [void]$sb.AppendLine("- $warning")
        }
        [void]$sb.AppendLine('')
    }

    $directory = Split-Path -Parent $reportFull
    if ($directory -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($reportFull, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))

    $failed = $false
    foreach ($r in $script:results) { if (-not $r.Passed) { $failed = $true } }
    foreach ($item in $script:androidResults) { if (-not $item.Ok) { $failed = $true } }
    return (-not $failed)
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------

$script:runId = [guid]::NewGuid().ToString('N').Substring(0, 8)
$script:workRoot = Join-Path ([IO.Path]::GetTempPath()) ("aifw-06b2-runs-" + $script:runId)
New-Item -ItemType Directory -Path $script:workRoot -Force | Out-Null

$script:playerDir = ''
$script:playerExe = ''

$exitCode = 0
try {
    if (-not $AndroidOnly) {
        Write-Section '准备：Windows64 IL2CPP 母包与两版补丁'
        try {
            Prepare-WindowsBuilds
            $prepOk = Test-WindowsMotherArtifacts
            if (-not $prepOk) { $script:playerProceeded = $false }
        } catch {
            $script:playerProceeded = $false
            $err = New-ScenarioRecord -Id 'PREP' -Name 'Windows64 母包准备'
            Add-Check $err '构建或校验完成' $false $_.Exception.Message
            [void](Complete-Scenario $err)
        }

        if ($script:playerProceeded) {
            Invoke-WindowsScenarios
        }
    }

    if (-not $SkipAndroidBuild) {
        Write-Section '准备：Android ARM64 IL2CPP 母包 APK 与 Android 补丁'
        try {
            Invoke-AndroidChecks
        } catch {
            $script:androidResults.Add([PSCustomObject]@{ Name = 'Android 构建与验收'; Ok = $false; Detail = $_.Exception.Message })
        }
    } elseif ($SkipAndroidBuild) {
        $script:warnings.Add('已按 -SkipAndroidBuild 跳过 Android APK 与补丁构建验收。')
    }

    $passed = Write-MatrixReport
    if (-not $passed) { $exitCode = 1 }
    Write-Host ''
    Write-Host ("报告已写入：{0}" -f $reportFull)
    if ($exitCode -eq 0) { Write-Host '06B-2 补丁故障矩阵与 Android 产物验收通过。' -ForegroundColor Green }
    else { Write-Host '06B-2 存在失败项，详见报告。' -ForegroundColor Red }
} catch {
    $script:warnings.Add('主流程异常：' + $_.Exception.Message)
    try { [void](Write-MatrixReport) } catch { }
    Write-Host ("脚本异常：{0}" -f $_.Exception.Message) -ForegroundColor Red
    $exitCode = 2
}

exit $exitCode
