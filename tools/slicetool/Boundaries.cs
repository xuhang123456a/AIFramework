using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIFramework.SliceTool;

public static class Boundaries
{
    internal static IEnumerable<string> Sources(string root) =>
        Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(path => path.Replace('\\', '/')).Order(StringComparer.Ordinal);

    internal static CSharpCompilation Compile(IEnumerable<SyntaxTree> trees)
    {
        var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        return CSharpCompilation.Create("SliceScan", trees,
            assemblies.Where(p => Path.GetDirectoryName(p) == Path.GetDirectoryName(typeof(object).Assembly.Location))
                .Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public static void Namespace(SyntaxTree tree, string expected)
    {
        var types = tree.GetRoot().DescendantNodes()
            .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax).ToArray();
        if (types.Length == 0) throw new InvalidDataException($"无归属类型 {tree.FilePath}");
        foreach (var type in types)
        {
            string ns = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()
                .Reverse().Select(n => n.Name.ToString()));
            if (ns != expected && !ns.StartsWith(expected + ".", StringComparison.Ordinal))
                throw new InvalidDataException($"目录要求 {expected}，实际 {ns}，文件 {tree.FilePath}");
        }
    }

    public static void CheckTests(SyntaxTree tree)
    {
        foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (!method.AttributeLists.SelectMany(x => x.Attributes)
                .Any(x => x.Name.ToString() is "Fact" or "Theory" or "Xunit.Fact" or "Xunit.Theory")) continue;
            var body = method.Body?.WithoutTrivia().ToString() ?? method.ExpressionBody?.ToString() ?? "";
            if (method.Body?.Statements.Count == 0 || body.Contains("SLICE_TODO") ||
                System.Text.RegularExpressions.Regex.IsMatch(body, @"Assert\s*\.\s*(True\s*\(\s*true|False\s*\(\s*false)\s*[,)]"))
                throw new InvalidDataException($"空测试或占位断言 {tree.FilePath} {method.Identifier}");
        }
    }

    // 只约束玩法子目录之间的具体类型引用。根目录的宿主、公共端口以及 Views 由装配层共享。
    public static void GameplayFolders(IEnumerable<SyntaxTree> sources)
    {
        var compilation = Compile(sources);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var symbol = model.GetSymbolInfo(name).Symbol;
                if (symbol == null || symbol is INamespaceSymbol) continue;
                foreach (var location in (symbol as INamedTypeSymbol ?? symbol.ContainingType)?.Locations
                    ?? System.Collections.Immutable.ImmutableArray<Location>.Empty)
                {
                    if (location.SourceTree is { } other && other.FilePath.Split('/')[0] != tree.FilePath.Split('/')[0])
                        throw new InvalidDataException($"玩法越界 {tree.FilePath} → {other.FilePath} ({name})");
                }
            }
        }
    }

    internal static void CheckInstallers(Registration[] registrations)
    {
        var file = $"{SliceIndex.Unity}/AIFrameworkUnityHost.Modules.cs";
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot();
        foreach (var r in registrations.Where(x => x.Kind == "UnityInstaller"))
        {
            var installer = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .SingleOrDefault(x => x.Identifier.ValueText == r.Type);
            if (installer == null || !installer.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                .Any(x => x.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax key &&
                    key.Token.ValueText == r.Id))
                throw new InvalidDataException($"安装入口与注册声明不匹配 {r.Type} / {r.Id}");
        }
    }

    internal static void CheckGameplay()
    {
        foreach (string root in new[] { "src/AIFramework.Kernel.Turn", SliceIndex.Unity + "/Battle" })
            GameplayFolders(Sources(root).Select(p => p[(root.Length + 1)..]).Where(p => p.Contains('/'))
                .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText($"{root}/{p}"), path: p)));
    }
}
