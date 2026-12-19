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
    $build = dotnet build tools/slicetool -v q --nologo
    if ($LASTEXITCODE) { throw ($build -join [Environment]::NewLine) }
    $mode = if ($Expand) { 'expand' } else { 'inspect' }
    dotnet artifacts/bin/SliceTool/Debug/net10.0/SliceTool.dll $mode $Id
    if ($LASTEXITCODE) { throw "无法生成切片索引 $Id" }
} finally { Pop-Location }
