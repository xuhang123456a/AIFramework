using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIFramework.SliceTool;

public sealed record SliceExtras(string[]? EntryPoints = null, string[]? AssetPrefixes = null,
    string[]? AdditionalTests = null);

public sealed class SliceIndex(string id)
{
    internal const string Unity = "src/Adapters/AIFramework.Adapters.Unity/Runtime";
    private const string Features = "src/AIFramework.Features";
    private const string TestsRoot = "tests/AIFramework.Features.Tests";
    public string Id => id;
    public string Card => $"{Features}/Feature.{id}/CONTRACT.md";
    public string Verify => $"pwsh tools/verify-slice.ps1 -Id {id}";
    public SortedSet<string> Implementation { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Contracts { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Data { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Generated { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Assembly { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Tests { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Symbols { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Sends { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Handles { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Unknown { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Consumers { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Producers { get; } = new(StringComparer.Ordinal);
    public string[] AssetPrefixes { get; private set; } = [];
    public bool Realtime { get; private set; }
    private IEnumerable<string> Paths => Implementation.Concat(Data).Concat(Generated).Concat(Tests)
        .Concat(Assembly).Append(Card);

    private void Scan(SyntaxTree tree, SemanticModel model)
    {
        Boundaries.Namespace(tree, $"AIFramework.Features.{Id}");
        (tree.FilePath.EndsWith(".g.cs") ? Generated : Implementation).Add(tree.FilePath);
        var root = tree.GetRoot();
        foreach (var decl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(decl) is not INamedTypeSymbol type) continue;
            Symbols.Add(type.ToDisplayString());
            foreach (var contract in type.AllInterfaces)
            {
                if (contract.Name == "ISkillInteractionPhase") Realtime = true;
                if (contract.Name is "ICommandHandler" or "IQueryHandler" or "IEventHandler")
                    Message(contract.TypeArguments.FirstOrDefault(), Handles, decl);
            }
        }
        foreach (var node in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            var symbol = model.GetSymbolInfo(node).Symbol;
            if (symbol is INamespaceSymbol) continue;
            foreach (var loc in symbol?.Locations ?? [])
                if (loc.SourceTree?.FilePath is { } path && path.StartsWith("src/AIFramework.Contracts/"))
                    Contracts.Add(path);
            string name = node.Identifier.ValueText;
            if (node.Parent is not InvocationExpressionSyntax &&
                node.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } &&
                node.Parent is not MemberBindingExpressionSyntax { Parent: InvocationExpressionSyntax }) continue;
            bool send = name is "Send" or "Publish" or "Query";
            if (!send && name is not ("RegisterCommandHandler" or "RegisterQueryHandler" or "Subscribe")) continue;
            if (symbol is IMethodSymbol method)
            {
                if (method.ContainingType.Name is not ("ICqeBus" or "CqeSubscription")) continue;
                Message(method.TypeArguments.FirstOrDefault(), send ? Sends : Handles, node);
            }
            else Unknown.Add(node.GetLocation().GetLineSpan().ToString());
        }
        void Message(ITypeSymbol? message, SortedSet<string> set, SyntaxNode node)
        {
            // 同一文件内的私有泛型转发器（例如 Inventory.Publish<T>）按实际调用点展开。
            if (message is ITypeParameterSymbol { ContainingSymbol: IMethodSymbol wrapper } parameter &&
                wrapper.DeclaredAccessibility == Accessibility.Private &&
                wrapper.ContainingType.DeclaringSyntaxReferences.Length == 1)
            {
                var calls = root.DescendantNodes().OfType<SimpleNameSyntax>()
                    .Where(n => n.Identifier.ValueText == wrapper.Name)
                    .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
                    .Where(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, wrapper)).ToArray();
                if (calls.Length > 0 && calls.All(m => m.TypeArguments[parameter.Ordinal] is INamedTypeSymbol { TypeKind: not TypeKind.Error }))
                {
                    foreach (var call in calls) set.Add(call.TypeArguments[parameter.Ordinal].ToDisplayString());
                    return;
                }
            }
            if (message == null || message.TypeKind is TypeKind.Error or TypeKind.TypeParameter)
                Unknown.Add(node.GetLocation().GetLineSpan().ToString());
            else set.Add(message.ToDisplayString());
        }
    }

    public static SliceIndex[] Build(Registration[] registrations, JsonSerializerOptions options)
    {
        var featureSources = Boundaries.Sources(Features).ToArray();
        var featureTrees = featureSources.Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p)).ToArray();
        Boundaries.CheckInstallers(registrations, featureTrees);
        Boundaries.CheckGameplay();
        var items = Directory.GetDirectories(Features, "Feature.*").Order(StringComparer.Ordinal)
            .Select(p => new SliceIndex(Path.GetFileName(p)[8..])).ToArray();
        var byId = items.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        if (items.Length == 0) throw new InvalidDataException("切片为空");
        SliceIndex Owner(string path)
        {
            string folder = path.Split('/')[2];
            if (!folder.StartsWith("Feature.") || !byId.TryGetValue(folder[8..], out var item)
                || folder != "Feature." + item.Id) throw new InvalidDataException($"孤儿文件 {path}");
            return item;
        }
        var contractTrees = Boundaries.Sources("src/AIFramework.Contracts")
            .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p));
        var compilation = Boundaries.Compile(contractTrees.Concat(featureTrees));
        foreach (var tree in featureTrees.Where(t => t.FilePath.StartsWith(Features + "/Feature.")))
            Owner(tree.FilePath).Scan(tree, compilation.GetSemanticModel(tree));
        foreach (string p in featureSources.Where(p => !p.StartsWith(Features + "/Feature.")))
            if (!p.StartsWith(Features + "/Interactions/")) throw new InvalidDataException($"孤儿文件 {p}");
        foreach (string p in Boundaries.Sources(TestsRoot).Where(p => !p.StartsWith(TestsRoot + "/Fakes/")))
        {
            var item = Owner(p);
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p);
            Boundaries.Namespace(tree, $"AIFramework.Features.Tests.{item.Id}");
            Boundaries.CheckTests(tree);
            item.Tests.Add(p);
        }
        using var tables = JsonDocument.Parse(File.ReadAllText("tools/tablegen/table-codegen.json"));
        foreach (var item in items)
        {
            string dir = $"{Features}/Feature.{item.Id}";
            string scene = $"{Unity}/Battle/{item.Id}";
            string card = File.ReadAllText(item.Card);
            if (!SyntaxFacts.IsValidIdentifier(item.Id) || item.Tests.Count == 0 || item.Implementation.Count == 0 ||
                !System.Text.RegularExpressions.Regex.IsMatch(card, item.Verify.Replace(".", @"\.") + @"(?!\w)"))
                throw new InvalidDataException($"检查实现、测试与契约卡 {item.Card}，应包含 {item.Verify}");
            if (Directory.Exists(scene))
            {
                item.Realtime = true;
                foreach (var p in Boundaries.Sources(scene))
                    (p.EndsWith(".g.cs") ? item.Generated : item.Assembly).Add(p);
            }
            foreach (var row in tables.RootElement.GetProperty("entries").EnumerateArray())
            {
                string output = row.GetProperty("outputDir").GetString()!;
                if (output != dir && output != scene) continue;
                string table = row.GetProperty("table").GetString()!;
                item.Data.Add($"tables/{table}.json");
                item.Generated.Add($"{output}/{table}Reader.g.cs");
            }
            foreach (string path in Directory.GetFiles(dir, "*.bindings.json"))
            {
                using var binding = JsonDocument.Parse(File.ReadAllText(path));
                string panel = binding.RootElement.GetProperty("panel").GetString()!;
                item.Data.Add(path.Replace('\\','/'));
                item.Generated.Add($"{Unity}/Views/{panel}ViewBinder.g.cs");
                item.Generated.Add($"{dir}/I{panel}View.g.cs");
            }
            foreach (var r in registrations.Where(r => r.Slice == item.Id))
                item.Assembly.Add($"{Registration.DirectoryName}/{r.Id}.json");
            string extra = dir + "/slice.json";
            if (File.Exists(extra))
            {
                var info = JsonSerializer.Deserialize<SliceExtras>(File.ReadAllText(extra), options)
                    ?? throw new InvalidDataException(extra);
                item.Assembly.UnionWith(ValidateEntryPoints(item.Id, info.EntryPoints ?? []));
                item.Tests.UnionWith(ValidateAdditionalTests(item.Id, info.AdditionalTests ?? []));
                item.AssetPrefixes = ValidateAssetPrefixes(item.Id, info.AssetPrefixes ?? []);
                item.Data.Add(extra);
            }
            foreach (var p in item.Paths)
            {
                try
                {
                    NormalizeRelativePath(p);
                    if (!File.Exists(p)) throw new InvalidDataException($"失效路径 {item.Id} {p}");
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException($"失效路径 {item.Id} {p}");
                }
            }
            foreach (var other in items.Where(x => x != item))
            {
                if (item.Sends.Overlaps(other.Handles)) item.Consumers.Add(other.Id);
                if (item.Handles.Overlaps(other.Sends)) item.Producers.Add(other.Id);
            }
        }
        return items;
    }

    // slice.json 额外声明只允许仓库内普通相对路径：拒绝绝对路径、盘符、反斜杠、"."/".."、空段、重复 "/"、越出仓根与不存在的目标。
    public static string NormalizeRelativePath(string value, string? repoRoot = null)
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

    private static bool InRepo(string relative, string repoRoot, bool directory) =>
        directory ? Directory.Exists(Path.Combine(repoRoot, relative)) : File.Exists(Path.Combine(repoRoot, relative));

    // EntryPoints：仅允许 .cs。位于本切片 Feature 目录时全部类型命名空间须在 AIFramework.Features.<Id>；
    // 位于 src/Adapters/ 时必须落在明确的 Feature.<Id>/ 或 Battle/<Id>/ 目录段且命名空间在 AIFramework.Adapters.*；
    // 拒绝 Contracts、其他切片、公共宿主与测试文件。
    public static string[] ValidateEntryPoints(string id, IEnumerable<string> values, string repoRoot = ".")
    {
        var result = new List<string>();
        foreach (string raw in values)
        {
            string p = NormalizeRelativePath(raw, repoRoot);
            if (!p.EndsWith(".cs", StringComparison.Ordinal)) throw new InvalidDataException($"EntryPoints 仅允许 .cs {p}");
            if (!InRepo(p, repoRoot, false)) throw new InvalidDataException($"EntryPoints 文件不存在 {p}");
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repoRoot, p)), path: p);
            string featureRoot = Features + $"/Feature.{id}/";
            if (p.StartsWith(featureRoot, StringComparison.Ordinal))
                Boundaries.Namespace(tree, $"AIFramework.Features.{id}");
            else if (p.StartsWith("src/Adapters/", StringComparison.Ordinal))
            {
                var parts = p.Split('/');
                if (parts.Length < 5 || IsHostFile(parts))
                    throw new InvalidDataException($"EntryPoints 禁止指向公共宿主或非目录段 {p}");
                if (!IsOwnedAdapterPath(parts, id))
                    throw new InvalidDataException($"EntryPoints 不在 Feature.{id}/ 或 Battle/{id}/ 目录段 {p}");
                Boundaries.Namespace(tree, "AIFramework.Adapters");
            }
            else throw new InvalidDataException($"EntryPoints 仅允许本切片 Feature 目录或 Adapters 目录 {p}");
            result.Add(p);
        }
        return result.ToArray();
    }

    // 公共宿主文件：Adapters 根目录（非 Feature.<Id>/ 或 Battle/<Id>/ 分段）与 Boot.AOT、Console、Registrations。
    private static bool IsHostFile(string[] parts) =>
        parts[2] is "AIFramework.Boot.AOT" or "AIFramework.Adapters.Console" or "Registrations" ||
        (parts[2] == "AIFramework.Adapters.Unity" && parts.Length > 3 && parts[3] == "Runtime" && parts.Length <= 4);

    // 文件必须位于明确的 Feature.<Id>/ 目录段之后，或 Battle/<Id>/ 目录段之后。
    private static bool IsOwnedAdapterPath(string[] parts, string id)
    {
        for (int i = 3; i + 1 < parts.Length; i++)
            if (parts[i] == "Feature." + id || (parts[i] == "Battle" && parts[i + 1] == id && i + 2 < parts.Length)) return true;
        return false;
    }

    // AdditionalTests：仅允许 tests/ 下 .cs（禁止 Fakes 与其他 Feature.<Other>），命名空间须在 AIFramework.Features.Tests.<Id>，并接受 CheckTests。
    public static string[] ValidateAdditionalTests(string id, IEnumerable<string> values, string repoRoot = ".")
    {
        var result = new List<string>();
        foreach (string raw in values)
        {
            string p = NormalizeRelativePath(raw, repoRoot);
            if (!p.EndsWith(".cs", StringComparison.Ordinal)) throw new InvalidDataException($"AdditionalTests 仅允许 .cs {p}");
            var parts = p.Split('/');
            if (parts.Length < 2 || parts[0] != "tests") throw new InvalidDataException($"AdditionalTests 必须在 tests/ 下 {p}");
            if (parts.Any(x => x == "Fakes")) throw new InvalidDataException($"AdditionalTests 禁止指向 Fakes {p}");
            if (parts.Any(x => x.StartsWith("Feature.", StringComparison.Ordinal) && x is var name && name != "Feature." + id))
                throw new InvalidDataException($"AdditionalTests 禁止指向其他切片 {p}");
            if (!InRepo(p, repoRoot, false)) throw new InvalidDataException($"AdditionalTests 文件不存在 {p}");
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repoRoot, p)), path: p);
            Boundaries.Namespace(tree, $"AIFramework.Features.Tests.{id}");
            Boundaries.CheckTests(tree);
            result.Add(p);
        }
        return result.ToArray();
    }

    // AssetPrefixes：执行相对路径与越界校验；仅允许明确资产根或本切片目录，拒绝仓库根、文档、契约与其他切片目录。
    public static string[] ValidateAssetPrefixes(string id, IEnumerable<string> values, string repoRoot = ".")
    {
        string ownFeature = $"src/AIFramework.Features/Feature.{id}";
        var result = new List<string>();
        foreach (string raw in values)
        {
            string p = NormalizeRelativePath(raw, repoRoot);
            if (!InRepo(p, repoRoot, true) && !InRepo(p, repoRoot, false))
                throw new InvalidDataException($"AssetPrefixes 目标不存在 {p}");
            bool allowed = p == ownFeature || p.StartsWith(ownFeature + "/", StringComparison.Ordinal)
                || p.StartsWith("unity/Assets/Business/", StringComparison.Ordinal)
                || p.StartsWith("unity/Assets/AIFrameworkDemo/", StringComparison.Ordinal)
                || p.StartsWith("tables/", StringComparison.Ordinal);
            if (!allowed)
                throw new InvalidDataException($"AssetPrefixes 必须位于本切片目录或资产目录下 {p}");
            foreach (string segment in p.Split('/'))
                if (segment.StartsWith("Feature.", StringComparison.Ordinal) && segment != "Feature." + id)
                    throw new InvalidDataException($"AssetPrefixes 覆盖其他切片目录 {p}");
            result.Add(p);
        }
        return result.ToArray();
    }

    public static SliceIndex Find(SliceIndex[] items, string query)
    {
        var path = Path.GetRelativePath(".", query).Replace('\\','/');
        var exact = items.SingleOrDefault(x => x.Id.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var matches = items.Where(x => x.Symbols.Any(s => s == query || s.EndsWith("." + query, StringComparison.Ordinal))
            || x.Paths.Any(p => p == path || Path.GetFileName(p) == query)).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException(
            $"切片未找到或不唯一 {query} [{string.Join(", ", matches.Select(x => x.Id))}]");
    }
}
