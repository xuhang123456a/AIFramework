#nullable enable
using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace AIFramework.Analyzer
{
    /// <summary>
    /// AIF002 + AIF003：在 5 个纯逻辑程序集（含 Contracts）内生效。
    /// 门禁一律按 <see cref="Compilation.AssemblyName"/> 精确匹配，不靠命名空间前缀猜程序集身份。
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class PureLogicAnalyzer : DiagnosticAnalyzer
    {
        private const string SystemNamespaceName = "System";
        private const string DiagnosticsNamespaceName = "System.Diagnostics";
        private const string DateTimeTypeName = "DateTime";
        private const string DateTimeOffsetTypeName = "DateTimeOffset";
        private const string EnvironmentTypeName = "Environment";
        private const string GuidTypeName = "Guid";
        private const string RandomTypeName = "Random";
        private const string StopwatchTypeName = "Stopwatch";
        private const string NowPropertyName = "Now";
        private const string UtcNowPropertyName = "UtcNow";
        private const string TodayPropertyName = "Today";
        private const string SharedPropertyName = "Shared";
        private const string TickCountPropertyName = "TickCount";
        private const string TickCount64PropertyName = "TickCount64";
        private const string NewGuidMethodName = "NewGuid";
        private const string StartNewMethodName = "StartNew";
        private const string GetTimestampMethodName = "GetTimestamp";

        private static readonly ImmutableArray<DiagnosticDescriptor> SupportedDiagnosticsArray = ImmutableArray.Create(
            AnalyzerDescriptors.EngineReference,
            AnalyzerDescriptors.NonDeterministicApi);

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
            string? assemblyName = context.Compilation.AssemblyName;
            if (assemblyName == null
                || !SliceNamespaces.ShouldAnalyzePureLogic(
                    assemblyName,
                    context.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
            {
                return;
            }

            string reportedAssemblyName = assemblyName;

            context.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeEngineReference(nodeContext, reportedAssemblyName),
                SyntaxKind.IdentifierName,
                SyntaxKind.GenericName,
                SyntaxKind.UsingDirective);

            context.RegisterOperationAction(AnalyzePropertyReference, OperationKind.PropertyReference);
            context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
            context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        }

        private static void AnalyzeEngineReference(SyntaxNodeAnalysisContext context, string assemblyName)
        {
            NamespaceReference? reference = SliceNamespaces.ResolveReference(context.Node, context.SemanticModel);
            if (!(reference is NamespaceReference resolved))
            {
                return;
            }

            if (!SliceNamespaces.IsEngineNamespace(resolved.NamespaceName))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.EngineReference,
                resolved.Location,
                assemblyName,
                resolved.NamespaceName));
        }

        private static void AnalyzePropertyReference(OperationAnalysisContext context)
        {
            if (!(context.Operation is IPropertyReferenceOperation operation)
                || operation.Parent is INameOfOperation)
            {
                return;
            }

            IPropertySymbol? property = operation.Property;
            if (property == null)
            {
                return;
            }

            if (!IsBlockedProperty(property))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.NonDeterministicApi,
                operation.Syntax.GetLocation(),
                property.ToDisplayString()));
        }

        private static void AnalyzeInvocation(OperationAnalysisContext context)
        {
            if (!(context.Operation is IInvocationOperation operation)
                || operation.Parent is INameOfOperation
                || operation.Arguments.Length != 0)
            {
                return;
            }

            IMethodSymbol? method = operation.TargetMethod;
            if (method == null || !IsBlockedInvocation(method))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.NonDeterministicApi,
                operation.Syntax.GetLocation(),
                method.ToDisplayString()));
        }

        private static void AnalyzeObjectCreation(OperationAnalysisContext context)
        {
            if (!(context.Operation is IObjectCreationOperation operation))
            {
                return;
            }

            // 无参 new Random() 才报；new Random(seed) 是确定性用法，放行。
            if (operation.Arguments.Length != 0)
            {
                return;
            }

            IMethodSymbol? constructor = operation.Constructor;
            if (constructor == null)
            {
                return;
            }

            ITypeSymbol? createdType = operation.Type;
            if (createdType == null)
            {
                return;
            }

            if (!(createdType is INamedTypeSymbol createdNamedType)
                || !IsExactType(createdNamedType, SystemNamespaceName, RandomTypeName))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                AnalyzerDescriptors.NonDeterministicApi,
                operation.Syntax.GetLocation(),
                createdType.ToDisplayString() + "()"));
        }

        private static bool IsBlockedProperty(IPropertySymbol property)
        {
            if (!property.IsStatic)
            {
                return false;
            }

            INamedTypeSymbol? containingType = property.ContainingType;
            if (IsExactType(containingType, SystemNamespaceName, DateTimeTypeName))
            {
                return IsAnyMember(property, NowPropertyName, UtcNowPropertyName, TodayPropertyName);
            }

            if (IsExactType(containingType, SystemNamespaceName, DateTimeOffsetTypeName))
            {
                return IsAnyMember(property, NowPropertyName, UtcNowPropertyName);
            }

            if (IsExactType(containingType, SystemNamespaceName, EnvironmentTypeName))
            {
                return IsAnyMember(property, TickCountPropertyName, TickCount64PropertyName);
            }

            return IsExactType(containingType, SystemNamespaceName, RandomTypeName)
                && IsMember(property, SharedPropertyName);
        }

        private static bool IsBlockedInvocation(IMethodSymbol method)
        {
            if (!method.IsStatic)
            {
                return false;
            }

            INamedTypeSymbol? containingType = method.ContainingType;
            if (IsExactType(containingType, SystemNamespaceName, GuidTypeName))
            {
                return IsMember(method, NewGuidMethodName);
            }

            return IsExactType(containingType, DiagnosticsNamespaceName, StopwatchTypeName)
                && IsAnyMember(method, StartNewMethodName, GetTimestampMethodName);
        }

        private static bool IsExactType(
            INamedTypeSymbol? type,
            string namespaceName,
            string typeName)
        {
            if (type == null
                || type.ContainingType != null
                || !string.Equals(type.Name, typeName, StringComparison.Ordinal))
            {
                return false;
            }

            INamespaceSymbol? containingNamespace = type.ContainingNamespace;
            return containingNamespace != null
                && !containingNamespace.IsGlobalNamespace
                && string.Equals(
                    containingNamespace.ToDisplayString(),
                    namespaceName,
                    StringComparison.Ordinal);
        }

        private static bool IsAnyMember(ISymbol member, string firstName, string secondName, string thirdName)
        {
            return IsMember(member, firstName)
                || IsMember(member, secondName)
                || IsMember(member, thirdName);
        }

        private static bool IsAnyMember(ISymbol member, string firstName, string secondName)
        {
            return IsMember(member, firstName) || IsMember(member, secondName);
        }

        private static bool IsMember(ISymbol member, string memberName)
        {
            return string.Equals(member.Name, memberName, StringComparison.Ordinal);
        }
    }
}
