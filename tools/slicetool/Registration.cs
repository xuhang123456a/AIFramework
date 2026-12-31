using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIFramework.SliceTool;

public sealed record Registration(string Id, string Kind, string Type, int Order = 0,
    string[]? After = null, string Host = "Both", string? Payload = null, string? Slice = null)
{
    public const string DirectoryName = "src/Adapters/Registrations";
    public static readonly string[] Hosts = { "Unity", "Console" };

    public static Registration[] ReadAll(JsonSerializerOptions options)
    {
        return Directory.GetFiles(DirectoryName, "*.json").Select(path =>
        {
            var item = JsonSerializer.Deserialize<Registration>(File.ReadAllText(path), options);
            if (item == null || item.Id != Path.GetFileNameWithoutExtension(path))
                throw new InvalidDataException($"注册 ID 与文件名不符 {path}");
            if (item.Slice != null && (!Identifier(item.Slice) ||
                !Directory.Exists("src/AIFramework.Features/Feature." + item.Slice)))
                throw new InvalidDataException($"无效切片 {path}");
            ValidateOwnership(item);
            return item;
        }).ToArray();
    }

    private static bool Identifier(string? value) =>
        value != null && Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_]*\z");

    private static bool TypeName(string? value) => value != null && value.Split('.').All(Identifier);

    // 完整 Feature 类型名必须声明所属 Slice；非安装器填写 Slice 时目标类型必须归属该切片。
    private static void ValidateOwnership(Registration r)
    {
        if (r.Kind == "UnityInstaller") return; // 安装入口 Type 是宿主方法名，归属由 Boundaries.CheckUnityInstallers 校验
        string? owner = SliceOf(r.Type);
        if (owner != null && r.Slice != owner)
            throw new InvalidDataException($"注册 {r.Id} 的类型属于切片 {owner}，须声明 Slice={owner}");
        if (r.Slice != null && r.Kind != "UnityInstaller" && owner != r.Slice)
            throw new InvalidDataException($"注册 {r.Id} 声明属于切片 {r.Slice}，但类型 {r.Type} 不属于该切片的 Feature 类型");
    }

    // 完整类型名 AIFramework.Features.<X>.* 归切片 X（拒绝 global:: 前缀与嵌套泛型写法）。
    public static string? SliceOf(string type)
    {
        const string prefix = "AIFramework.Features.";
        if (!type.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string rest = type[prefix.Length..];
        int dot = rest.IndexOf('.');
        if (dot <= 0 || dot == rest.Length - 1) return null;
        string slice = rest[..dot];
        return Identifier(slice) && rest[(dot + 1)..].Split('.').All(Identifier) ? slice : null;
    }

    // After 仅约束同一安装阶段的顺序。先按依赖拓扑，再按 Order 和 ID 消除目录枚举顺序的影响。
    public static Registration[] Sort(IEnumerable<Registration> input, string host)
    {
        var map = new Dictionary<string, Registration>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in input)
        {
            if (!TypeName(r.Id) || !TypeName(r.Type) ||
                r.Host is not ("Both" or "Unity" or "Console") ||
                r.Kind is not ("World" or "Realtime" or "Skill" or "Provider" or "UnityInstaller" or "UnityModule") ||
                (r.Kind.StartsWith("Unity", StringComparison.Ordinal) && r.Host != "Unity") ||
                (r.Payload != null && (r.Kind != "World" || !TypeName(r.Payload))) ||
                (r.Kind == "UnityInstaller" && !Identifier(r.Type)))
                throw new InvalidDataException($"无效注册 {r.Id}");
            ValidateOwnership(r);
            if (!map.TryAdd(r.Id, r)) throw new InvalidDataException($"重复注册 {r.Id}");
        }

        if (host is not ("Unity" or "Console")) throw new InvalidDataException($"无效宿主 {host}");
        if (map.Values.Count(x => x.Kind == "UnityInstaller") !=
            map.Values.Where(x => x.Kind == "UnityInstaller").Select(x => x.Type).Distinct().Count())
            throw new InvalidDataException("同一 Unity 安装入口重复声明");
        var pending = map.Values.Where(r => r.Host == "Both" || r.Host == host)
            .OrderBy(r => r.Order).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        foreach (var item in pending)
        foreach (string dep in item.After ?? Array.Empty<string>())
            if (!pending.Any(x => x.Id == dep && x.Stage == item.Stage))
                throw new InvalidDataException($"{host} {item.Id} 的同阶段依赖缺失 {dep}");

        var done = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Registration>();
        while (pending.Count > 0)
        {
            int index = pending.FindIndex(r => r.After == null || r.After.All(done.Contains));
            if (index < 0)
                throw new InvalidDataException("注册循环 " + string.Join(", ", pending.Select(r => r.Id)));
            var next = pending[index];
            pending.RemoveAt(index);
            result.Add(next);
            done.Add(next.Id);
        }
        return result.ToArray();
    }

    private int Stage => Kind switch { "Skill" => 0, "UnityInstaller" or "UnityModule" => 2, _ => 1 };

    public static string Generate(IEnumerable<Registration> input, string host)
    {
        var rows = Sort(input, host);
        string factory = host == "Unity" ? "UnityKernelFactory" : "DemoKernelFactory";
        string phases = host == "Unity" ? "CreateDefaultPhases" : "DefaultPhases";
        var output = new StringBuilder();
        void Line(string line = "") => output.Append(line).Append('\n');
        Line("// <auto-generated> dotnet run --project tools/slicetool -- generate </auto-generated>");
        Line("#nullable enable");
        Line("using System.Collections.Generic;");
        Line("using AIFramework.Contracts.Gameplay;");
        Line();
        Line($"namespace AIFramework.Adapters.{host}");
        Line("{");
        Line($"    public sealed partial class {factory}");
        Line("    {");
        Line($"        public static IReadOnlyList<ISkillInteractionPhase> {phases}() => new ISkillInteractionPhase[]");
        Line("        {");
        foreach (var r in rows.Where(r => r.Stage == 0))
            Line($"            new global::{r.Type}(),");
        Line("        };");
        Line();
        Line("        private void RegisterBuiltInCartridges()");
        Line("        {");
        foreach (var r in rows.Where(r => r.Stage == 1))
        {
            if (r.Kind == "Provider")
            {
                string variable = $"provider{Array.IndexOf(rows, r)}";
                Line($"            IGameplayCartridgeProvider {variable} = new global::{r.Type}();");
                Line($"            if ({variable}.Id.Value != \"{r.Id}\") throw new System.InvalidOperationException(\"卡带 ID 不匹配 {r.Id}\");");
                Line($"            _registry.Register({variable});");
                continue;
            }
            Line($"            _registry.Register({CartridgeIdExpression(r.Id)}, (in GameplaySessionRequest request) =>");
            Line("            {");
            Line("                var init = request.Init;");
            if (r.Payload != null)
                Line($"                if (request.Payload is global::{r.Payload} setup) return new global::{r.Type}(in init, setup, sessionId: request.SessionId, cartridgeId: request.CartridgeId);");
            Line($"                if (request.Payload != null) throw new System.ArgumentException(\"卡带 {r.Id} 不接受此类型的开局载荷。\", nameof(request));");
            if (r.Kind == "Realtime")
                Line($"                return new global::{r.Type}(in init, _spatial, _phases, sessionId: request.SessionId, cartridgeId: request.CartridgeId);");
            else
                Line($"                return new global::{r.Type}(in init, sessionId: request.SessionId, cartridgeId: request.CartridgeId);");
            Line("            });");
        }
        Line("        }");
        Line("    }");
        if (host == "Unity")
        {
            Line();
            Line("    public sealed partial class AIFrameworkUnityHost");
            Line("    {");
            Line("        private void RegisterBuiltInFeatureModules()");
            Line("        {");
            foreach (var r in rows.Where(r => r.Stage == 2))
            {
                if (r.Kind == "UnityInstaller")
                {
                    Line($"            {r.Type}();");
                    continue;
                }
                string variable = $"module{Array.IndexOf(rows, r)}";
                Line($"            global::AIFramework.Contracts.Modules.IFrameworkModule {variable} = new global::{r.Type}();");
                Line($"            if ({variable}.Name != \"{r.Id}\") throw new System.InvalidOperationException(\"模块 ID 不匹配 {r.Id}\");");
                Line($"            _modules.Register({variable});");
            }
            Line("        }");
            Line("    }");
        }
        Line("}");
        return output.ToString();
    }

    private static string CartridgeIdExpression(string id) =>
        id switch
        {
            "Turn" => "GameplayCartridgeId.Turn",
            "Realtime" => "GameplayCartridgeId.Realtime",
            "MineSweeper" => "GameplayCartridgeId.MineSweeper",
            _ => $"new GameplayCartridgeId(\"{id}\")"
        };

    public static void Sync(Registration[] items, bool write)
    {
        var targets = Hosts.Select(host => (
            Path: $"src/Adapters/AIFramework.Adapters.{host}/" + (host == "Unity" ? "Runtime/" : "") + "Builtins.g.cs",
            Text: Generate(items, host))).ToArray();
        foreach (var target in targets)
        {
            if (File.Exists(target.Path) && File.ReadAllText(target.Path).ReplaceLineEndings("\n") == target.Text)
                continue;
            if (!write) throw new InvalidDataException($"注册代码过期 {target.Path}，运行 dotnet run --project tools/slicetool -- generate");
            File.WriteAllText(target.Path, target.Text);
        }
    }
}
