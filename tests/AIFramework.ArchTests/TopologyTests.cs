using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIFramework.Contracts.Cqe;
using AIFramework.Core.Cqe;
using AIFramework.Features.DailySignIn;
using AIFramework.Kernel.Realtime;
using AIFramework.Kernel.Turn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AIFramework.ArchTests
{
    /// <summary>
    /// 程序集依赖拓扑守卫（纯反射，不引入 NetArchTest）：读编译出的程序集元数据里的引用表，
    /// 过滤 <c>AIFramework.</c> 前缀后逐个断言，验证各运行库对 Contracts 的单向依赖。
    /// </summary>
    public sealed class TopologyTests
    {
        private const string ContractsAssemblyName = "AIFramework.Contracts";
        private const string CoreAssemblyName = "AIFramework.Core";
        private const string KernelTurnAssemblyName = "AIFramework.Kernel.Turn";
        private const string KernelRealtimeAssemblyName = "AIFramework.Kernel.Realtime";
        private const string FeaturesAssemblyName = "AIFramework.Features";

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
        public void TurnKernel_MustReferenceContractsOnly()
        {
            AssertReferencesAreExactly(typeof(TurnWorld).Assembly, KernelTurnAssemblyName, ContractsAssemblyName);
        }

        [Fact]
        public void RealtimeKernel_MustReferenceContractsOnly()
        {
            AssertReferencesAreExactly(typeof(BattleWorld).Assembly, KernelRealtimeAssemblyName, ContractsAssemblyName);
        }

        [Fact]
        public void Features_MustReferenceContractsOnly()
        {
            AssertReferencesAreExactly(typeof(SignInHandler).Assembly, FeaturesAssemblyName, ContractsAssemblyName);
        }

        [Fact]
        public void Kernels_MustNotReferenceEachOther()
        {
            string[] turnReferences = GetAIFrameworkReferences(typeof(TurnWorld).Assembly);
            string[] realtimeReferences = GetAIFrameworkReferences(typeof(BattleWorld).Assembly);

            Assert.DoesNotContain(KernelRealtimeAssemblyName, turnReferences);
            Assert.DoesNotContain(KernelTurnAssemblyName, realtimeReferences);
        }

        /// <summary>
        /// 取程序集元数据里的引用表，只保留 <c>AIFramework.</c> 前缀的条目（排序保证断言稳定）。
        /// 要求同时校验目标程序集名，避免"拿错程序集"导致断言永远成立。
        /// </summary>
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
        public void DemoAsmdef_MustNotReferenceAnyHotUpdateAssembly()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "unity", "Assets", "AIFrameworkDemo", "AIFrameworkDemo.asmdef");
            string[] references = ReadAsmdefReferences(path);

            foreach (string reference in references)
            {
                Assert.False(
                    reference.StartsWith("AIFramework.", StringComparison.Ordinal),
                    "AIFrameworkDemo 不允许静态引用热更程序集，发现：" + reference);
            }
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
        public void AdaptersUnityAsmdef_MustReferenceYooAssetAndNotHybridClr()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "Adapters", "AIFramework.Adapters.Unity", "AIFramework.Adapters.Unity.asmdef");
            string[] references = ReadAsmdefReferences(path);

            Assert.Contains("AIFramework.Adapters.Unity.Core", references);
            Assert.Contains("YooAsset", references);
            Assert.DoesNotContain("HybridCLR.Runtime", references);
            Assert.DoesNotContain("AIFramework.Boot.AOT", references);
        }

        [Fact]
        public void CheckedInBootScene_OnlyBindsAotBootController()
        {
            string root = FindRepoRoot();
            string scene = File.ReadAllText(Path.Combine(root, "unity/Assets/AIFrameworkDemo/Scenes/BootScene.unity"));
            string meta = File.ReadAllText(Path.Combine(root, "src/Adapters/AIFramework.Boot.AOT/Runtime/BootController.cs.meta"));
            Match guid = Regex.Match(meta, @"(?m)^guid: ([0-9a-f]{32})");
            Assert.True(guid.Success);
            Match script = Assert.Single(Regex.Matches(scene, @"(?m)^  m_Script: [^\r\n]*"));
            Assert.Contains("guid: " + guid.Groups[1].Value, script.Value);
            Assert.DoesNotContain("AIFramework.Adapters.Unity::", scene);
        }

        [Fact]
        public void UnityHost_MustNotReferenceArenaRulesSettleRealtimeOrDemoCompositionRoot()
        {
            string root = FindRepoRoot();
            string path = Path.Combine(
                root,
                "src",
                "Adapters",
                "AIFramework.Adapters.Unity",
                "Runtime",
                "AIFrameworkUnityHost.cs");
            SyntaxNode source = ParseCSharp(path);
            var forbidden = new HashSet<string>(StringComparer.Ordinal)
            {
                "ArenaRules",
                "SettleRealtime",
                "AIFrameworkDemoCompositionRoot"
            };
            var violations = new List<string>();

            foreach (SyntaxToken token in source.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.IdentifierToken)
                    && forbidden.Contains(token.ValueText)
                    && !violations.Contains(token.ValueText))
                {
                    violations.Add(token.ValueText);
                }
            }

            Assert.True(
                violations.Count == 0,
                "AIFrameworkUnityHost.cs 不得引用演示组合根或竞技场结算，发现：" + string.Join("、", violations));
        }

        [Fact]
        public void UnityRuntime_MustNotCallLegacyUnityAssetRuntimeStaticMethods()
        {
            string root = FindRepoRoot();
            string[] runtimeDirectories =
            {
                Path.Combine(root, "src", "Adapters", "AIFramework.Adapters.Unity.Core", "Runtime"),
                Path.Combine(root, "src", "Adapters", "AIFramework.Adapters.Unity", "Runtime")
            };
            var files = new List<string>();
            foreach (string dir in runtimeDirectories)
            {
                files.AddRange(Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories));
            }
            files.Sort(StringComparer.Ordinal);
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

            Assert.True(
                violations.Count == 0,
                "Unity Runtime 不得调用旧 UnityAssetRuntime 静态资源入口，发现："
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
        }

        [Fact]
        public void HybridClrSettings_MustDeclareAllHotUpdateAssembliesInOrder()
        {
            string repoRoot = FindRepoRoot();
            string path = Path.Combine(repoRoot, "unity", "ProjectSettings", "HybridCLRSettings.asset");
            string content = File.ReadAllText(path);

            Match section = Regex.Match(content, @"hotUpdateAssemblies:\s*(?<items>(?:\r?\n\s*-\s*[^\r\n]+)+)");
            Assert.True(section.Success, "HybridCLRSettings.asset 缺少 hotUpdateAssemblies 列表。");

            var actual = new List<string>();
            foreach (Match item in Regex.Matches(section.Groups["items"].Value, @"^\s*-\s*(?<name>[^\r\n]+)", RegexOptions.Multiline))
            {
                actual.Add(item.Groups["name"].Value.Trim());
            }

            string[] expected =
            {
                "AIFramework.Contracts",
                "AIFramework.Core",
                "AIFramework.Kernel.Turn",
                "AIFramework.Kernel.Realtime",
                "AIFramework.Features",
                "AIFramework.Adapters.Unity.Core",
                "AIFramework.Adapters.Unity"
            };

            Assert.Equal(expected, actual);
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
