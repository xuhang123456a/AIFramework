using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIFramework.SliceTool;

public sealed record ExternalGeneratedCompositionConfig(
    string OutputPath,
    string Namespace,
    string ClassName,
    string MethodName = "RegisterGeneratedModules");

public sealed record ExternalProductConfig(
    string ProductName,
    string GameplayRoot,
    string? PresentationRoot = null,
    string[]? SharedPresentationFolders = null,
    string? ShellAsmdef = null,
    string? ManifestPath = null,
    string[]? ForbiddenFrameworkPackages = null,
    bool RequireContractCard = true,
    bool CheckMarkdownLinks = true,
    string[]? MarkdownRoots = null,
    string? ModulesRegistrationDir = null,
    ExternalGeneratedCompositionConfig? GeneratedComposition = null);

public sealed record ExternalModuleRegistration(
    string Id,
    string ModuleType,
    string? SubpackageName = null,
    string? CatalogAddress = null,
    int LevelCount = 0,
    int Order = 0,
    string? ConstructorMode = null);

public sealed record ExternalCheckReport(
    string ProductName,
    string[] GameplaySlices,
    string[] PresentationSlices,
    int RegisteredModules);

/// <summary>
/// 外部产品仓库通用的切片隔离守卫与零冲突组合根生成器（通过 <c>--config aiframework.slices.json</c> 驱动）。
/// 让任意基于 AIFramework 构建的外部 Unity 产品无需复制或硬编码内部路径即可复用切片检查与代码生成。
/// </summary>
public static class ExternalProductGuard
{
    public static ExternalProductConfig LoadConfig(string configPath, JsonSerializerOptions options, out string repoRoot)
    {
        string fullConfigPath = Path.GetFullPath(configPath);
        if (!File.Exists(fullConfigPath))
        {
            throw new FileNotFoundException("找不到外部产品切片配置文件：" + fullConfigPath, fullConfigPath);
        }

        repoRoot = Path.GetDirectoryName(fullConfigPath)!;
        var config = JsonSerializer.Deserialize<ExternalProductConfig>(File.ReadAllText(fullConfigPath), options)
            ?? throw new InvalidDataException("外部产品切片配置反序列化失败：" + fullConfigPath);
        if (string.IsNullOrWhiteSpace(config.ProductName))
        {
            throw new InvalidDataException("配置缺少 ProductName。");
        }

        if (string.IsNullOrWhiteSpace(config.GameplayRoot))
        {
            throw new InvalidDataException("配置缺少 GameplayRoot。");
        }

        return config;
    }

    public static ExternalModuleRegistration[] ReadModuleRegistrations(
        string repoRoot,
        ExternalProductConfig config,
        JsonSerializerOptions options)
    {
        if (string.IsNullOrWhiteSpace(config.ModulesRegistrationDir))
        {
            return Array.Empty<ExternalModuleRegistration>();
        }

        string relDir = NormalizeRelativePath(config.ModulesRegistrationDir, repoRoot);
        string fullDir = Path.Combine(repoRoot, relDir);
        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException("找不到模块注册目录：" + fullDir);
        }

        var map = new Dictionary<string, ExternalModuleRegistration>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(fullDir, "*.json").Order(StringComparer.Ordinal))
        {
            var item = JsonSerializer.Deserialize<ExternalModuleRegistration>(File.ReadAllText(file), options)
                ?? throw new InvalidDataException("无效模块注册 JSON：" + file);
            string expectedId = Path.GetFileNameWithoutExtension(file);
            if (!string.Equals(item.Id, expectedId, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"模块注册 ID 与文件名不一致：{file}（Id={item.Id}，期望={expectedId}）");
            }

            if (!IsIdentifier(item.Id) || !IsQualifiedTypeName(item.ModuleType))
            {
                throw new InvalidDataException($"模块注册包含非法标识或类型名：{file}");
            }

            bool parameterless = IsParameterlessModule(item);
            if (!parameterless
                && (string.IsNullOrWhiteSpace(item.SubpackageName) || string.IsNullOrWhiteSpace(item.CatalogAddress) || item.LevelCount <= 0))
            {
                throw new InvalidDataException($"模块注册缺少有效分包/目录/关卡数（非 parameterless 模式必填）：{file}");
            }

            if (!map.TryAdd(item.Id, item))
            {
                throw new InvalidDataException($"重复模块注册：{item.Id}");
            }
        }

        return map.Values
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public static string GenerateCompositionSource(
        ExternalGeneratedCompositionConfig gen,
        IReadOnlyList<ExternalModuleRegistration> modules)
    {
        if (!IsQualifiedTypeName(gen.Namespace) || !IsIdentifier(gen.ClassName) || !IsIdentifier(gen.MethodName))
        {
            throw new InvalidDataException("GeneratedComposition 配置包含非法命名空间、类名或方法名。");
        }

        bool anySubpackageModule = modules.Any(m => !IsParameterlessModule(m));
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append('\n');
        Line("// <auto-generated> dotnet run --project <AIFramework>/tools/slicetool -- product-generate --config aiframework.slices.json </auto-generated>");
        Line("#nullable enable");
        Line("using System;");
        if (anySubpackageModule)
        {
            Line("using AIFramework.Adapters.Unity.Assets;");
        }
        Line();
        Line($"namespace {gen.Namespace}");
        Line("{");
        Line($"    public static partial class {gen.ClassName}");
        Line("    {");
        if (anySubpackageModule)
        {
            Line($"        public static void {gen.MethodName}(");
            Line("            Action<object> registerModule,");
            Line("            YooAssetSubpackageLoader subpackages,");
            Line("            Func<string, SubpackageLoadOptions> optionsFactory)");
        }
        else
        {
            Line($"        public static void {gen.MethodName}(Action<object> registerModule)");
        }
        Line("        {");
        foreach (var m in modules.OrderBy(x => x.Order).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            if (IsParameterlessModule(m))
            {
                Line($"            registerModule(new global::{m.ModuleType}());");
            }
            else
            {
                Line($"            registerModule(new global::{m.ModuleType}(");
                Line("                subpackages,");
                Line($"                () => optionsFactory(\"{Escape(m.SubpackageName!)}\"),");
                Line($"                \"{Escape(m.CatalogAddress!)}\",");
                Line($"                levelCount: {m.LevelCount}));");
            }
        }
        Line("        }");
        Line("    }");
        Line("}");
        return sb.ToString();
    }

    public static void SyncGeneratedComposition(
        string repoRoot,
        ExternalProductConfig config,
        IReadOnlyList<ExternalModuleRegistration> modules,
        bool write)
    {
        if (config.GeneratedComposition == null)
        {
            return;
        }

        string relOut = NormalizeRelativePath(config.GeneratedComposition.OutputPath, repoRoot);
        string fullOut = Path.Combine(repoRoot, relOut);
        string expected = GenerateCompositionSource(config.GeneratedComposition, modules);

        if (write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
            File.WriteAllText(fullOut, expected, new UTF8Encoding(false));
            return;
        }

        if (!File.Exists(fullOut))
        {
            throw new InvalidDataException("缺少生成组合根文件（请执行 product-generate）：" + relOut);
        }

        string actual = File.ReadAllText(fullOut).Replace("\r\n", "\n");
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidDataException("生成组合根文件已过期（请重新执行 product-generate）：" + relOut);
        }
    }

    public static ExternalCheckReport Check(string repoRoot, ExternalProductConfig config, JsonSerializerOptions options)
    {
        string gameplayRel = NormalizeRelativePath(config.GameplayRoot, repoRoot);
        string gameplayFull = Path.Combine(repoRoot, gameplayRel);
        if (!Directory.Exists(gameplayFull))
        {
            throw new DirectoryNotFoundException("找不到 GameplayRoot 目录：" + gameplayFull);
        }

        string[] gameplayDirs = Directory.GetDirectories(gameplayFull).Order(StringComparer.Ordinal).ToArray();
        if (gameplayDirs.Length == 0)
        {
            throw new InvalidDataException("GameplayRoot 下未发现任何玩法切片目录：" + gameplayRel);
        }

        var asmdefGuidMap = BuildAsmdefGuidMap(repoRoot);
        var gameplayIds = new List<string>(gameplayDirs.Length);
        var gameplayAsmNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (string dir in gameplayDirs)
        {
            string id = Path.GetFileName(dir);
            if (!IsIdentifier(id))
            {
                throw new InvalidDataException("玩法切片目录名不是合法 C# 标识符：" + id);
            }

            gameplayIds.Add(id);
            if (config.RequireContractCard && !File.Exists(Path.Combine(dir, "CONTRACT.md")))
            {
                throw new InvalidDataException($"玩法切片 {id} 缺少契约卡 CONTRACT.md");
            }

            string asmdef = FindSingleAsmdef(dir, $"玩法切片 {id}");
            var asm = ReadAsmdef(asmdef, asmdefGuidMap);
            if (!asm.NoEngineReferences)
            {
                throw new InvalidDataException($"纯逻辑玩法切片 {id} 必须开启 noEngineReferences: true（{Path.GetFileName(asmdef)}）");
            }

            if (asm.References.Length != 1 || !string.Equals(asm.References[0], "AIFramework.Contracts", StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"纯逻辑玩法切片 {id} 只能引用 AIFramework.Contracts，实际引用：[{string.Join(", ", asm.References)}]");
            }

            gameplayAsmNames.Add(asm.Name);
        }

        // 扫描玩法源码：禁止引擎命名空间与兄弟切片互相引用
        foreach (string dir in gameplayDirs)
        {
            string id = Path.GetFileName(dir);
            var siblings = gameplayIds.Where(other => !string.Equals(other, id, StringComparison.Ordinal)).ToArray();
            foreach (string cs in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(cs), path: cs);
                foreach (var u in tree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>())
                {
                    string ns = u.Name?.ToString() ?? string.Empty;
                    if (ns == "UnityEngine" || ns.StartsWith("UnityEngine.", StringComparison.Ordinal)
                        || ns == "UnityEditor" || ns.StartsWith("UnityEditor.", StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"纯逻辑玩法切片 {id} 禁止引用引擎命名空间 {ns}（{Path.GetRelativePath(repoRoot, cs)}）");
                    }

                    foreach (string sibling in siblings)
                    {
                        if (ContainsSegment(ns, sibling))
                        {
                            throw new InvalidDataException($"玩法切片 {id} 禁止引用兄弟切片 {sibling}（{Path.GetRelativePath(repoRoot, cs)}）");
                        }
                    }
                }
            }
        }

        // 表现层切片隔离检查
        var presentationIds = new List<string>();
        var presentationAsmNames = new HashSet<string>(StringComparer.Ordinal);
        string? shellAsmName = null;
        if (!string.IsNullOrWhiteSpace(config.ShellAsmdef))
        {
            string shellRel = NormalizeRelativePath(config.ShellAsmdef, repoRoot);
            var shellAsm = ReadAsmdef(Path.Combine(repoRoot, shellRel), asmdefGuidMap);
            shellAsmName = shellAsm.Name;
        }

        if (!string.IsNullOrWhiteSpace(config.PresentationRoot))
        {
            string presRel = NormalizeRelativePath(config.PresentationRoot, repoRoot);
            string presFull = Path.Combine(repoRoot, presRel);
            if (!Directory.Exists(presFull))
            {
                throw new DirectoryNotFoundException("找不到 PresentationRoot 目录：" + presFull);
            }

            var sharedFolders = new HashSet<string>(config.SharedPresentationFolders ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            string[] presDirs = Directory.GetDirectories(presFull)
                .Where(d => !sharedFolders.Contains(Path.GetFileName(d)))
                .Order(StringComparer.Ordinal)
                .ToArray();

            var presMap = new List<(string Id, AsmdefInfo Info, string Path)>();
            foreach (string dir in presDirs)
            {
                string id = Path.GetFileName(dir);
                string asmdef = FindSingleAsmdef(dir, $"表现切片 {id}");
                var info = ReadAsmdef(asmdef, asmdefGuidMap);
                presentationIds.Add(id);
                presentationAsmNames.Add(info.Name);
                presMap.Add((id, info, asmdef));
            }

            foreach (var (id, info, asmPath) in presMap)
            {
                foreach (string reference in info.References)
                {
                    if (shellAsmName != null && string.Equals(reference, shellAsmName, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"表现切片 {id} 禁止反向依赖产品外壳 {shellAsmName}（{Path.GetFileName(asmPath)}）");
                    }

                    foreach (var other in presMap)
                    {
                        if (other.Id != id && string.Equals(reference, other.Info.Name, StringComparison.Ordinal))
                        {
                            throw new InvalidDataException($"表现切片 {id} 禁止引用兄弟表现切片 {other.Id}（{reference}）");
                        }
                    }

                    foreach (string otherGame in gameplayIds)
                    {
                        if (!string.Equals(otherGame, id, StringComparison.Ordinal) && ContainsSegment(reference, otherGame))
                        {
                            throw new InvalidDataException($"表现切片 {id} 禁止引用其他玩法逻辑 {otherGame}（{reference}）");
                        }
                    }
                }
            }
        }

        // 外壳隔离检查：禁止引用任何具体玩法或表现程序集
        if (!string.IsNullOrWhiteSpace(config.ShellAsmdef))
        {
            string shellRel = NormalizeRelativePath(config.ShellAsmdef, repoRoot);
            var shellAsm = ReadAsmdef(Path.Combine(repoRoot, shellRel), asmdefGuidMap);
            foreach (string reference in shellAsm.References)
            {
                if (gameplayAsmNames.Contains(reference) || presentationAsmNames.Contains(reference))
                {
                    throw new InvalidDataException($"产品外壳 {shellAsm.Name} 禁止引用具体玩法或表现程序集：{reference}");
                }
            }
        }

        // manifest.json 禁止引入框架示例/无关包检查
        if (!string.IsNullOrWhiteSpace(config.ManifestPath) && config.ForbiddenFrameworkPackages is { Length: > 0 })
        {
            string manifestRel = NormalizeRelativePath(config.ManifestPath, repoRoot);
            string manifestFull = Path.Combine(repoRoot, manifestRel);
            if (!File.Exists(manifestFull))
            {
                throw new FileNotFoundException("找不到 Unity manifest.json：" + manifestFull, manifestFull);
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(manifestFull));
            if (doc.RootElement.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                foreach (string forbidden in config.ForbiddenFrameworkPackages)
                {
                    if (deps.TryGetProperty(forbidden, out _))
                    {
                        throw new InvalidDataException($"外部产品 manifest.json 禁止依赖框架示例或禁止包：{forbidden}");
                    }
                }
            }
        }

        // 生成组合根一致性检查
        var registrations = ReadModuleRegistrations(repoRoot, config, options);
        SyncGeneratedComposition(repoRoot, config, registrations, write: false);

        // 文档相对链接检查
        if (config.CheckMarkdownLinks)
        {
            CheckExternalMarkdownLinks(repoRoot, config, gameplayDirs);
        }

        return new ExternalCheckReport(
            config.ProductName,
            gameplayIds.ToArray(),
            presentationIds.ToArray(),
            registrations.Length);
    }

    private static void CheckExternalMarkdownLinks(string repoRoot, ExternalProductConfig config, string[] gameplayDirs)
    {
        var files = new List<string>();
        foreach (string entry in config.MarkdownRoots ?? new[] { "AGENTS.md", "README.md", "Doc" })
        {
            string full = Path.Combine(repoRoot, entry);
            if (File.Exists(full))
            {
                files.Add(Path.GetRelativePath(repoRoot, full).Replace('\\', '/'));
            }
            else if (Directory.Exists(full))
            {
                foreach (string md in Directory.GetFiles(full, "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    files.Add(Path.GetRelativePath(repoRoot, md).Replace('\\', '/'));
                }
            }
        }

        foreach (string dir in gameplayDirs)
        {
            string card = Path.Combine(dir, "CONTRACT.md");
            if (File.Exists(card))
            {
                files.Add(Path.GetRelativePath(repoRoot, card).Replace('\\', '/'));
            }
        }

        var errors = new List<string>();
        foreach (string relative in files.Distinct(StringComparer.Ordinal))
        {
            string text = File.ReadAllText(Path.Combine(repoRoot, relative));
            string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            foreach (var link in MarkdownLinks.Parse(text))
            {
                if (link.Target.StartsWith("//", StringComparison.Ordinal)
                    || link.Target.StartsWith('#')
                    || link.Target.Length == 0
                    || Regex.IsMatch(link.Target, @"\A[A-Za-z][A-Za-z0-9+.-]*:") && !Regex.IsMatch(link.Target, @"\A[A-Za-z]:"))
                {
                    continue;
                }

                string? problem = MarkdownLinks.Resolve(repoRoot, directory, link.Target, out _);
                if (problem != null)
                {
                    errors.Add($"{relative}:{link.Line} -> {link.Target}（{problem}）");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidDataException("文档断链：\n" + string.Join("\n", errors));
        }
    }

    private sealed record AsmdefInfo(string Name, string[] References, bool NoEngineReferences);

    private static string FindSingleAsmdef(string directory, string label)
    {
        string[] found = Directory.GetFiles(directory, "*.asmdef", SearchOption.TopDirectoryOnly);
        if (found.Length != 1)
        {
            throw new InvalidDataException($"{label} 根目录必须包含且仅包含 1 个 .asmdef，实际找到 {found.Length} 个（{directory}）");
        }

        return found[0];
    }

    private static bool IsParameterlessModule(ExternalModuleRegistration item)
    {
        if (string.Equals(item.ConstructorMode, "parameterless", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.IsNullOrWhiteSpace(item.ConstructorMode)
            && string.IsNullOrWhiteSpace(item.SubpackageName)
            && string.IsNullOrWhiteSpace(item.CatalogAddress)
            && item.LevelCount <= 0;
    }

    private static Dictionary<string, string> BuildAsmdefGuidMap(string repoRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(repoRoot))
        {
            return map;
        }

        foreach (string asmPath in Directory.EnumerateFiles(repoRoot, "*.asmdef", SearchOption.AllDirectories))
        {
            string relNormalized = "/" + Path.GetRelativePath(repoRoot, asmPath).Replace('\\', '/');
            if (relNormalized.Contains("/Library/", StringComparison.OrdinalIgnoreCase)
                || relNormalized.Contains("/Temp/", StringComparison.OrdinalIgnoreCase)
                || relNormalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                || relNormalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string metaPath = asmPath + ".meta";
            if (!File.Exists(metaPath))
            {
                continue;
            }

            try
            {
                string? guid = ReadGuidFromMeta(metaPath);
                if (string.IsNullOrWhiteSpace(guid))
                {
                    continue;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(asmPath));
                string? name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    map[guid!] = name!;
                }
            }
            catch (Exception)
            {
            }
        }

        return map;
    }

    private static string? ReadGuidFromMeta(string metaPath)
    {
        foreach (string line in File.ReadLines(metaPath))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("guid:", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed.Substring(5).Trim();
            }
        }

        return null;
    }

    private static AsmdefInfo ReadAsmdef(string path, IReadOnlyDictionary<string, string>? guidMap = null)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("找不到 .asmdef：" + path, path);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        string name = doc.RootElement.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
        var refs = new List<string>();
        if (doc.RootElement.TryGetProperty("references", out var r) && r.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in r.EnumerateArray())
            {
                string? s = item.GetString();
                if (string.IsNullOrWhiteSpace(s))
                {
                    continue;
                }

                if (s.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase) && guidMap != null)
                {
                    string guid = s.Substring(5).Trim();
                    if (guidMap.TryGetValue(guid, out string? resolvedName))
                    {
                        refs.Add(resolvedName);
                        continue;
                    }
                }

                refs.Add(s);
            }
        }

        bool noEngine = doc.RootElement.TryGetProperty("noEngineReferences", out var ne) && ne.ValueKind == JsonValueKind.True;
        return new AsmdefInfo(name, refs.ToArray(), noEngine);
    }

    private static bool ContainsSegment(string dottedName, string segment) =>
        dottedName.Split('.').Any(part => string.Equals(part, segment, StringComparison.Ordinal));

    private static bool IsIdentifier(string? value) =>
        value != null && Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_]*\z");

    private static bool IsQualifiedTypeName(string? value) =>
        value != null && value.Split('.').All(IsIdentifier);

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string NormalizeRelativePath(string value, string? repoRoot = null)
    {
        if (value.Length == 0) throw new InvalidDataException("空路径");
        if (value.Contains('\\')) throw new InvalidDataException($"路径禁止反斜杠 {value}");
        if (value.StartsWith('/') || (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':'))
            throw new InvalidDataException($"路径须为相对仓库根目录 {value}");
        if (value.EndsWith('/')) throw new InvalidDataException($"路径须指向文件或目录 {value}");
        if (value.Split('/').Any(x => x is "" or "." or "..")) throw new InvalidDataException($"路径含空段或点段 {value}");
        string root = Path.GetFullPath(Path.GetFullPath(repoRoot ?? "."));
        string full = Path.GetFullPath(value, root);
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"路径越出仓库根目录 {value}");
        return value;
    }
}
