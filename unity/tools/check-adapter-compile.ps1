<#
.SYNOPSIS
    在没有 Unity 的机器上，按真实程序集拓扑对 AOT / 热更 / 编辑器三层做"形状级"编译校验。

.DESCRIPTION
    按四工程隔离 DAG 编译，验证 AOT 与热更边界零反向引用：
      1. UnityShims                  （unity/tools/shims/*.cs）
      2. AIFramework.Boot.AOT        （零引用任何 AIFramework.* 核心或热更程序集）
      3. AIFramework.Adapters.Unity  （热更表现层，零引用 Boot.AOT）
      4. AIFramework.Demo.Editor     （编辑器构建与场景脚本）

.EXAMPLE
    pwsh unity/tools/check-adapter-compile.ps1
#>
[CmdletBinding()]
param(
    [switch]$KeepTemp
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$bootAotRuntime = Join-Path $repoRoot 'src/Adapters/AIFramework.Boot.AOT/Runtime'
$adapterRuntime = Join-Path $repoRoot 'src/Adapters/AIFramework.Adapters.Unity/Runtime'
$shimDir = Join-Path $PSScriptRoot 'shims'

if (-not (Test-Path $bootAotRuntime)) {
    throw "找不到 Boot.AOT 源码目录：$bootAotRuntime"
}

if (-not (Test-Path $adapterRuntime)) {
    throw "找不到适配层源码目录：$adapterRuntime"
}

if (-not (Test-Path $shimDir)) {
    throw "找不到形状桩目录：$shimDir"
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('aifw-unity-check-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $srcRoot = (Join-Path $repoRoot 'src') -replace '\\', '/'
    $shimGlob = ($shimDir -replace '\\', '/') + '/*.cs'
    $bootGlob = ($bootAotRuntime -replace '\\', '/') + '/**/*.cs'
    $runtimeGlob = ($adapterRuntime -replace '\\', '/') + '/**/*.cs'
    $editorRootGlob = ((Join-Path $repoRoot 'unity/Assets') -replace '\\', '/') + '/**/Editor/**/*.cs'
    $installerPath = ((Join-Path $repoRoot 'unity/Assets/Editor/AnalyzerLabelInstaller.cs') -replace '\\', '/')

    $shimsProj = Join-Path $tempRoot 'UnityShims.csproj'
    $bootProj = Join-Path $tempRoot 'AIFramework.Boot.AOT.csproj'
    $adapterProj = Join-Path $tempRoot 'AIFramework.Adapters.Unity.csproj'
    $editorProj = Join-Path $tempRoot 'AIFramework.Demo.Editor.csproj'

    $commonProps = @'
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <ImplicitUsings>disable</ImplicitUsings>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
'@

    Set-Content -LiteralPath $shimsProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$shimGlob" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $bootProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$bootGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $adapterProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$runtimeGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$srcRoot/AIFramework.Contracts/AIFramework.Contracts.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Core/AIFramework.Core.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Kernel.Turn/AIFramework.Kernel.Turn.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Kernel.Realtime/AIFramework.Kernel.Realtime.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Features/AIFramework.Features.csproj" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $editorProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$editorRootGlob" Exclude="$installerPath" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$bootProj" />
    <ProjectReference Include="$adapterProj" />
    <ProjectReference Include="$srcRoot/AIFramework.Contracts/AIFramework.Contracts.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Core/AIFramework.Core.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Kernel.Turn/AIFramework.Kernel.Turn.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Kernel.Realtime/AIFramework.Kernel.Realtime.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Features/AIFramework.Features.csproj" />
  </ItemGroup>
</Project>
"@

    Write-Host '校验 Unity AOT / 热更 / 编辑器分层编译（形状级）…'
    dotnet build $editorProj -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "适配层形状级编译失败，退出码 $LASTEXITCODE"
    }

    Write-Host '通过：Boot.AOT 零引用业务、Adapters.Unity 与 Editor 脚本均与 Unity/YooAsset/HybridCLR API 形状一致。'
}
finally {
    if ($KeepTemp) {
        Write-Host "临时工程保留在：$tempRoot"
    }
    else {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
