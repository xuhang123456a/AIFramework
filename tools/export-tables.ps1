[CmdletBinding()]
param(
    [switch]$Check,
    [string]$LubanDll
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repo 'artifacts'
$toolDirectory = Join-Path $artifacts 'luban-tool-v4.12.0'

if (-not $LubanDll) {
    $LubanDll = Join-Path $toolDirectory 'Luban/Luban.dll'
    if (-not (Test-Path -LiteralPath $LubanDll -PathType Leaf)) {
        $staging = Join-Path $artifacts ('luban-install-' + [Guid]::NewGuid().ToString('N'))
        $archive = Join-Path $staging 'Luban.7z'
        $extracted = Join-Path $staging 'unpacked'
        New-Item -ItemType Directory -Path $extracted -Force | Out-Null
        try {
            $url = 'https://github.com/focus-creative-games/luban/releases/download/v4.12.0/Luban.7z'
            $expected = '2450048E8943099B6FC65EC989D0287FE1821413E330CCCB8D686F16D21F1F45'
            Invoke-WebRequest -Uri $url -OutFile $archive
            if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expected) {
                throw 'Luban 发行包的 SHA-256 与固定版本不符。'
            }

            $sevenZipCmd = Get-Command 7z -ErrorAction SilentlyContinue
            $sevenZipPath = if ($sevenZipCmd) {
                $sevenZipCmd.Source
            } elseif (Test-Path 'C:\Program Files\7-Zip\7z.exe') {
                'C:\Program Files\7-Zip\7z.exe'
            } elseif (Test-Path 'C:\Program Files (x86)\7-Zip\7z.exe') {
                'C:\Program Files (x86)\7-Zip\7z.exe'
            } else {
                $null
            }

            if ($sevenZipPath) {
                & $sevenZipPath x $archive "-o$extracted" -y | Out-Null
            } elseif ($IsWindows) {
                & tar.exe -xf $archive -C $extracted
            } else {
                throw '未找到 7z 解压工具，请安装 7-Zip 或通过 -LubanDll 指定本地 Luban。'
            }
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $extracted 'Luban/Luban.dll') -PathType Leaf)) {
                throw 'Luban 发行包解压失败。'
            }

            try {
                [IO.Directory]::Move($extracted, $toolDirectory)
            } catch [IO.IOException] {
                if (-not (Test-Path -LiteralPath $LubanDll -PathType Leaf)) { throw }
            }
        } finally {
            [IO.Directory]::Delete($staging, $true)
        }
    }
}

$LubanDll = (Resolve-Path -LiteralPath $LubanDll).Path
$vendor = Split-Path -Parent $LubanDll
$runner = Join-Path $artifacts 'bin/LubanRunner/Debug/net10.0/LubanRunner.dll'
$commandArgs = @('--luban', $runner)
if ($Check) {
    $commandArgs += '--check'
    $commandArgs += '--check-code'
} else {
    $commandArgs += '--gen-code'
}

Push-Location -LiteralPath $repo
try {
    & dotnet build tools/luban/LubanRunner.csproj "-p:LubanDirectory=$vendor" --nologo -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & dotnet run --project tools/tablegen/TableGen.csproj -- @commandArgs
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
