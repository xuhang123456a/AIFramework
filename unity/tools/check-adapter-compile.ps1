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
$bootEditorRoot = Join-Path $repoRoot 'src/Adapters/AIFramework.Boot.Editor/Editor'
$adapterCoreRuntime = Join-Path $repoRoot 'src/Adapters/AIFramework.Adapters.Unity.Core/Runtime'
$adapterRuntime = Join-Path $repoRoot 'src/Adapters/AIFramework.Adapters.Unity/Runtime'
$shimDir = Join-Path $PSScriptRoot 'shims'

if (-not (Test-Path $bootAotRuntime)) {
    throw "找不到 Boot.AOT 源码目录：$bootAotRuntime"
}

if (-not (Test-Path $bootEditorRoot)) {
    throw "找不到 Boot.Editor 源码目录：$bootEditorRoot"
}

if (-not (Test-Path $adapterCoreRuntime)) {
    throw "找不到通用适配层源码目录：$adapterCoreRuntime"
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
    $bootEditorGlob = ($bootEditorRoot -replace '\\', '/') + '/**/*.cs'
    $coreRuntimeGlob = ($adapterCoreRuntime -replace '\\', '/') + '/**/*.cs'
    $runtimeGlob = ($adapterRuntime -replace '\\', '/') + '/**/*.cs'
    $editorRootGlob = ((Join-Path $repoRoot 'unity/Assets') -replace '\\', '/') + '/**/Editor/**/*.cs'
    $installerPath = ((Join-Path $repoRoot 'unity/Assets/Editor/AnalyzerLabelInstaller.cs') -replace '\\', '/')

    $shimsProj = Join-Path $tempRoot 'UnityShims.csproj'
    $bootProj = Join-Path $tempRoot 'AIFramework.Boot.AOT.csproj'
    $bootIl2CppProj = Join-Path $tempRoot 'AIFramework.Boot.AOT.Il2Cpp.csproj'
    $bootEditorProj = Join-Path $tempRoot 'AIFramework.Boot.Editor.csproj'
    $adapterCoreProj = Join-Path $tempRoot 'AIFramework.Adapters.Unity.Core.csproj'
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

    Set-Content -LiteralPath $adapterProj -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
$commonProps
  <ItemGroup>
    <Compile Include="$runtimeGlob" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="$shimsProj" />
    <ProjectReference Include="$adapterCoreProj" />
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
    <ProjectReference Include="$bootEditorProj" />
    <ProjectReference Include="$adapterCoreProj" />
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

    # 形状桩把 UnityEngine / TMPro 都当成本地符号，因此"形状编译通过"并不能证明
    # Unity 里真的能编过——程序集引用是由 .asmdef 决定的，漏一个引用就是真机红一片。
    # 这一段按"源码里用到的 Unity 包命名空间 → 对应 asmdef 是否已引用"做核对。
    $asmdefRules = @(
        @{
            Asmdef = Join-Path $repoRoot 'src\Adapters\AIFramework.Adapters.Unity\AIFramework.Adapters.Unity.asmdef'
            Source = Join-Path $repoRoot 'src\Adapters\AIFramework.Adapters.Unity'
            Rules = @(
                @{ Pattern = '\bTMPro\b|TextMeshProUGUI|TMP_Text'; Need = 'Unity.TextMeshPro'; Why = 'TextMeshPro 文本' }
            )
        },
        @{
            Asmdef = Join-Path $repoRoot 'unity\Assets\AIFrameworkDemo\Editor\AIFramework.Demo.Editor.asmdef'
            Source = Join-Path $repoRoot 'unity\Assets\AIFrameworkDemo\Editor'
            Rules = @(
                @{ Pattern = '\bTMPro\b|TextMeshProUGUI|TMP_Text'; Need = 'Unity.TextMeshPro'; Why = 'TextMeshPro 文本' }
            )
        }
    )

    foreach ($entry in $asmdefRules) {
        if (-not (Test-Path $entry.Asmdef)) { continue }
        $asmdefJson = Get-Content $entry.Asmdef -Raw | ConvertFrom-Json
        $declared = @($asmdefJson.references)

        $hits = Get-ChildItem $entry.Source -Recurse -File -Filter *.cs -ErrorAction SilentlyContinue |
            Select-String -Pattern ($entry.Rules | ForEach-Object { $_.Pattern })

        foreach ($rule in $entry.Rules) {
            $used = $hits | Where-Object { $_.Line -match $rule.Pattern } | Select-Object -First 1
            if ($null -eq $used) { continue }
            if ($declared -contains $rule.Need) { continue }

            throw ("asmdef 缺少程序集引用：{0} 用到了 {1}，但 {2} 的 references 里没有 '{3}'（真机/编辑器编译会把 {1} 判为未找到类型）" -f `
                    $used.Filename, $rule.Why, (Split-Path $entry.Asmdef -Leaf), $rule.Need)
        }
    }

    Write-Host '通过：Boot.AOT 零引用业务、Adapters.Unity 与 Editor 脚本均与 Unity/YooAsset/HybridCLR API 形状一致。'
    Write-Host '通过：asmdef 程序集引用与源码实际使用一致（TMP 等 Unity 包）。'
}
finally {
    if ($KeepTemp) {
        Write-Host "临时工程保留在：$tempRoot"
    }
    else {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
