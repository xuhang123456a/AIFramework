using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using AIFramework.SliceTool;

var options = new JsonSerializerOptions
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
};
try
{
    if (args is ["product-check", "--config", var checkConfig])
    {
        var cfg = ExternalProductGuard.LoadConfig(checkConfig, options, out string repoRoot);
        var report = ExternalProductGuard.Check(repoRoot, cfg, options);
        Console.WriteLine(
            $"外部产品 {report.ProductName} 校验通过：纯逻辑玩法 {report.GameplaySlices.Length} 个 [{string.Join(", ", report.GameplaySlices)}]，" +
            $"表现切片 {report.PresentationSlices.Length} 个 [{string.Join(", ", report.PresentationSlices)}]，注册模块 {report.RegisteredModules} 个。");
        return 0;
    }

    if (args is ["product-generate", "--config", var genConfig])
    {
        var cfg = ExternalProductGuard.LoadConfig(genConfig, options, out string repoRoot);
        var modules = ExternalProductGuard.ReadModuleRegistrations(repoRoot, cfg, options);
        ExternalProductGuard.SyncGeneratedComposition(repoRoot, cfg, modules, write: true);
        Console.WriteLine($"外部产品 {cfg.ProductName} 组合根生成完成：共 {modules.Length} 个模块。");
        return 0;
    }

    if (args is ["product-doctor", "--config", var docConfig])
    {
        var report = ExternalProductScaffolder.Doctor(docConfig, options);
        Console.WriteLine($"=== AIFramework 外部产品体检：{report.ProductName} ===");
        foreach (var item in report.Items)
        {
            string tag = item.Severity switch
            {
                DoctorSeverity.Pass => "PASS",
                DoctorSeverity.Warn => "WARN",
                _ => "FAIL"
            };
            Console.WriteLine($"  [{tag}] {item.Name}：{item.Detail}");
        }

        Console.WriteLine($"汇总：PASS={report.PassCount}, WARN={report.WarnCount}, FAIL={report.FailCount}");
        return report.Passed ? 0 : 1;
    }

    if (args.Length >= 1 && args[0] == "product-init")
    {
        string? dir = null;
        string? name = null;
        string? framework = null;
        bool force = false;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--dir" when i + 1 < args.Length:
                    dir = args[++i];
                    break;
                case "--name" when i + 1 < args.Length:
                    name = args[++i];
                    break;
                case "--framework" when i + 1 < args.Length:
                    framework = args[++i];
                    break;
                case "--force":
                    force = true;
                    break;
                default:
                    throw new ArgumentException("未知参数：" + args[i] + "。用法：product-init --dir <目录> --name <产品名> [--framework <AIFramework根>] [--force]");
            }
        }

        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("用法：product-init --dir <目录> --name <产品名> [--framework <AIFramework根>] [--force]");
        }

        string resolvedFramework = string.IsNullOrWhiteSpace(framework) ? Directory.GetCurrentDirectory() : framework!;
        var initResult = ExternalProductScaffolder.Init(dir!, name!, resolvedFramework, options, force);
        Console.WriteLine($"外部产品 {initResult.ProductName} 脚手架创建完成（{initResult.TargetDirectory}），共生成 {initResult.CreatedFiles.Length} 个文件。");
        return 0;
    }

    if (args.Length >= 1 && args[0] == "sync-analyzer")
    {
        string? target = null;
        string? config = null;
        string? framework = null;
        bool buildRelease = true;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target" when i + 1 < args.Length:
                    target = args[++i];
                    break;
                case "--config" when i + 1 < args.Length:
                    config = args[++i];
                    break;
                case "--framework" when i + 1 < args.Length:
                    framework = args[++i];
                    break;
                case "--no-build":
                    buildRelease = false;
                    break;
                default:
                    throw new ArgumentException("未知参数：" + args[i] + "。用法：sync-analyzer (--target <Unity工程目录> | --config <aiframework.slices.json>) [--framework <AIFramework根>] [--no-build]");
            }
        }

        if (string.IsNullOrWhiteSpace(target) && !string.IsNullOrWhiteSpace(config))
        {
            ExternalProductGuard.LoadConfig(config!, options, out string repoRoot);
            target = Path.Combine(repoRoot, "unity");
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("用法：sync-analyzer (--target <Unity工程目录> | --config <aiframework.slices.json>) [--framework <AIFramework根>] [--no-build]");
        }

        string resolvedFramework = string.IsNullOrWhiteSpace(framework) ? Directory.GetCurrentDirectory() : framework!;
        SyncAnalyzerResult synced = ExternalProductScaffolder.SyncAnalyzer(resolvedFramework, target!, buildRelease);
        Console.WriteLine($"Analyzer DLL 同步完成：{synced.DestinationDll}（{synced.SizeBytes} 字节）。Unity 打开或刷新后由 com.aiframework.boot.editor 自动打标生效。");
        return 0;
    }

    var registrations = Registration.ReadAll(options);
    Registration.Sync(registrations, args is ["generate"]);
    if (args is ["generate"]) return 0;
    var items = SliceIndex.Build(registrations, options);
    if (args is ["check"])
    {
        MarkdownLinks.Check(".");
        Directory.CreateDirectory("artifacts/slices");
        File.WriteAllText("artifacts/slices/index.json", JsonSerializer.Serialize(items, options));
        Console.WriteLine($"切片 {items.Length} 个，注册 {registrations.Length} 项，文档链接有效，Unity / Console 一致。");
    }
    else if (args is ["inspect", _] or ["expand", _])
    {
        string path = Path.GetRelativePath(".", args[1]).Replace('\\', '/');
        if (args[0] == "expand" && path.StartsWith("src/AIFramework.Contracts/") && File.Exists(path))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Contract = path,
                FeatureReferences = items.Where(x => x.Contracts.Contains(path)).Select(x => x.Id),
                Verify = "pwsh tools/verify-all.ps1"
            }, options));
            return 0;
        }
        var item = SliceIndex.Find(items, args[1]);
        var related = items.Where(x => x != item && (item.Consumers.Contains(x.Id) ||
            item.Producers.Contains(x.Id) || x.Contracts.Overlaps(item.Contracts))).Select(x => x.Id);
        // Unknown 只汇总当前切片与直接 CQE 生产/消费者，避免全仓其他切片的占位放大本切片扩圈。
        var unknown = items.Where(x => x == item || item.Consumers.Contains(x.Id) || item.Producers.Contains(x.Id))
            .SelectMany(x => x.Unknown).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Slice = item, ReverseReferences = args[0] == "expand" ? related : null,
            Unknown = unknown
        }, options));
    }
    else throw new ArgumentException("generate | check | inspect <ID/路径/类型> | expand <ID/路径/类型>");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
