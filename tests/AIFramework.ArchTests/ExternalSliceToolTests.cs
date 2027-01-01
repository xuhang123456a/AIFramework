#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIFramework.SliceTool;
using Xunit;

namespace AIFramework.ArchTests
{
    public sealed class ExternalSliceToolTests : IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aifw-external-slicetool-");

        [Fact]
        public void ProductGenerateAndCheck_ValidExternalProduct_SucceedsAndIsOrderIndependent()
        {
            string configPath = CreateValidExternalProduct(withModules: true);
            ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, JsonOptions, out string repoRoot);

            ExternalModuleRegistration[] modules = ExternalProductGuard.ReadModuleRegistrations(repoRoot, cfg, JsonOptions);
            Assert.Equal(new[] { "Alpha", "Beta" }, new[] { modules[0].Id, modules[1].Id });

            string generated1 = ExternalProductGuard.GenerateCompositionSource(cfg.GeneratedComposition!, modules);
            ExternalProductGuard.SyncGeneratedComposition(repoRoot, cfg, modules, write: true);

            // Reverse order input still sorts identically by (Order, Id)
            ExternalProductGuard.SyncGeneratedComposition(repoRoot, cfg, new[] { modules[1], modules[0] }, write: false);
            ExternalCheckReport report = ExternalProductGuard.Check(repoRoot, cfg, JsonOptions);
            Assert.Equal("SampleProduct", report.ProductName);
            Assert.Equal(new[] { "Alpha", "Beta" }, report.GameplaySlices);
            Assert.Equal(new[] { "Alpha", "Beta" }, report.PresentationSlices);
            Assert.Equal(2, report.RegisteredModules);

            // Stale generated file must be rejected by product-check
            string genPath = Path.Combine(repoRoot, cfg.GeneratedComposition!.OutputPath);
            File.WriteAllText(genPath, generated1 + "// hand-tampered\n");
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
        }

        [Fact]
        public void ProductCheck_RejectsEngineOrSiblingLeakInGameplaySlice()
        {
            string configPath = CreateValidExternalProduct(withModules: false);
            ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, JsonOptions, out string repoRoot);

            // 1. noEngineReferences=false rejected
            string alphaAsm = Path.Combine(repoRoot, "unity/Assets/Gameplay/Alpha/Sample.Gameplay.Alpha.asmdef");
            string originalAsm = File.ReadAllText(alphaAsm);
            File.WriteAllText(alphaAsm, originalAsm.Replace("true", "false"));
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            File.WriteAllText(alphaAsm, originalAsm);

            // 2. UnityEngine using in pure gameplay rejected
            string alphaCs = Path.Combine(repoRoot, "unity/Assets/Gameplay/Alpha/AlphaSession.cs");
            string originalCs = File.ReadAllText(alphaCs);
            File.WriteAllText(alphaCs, "using UnityEngine;\n" + originalCs);
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));

            // 3. Sibling gameplay reference rejected
            File.WriteAllText(alphaCs, "using Sample.Gameplay.Beta;\n" + originalCs);
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            File.WriteAllText(alphaCs, originalCs);

            // Restored layout passes again
            ExternalProductGuard.Check(repoRoot, cfg, JsonOptions);
        }

        [Fact]
        public void ProductCheck_RejectsShellLeakPresentationCrossRefAndForbiddenFrameworkPackage()
        {
            string configPath = CreateValidExternalProduct(withModules: false);
            ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, JsonOptions, out string repoRoot);

            // 1. Shell referencing gameplay assembly rejected
            string shellAsm = Path.Combine(repoRoot, "unity/Assets/Product/Shell/Sample.Product.Shell.asmdef");
            string originalShell = File.ReadAllText(shellAsm);
            File.WriteAllText(shellAsm, "{\"name\":\"Sample.Product.Shell\",\"references\":[\"Sample.Gameplay.Alpha\"]}");
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            File.WriteAllText(shellAsm, originalShell);

            // 2. Presentation slice referencing sibling presentation slice rejected
            string presAlpha = Path.Combine(repoRoot, "unity/Assets/Presentation/Alpha/Sample.Presentation.Alpha.asmdef");
            string originalPres = File.ReadAllText(presAlpha);
            File.WriteAllText(presAlpha, "{\"name\":\"Sample.Presentation.Alpha\",\"references\":[\"Sample.Gameplay.Alpha\",\"Sample.Presentation.Beta\"]}");
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            File.WriteAllText(presAlpha, originalPres);

            // 3. Manifest referencing forbidden com.aiframework.features rejected
            string manifest = Path.Combine(repoRoot, "unity/Packages/manifest.json");
            string originalManifest = File.ReadAllText(manifest);
            File.WriteAllText(manifest, "{\"dependencies\":{\"com.aiframework.contracts\":\"file:../c\",\"com.aiframework.features\":\"file:../f\"}}");
            Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            File.WriteAllText(manifest, originalManifest);

            ExternalProductGuard.Check(repoRoot, cfg, JsonOptions);
        }

        [Fact]
        public void ProductInit_CreatesValidSkeleton_ThatImmediatelyPassesCheckAndDoctor()
        {
            string frameworkRoot = LocateFrameworkRoot();
            string targetDir = Path.Combine(_root.FullName, "NewCommercialGame");

            ProductInitResult init = ExternalProductScaffolder.Init(
                targetDir,
                "StarQuest",
                frameworkRoot,
                JsonOptions);

            Assert.Equal("StarQuest", init.ProductName);
            Assert.True(init.CreatedFiles.Length >= 10);

            string configPath = Path.Combine(targetDir, "aiframework.slices.json");
            ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, JsonOptions, out string repoRoot);
            ExternalCheckReport check = ExternalProductGuard.Check(repoRoot, cfg, JsonOptions);
            Assert.Equal(new[] { "Sample" }, check.GameplaySlices);
            Assert.Equal(1, check.RegisteredModules);

            ProductDoctorReport doctor = ExternalProductScaffolder.Doctor(configPath, JsonOptions);
            Assert.True(doctor.Passed, "Fresh product-init skeleton must pass product-doctor with 0 FAILs.");
            Assert.Equal(0, doctor.FailCount);
            Assert.Contains(doctor.Items, i => i.Severity == DoctorSeverity.Warn && i.Name.Contains("Analyzer DLL"));

            // SyncAnalyzer (--no-build uses already compiled DLL) turns Analyzer DLL check from Warn to Pass
            SyncAnalyzerResult synced = ExternalProductScaffolder.SyncAnalyzer(
                frameworkRoot,
                Path.Combine(targetDir, "unity"),
                buildRelease: false);
            Assert.True(File.Exists(synced.DestinationDll));
            Assert.True(synced.SizeBytes > 0);
            ProductDoctorReport afterSync = ExternalProductScaffolder.Doctor(configPath, JsonOptions);
            Assert.Contains(afterSync.Items, i => i.Severity == DoctorSeverity.Pass && i.Name.Contains("Analyzer DLL"));

            // Re-running without --force must refuse to overwrite existing files
            Assert.Throws<IOException>(() =>
                ExternalProductScaffolder.Init(targetDir, "StarQuest", frameworkRoot, JsonOptions, force: false));
        }

        [Fact]
        public void ProductDoctor_FailsOnMissingEditorConfigOrUnwiredAnalyzerCsproj()
        {
            string frameworkRoot = LocateFrameworkRoot();
            string targetDir = Path.Combine(_root.FullName, "BrokenGame");
            ExternalProductScaffolder.Init(targetDir, "BrokenGame", frameworkRoot, JsonOptions);
            string configPath = Path.Combine(targetDir, "aiframework.slices.json");

            // Remove .editorconfig -> doctor must FAIL
            string editorConfig = Path.Combine(targetDir, "unity", ".editorconfig");
            string savedEditorConfig = File.ReadAllText(editorConfig);
            File.Delete(editorConfig);
            ProductDoctorReport report1 = ExternalProductScaffolder.Doctor(configPath, JsonOptions);
            Assert.False(report1.Passed);
            Assert.Contains(report1.Items, i => i.Severity == DoctorSeverity.Fail && i.Name.Contains(".editorconfig"));
            File.WriteAllText(editorConfig, savedEditorConfig);

            // Strip AIFrameworkPureLogic from csproj -> doctor must FAIL
            string csproj = Path.Combine(targetDir, "src", "BrokenGame.Gameplay.Sample.csproj");
            string savedCsproj = File.ReadAllText(csproj);
            File.WriteAllText(csproj, savedCsproj.Replace("<AIFrameworkPureLogic>true</AIFrameworkPureLogic>", ""));
            ProductDoctorReport report2 = ExternalProductScaffolder.Doctor(configPath, JsonOptions);
            Assert.False(report2.Passed);
            Assert.Contains(report2.Items, i => i.Severity == DoctorSeverity.Fail && i.Name.Contains("Analyzer"));
            File.WriteAllText(csproj, savedCsproj);

            // Restored -> PASS
            Assert.True(ExternalProductScaffolder.Doctor(configPath, JsonOptions).Passed);
        }

        [Fact]
        public void Check_ResolvesUnityGuidReferencesAndRejectsCrossSliceViolation()
        {
            string configPath = CreateValidExternalProduct(withModules: false);
            Write("unity/Assets/Presentation/Beta/Sample.Presentation.Beta.asmdef.meta",
                "fileFormatVersion: 2\nguid: 11223344556677889900aabbccddeeff\n");
            // Alpha 表现层试图通过 Unity GUID: 引用偷渡兄弟表现层 Beta
            Write("unity/Assets/Presentation/Alpha/Sample.Presentation.Alpha.asmdef",
                "{\"name\":\"Sample.Presentation.Alpha\",\"references\":[\"Sample.Gameplay.Alpha\",\"AIFramework.Contracts\",\"AIFramework.Core\",\"GUID:11223344556677889900aabbccddeeff\"]}");

            ExternalProductConfig cfg = ExternalProductGuard.LoadConfig(configPath, JsonOptions, out string repoRoot);
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ExternalProductGuard.Check(repoRoot, cfg, JsonOptions));
            Assert.Contains("兄弟表现切片", ex.Message);
        }

        [Fact]
        public void ProductInit_EmitsRealDependenciesSampleModuleAndContractCompliantSession()
        {
            string frameworkRoot = LocateFrameworkRoot();
            string targetDir = Path.Combine(_root.FullName, "FreshGame");
            ExternalProductScaffolder.Init(targetDir, "FreshGame", frameworkRoot, JsonOptions);

            string manifest = File.ReadAllText(Path.Combine(targetDir, "unity", "Packages", "manifest.json"));
            Assert.Contains("com.code-philosophy.hybridclr", manifest);
            Assert.Contains("com.tuyoogame.yooasset", manifest);

            Assert.True(File.Exists(Path.Combine(targetDir, "unity", "Assets", "Presentation", "Sample", "SampleGameModule.cs")));
            Assert.True(File.Exists(Path.Combine(targetDir, "unity", "Assets", "Product", "Composition", "FreshGame.Composition.asmdef")));

            string generated = File.ReadAllText(Path.Combine(targetDir, "unity", "Assets", "Product", "Composition", "FreshGameModules.g.cs"));
            Assert.Contains("new global::FreshGame.Presentation.Sample.SampleGameModule()", generated);
            Assert.DoesNotContain("YooAssetSubpackageLoader", generated);

            string sessionSrc = File.ReadAllText(Path.Combine(targetDir, "unity", "Assets", "Gameplay", "Sample", "SampleSession.cs"));
            Assert.Contains("if (!IsFinished)", sessionSrc);
            Assert.Contains("if (_collected)", sessionSrc);
        }

        private static string LocateFrameworkRoot()
        {
            DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current != null)
            {
                if (File.Exists(Path.Combine(current.FullName, "AIFramework.Pure.sln")))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate AIFramework.Pure.sln from test base directory.");
        }

        private string CreateValidExternalProduct(bool withModules)
        {
            Write("AGENTS.md", "# Sample\nSee [Alpha](unity/Assets/Gameplay/Alpha/CONTRACT.md).\n");
            Write("unity/Packages/manifest.json", "{\"dependencies\":{\"com.aiframework.contracts\":\"file:../c\",\"com.aiframework.adapters.unity.core\":\"file:../u\"}}");
            Write("unity/Assets/Product/Shell/Sample.Product.Shell.asmdef", "{\"name\":\"Sample.Product.Shell\",\"references\":[\"AIFramework.Contracts\",\"AIFramework.Core\"]}");

            foreach (string id in new[] { "Alpha", "Beta" })
            {
                Write($"unity/Assets/Gameplay/{id}/CONTRACT.md", $"# {id}\n");
                Write($"unity/Assets/Gameplay/{id}/Sample.Gameplay.{id}.asmdef",
                    "{\"name\":\"Sample.Gameplay." + id + "\",\"noEngineReferences\":true,\"references\":[\"AIFramework.Contracts\"]}");
                Write($"unity/Assets/Gameplay/{id}/{id}Session.cs",
                    $"namespace Sample.Gameplay.{id} {{ public sealed class {id}Session {{}} }}");

                Write($"unity/Assets/Presentation/{id}/Sample.Presentation.{id}.asmdef",
                    "{\"name\":\"Sample.Presentation." + id + "\",\"references\":[\"Sample.Gameplay." + id + "\",\"AIFramework.Contracts\",\"AIFramework.Core\"]}");
            }

            Write("unity/Assets/Presentation/Shared/Sample.Presentation.Shared.asmdef", "{\"name\":\"Sample.Presentation.Shared\",\"references\":[]}");

            string modulesJson = string.Empty;
            if (withModules)
            {
                Write("registrations/Beta.json", "{\"id\":\"Beta\",\"moduleType\":\"Sample.Presentation.Beta.BetaModule\",\"subpackageName\":\"BetaPkg\",\"catalogAddress\":\"BetaCat\",\"levelCount\":10,\"order\":20}");
                Write("registrations/Alpha.json", "{\"id\":\"Alpha\",\"moduleType\":\"Sample.Presentation.Alpha.AlphaModule\",\"subpackageName\":\"AlphaPkg\",\"catalogAddress\":\"AlphaCat\",\"levelCount\":5,\"order\":10}");
                modulesJson = ",\n"
                    + "  \"modulesRegistrationDir\": \"registrations\",\n"
                    + "  \"generatedComposition\": {\n"
                    + "    \"outputPath\": \"unity/Assets/Product/Composition/SampleModules.g.cs\",\n"
                    + "    \"namespace\": \"Sample.Composition\",\n"
                    + "    \"className\": \"SampleModuleCatalog\"\n"
                    + "  }";
            }

            string configContent = "{\n"
                + "  \"productName\": \"SampleProduct\",\n"
                + "  \"gameplayRoot\": \"unity/Assets/Gameplay\",\n"
                + "  \"presentationRoot\": \"unity/Assets/Presentation\",\n"
                + "  \"sharedPresentationFolders\": [\"Shared\"],\n"
                + "  \"shellAsmdef\": \"unity/Assets/Product/Shell/Sample.Product.Shell.asmdef\",\n"
                + "  \"manifestPath\": \"unity/Packages/manifest.json\",\n"
                + "  \"forbiddenFrameworkPackages\": [\"com.aiframework.features\", \"com.aiframework.kernel.turn\", \"com.aiframework.kernel.realtime\", \"com.aiframework.adapters.unity\"],\n"
                + "  \"requireContractCard\": true,\n"
                + "  \"checkMarkdownLinks\": true,\n"
                + "  \"markdownRoots\": [\"AGENTS.md\"]"
                + modulesJson + "\n"
                + "}\n";
            return Write("aiframework.slices.json", configContent);
        }

        private string Write(string relPath, string content)
        {
            string full = Path.Combine(_root.FullName, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            if (_root.Exists)
            {
                _root.Delete(recursive: true);
            }
        }
    }
}
