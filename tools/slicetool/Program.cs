using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using AIFramework.SliceTool;

var options = new JsonSerializerOptions
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    WriteIndented = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
};
try
{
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
