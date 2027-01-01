#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AIFramework.Analyzer
{
    /// <summary>
    /// AIF001 + AIF004：只在 <c>AIFramework.Features</c> 程序集内生效。
    /// 同一个编译单元（compilation start）里同时注册两条规则，共用一次引用点解析。
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class FeaturesLayoutAnalyzer : DiagnosticAnalyzer
    {
        // 完整交互命名空间 -> 显式获准访问的切片名。当前没有已登记的特例。
        private static readonly Dictionary<string, string[]> InteractionReferences =
            new Dictionary<string, string[]>(StringComparer.Ordinal);

        private static readonly ImmutableArray<DiagnosticDescriptor> SupportedDiagnosticsArray = ImmutableArray.Create(
            AnalyzerDescriptors.CrossSlice,
            AnalyzerDescriptors.UnassignedSlice,
            AnalyzerDescriptors.ForbiddenLayerReference);

        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedDiagnosticsArray;

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private static void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            if (!SliceNamespaces.TryResolveSliceRootNamespace(
                    context.Compilation.AssemblyName,
                    context.Options.AnalyzerConfigOptionsProvider.GlobalOptions,
                    out string sliceRootNamespace))
            {
                return;
            }

            // 标识符 / 泛型名 / using 指令走同一个解析入口：using 指令在解析内部独占处理，
            // 其内部的标识符会被跳过，因此同一处引用只会产生一条诊断。
            context.RegisterSymbolAction(
                symbolContext => AnalyzeSliceDeclaration(symbolContext, sliceRootNamespace),
                SymbolKind.NamedType);
            context.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeReferenceNode(nodeContext, sliceRootNamespace),
                SyntaxKind.IdentifierName,
                SyntaxKind.GenericName,
                SyntaxKind.UsingDirective);
        }

        private static void AnalyzeSliceDeclaration(SymbolAnalysisContext context, string sliceRootNamespace)
        {
            INamespaceSymbol ns = context.Symbol.ContainingNamespace;
            string name = ns.ToDisplayString();
            // netstandard 编译所需的 C# 9 垫片由 Directory.Build.targets 链接到纯逻辑程序集。
            if (name == "System.Runtime.CompilerServices" && context.Symbol.Name == "IsExternalInit"
                && context.Symbol.DeclaredAccessibility == Accessibility.Internal)
            {
                return;
            }

            if (!SliceNamespaces.IsNamespaceWithin(name, sliceRootNamespace)
                || name == sliceRootNamespace)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    AnalyzerDescriptors.UnassignedSlice,
                    context.Symbol.Locations[0],
                    context.Symbol.Name,
                    sliceRootNamespace));
            }
        }

        private static void AnalyzeReferenceNode(SyntaxNodeAnalysisContext context, string sliceRootNamespace)
        {
            NamespaceReference? reference = SliceNamespaces.ResolveReference(context.Node, context.SemanticModel);
            if (!(reference is NamespaceReference resolved))
            {
                return;
            }

            ReportCrossSlice(context, resolved, sliceRootNamespace);
            ReportForbiddenLayer(context, resolved);
        }

        private static void ReportCrossSlice(
            SyntaxNodeAnalysisContext context,
            NamespaceReference reference,
            string sliceRootNamespace)
        {
            string? targetSlice = SliceNamespaces.GetSliceName(reference.NamespaceName, sliceRootNamespace);
            if (targetSlice == null)
            {
                return;
            }

            string? currentNamespace = SliceNamespaces.GetCurrentNamespaceName(context.SemanticModel, context.Node, context.CancellationToken);
            string? currentSlice = currentNamespace == null
                ? null
                : SliceNamespaces.GetSliceName(currentNamespace, sliceRootNamespace);
            if (currentSlice == targetSlice
                || (currentNamespace != null && InteractionReferences.TryGetValue(currentNamespace, out string[] slices)
                    && Array.IndexOf(slices, targetSlice) >= 0))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.CrossSlice,
                reference.Location,
                reference.NamespaceName,
                targetSlice,
                currentSlice ?? "(未归入切片)"));
        }

        private static void ReportForbiddenLayer(SyntaxNodeAnalysisContext context, NamespaceReference reference)
        {
            if (!IsForbiddenLayerNamespace(reference.NamespaceName))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.ForbiddenLayerReference,
                reference.Location,
                reference.NamespaceName));
        }

        private static bool IsForbiddenLayerNamespace(string namespaceName)
        {
            // 按命名空间前缀判定，不依赖程序集身份：Features 本身不引用这些程序集，
            // 该规则主要防"Unity 里 asmdef 引用过宽"与内存编译负向测试。
            return SliceNamespaces.IsNamespaceWithin(namespaceName, SliceNamespaces.CoreNamespace)
                || SliceNamespaces.IsNamespaceWithin(namespaceName, SliceNamespaces.KernelNamespace)
                || SliceNamespaces.IsNamespaceWithin(namespaceName, SliceNamespaces.AdaptersNamespace);
        }
    }
}
