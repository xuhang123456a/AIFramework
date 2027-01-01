<#
.SYNOPSIS
    在没有 Unity 的机器上，按真实程序集拓扑对 AOT / 底座热更 / 编辑器三层做"形状级"编译校验。

.DESCRIPTION
    按隔离 DAG 编译，验证 AOT 与热更边界零反向引用：
      1. UnityShims                  （unity/tools/shims/*.cs）
      2. AIFramework.Boot.AOT        （零引用任何 AIFramework.* 核心或热更程序集，含 ENABLE_IL2CPP 分支）
      3. AIFramework.Boot.Editor     （仅引用 Boot.AOT + YooAsset）
      4. AIFramework.Adapters.Unity.Core（仅引用 Contracts + Core + YooAsset）
      5. AIFramework.Probe           （极简热更探针，零引用 Boot.AOT）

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
$bootEditorRoot = Join-Path $repoRoot 'src/Adapters/AIFramework.Boot.Editor/Editor'
$adapterCoreRuntime = Join-Path $repoRoot 'src/Adapters/AIFramework.Adapters.Unity.Core/Runtime'
$probeRoot = Join-Path $repoRoot 'unity/Assets/Probe'
$shimDir = Join-Path $PSScriptRoot 'shims'

foreach ($dir in @($bootAotRuntime, $bootEditorRoot, $adapterCoreRuntime, $probeRoot, $shimDir)) {
    if (-not (Test-Path $dir)) {
        throw "找不到必要源码目录：$dir"
    }
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('aifw-unity-check-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $srcRoot = (Join-Path $repoRoot 'src') -replace '\\', '/'
    $shimGlob = ($shimDir -replace '\\', '/') + '/*.cs'
    $bootGlob = ($bootAotRuntime -replace '\\', '/') + '/**/*.cs'
    $bootEditorGlob = ($bootEditorRoot -replace '\\', '/') + '/**/*.cs'
    $coreRuntimeGlob = ($adapterCoreRuntime -replace '\\', '/') + '/**/*.cs'
    $probeGlob = ($probeRoot -replace '\\', '/') + '/*.cs'

    $shimsProj = Join-Path $tempRoot 'UnityShims.csproj'
    $bootProj = Join-Path $tempRoot 'AIFramework.Boot.AOT.csproj'
    $bootIl2CppProj = Join-Path $tempRoot 'AIFramework.Boot.AOT.Il2Cpp.csproj'
    $bootEditorProj = Join-Path $tempRoot 'AIFramework.Boot.Editor.csproj'
    $adapterCoreProj = Join-Path $tempRoot 'AIFramework.Adapters.Unity.Core.csproj'
    $probeProj = Join-Path $tempRoot 'AIFramework.Probe.csproj'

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

    Set-Content -LiteralPath $bootIl2CppProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <PropertyGroup>
    <DefineConstants>ENABLE_IL2CPP</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$bootGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $bootEditorProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$bootEditorGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$bootProj" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $adapterCoreProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$coreRuntimeGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$srcRoot/AIFramework.Contracts/AIFramework.Contracts.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Core/AIFramework.Core.csproj" />
  </ItemGroup>
</Project>
"@

    Set-Content -LiteralPath $probeProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$probeGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$adapterCoreProj" />
    <ProjectReference Include="$srcRoot/AIFramework.Contracts/AIFramework.Contracts.csproj" />
    <ProjectReference Include="$srcRoot/AIFramework.Core/AIFramework.Core.csproj" />
  </ItemGroup>
</Project>
"@

    Write-Host '校验 AIFramework.Adapters.Unity.Core + Probe 形状编译…'
    dotnet build $probeProj -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "适配层形状级编译失败，退出码 $LASTEXITCODE"
    }

    Write-Host '校验 AIFramework.Boot.Editor 形状编译…'
    dotnet build $bootEditorProj -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Boot.Editor 形状级编译失败，退出码 $LASTEXITCODE"
    }

    Write-Host '校验 AIFramework.Boot.AOT (ENABLE_IL2CPP 分支) 形状编译…'
    dotnet build $bootIl2CppProj -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Boot.AOT IL2CPP 分支形状级编译失败，退出码 $LASTEXITCODE"
    }

    Write-Host '通过：Boot.AOT 零引用业务、Boot.Editor、Adapters.Unity.Core 与 Probe 均与 Unity/YooAsset/HybridCLR API 形状一致。'
}
finally {
    if ($KeepTemp) {
        Write-Host "临时工程保留在：$tempRoot"
    }
    else {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
