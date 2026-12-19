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
        Boundaries.CheckInstallers(registrations);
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
        var compilation = Boundaries.Compile(Boundaries.Sources("src/AIFramework.Contracts")
            .Concat(Boundaries.Sources(Features)).Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p)));
        foreach (var tree in compilation.SyntaxTrees.Where(t => t.FilePath.StartsWith(Features + "/Feature.")))
            Owner(tree.FilePath).Scan(tree, compilation.GetSemanticModel(tree));
        foreach (string p in Boundaries.Sources(Features).Where(p => !p.StartsWith(Features + "/Feature.")))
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
                item.Assembly.UnionWith(info.EntryPoints ?? []);
                item.Tests.UnionWith(info.AdditionalTests ?? []);
                item.AssetPrefixes = info.AssetPrefixes ?? [];
                item.Data.Add(extra);
            }
            foreach (var p in item.Paths)
                if (Path.IsPathRooted(p) || p.Split('/', '\\').Contains("..") || !File.Exists(p))
                    throw new InvalidDataException($"失效路径 {item.Id} {p}");
            foreach (var other in items.Where(x => x != item))
            {
                if (item.Sends.Overlaps(other.Handles)) item.Consumers.Add(other.Id);
                if (item.Handles.Overlaps(other.Sends)) item.Producers.Add(other.Id);
            }
        }
        return items;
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
