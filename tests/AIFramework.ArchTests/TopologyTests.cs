using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIFramework.Contracts.Cqe;
using AIFramework.Core.Cqe;
using AIFramework.Kernel.Realtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AIFramework.ArchTests
{
    /// <summary>
    /// 程序集依赖拓扑守卫（纯反射 + 静态 asmdef 扫描）：验证底座单向依赖、
    /// Boot.AOT 零业务引用、可选实时内核隔离以及无旧静态资源入口残留。
    /// </summary>
    public sealed class TopologyTests
    {
        private const string ContractsAssemblyName = "AIFramework.Contracts";
        private const string CoreAssemblyName = "AIFramework.Core";
        private const string KernelRealtimeAssemblyName = "AIFramework.Kernel.Realtime";

        [Fact]
        public void Contracts_MustNotReferenceAnyAIFrameworkAssembly()
        {
            string[] references = GetAIFrameworkReferences(typeof(ICqeBus).Assembly);
            Assert.Empty(references);
        }

        [Fact]
        public void Core_MustReferenceContractsOnly()
        {
            AssertReferencesAreExactly(typeof(CqeBus).Assembly, CoreAssemblyName, ContractsAssemblyName);
        }

        [Fact]
        public void RealtimeKernel_MustReferenceContractsOnly()
        {
            AssertReferencesAreExactly(typeof(BattleWorld).Assembly, KernelRealtimeAssemblyName, ContractsAssemblyName);
        }

        [Fact]
        public void BootAotAsmdef_MustNotReferenceAnyHotUpdateAssembly()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "Adapters", "AIFramework.Boot.AOT", "AIFramework.Boot.AOT.asmdef");
            string[] references = ReadAsmdefReferences(path);

            foreach (string reference in references)
            {
                Assert.False(
                    reference.StartsWith("AIFramework.", StringComparison.Ordinal),
                    "AIFramework.Boot.AOT 不允许引用任何框架/热更程序集，发现：" + reference);
            }

            Assert.Contains("YooAsset", references);
            Assert.Contains("HybridCLR.Runtime", references);
        }

        [Fact]
        public void BootEditorAsmdef_MustReferenceOnlyBootAotAndYooAsset()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "Adapters", "AIFramework.Boot.Editor", "AIFramework.Boot.Editor.asmdef");
            string[] references = ReadAsmdefReferences(path);
            Array.Sort(references, StringComparer.Ordinal);

            string[] expected =
            {
                "AIFramework.Boot.AOT",
                "YooAsset",
                "YooAsset.Editor"
            };

            Assert.Equal(expected, references);
        }

        [Fact]
        public void AdaptersUnityCoreAsmdef_MustReferenceOnlyContractsCoreAndYooAsset()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "Adapters", "AIFramework.Adapters.Unity.Core", "AIFramework.Adapters.Unity.Core.asmdef");
            string[] references = ReadAsmdefReferences(path);
            Array.Sort(references, StringComparer.Ordinal);

            string[] expected =
            {
                "AIFramework.Contracts",
                "AIFramework.Core",
                "YooAsset"
            };

            Assert.Equal(expected, references);
        }

        [Fact]
        public void BasePackages_MustNotContainDemoPathsOrRealtimeCombatTypes()
        {
            string root = FindRepoRoot();
            string unityCoreDir = Path.Combine(root, "src", "Adapters", "AIFramework.Adapters.Unity.Core", "Runtime");
            foreach (string file in Directory.GetFiles(unityCoreDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                Assert.DoesNotContain("AIFrameworkDemo", content, StringComparison.Ordinal);
            }

            string contractsDir = Path.Combine(root, "src", "AIFramework.Contracts");
            foreach (string file in Directory.GetFiles(contractsDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                Assert.DoesNotContain("MineSweeper", content, StringComparison.Ordinal);
                Assert.DoesNotContain("IRealtimeSandbox", content, StringComparison.Ordinal);
                Assert.DoesNotContain("CombatOutcome", content, StringComparison.Ordinal);
            }

            string bootAotDir = Path.Combine(root, "src", "Adapters", "AIFramework.Boot.AOT", "Runtime");
            foreach (string file in Directory.GetFiles(bootAotDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                Assert.DoesNotContain("AIFramework.Features", content, StringComparison.Ordinal);
                Assert.DoesNotContain("AIFramework.Kernel.Turn", content, StringComparison.Ordinal);
                Assert.DoesNotContain("AIFramework.Adapters.Unity.HotUpdateEntry", content, StringComparison.Ordinal);
                Assert.DoesNotContain("\"LobbyScene\"", content, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void UnityCoreRuntime_MustNotCallLegacyUnityAssetRuntimeStaticMethods()
        {
            string root = FindRepoRoot();
            string dir = Path.Combine(root, "src", "Adapters", "AIFramework.Adapters.Unity.Core", "Runtime");
            string[] files = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            var forbiddenMethods = new HashSet<string>(StringComparer.Ordinal)
            {
                "UseYooAsset",
                "ConfigureYooAsset",
                "ResetToLocalFallback",
                "CreateUnityAssetProvider"
            };
            var violations = new List<string>();

            foreach (string file in files)
            {
                SyntaxNode source = ParseCSharp(file);
                foreach (SyntaxNode node in source.DescendantNodes())
                {
                    if (node is InvocationExpressionSyntax invocation
                        && IsLegacyUnityAssetRuntimeCall(invocation, forbiddenMethods))
                    {
                        violations.Add(file + ": " + invocation);
                    }
                }
            }

            Assert.Empty(violations);
        }

        private static string[] GetAIFrameworkReferences(Assembly assembly)
        {
            var names = new List<string>();
            foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                string? name = reference.Name;
                if (name != null && name.StartsWith("AIFramework.", StringComparison.Ordinal))
                {
                    names.Add(name);
                }
            }

            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }

        private static void AssertReferencesAreExactly(Assembly assembly, string expectedAssemblyName, params string[] expected)
        {
            Assert.Equal(expectedAssemblyName, assembly.GetName().Name);

            string[] actual = GetAIFrameworkReferences(assembly);
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i], actual[i]);
            }
        }

        private static SyntaxNode ParseCSharp(string path)
        {
            string source = Regex.Replace(File.ReadAllText(path), @"(?m)^\s*#[^\r\n]*", string.Empty);
            return CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.CSharp9),
                path).GetRoot();
        }

        private static bool IsLegacyUnityAssetRuntimeCall(
            InvocationExpressionSyntax invocation,
            ICollection<string> forbiddenMethods)
        {
            MemberAccessExpressionSyntax? memberAccess = invocation.Expression as MemberAccessExpressionSyntax;
            if (memberAccess == null || !forbiddenMethods.Contains(memberAccess.Name.Identifier.ValueText))
            {
                return false;
            }

            SyntaxToken target = default;
            foreach (SyntaxToken token in memberAccess.Expression.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.IdentifierToken))
                {
                    target = token;
                }
            }

            return target.IsKind(SyntaxKind.IdentifierToken)
                && string.Equals(target.ValueText, "UnityAssetRuntime", StringComparison.Ordinal);
        }

        private static string[] ReadAsmdefReferences(string path)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement refs = doc.RootElement.GetProperty("references");
            var list = new List<string>();
            foreach (JsonElement item in refs.EnumerateArray())
            {
                string? value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
            }

            return list.ToArray();
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "AIFramework.Pure.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("无法定位仓库根目录 AIFramework.Pure.sln。");
        }
    }
}
