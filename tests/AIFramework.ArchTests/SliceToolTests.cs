using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AIFramework.SliceTool;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AIFramework.ArchTests
{
    public sealed class SliceToolTests
    {
        private static readonly Registration A = new("A", "Provider", "Test.ProviderA");
        private static readonly Registration B = new("B", "Provider", "Test.ProviderB");

        [Theory]
        [InlineData("Unity")]
        [InlineData("Console")]
        public void IndependentContributionsAreOrderIndependent(string host)
        {
            var rows = new[] { B, A, new Registration("Mode", "World", "Test.Mode", -10, new[] { "B" }) };
            var actual = Registration.Generate(rows, host);
            Assert.Equal(actual, Registration.Generate(rows.Reverse(), host));
            Assert.Contains("Test.ProviderA", actual);
            Assert.Contains("Test.ProviderB", actual);
            Assert.Equal(new[] { "A", "B", "Mode" }, Registration.Sort(rows, host).Select(x => x.Id));
        }

        [Fact]
        public void HostSpecificProviderMustNotLeak()
        {
            var rows = new[] { A, B with { Host = "Unity" } };
            Assert.Contains("Test.ProviderB", Registration.Generate(rows, "Unity"));
            Assert.DoesNotContain("Test.ProviderB", Registration.Generate(rows, "Console"));
            rows[0] = A with { After = new[] { "B" } };
            Assert.Throws<InvalidDataException>(() => Registration.Generate(rows, "Console"));
        }

        [Fact]
        public void DuplicateMissingAndCyclicDeclarationsFail()
        {
            var a = A with { After = new[] { "B" } };
            Assert.Throws<InvalidDataException>(() => Registration.Sort(new[] { A, A }, "Unity"));
            Assert.Throws<InvalidDataException>(() => Registration.Sort(new[] { a }, "Unity"));
            Assert.Throws<InvalidDataException>(() => Registration.Sort(new[] { a, B with { After = new[] { "A" } } }, "Unity"));
        }

        [Theory]
        [InlineData("namespace A.Sub { class C {} }", true)]
        [InlineData("namespace B { partial class C {} }", false)]
        [InlineData("namespace A { class C {} } namespace B { partial class C {} }", false)]
        [InlineData("class C {}", false)]
        public void CheckEveryDeclaration(string source, bool valid)
        {
            void Check() => Boundaries.Namespace(CSharpSyntaxTree.ParseText(source), "A");
            if (valid) Check();
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Theory]
        [InlineData("Assert.True(true);")]
        [InlineData("")]
        [InlineData("throw new Exception(\"SLICE_TODO\");")]
        public void EmptyTestsCannotPass(string body)
        {
            var tree = CSharpSyntaxTree.ParseText($"class T {{ [Fact] void Verify() {{ {body} }} }}");
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckTests(tree));
        }

        [Theory]
        [InlineData("A", true)]
        [InlineData("B", false)]
        public void ConcreteGameplayTypesStayLocalEvenThroughAliases(string folder, bool valid)
        {
            var trees = new[] {
                CSharpSyntaxTree.ParseText("namespace Battle { class Controller {} }", path: "A/C.cs"),
                CSharpSyntaxTree.ParseText("using Alias = Battle.Controller; class Other { Alias field; }", path: folder + "/O.cs")
            };
            if (valid) Boundaries.GameplayFolders(trees);
            else Assert.Throws<InvalidDataException>(() => Boundaries.GameplayFolders(trees));
        }

        [Theory]
        [InlineData("[Fact(Skip = \"later\")] void V() {}")]
        [InlineData("[FactAttribute(Skip=\"x\")] void V() {}")]
        [InlineData("[Theory(Skip = \"x\")] void V(int a) {}")]
        [InlineData("[Xunit.Fact(Skip = \"x\")] void V() {}")]
        [InlineData("[Xunit.TheoryAttribute(Skip = \"x\")] void V(int a) {}")]
        [InlineData("[Fact] void V() { Assert.True(true); }")]
        [InlineData("[Fact] void V() { Assert.False(false); }")]
        [InlineData("[Fact] void V() { Assert.Equal(1, 1); }")]
        [InlineData("[Fact] void V() { Assert.StrictEqual(\"a\", \"a\"); }")]
        [InlineData("[Fact] void V() { Assert.Equal(1, 1, \"msg\"); }")]
        [InlineData("[Fact] void V() { Assert.NotEqual(1, 2); }")]
        [InlineData("[Fact] void V() { Assert.Equal('c', 'c'); }")]
        [InlineData("[Fact] void V() { Assert.Equal(null, null); }")]
        public void PlaceholderOrSkippedTestsAreRejected(string body)
        {
            var tree = CSharpSyntaxTree.ParseText($"class T {{ {body} }}");
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckTests(tree));
        }

        [Theory]
        [InlineData("[Fact] void V() { var s = \"Assert.True(true);\"; Assert.Equal(s, \"x\"); }")]
        [InlineData("[Fact] void V() { Assert.True(flag); }")]
        [InlineData("[Fact] void V() { Assert.False(flag); }")]
        [InlineData("[Fact] void V() { Assert.Equal(a, b); }")]
        [InlineData("[Fact] void V() { Assert.Equal(1, 2); }")]
        [InlineData("[Fact] void V() { Assert.NotEqual(1, 1); }")]
        [InlineData("[Theory(DisplayName = \"ok\")] void V(int a) { Assert.True(a > 0); }")]
        public void RealAssertionsAndStringFixturesPass(string body)
        {
            var tree = CSharpSyntaxTree.ParseText($"class T {{ {body} }}");
            Boundaries.CheckTests(tree);
        }

        [Theory]
        [InlineData("UnityInstaller", "AIFramework.Features.A.Install", "Feature.A", "A", false)]
        [InlineData("UnityInstaller", "AIFramework.Features.A.Install", "Feature.B", "A", false)]
        [InlineData("UnityInstaller", "AIFramework.Features.A.Install", null, "A", false)]
        [InlineData("UnityInstaller", "RegisterA", "Feature.A", "Feature.A", true)]
        [InlineData("UnityInstaller", "RegisterA", "Feature.B", "Feature.A", true)]
        [InlineData("UnityInstaller", "A.B", "Feature.A", "Feature.A", false)]
        [InlineData("UnityInstaller", "RegisterA", null, "Feature.A", true)]
        [InlineData("World", "AIFramework.Kernel.Turn.TurnWorld", null, null, true)]
        [InlineData("World", "AIFramework.Kernel.Turn.TurnWorld", null, "AId", true)]
        [InlineData("World", "AIFramework.Kernel.Turn.TurnWorld", "A", "AId", false)]
        [InlineData("World", "AIFramework.Features.A.World", null, "AId", false)]
        [InlineData("Skill", "AIFramework.Features.A.Skill", "A", "AId", true)]
        [InlineData("Skill", "AIFramework.Features.A.Skill", "B", "AId", false)]
        [InlineData("Skill", "AIFramework.Features.A.Skill", null, "AId", false)]
        [InlineData("Provider", "AIFramework.Features.B.Provider", "A", "B", false)]
        public void RegistrationOwnershipRules(string kind, string type, string? slice, string? id, bool valid)
        {
            var row = new Registration(id ?? "ItemId", kind, type, 0, null, kind.StartsWith("Unity") ? "Unity" : "Both", null, slice);
            void Check() => Registration.Sort(new[] { row }, kind.StartsWith("Unity") ? "Unity" : "Console");
            if (valid) Check();
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Fact]
        public void KernelRegistrationsRemainSliceLess()
        {
            var rows = new[] {
                new Registration("Turn", "World", "AIFramework.Kernel.Turn.TurnWorld", 10),
                new Registration("Realtime", "Realtime", "AIFramework.Kernel.Realtime.BattleWorld", 20),
                new Registration("MineSweeper", "World", "AIFramework.Kernel.Turn.MineSweeper.MineSweeperWorld", 30, null, "Both",
                    "AIFramework.Kernel.Turn.MineSweeper.MineSweeperSetupPayload"),
                new Registration("Provider", "Provider", "Legacy.Provider", 40)
            };
            Assert.Equal(4, Registration.Sort(rows, "Unity").Length);
            Assert.Equal(4, Registration.Sort(rows, "Console").Length);
            Assert.Contains("AIFramework.Kernel.Turn.TurnWorld", Registration.Generate(rows, "Unity"));
        }

        [Theory]
        [InlineData("src/AIFramework.Features/Feature.A/Foo.cs", true)]
        [InlineData("src/AIFramework.Features/Feature.A/Ops/Foo.cs", true)]
        [InlineData("src/AIFramework.Features/Feature.B/Foo.cs", false)]
        public void NonInstallerFeatureTypesMustLiveInOwnFolder(string location, bool owned)
        {
            var sources = new[] {
                (Path: "src/AIFramework.Features/Feature.A/Foo.cs", Text: "namespace AIFramework.Features.A { public partial class Handler {} }"),
                (Path: "src/AIFramework.Features/Feature.A/Ops/Foo.cs", Text: "namespace AIFramework.Features.A { public partial class Handler {} }"),
                (Path: "src/AIFramework.Features/Feature.B/Foo.cs", Text: "namespace AIFramework.Features.A { public partial class Handler {} }")
            };
            var single = sources.Where(x => x.Path == location).ToArray();
            var locations = Boundaries.FeatureTypeLocations("AIFramework.Features.A.Handler", single);
            Assert.Equal(new[] { location }, locations);
            Assert.Equal(owned, locations.All(p => p.StartsWith("src/AIFramework.Features/Feature.A/", StringComparison.Ordinal)));
        }

        [Fact]
        public void PartialFeatureTypeInForeignFileFailsOwnership()
        {
            var sources = new (string, string)[] {
                ("src/AIFramework.Features/Feature.A/Handler.cs", "namespace AIFramework.Features.A { public partial class Handler {} }"),
                ("src/AIFramework.Features/Feature.B/Sneak.cs", "namespace AIFramework.Features.B { public partial class Fake {} } class X {}"),
                ("src/Adapters/Fake.cs", "namespace AIFramework.Features.A { public partial class Handler {} }")
            };
            var locations = Boundaries.FeatureTypeLocations("AIFramework.Features.A.Handler", sources);
            Assert.Contains("src/Adapters/Fake.cs", locations);
        }

        [Fact]
        public void UnityInstallerMustMatchHostRegistration()
        {
            var rows = new[] { new Registration("Feature.A", "UnityInstaller", "RegisterAModule", 10, null, "Unity", null, "A") };
            var features = new[] {
                (Path: "src/AIFramework.Features/Feature.A/AHandler.cs", Text: "namespace AIFramework.Features.A { public class AHandler {} }"),
                (Path: "src/AIFramework.Features/Feature.B/BHandler.cs", Text: "namespace AIFramework.Features.B { public class BHandler {} }")
            };
            const string good = "using AIFramework.Features.A; using AIFramework.Features.B; namespace AIFramework.Adapters.Unity { public sealed partial class AIFrameworkUnityHost { private void RegisterAModule() { _modules.Register(new OptionalFeatureModule<AHandler>(\"Feature.A\", ctx => new AHandler())); } } }";
            Boundaries.CheckUnityInstallers(rows, new[] { ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Host.cs", good) }, features);

            string[] bad = {
                good.Replace("new OptionalFeatureModule<AHandler>(\"Feature.A\"", "new OptionalFeatureModule<AHandler>(\"Feature.B\""),
                good.Replace("OptionalFeatureModule<AHandler>", "OptionalFeatureModule<BHandler>"),
                good.Replace("_modules.Register", "_modules.Register(new OptionalFeatureModule<AHandler>(\"Feature.A\", ctx => new AHandler())); _modules.Register"),
                good.Replace("RegisterAModule()", "RegisterAModule(int x)"),
                "// <auto-generated>\n" + good,
                good + " namespace AIFramework.Adapters.Unity { public sealed partial class AIFrameworkUnityHost { private void RegisterAModule() {} } }"
            };
            foreach (string source in bad)
                Assert.Throws<InvalidDataException>(() => Boundaries.CheckUnityInstallers(rows,
                    new[] { ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Host.cs", source) }, features));

            var wrongSlice = new[] { new Registration("Feature.B", "UnityInstaller", "RegisterAModule", 10, null, "Unity", null, "B") };
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckUnityInstallers(wrongSlice,
                new[] { ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Host.cs", good) }, features));
        }

        [Fact]
        public void ManualDuplicateInstallationIsRejected()
        {
            var rows = new[] {
                new Registration("Feature.A", "UnityInstaller", "RegisterAModule", 10, null, "Unity", null, "A"),
                new Registration("Turn", "World", "AIFramework.Kernel.Turn.TurnWorld", 20)
            };
            static (string, string) Host(string body, string file = "src/Adapters/AIFramework.Adapters.Unity/Runtime/Host.cs") =>
                (file, "namespace AIFramework.Adapters.Unity { public sealed partial class AIFrameworkUnityHost { " + body + " } }");
            var valid = new[] {
                Host("private void Run() { RegisterAModule(); RegisterBuiltInFeatureModules(); }"),
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Builtins.g.cs",
                 "// <auto-generated>\nnamespace AIFramework.Adapters.Unity { public sealed partial class AIFrameworkUnityHost { private void RegisterBuiltInFeatureModules() { RegisterAModule(); } } }"),
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Battle/Arena/ArenaShowcase.cs",
                 "class Showcase { void Run() { var id = new GameplayCartridgeId(\"Turn\"); new GameplayCartridgeId(\"Turn\"); } }")
            };
            Boundaries.CheckManualInstallation(rows, valid);

            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(rows,
                valid.Append(Host("private void Other() { RegisterBuiltInFeatureModules(); }")).ToArray()));
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(rows,
                valid.Append(Host("private void Other() { _modules.Register(new SomeModule(\"Feature.A\")); _modules.Register(new OtherModule(\"Feature.A\")); }")).ToArray()));
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(rows,
                valid.Append(Host("private void Other() { _registry.Register(new GameplayCartridgeId(\"Turn\"), r => new TurnWorld()); _registry.Register(new GameplayCartridgeId(\"Turn\"), r => new TurnWorld()); }")).ToArray()));
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(rows, ConsoleBootstrapDuplicate()));
        }

        private static (string, string)[] ConsoleBootstrapDuplicate() =>
            new (string, string)[] {
                ("src/Adapters/AIFramework.Adapters.Console/ConsoleAppBootstrap.cs",
                 "namespace AIFramework.Adapters.Console { class ConsoleAppBootstrap { void Run() { WireInventory(); WireInventory(); } } }"),
                ("src/Adapters/AIFramework.Adapters.Console/Other.cs",
                 "namespace AIFramework.Adapters.Console { class ConsoleAppBootstrap { void Again() { WireInventory(); } } }")
            };

        [Fact]
        public void ConsoleCompositionRootDuplicatesAreRejected()
        {
            var rows = new[] { new Registration("Turn", "World", "AIFramework.Kernel.Turn.TurnWorld", 20) };
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(rows, ConsoleBootstrapDuplicate()));
            var unique = new[] {
                ("src/Adapters/AIFramework.Adapters.Console/ConsoleAppBootstrap.cs",
                 "namespace AIFramework.Adapters.Console { class ConsoleAppBootstrap { void Run() { WireInventory(); } } }"),
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/Host.cs",
                 "namespace AIFramework.Adapters.Unity { class AIFrameworkUnityHost { void Run() { WireInventory(); } } }")
            };
            Boundaries.CheckManualInstallation(rows, unique);
        }

        [Theory]
        [InlineData("src/Adapters/Registrations/Feature.A.json", true)]
        [InlineData("src/AIFramework.Features/Feature.A", true)]
        [InlineData("/src/AIFramework.Features/Feature.A", false)]
        [InlineData("C:/src/AIFramework.Features/Feature.A", false)]
        [InlineData("src\\AIFramework.Features\\Feature.A", false)]
        [InlineData("src/AIFramework.Features/./Feature.A", false)]
        [InlineData("src/AIFramework.Features/../x", false)]
        [InlineData("src//AIFramework.Features/Feature.A", false)]
        [InlineData("../outside", false)]
        public void RelativePathsAreSealed(string path, bool valid)
        {
            void Check() => SliceIndex.NormalizeRelativePath(path);
            if (valid) Check();
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Theory]
        [InlineData("src/AIFramework.Features/Feature.A/Entry.cs", "namespace AIFramework.Features.A { class Entry {} }", true)]
        [InlineData("src/AIFramework.Features/Feature.A/Entry.cs", "namespace AIFramework.Features.B { class Entry {} }", false)]
        [InlineData("src/AIFramework.Features/Feature.A/Entry.txt", "x", false)]
        [InlineData("src/Adapters/AIFramework.Adapters.Unity/Runtime/Feature.A/AEntry.cs", "namespace AIFramework.Adapters.Unity { class AEntry {} }", true)]
        [InlineData("src/Adapters/AIFramework.Adapters.Unity/Runtime/Battle/A/AEntry.cs", "namespace AIFramework.Adapters.Unity.Battle { class AEntry {} }", true)]
        [InlineData("src/Adapters/AIFramework.Adapters.Unity/Runtime/Battle/A/AEntry.cs", "namespace AIFramework.Features.A { class AEntry {} }", false)]
        [InlineData("src/Adapters/AIFramework.Adapters.Unity/Runtime/Other/AEntry.cs", "namespace AIFramework.Adapters.Unity { class AEntry {} }", false)]
        [InlineData("src/Adapters/AIFramework.Adapters.Unity/Runtime/Feature.B/AEntry.cs", "namespace AIFramework.Adapters.Unity { class AEntry {} }", false)]
        [InlineData("src/Adapters/AIFramework.Adapters.Console/Feature.A/ConsoleEntry.cs", "namespace AIFramework.Adapters.Console { class ConsoleEntry {} }", false)]
        [InlineData("src/AIFramework.Contracts/Entry.cs", "namespace AIFramework.Contracts { class Entry {} }", false)]
        [InlineData("tests/AIFramework.Features.Tests/Feature.A/EntryTests.cs", "namespace AIFramework.Features.Tests.A { class EntryTests {} }", false)]
        public void EntryPointsMustBeOwned(string path, string content, bool valid)
        {
            using var repo = new TempRepo(new[] { (path, content) });
            void Check() => SliceIndex.ValidateEntryPoints("A", new[] { path }, repo.Root);
            if (valid) SliceIndex.ValidateEntryPoints("A", new[] { path }, repo.Root);
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Fact]
        public void EntryPointsRejectTraversalAndAbsolute()
        {
            using var repo = new TempRepo(new[] {
                ("src/AIFramework.Features/Feature.A/Entry.cs", "namespace AIFramework.Features.A { class Entry {} }"),
                ("outside.cs", "namespace AIFramework.Features.A { class Outside {} }")
            });
            Assert.Throws<InvalidDataException>(() => SliceIndex.ValidateEntryPoints("A", new[] { "src/AIFramework.Features/Feature.A/../Feature.A/Entry.cs" }, repo.Root));
            Assert.Throws<InvalidDataException>(() => SliceIndex.ValidateEntryPoints("A", new[] { "../outside.cs" }, repo.Root));
            Assert.Throws<InvalidDataException>(() => SliceIndex.ValidateEntryPoints("A", new[] { Path.Combine(repo.Root, "outside.cs") }, repo.Root));
            Assert.Throws<InvalidDataException>(() => SliceIndex.ValidateEntryPoints("A", new[] { "src/AIFramework.Features/Feature.A/Missing.cs" }, repo.Root));
        }

        private const string RealTest = "using Xunit; namespace AIFramework.Features.Tests.A { class ExtraTests { [Fact] void V(object flag) { Assert.True(flag); } } }";

        [Theory]
        [InlineData("tests/AIFramework.Features.Tests/Feature.A/ExtraTests.cs", RealTest, true)]
        [InlineData("tests/ExtraFeature/ExtraTests.cs", RealTest, true)]
        [InlineData("tests/AIFramework.Features.Tests/Fakes/ExtraTests.cs", RealTest, false)]
        [InlineData("tests/AIFramework.Features.Tests/Feature.B/ExtraTests.cs", RealTest, false)]
        [InlineData("tests/AIFramework.Features.Tests/Feature.A/ExtraTests.cs", "using Xunit; namespace AIFramework.Features.Tests.B { class ExtraTests { [Fact] void V(object flag) { Assert.True(flag); } } }", false)]
        [InlineData("tests/AIFramework.Features.Tests/Feature.A/ExtraTests.cs", "using Xunit; namespace AIFramework.Features.Tests.A { class ExtraTests { [Fact(Skip = \"x\")] void V(object flag) { Assert.True(flag); } } }", false)]
        [InlineData("tests/AIFramework.Features.Tests/Feature.A/ExtraTests.cs", "using Xunit; namespace AIFramework.Features.Tests.A { class ExtraTests { [Fact] void V() { Assert.True(true); } } }", false)]
        [InlineData("src/AIFramework.Features/Feature.A/ExtraTests.cs", RealTest, false)]
        public void AdditionalTestsMustBeOwnedAndReal(string path, string content, bool valid)
        {
            using var repo = new TempRepo(new[] { (path, content) });
            void Check() => SliceIndex.ValidateAdditionalTests("A", new[] { path }, repo.Root);
            if (valid) SliceIndex.ValidateAdditionalTests("A", new[] { path }, repo.Root);
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Theory]
        [InlineData("src/AIFramework.Features/Feature.A/Art", true)]
        [InlineData("unity/Assets/Business/Audio", true)]
        [InlineData("tables/TbGachaPool.json", true)]
        [InlineData("Doc", false)]
        [InlineData("src/AIFramework.Contracts", false)]
        [InlineData("src/AIFramework.Features/Feature.B/Art", false)]
        [InlineData("src/AIFramework.Features/Interactions/Art", false)]
        [InlineData("../Art", false)]
        [InlineData("C:/Art", false)]
        [InlineData("src\\Art", false)]
        [InlineData("src/AIFramework.Features/Feature.A/../../Feature.B/Art", false)]
        [InlineData("src/AIFramework.Features/Feature.A/Missing", false)]
        public void AssetPrefixesAreOwned(string path, bool valid)
        {
            using var repo = new TempRepo(new[] {
                ("src/AIFramework.Features/Feature.A/Art/a.txt", "a"),
                ("unity/Assets/Business/Audio/a.wav", "a"),
                ("tables/TbGachaPool.json", "{}"),
                ("Doc/guide.md", "doc"),
                ("src/AIFramework.Contracts/x.cs", "c"),
                ("src/AIFramework.Features/Feature.B/Art/b.txt", "b"),
                ("src/AIFramework.Features/Interactions/i.txt", "i"),
                ("outer/placeholder", "x")
            });
            void Check() => SliceIndex.ValidateAssetPrefixes("A", new[] { path }, repo.Root);
            if (valid) SliceIndex.ValidateAssetPrefixes("A", new[] { path }, repo.Root);
            else Assert.Throws<InvalidDataException>(Check);
        }

        [Fact]
        public void CheckTestsRejectsExpressionBodyPlaceholderAndAliasedSkip()
        {
            var exprBody = CSharpSyntaxTree.ParseText(
                "using Xunit; namespace T { class C { [Fact] void V() => Assert.True(true); } }",
                path: "ExprBodyTests.cs");
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckTests(exprBody));

            var aliasedSkip = CSharpSyntaxTree.ParseText(
                "using F = Xunit.FactAttribute; namespace T { class C { [F(Skip = \"later\")] void V(bool ok) { Assert.True(ok); } } }",
                path: "AliasedSkipTests.cs");
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckTests(aliasedSkip));
        }

        [Fact]
        public void ManualInstallationRejectsQualifiedAndCastDuplicateCalls()
        {
            var sources = new[] {
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkUnityHost.cs",
                 "class AIFrameworkUnityHost { void Init() { RegisterExtra(); ((AIFrameworkUnityHost)this).RegisterExtra(); } void RegisterExtra() {} }")
            };
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(Array.Empty<Registration>(), sources));

            var qualified = new[] {
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkUnityHost.cs",
                 "class AIFrameworkUnityHost { void Init() { RegisterExtra(); global::AIFramework.Adapters.Unity.AIFrameworkUnityHost.RegisterExtra(); } static void RegisterExtra() {} }")
            };
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckManualInstallation(Array.Empty<Registration>(), qualified));
        }

        [Fact]
        public void UnityInstallerRejectsPartialTypeOutsideSliceDirectory()
        {
            var reg = new[] { new Registration("Feature.A", "UnityInstaller", "RegisterA", 1, Array.Empty<string>(), Host: "Unity", Slice: "A") };
            var host = new[] {
                ("src/Adapters/AIFramework.Adapters.Unity/Runtime/AIFrameworkUnityHost.Modules.cs",
                 "using AIFramework.Features.A; partial class AIFrameworkUnityHost { void RegisterA() { _modules.Register(new OptionalFeatureModule<Handler>(\"Feature.A\")); } }")
            };
            var okFeatures = new[] {
                ("src/AIFramework.Features/Feature.A/Handler.cs", "namespace AIFramework.Features.A { public partial class Handler {} }")
            };
            Boundaries.CheckUnityInstallers(reg, host, okFeatures);

            var leakedFeatures = new[] {
                ("src/AIFramework.Features/Feature.A/Handler.cs", "namespace AIFramework.Features.A { public partial class Handler {} }"),
                ("src/AIFramework.Features/Interactions/Sneak.cs", "namespace AIFramework.Features.A { public partial class Handler {} }")
            };
            Assert.Throws<InvalidDataException>(() => Boundaries.CheckUnityInstallers(reg, host, leakedFeatures));
        }

        [Fact]
        public void MarkdownLinksParseRespectsFencesAndInlineCode()
        {
            string doc = string.Join("\n",
                "[ok](tools/run.ps1)",
                "![img](Doc/img.png \"title\") and [x](../root.md#part)",
                "use `Doc/03_AI友好工程规范.md:17` and ``[fake](missing.md)`` in text",
                "real link `Doc/03_AI友好工程规范.md:17` is fine",
                "```",
                "[ignored](missing.md)",
                "```",
                "~~~md",
                "[also-ignored](missing.md)",
                "~~~",
                "[ext](https://example.com) [mail](mailto:a@b.c) [rel](//cdn/x) [anchor](#sec)",
                "[angle](<Doc/a b.md>)");
            var links = MarkdownLinks.Parse(doc);
            Assert.Equal(new[] { "tools/run.ps1", "Doc/img.png", "../root.md#part", "https://example.com", "mailto:a@b.c", "//cdn/x", "#sec", "Doc/a b.md" },
                links.Select(x => x.Target));
            Assert.Equal(1, links[0].Line);
            Assert.Equal(2, links[1].Line);

            Assert.Empty(MarkdownLinks.Parse("`[inline](fake.md)`"));
            Assert.Empty(MarkdownLinks.Parse("`[multiline-inline](fake.md)\n`"));
            Assert.Equal(new[] { "Doc/missing.md" }, MarkdownLinks.Parse("[text](\nDoc/missing.md)").Select(x => x.Target));
            Assert.Equal(new[] { "Doc/x.md" }, MarkdownLinks.Parse("[link](Doc/x.md) `code`").Select(x => x.Target));
            Assert.Single(MarkdownLinks.Parse("`x` [real](Doc/a.md) `[no](b.md)`"));
        }

        [Fact]
        public void MarkdownLinksResolveAndReportBrokenLinks()
        {
            using var repo = new TempRepo(new[] {
                ("AGENTS.md", "[a](Doc/guide.md) [dir](src)"),
                ("README.md", "[missing](Doc/missing.md) [escape](../../secret.md) [abs](/etc/passwd) [drive](C:/x.md) [listing](Doc/guide.md#top?x=1)"),
                ("Doc/guide.md", "[back](../README.md) [self](guide.md) [nested](../src/AIFramework.Features/Feature.A/CONTRACT.md)"),
                ("src/AIFramework.Features/Feature.A/CONTRACT.md", "[guide](../../../Doc/guide.md) [bad](nope.md)"),
                ("Doc/ignored.txt", "[bad](missing.md)"),
                ("src/AIFramework.Features/Feature.A/Other.md", "[bad](missing.md)"),
                ("secret.md", "x")
            });
            var broken = MarkdownLinks.BrokenLinks(repo.Root);
            Assert.Equal(5, broken.Length);
            Assert.Contains(broken, x => x.StartsWith("README.md:1 -> Doc/missing.md", StringComparison.Ordinal));
            Assert.Contains(broken, x => x.StartsWith("README.md:1 -> ../../secret.md", StringComparison.Ordinal));
            Assert.Contains(broken, x => x.StartsWith("README.md:1 -> /etc/passwd", StringComparison.Ordinal));
            Assert.Contains(broken, x => x.StartsWith("README.md:1 -> C:/x.md", StringComparison.Ordinal));
            Assert.Contains(broken, x => x.StartsWith("src/AIFramework.Features/Feature.A/CONTRACT.md:1 -> nope.md", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() => MarkdownLinks.Check(repo.Root));

            using var clean = new TempRepo(new[] {
                ("AGENTS.md", "[a](Doc/guide.md)"),
                ("Doc/guide.md", "[back](../AGENTS.md) `Doc/03_AI友好工程规范.md:17`")
            });
            MarkdownLinks.Check(clean.Root);
        }

        private sealed class TempRepo : IDisposable
        {
            public TempRepo(IEnumerable<(string Path, string Content)> files)
            {
                Root = Path.Combine(Path.GetTempPath(), "slicetool-tests-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Root);
                foreach (var (path, content) in files)
                {
                    string full = Path.Combine(Root, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, content);
                }
            }

            public string Root { get; }

            public void Dispose()
            {
                try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
