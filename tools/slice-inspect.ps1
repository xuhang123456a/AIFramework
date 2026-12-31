<#
.SYNOPSIS
    输入切片名、类型名或仓库内文件路径，输出 JSON。-Expand 追加共享契约及消息关系。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][Alias('Path','Symbol')][string]$Id,
    [switch]$Expand
)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $csproj = 'tools/slicetool/SliceTool.csproj'
    $tfmMatch = [regex]::Match((Get-Content -LiteralPath $csproj -Raw), '<TargetFramework>([^<]+)</TargetFramework>')
    $tfm = if ($tfmMatch.Success) { $tfmMatch.Groups[1].Value.Trim() } else { 'net10.0' }
    $dll = "artifacts/bin/SliceTool/Debug/$tfm/SliceTool.dll"
    $stampPath = "artifacts/obj/SliceTool/.inspect-fingerprint.$tfm"

    $inputLines = New-Object System.Collections.Generic.List[string]
    foreach ($rootFile in @('Directory.Build.props', 'Directory.Build.targets', 'global.json')) {
        if (Test-Path -LiteralPath $rootFile -PathType Leaf) {
            $fi = Get-Item -LiteralPath $rootFile
            $inputLines.Add("$rootFile|$($fi.Length)|$($fi.LastWriteTimeUtc.Ticks)")
        }
    }
    $toolFiles = Get-ChildItem -Path 'tools/slicetool' -Recurse -File |
        Where-Object { $_.FullName -notmatch '[/\\](bin|obj)[/\\]' -and ($_.Extension -in '.cs', '.csproj', '.props', '.targets') } |
        Sort-Object FullName
    foreach ($fi in $toolFiles) {
        $rel = [System.IO.Path]::GetRelativePath((Get-Location).Path, $fi.FullName).Replace('\', '/')
        $inputLines.Add("$rel|$($fi.Length)|$($fi.LastWriteTimeUtc.Ticks)")
    }
    $fingerprint = ($inputLines -join "`n")
    $needsBuild = !(Test-Path -LiteralPath $dll -PathType Leaf) -or
        !(Test-Path -LiteralPath $stampPath -PathType Leaf) -or
        ((Get-Content -LiteralPath $stampPath -Raw) -cne $fingerprint)
    if ($needsBuild) {
        $build = dotnet build $csproj -v q --nologo
        if ($LASTEXITCODE) { throw ($build -join [Environment]::NewLine) }
        $stampDir = Split-Path -Parent $stampPath
        if (!(Test-Path -LiteralPath $stampDir)) { New-Item -ItemType Directory -Path $stampDir -Force | Out-Null }
        [System.IO.File]::WriteAllText((Join-Path (Get-Location).Path $stampPath), $fingerprint, [System.Text.UTF8Encoding]::new($false))
    }
    $mode = if ($Expand) { 'expand' } else { 'inspect' }
    dotnet $dll $mode $Id
    if ($LASTEXITCODE) { throw "无法生成切片索引 $Id" }
} finally { Pop-Location }
