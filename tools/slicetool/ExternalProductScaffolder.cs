using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIFramework.SliceTool;

public enum DoctorSeverity
{
    Pass = 0,
    Warn = 1,
    Fail = 2
}

public sealed record DoctorCheckItem(string Name, DoctorSeverity Severity, string Detail);

public sealed record ProductDoctorReport(string ProductName, DoctorCheckItem[] Items)
{
    public bool Passed => Items.All(i => i.Severity != DoctorSeverity.Fail);
    public int PassCount => Items.Count(i => i.Severity == DoctorSeverity.Pass);
    public int WarnCount => Items.Count(i => i.Severity == DoctorSeverity.Warn);
    public int FailCount => Items.Count(i => i.Severity == DoctorSeverity.Fail);
}

public sealed record ProductInitResult(string TargetDirectory, string ProductName, string[] CreatedFiles);

public sealed record SyncAnalyzerResult(string SourceDll, string DestinationDll, long SizeBytes);

/// <summary>
/// 外部产品一键脚手架与接入体检（<c>product-init</c> / <c>product-doctor</c>）：
/// 把新商业项目接入 AIFramework 所需的底座包清单、Roslyn 编译守卫（MSBuild + Unity .editorconfig）、
/// 纯逻辑/表现/外壳隔离骨架与零冲突组合根压缩为单条命令与确定性体检。
/// </summary>
public static class ExternalProductScaffolder
{
    private static readonly string[] RequiredFrameworkPackages =
    {
        "com.aiframework.contracts",
        "com.aiframework.core",
        "com.aiframework.adapters.unity.core",
        "com.aiframework.boot.aot",
        "com.aiframework.boot.editor"
    };

    private static readonly string[] DefaultForbiddenPackages =
    {
        "com.aiframework.features",
        "com.aiframework.kernel.turn",
        "com.aiframework.kernel.realtime",
        "com.aiframework.adapters.unity"
    };

    public static ProductInitResult Init(
        string targetDir,
        string productName,
        string frameworkDir,
        JsonSerializerOptions jsonOptions,
        bool force = false)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            throw new ArgumentException("目标目录不能为空。", nameof(targetDir));
        }

        if (string.IsNullOrWhiteSpace(productName) || !Regex.IsMatch(productName, @"\A[A-Za-z][A-Za-z0-9_]*\z"))
        {
            throw new ArgumentException("产品名必须是合法 C# 标识符：" + productName, nameof(productName));
        }

        string fullTarget = Path.GetFullPath(targetDir);
        string fullFramework = Path.GetFullPath(frameworkDir);
        if (!File.Exists(Path.Combine(fullFramework, "AIFramework.Pure.sln")))
        {
            throw new DirectoryNotFoundException("framework 目录不是有效的 AIFramework 仓库根：" + fullFramework);
        }

        Directory.CreateDirectory(fullTarget);
        var created = new List<string>();
        var utf8NoBom = new UTF8Encoding(false);

        void WriteFile(string relPath, string content)
        {
            string full = Path.Combine(fullTarget, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full) && !force)
            {
                throw new IOException("目标文件已存在（如需覆盖请传 --force）：" + relPath);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content.Replace("\r\n", "\n"), utf8NoBom);
            created.Add(relPath.Replace('\\', '/'));
        }

        string packagesDir = Path.Combine(fullTarget, "unity", "Packages");
        string relFromPackages = Path.GetRelativePath(packagesDir, fullFramework).Replace('\\', '/');
        string srcDir = Path.Combine(fullTarget, "src");
        string relFromSrc = Path.GetRelativePath(srcDir, fullFramework).Replace('\\', '/');

        WriteFile("AGENTS.md",
            $"# {productName} 工程约束\n\n" +
            $"基于 AIFramework 正式底座包构建。纯逻辑切片见 [Sample 契约](unity/Assets/Gameplay/Sample/CONTRACT.md)。\n");

        WriteFile("aiframework.slices.json",
            "{\n" +
            $"  \"productName\": \"{productName}\",\n" +
            "  \"gameplayRoot\": \"unity/Assets/Gameplay\",\n" +
            "  \"presentationRoot\": \"unity/Assets/Presentation\",\n" +
            "  \"sharedPresentationFolders\": [\"Shared\"],\n" +
            $"  \"shellAsmdef\": \"unity/Assets/Product/Shell/{productName}.Product.Shell.asmdef\",\n" +
            "  \"manifestPath\": \"unity/Packages/manifest.json\",\n" +
            "  \"forbiddenFrameworkPackages\": [\n" +
            "    \"com.aiframework.features\",\n" +
            "    \"com.aiframework.kernel.turn\",\n" +
            "    \"com.aiframework.kernel.realtime\",\n" +
            "    \"com.aiframework.adapters.unity\"\n" +
            "  ],\n" +
            "  \"requireContractCard\": true,\n" +
            "  \"checkMarkdownLinks\": true,\n" +
            "  \"markdownRoots\": [\"AGENTS.md\"],\n" +
            "  \"modulesRegistrationDir\": \"registrations\",\n" +
            "  \"generatedComposition\": {\n" +
            $"    \"outputPath\": \"unity/Assets/Product/Composition/{productName}Modules.g.cs\",\n" +
            $"    \"namespace\": \"{productName}.Composition\",\n" +
            $"    \"className\": \"{productName}Modules\",\n" +
            "    \"methodName\": \"RegisterGeneratedModules\"\n" +
            "  }\n" +
            "}\n");

        WriteFile("unity/.editorconfig",
            "root = true\n\n" +
            "[*.cs]\n" +
            $"aiframework.pure_logic_assemblies = {productName}.Gameplay.*\n");

        WriteFile("unity/Packages/manifest.json",
            "{\n" +
            "  \"dependencies\": {\n" +
            $"    \"com.aiframework.contracts\": \"file:{relFromPackages}/src/AIFramework.Contracts\",\n" +
            $"    \"com.aiframework.core\": \"file:{relFromPackages}/src/AIFramework.Core\",\n" +
            $"    \"com.aiframework.adapters.unity.core\": \"file:{relFromPackages}/src/Adapters/AIFramework.Adapters.Unity.Core\",\n" +
            $"    \"com.aiframework.boot.aot\": \"file:{relFromPackages}/src/Adapters/AIFramework.Boot.AOT\",\n" +
            $"    \"com.aiframework.boot.editor\": \"file:{relFromPackages}/src/Adapters/AIFramework.Boot.Editor\",\n" +
            "    \"com.code-philosophy.hybridclr\": \"https://github.com/focus-creative-games/hybridclr_unity.git#v9.1.0\",\n" +
            "    \"com.tuyoogame.yooasset\": \"https://github.com/tuyoogame/YooAsset.git?path=Assets/YooAsset#2.3.19\",\n" +
            "    \"com.unity.ugui\": \"2.0.0\"\n" +
            "  }\n" +
            "}\n");

        WriteFile($"unity/Assets/Product/Abstractions/{productName}.Product.Abstractions.asmdef",
            "{\n" +
            $"  \"name\": \"{productName}.Product.Abstractions\",\n" +
            $"  \"rootNamespace\": \"{productName}.Product.Abstractions\",\n" +
            "  \"references\": [\"AIFramework.Contracts\", \"AIFramework.Core\"]\n" +
            "}\n");

        WriteFile($"unity/Assets/Product/Shell/{productName}.Product.Shell.asmdef",
            "{\n" +
            $"  \"name\": \"{productName}.Product.Shell\",\n" +
            $"  \"rootNamespace\": \"{productName}.Product.Shell\",\n" +
            $"  \"references\": [\"AIFramework.Contracts\", \"AIFramework.Core\", \"AIFramework.Adapters.Unity.Core\", \"{productName}.Product.Abstractions\", \"UnityEngine.UI\"]\n" +
            "}\n");

        WriteFile("unity/Assets/Gameplay/Sample/CONTRACT.md",
            $"# {productName} Sample 玩法切片契约\n\n" +
            "- CartridgeId: `Sample`\n" +
            "- 纯逻辑零 Unity 依赖，零非确定性 API（由 `AIFramework.Analyzer` 在编译期强制拦截）。\n");

        WriteFile($"unity/Assets/Gameplay/Sample/{productName}.Gameplay.Sample.asmdef",
            "{\n" +
            $"  \"name\": \"{productName}.Gameplay.Sample\",\n" +
            $"  \"rootNamespace\": \"{productName}.Gameplay.Sample\",\n" +
            "  \"references\": [\"AIFramework.Contracts\"],\n" +
            "  \"noEngineReferences\": true\n" +
            "}\n");

        WriteFile("unity/Assets/Gameplay/Sample/SampleSession.cs",
            "#nullable enable\n" +
            "using System;\n" +
            "using AIFramework.Contracts.Gameplay;\n\n" +
            $"namespace {productName}.Gameplay.Sample\n" +
            "{\n" +
            "    public sealed class SampleProvider : IGameplayCartridgeProvider\n" +
            "    {\n" +
            "        public GameplayCartridgeId Id => new GameplayCartridgeId(\"Sample\");\n" +
            "        public IGameplaySession Create(in GameplaySessionRequest request) => new SampleSession(request.SessionId, request.CartridgeId);\n" +
            "    }\n\n" +
            "    public sealed class SampleSession : IGameplaySession\n" +
            "    {\n" +
            "        private readonly GameSessionId _sessionId;\n" +
            "        private readonly GameplayCartridgeId _cartridgeId;\n" +
            "        private int _steps;\n" +
            "        private bool _collected;\n\n" +
            "        public SampleSession(GameSessionId sessionId, GameplayCartridgeId cartridgeId)\n" +
            "        {\n" +
            "            _sessionId = sessionId;\n" +
            "            _cartridgeId = cartridgeId;\n" +
            "        }\n\n" +
            "        public bool IsFinished => _steps > 0;\n" +
            "        public void Step(float deltaSeconds) => _steps++;\n\n" +
            "        public GameplayResult CollectResult()\n" +
            "        {\n" +
            "            if (!IsFinished)\n" +
            "            {\n" +
            "                throw new InvalidOperationException(\"SampleSession 尚未结束，禁止提前结算。\");\n" +
            "            }\n\n" +
            "            if (_collected)\n" +
            "            {\n" +
            "                throw new InvalidOperationException(\"SampleSession 结果已结算，禁止重复收取。\");\n" +
            "            }\n\n" +
            "            _collected = true;\n" +
            "            return new GameplayResult(_sessionId, _cartridgeId, isVictory: true, stepCount: _steps);\n" +
            "        }\n" +
            "    }\n" +
            "}\n");

        WriteFile($"unity/Assets/Presentation/Sample/{productName}.Presentation.Sample.asmdef",
            "{\n" +
            $"  \"name\": \"{productName}.Presentation.Sample\",\n" +
            $"  \"rootNamespace\": \"{productName}.Presentation.Sample\",\n" +
            $"  \"references\": [\"AIFramework.Contracts\", \"AIFramework.Core\", \"AIFramework.Adapters.Unity.Core\", \"{productName}.Product.Abstractions\", \"{productName}.Gameplay.Sample\"]\n" +
            "}\n");

        WriteFile("unity/Assets/Presentation/Sample/SampleGameModule.cs",
            "#nullable enable\n" +
            "using AIFramework.Core.Gameplay;\n" +
            $"using {productName}.Gameplay.Sample;\n\n" +
            $"namespace {productName}.Presentation.Sample\n" +
            "{\n" +
            "    public sealed class SampleGameModule\n" +
            "    {\n" +
            "        public string Id => \"Sample\";\n" +
            "        public void RegisterCartridge(GameplayCartridgeRegistry registry) => registry.Register(new SampleProvider());\n" +
            "    }\n" +
            "}\n");

        WriteFile($"unity/Assets/Product/Composition/{productName}.Composition.asmdef",
            "{\n" +
            $"  \"name\": \"{productName}.Composition\",\n" +
            $"  \"rootNamespace\": \"{productName}.Composition\",\n" +
            $"  \"references\": [\"AIFramework.Contracts\", \"AIFramework.Core\", \"AIFramework.Adapters.Unity.Core\", \"{productName}.Product.Abstractions\", \"{productName}.Product.Shell\", \"{productName}.Presentation.Sample\"]\n" +
            "}\n");

        WriteFile($"src/{productName}.Gameplay.Sample.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
            $"  <Import Project=\"{relFromSrc}/src/AIFramework.Analyzer/AIFramework.Analyzer.props\" />\n" +
            "  <PropertyGroup>\n" +
            "    <TargetFramework>netstandard2.1</TargetFramework>\n" +
            "    <LangVersion>9.0</LangVersion>\n" +
            "    <Nullable>enable</Nullable>\n" +
            "    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n" +
            $"    <AssemblyName>{productName}.Gameplay.Sample</AssemblyName>\n" +
            $"    <RootNamespace>{productName}.Gameplay.Sample</RootNamespace>\n" +
            "    <AIFrameworkPureLogic>true</AIFrameworkPureLogic>\n" +
            "  </PropertyGroup>\n" +
            "  <ItemGroup>\n" +
            "    <Compile Include=\"../unity/Assets/Gameplay/Sample/**/*.cs\" />\n" +
            $"    <ProjectReference Include=\"{relFromSrc}/src/AIFramework.Contracts/AIFramework.Contracts.csproj\" />\n" +
            "  </ItemGroup>\n" +
            "</Project>\n");

        WriteFile("registrations/Sample.json",
            "{\n" +
            "  \"id\": \"Sample\",\n" +
            $"  \"moduleType\": \"{productName}.Presentation.Sample.SampleGameModule\",\n" +
            "  \"constructorMode\": \"parameterless\",\n" +
            "  \"order\": 10\n" +
            "}\n");

        // 立刻生成零冲突组合根
        string configPath = Path.Combine(fullTarget, "aiframework.slices.json");
        ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, jsonOptions, out string repoRoot);
        ExternalModuleRegistration[] modules = ExternalProductGuard.ReadModuleRegistrations(repoRoot, cfg, jsonOptions);
        ExternalProductGuard.SyncGeneratedComposition(repoRoot, cfg, modules, write: true);
        created.Add($"unity/Assets/Product/Composition/{productName}Modules.g.cs");

        return new ProductInitResult(fullTarget, productName, created.ToArray());
    }

    public static ProductDoctorReport Doctor(
        string configPath,
        JsonSerializerOptions jsonOptions)
    {
        ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, jsonOptions, out string repoRoot);
        var items = new List<DoctorCheckItem>();

        // 1. 切片与架构基线检查（ExternalProductGuard.Check）
        try
        {
            ExternalCheckReport check = ExternalProductGuard.Check(repoRoot, cfg, jsonOptions);
            items.Add(new DoctorCheckItem(
                "切片与架构隔离（product-check）",
                DoctorSeverity.Pass,
                $"纯逻辑玩法 {check.GameplaySlices.Length} 个，表现切片 {check.PresentationSlices.Length} 个，注册模块 {check.RegisteredModules} 个"));
        }
        catch (Exception ex)
        {
            items.Add(new DoctorCheckItem("切片与架构隔离（product-check）", DoctorSeverity.Fail, ex.Message));
        }

        // 2. Unity manifest.json 正式底座包完备性与禁引检查
        string manifestRel = string.IsNullOrWhiteSpace(cfg.ManifestPath) ? "unity/Packages/manifest.json" : cfg.ManifestPath!;
        string manifestFull = Path.Combine(repoRoot, manifestRel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(manifestFull))
        {
            items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Fail, "缺少 " + manifestRel));
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestFull));
                if (!doc.RootElement.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Object)
                {
                    items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Fail, manifestRel + " 缺少 dependencies 对象"));
                }
                else
                {
                    var missing = RequiredFrameworkPackages.Where(p => !deps.TryGetProperty(p, out _)).ToArray();
                    string[] forbiddenList = cfg.ForbiddenFrameworkPackages is { Length: > 0 }
                        ? cfg.ForbiddenFrameworkPackages
                        : DefaultForbiddenPackages;
                    var forbiddenFound = forbiddenList.Where(p => deps.TryGetProperty(p, out _)).ToArray();

                    if (forbiddenFound.Length > 0)
                    {
                        items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Fail,
                            "禁止引入框架示例包：[" + string.Join(", ", forbiddenFound) + "]"));
                    }
                    else if (missing.Length > 0)
                    {
                        items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Fail,
                            "缺少推荐底座包：[" + string.Join(", ", missing) + "]"));
                    }
                    else
                    {
                        items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Pass,
                            "已全部接入 5 个正式底座包且零引入禁止示例包"));
                    }
                }
            }
            catch (Exception ex)
            {
                items.Add(new DoctorCheckItem("UPM 底座包清单", DoctorSeverity.Fail, "解析失败：" + ex.Message));
            }
        }

        // 3. Unity 6 .editorconfig 编译期守卫配置
        string editorConfigFull = Path.Combine(repoRoot, "unity", ".editorconfig");
        if (!File.Exists(editorConfigFull))
        {
            items.Add(new DoctorCheckItem("Unity .editorconfig 编译守卫", DoctorSeverity.Fail,
                "缺少 unity/.editorconfig（需声明 aiframework.pure_logic_assemblies 以在 Unity 6 启用 AIF002/AIF003）"));
        }
        else
        {
            string text = File.ReadAllText(editorConfigFull);
            if (text.Contains("aiframework.pure_logic_assemblies", StringComparison.OrdinalIgnoreCase)
                || text.Contains("aiframework.pure_logic", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new DoctorCheckItem("Unity .editorconfig 编译守卫", DoctorSeverity.Pass,
                    "unity/.editorconfig 已声明纯逻辑程序集守卫"));
            }
            else
            {
                items.Add(new DoctorCheckItem("Unity .editorconfig 编译守卫", DoctorSeverity.Fail,
                    "unity/.editorconfig 未声明 aiframework.pure_logic_assemblies 或 aiframework.pure_logic"));
            }
        }

        // 4. MSBuild 纯逻辑 .csproj 接入 AIFramework.Analyzer 校验
        string srcDir = Path.Combine(repoRoot, "src");
        if (!Directory.Exists(srcDir))
        {
            items.Add(new DoctorCheckItem("MSBuild 纯逻辑 Analyzer 接线", DoctorSeverity.Warn,
                "未发现 src/ 目录，跳过 .csproj Analyzer 校验"));
        }
        else
        {
            string[] csprojs = Directory.GetFiles(srcDir, "*.csproj", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();
            if (csprojs.Length == 0)
            {
                items.Add(new DoctorCheckItem("MSBuild 纯逻辑 Analyzer 接线", DoctorSeverity.Warn,
                    "src/ 下未找到 .csproj 文件"));
            }
            else
            {
                var unwired = new List<string>();
                foreach (string proj in csprojs)
                {
                    string text = File.ReadAllText(proj);
                    bool hasAnalyzer = text.Contains("AIFramework.Analyzer.props", StringComparison.OrdinalIgnoreCase)
                        || text.Contains("AIFramework.Analyzer.csproj", StringComparison.OrdinalIgnoreCase);
                    bool hasPureFlag = text.Contains("<AIFrameworkPureLogic>true</AIFrameworkPureLogic>", StringComparison.OrdinalIgnoreCase);
                    if (!hasAnalyzer || !hasPureFlag)
                    {
                        unwired.Add(Path.GetRelativePath(repoRoot, proj).Replace('\\', '/'));
                    }
                }

                if (unwired.Count > 0)
                {
                    items.Add(new DoctorCheckItem("MSBuild 纯逻辑 Analyzer 接线", DoctorSeverity.Fail,
                        "以下纯逻辑工程未接入 AIFramework.Analyzer.props + <AIFrameworkPureLogic>true</AIFrameworkPureLogic>：[" + string.Join(", ", unwired) + "]"));
                }
                else
                {
                    items.Add(new DoctorCheckItem("MSBuild 纯逻辑 Analyzer 接线", DoctorSeverity.Pass,
                        $"全部 {csprojs.Length} 个纯逻辑 .csproj 均已接入 AIF002/AIF003 编译期拦截"));
                }
            }
        }

        // 5. Unity Assets/Plugins/Analyzers/AIFramework.Analyzer.dll 检查（警告级，提示同步）
        string unityAnalyzerDll = Path.Combine(repoRoot, "unity", "Assets", "Plugins", "Analyzers", "AIFramework.Analyzer.dll");
        if (File.Exists(unityAnalyzerDll))
        {
            items.Add(new DoctorCheckItem("Unity 编辑器 Analyzer DLL", DoctorSeverity.Pass,
                "已就位 unity/Assets/Plugins/Analyzers/AIFramework.Analyzer.dll"));
        }
        else
        {
            items.Add(new DoctorCheckItem("Unity 编辑器 Analyzer DLL", DoctorSeverity.Warn,
                "尚未将 AIFramework.Analyzer.dll 同步至 unity/Assets/Plugins/Analyzers/（dotnet build 已受保护；放入后由 com.aiframework.boot.editor 自动打标生效）"));
        }

        // 6. 纯 AOT BootScene 检查（存在则校验是否含 BootController；未创建则提示）
        string bootScene = Path.Combine(repoRoot, "unity", "Assets", "Boot", "BootScene.unity");
        if (File.Exists(bootScene))
        {
            string sceneText = File.ReadAllText(bootScene);
            // BootController 在 BootScene 中会序列化 nextScene / entryAssemblyName
            if (sceneText.Contains("entryAssemblyName", StringComparison.Ordinal)
                && sceneText.Contains("nextScene", StringComparison.Ordinal))
            {
                items.Add(new DoctorCheckItem("纯 AOT BootScene", DoctorSeverity.Pass,
                    "unity/Assets/Boot/BootScene.unity 包含 BootController 序列化入口配置"));
            }
            else
            {
                items.Add(new DoctorCheckItem("纯 AOT BootScene", DoctorSeverity.Warn,
                    "找到 unity/Assets/Boot/BootScene.unity 但未检测到 BootController 序列化字段，请核对场景配置"));
            }
        }
        else
        {
            items.Add(new DoctorCheckItem("纯 AOT BootScene", DoctorSeverity.Warn,
                "尚未生成 unity/Assets/Boot/BootScene.unity（可通过 HotUpdateBuildEngine 或编辑器菜单初始化）"));
        }

        return new ProductDoctorReport(cfg.ProductName, items.ToArray());
    }

    /// <summary>
    /// 编译 Release 版 <c>AIFramework.Analyzer.dll</c>（可选跳过构建）并同步至目标 Unity 工程的
    /// <c>Assets/Plugins/Analyzers/AIFramework.Analyzer.dll</c>，供 Unity 6 编辑器 Roslyn 守卫即时生效。
    /// </summary>
    public static SyncAnalyzerResult SyncAnalyzer(
        string frameworkDir,
        string targetUnityDir,
        bool buildRelease = true)
    {
        if (string.IsNullOrWhiteSpace(frameworkDir))
        {
            throw new ArgumentException("AIFramework 根目录不能为空。", nameof(frameworkDir));
        }

        if (string.IsNullOrWhiteSpace(targetUnityDir))
        {
            throw new ArgumentException("目标 Unity 工程目录不能为空。", nameof(targetUnityDir));
        }

        string fullFramework = Path.GetFullPath(frameworkDir);
        string analyzerProj = Path.Combine(fullFramework, "src", "AIFramework.Analyzer", "AIFramework.Analyzer.csproj");
        if (!File.Exists(analyzerProj))
        {
            throw new FileNotFoundException("未找到 AIFramework.Analyzer.csproj：" + analyzerProj);
        }

        string fullUnity = Path.GetFullPath(targetUnityDir);
        if (!Directory.Exists(Path.Combine(fullUnity, "Assets")))
        {
            throw new DirectoryNotFoundException("目标目录不包含 Assets/，不是有效的 Unity 工程目录：" + fullUnity);
        }

        if (buildRelease)
        {
            var psi = new ProcessStartInfo("dotnet", $"build \"{analyzerProj}\" -c Release --nologo -v:q")
            {
                WorkingDirectory = fullFramework,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using Process proc = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 dotnet build 构建 AIFramework.Analyzer。");
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"构建 AIFramework.Analyzer 失败（退出码 {proc.ExitCode}）：{stdout}\n{stderr}".Trim());
            }
        }

        string[] candidates =
        {
            Path.Combine(fullFramework, "artifacts", "bin", "AIFramework.Analyzer", "Release", "netstandard2.0", "AIFramework.Analyzer.dll"),
            Path.Combine(fullFramework, "src", "AIFramework.Analyzer", "bin", "Release", "netstandard2.0", "AIFramework.Analyzer.dll"),
            Path.Combine(fullFramework, "artifacts", "bin", "AIFramework.Analyzer", "Debug", "netstandard2.0", "AIFramework.Analyzer.dll")
        };

        string? sourceDll = candidates.FirstOrDefault(File.Exists);
        if (sourceDll == null)
        {
            throw new FileNotFoundException("未找到已编译的 AIFramework.Analyzer.dll，请先去掉 --no-build 或手动构建 Analyzer。");
        }

        string destDir = Path.Combine(fullUnity, "Assets", "Plugins", "Analyzers");
        Directory.CreateDirectory(destDir);
        string destDll = Path.Combine(destDir, "AIFramework.Analyzer.dll");
        File.Copy(sourceDll, destDll, overwrite: true);
        long size = new FileInfo(destDll).Length;
        return new SyncAnalyzerResult(sourceDll, destDll, size);
    }
}
