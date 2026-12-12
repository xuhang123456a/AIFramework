using System;
using System.IO;
using System.Text;
using AIFramework.TableGen;
using Xunit;

namespace AIFramework.TableGen.Tests
{
    public sealed class TableCodeGenTests
    {
        [Fact]
        public void GenerateSource_ScalarArraysAndStructArrays_IncludesExpectedReaderTypes()
        {
            string json = @"{
  ""table"": ""TbSample"",
  ""types"": {
    ""Entry"": [
      { ""name"": ""lang"", ""type"": ""int32"" },
      { ""name"": ""text"", ""type"": ""string"" }
    ]
  },
  ""columns"": [
    { ""name"": ""id"", ""type"": ""int32"" },
    { ""name"": ""ratio"", ""type"": ""float32"" },
    { ""name"": ""enabled"", ""type"": ""bool"" },
    { ""name"": ""tags"", ""type"": ""string[]"" },
    { ""name"": ""nums"", ""type"": ""int32[]"" },
    { ""name"": ""entries"", ""type"": ""Entry[]"" }
  ],
  ""rows"": []
}";
            TableData data = TableSchemaReader.Parse(json, "TbSample.json");
            string source = TableCodeGenerator.GenerateSource(data.Schema, "AIFramework.Sample");

            Assert.Contains("namespace AIFramework.Sample", source);
            Assert.Contains("internal readonly struct TbSampleEntryRow", source);
            Assert.Contains("internal readonly struct TbSampleRow", source);
            Assert.Contains("internal static class TbSampleReader", source);
            Assert.Contains("reader.ReadFloat32(\"ratio\")", source);
            Assert.Contains("reader.ReadBool(\"enabled\")", source);
            Assert.Contains("reader.ReadStringArray(\"tags\")", source);
            Assert.Contains("reader.ReadInt32Array(\"nums\")", source);
            Assert.Contains("reader.ReadCount(\"entries\")", source);
        }

        [Fact]
        public void Cli_CheckCodeAgainstRepo_Passes()
        {
            string repoRoot = RepoLayout.FindRoot(AppContext.BaseDirectory)
                ?? throw new InvalidOperationException("无法定位仓库根。");

            var output = new StringWriter();
            var error = new StringWriter();
            int code = TableGenCli.Run(new[] { "--check-code" }, output, error, repoRoot);

            Assert.Equal(TableGenCli.ExitSuccess, code);
            Assert.Contains("--check-code 通过", output.ToString());
        }

        [Fact]
        public void Cli_CheckCode_DetectsDriftAndInvalidManifest()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "aifw-codegen-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string tablesDir = Path.Combine(tempRoot, "tables");
                Directory.CreateDirectory(tablesDir);
                File.WriteAllText(
                    Path.Combine(tablesDir, "TbMini.json"),
                    @"{ ""table"": ""TbMini"", ""columns"": [{ ""name"": ""id"", ""type"": ""int32"" }], ""rows"": [] }",
                    new UTF8Encoding(false));

                string manifestPath = Path.Combine(tempRoot, "manifest.json");
                File.WriteAllText(
                    manifestPath,
                    @"{ ""entries"": [{ ""table"": ""TbMini"", ""outputDir"": ""out"", ""namespace"": ""Demo.Mini"" }] }",
                    new UTF8Encoding(false));

                var output = new StringWriter();
                var error = new StringWriter();
                Assert.Equal(
                    TableGenCli.ExitSuccess,
                    TableGenCli.Run(
                        new[] { "--gen-code", "--tables", tablesDir, "--code-manifest", manifestPath },
                        output,
                        error,
                        tempRoot));

                string generatedPath = Path.Combine(tempRoot, "out", "TbMiniReader.g.cs");
                Assert.True(File.Exists(generatedPath));
                File.AppendAllText(generatedPath, "\n// hand-edited\n", new UTF8Encoding(false));

                int driftCode = TableGenCli.Run(
                    new[] { "--check-code", "--tables", tablesDir, "--code-manifest", manifestPath },
                    new StringWriter(),
                    new StringWriter(),
                    tempRoot);
                Assert.Equal(TableGenCli.ExitDrift, driftCode);

                // 缺表映射应返回 ExitInvalidTable
                File.WriteAllText(manifestPath, @"{ ""entries"": [] }", new UTF8Encoding(false));
                int invalidCode = TableGenCli.Run(
                    new[] { "--check-code", "--tables", tablesDir, "--code-manifest", manifestPath },
                    new StringWriter(),
                    new StringWriter(),
                    tempRoot);
                Assert.Equal(TableGenCli.ExitInvalidTable, invalidCode);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }
    }
}
