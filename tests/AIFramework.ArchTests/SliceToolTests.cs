using System;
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
    }
}
