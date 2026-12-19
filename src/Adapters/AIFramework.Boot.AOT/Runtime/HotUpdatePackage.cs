#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AIFramework.Boot.AOT
{
    /// <summary>单个热更程序集的待写入字节负载。</summary>
    public readonly struct HotUpdateAssemblyPayload
    {
        public HotUpdateAssemblyPayload(string assemblyName, byte[] bytes)
        {
            AssemblyName = assemblyName;
            Bytes = bytes;
        }

        public string AssemblyName { get; }

        public byte[] Bytes { get; }
    }

    /// <summary>清单中单个热更程序集的完整性元数据。</summary>
    public sealed class HotUpdateAssemblyEntry
    {
        public HotUpdateAssemblyEntry(string name, string fileName, string sha256, long byteLength)
        {
            Name = name;
            FileName = fileName;
            Sha256 = sha256;
            ByteLength = byteLength;
        }

        public string Name { get; }

        public string FileName { get; }

        public string Sha256 { get; }

        public long ByteLength { get; }
    }

    /// <summary>热更包清单（描述 AOT 补充元数据清单 + 6 个热更程序集的拓扑序与校验信息）。</summary>
    public sealed class HotUpdateBundleManifest
    {
        public HotUpdateBundleManifest(
            string version,
            IReadOnlyList<string> aotAssemblies,
            IReadOnlyList<HotUpdateAssemblyEntry> hotUpdateAssemblies)
        {
            Version = version;
            AotAssemblies = aotAssemblies;
            HotUpdateAssemblies = hotUpdateAssemblies;
        }

        public string Version { get; }

        public IReadOnlyList<string> AotAssemblies { get; }

        public IReadOnlyList<HotUpdateAssemblyEntry> HotUpdateAssemblies { get; }
    }

    /// <summary>已读取并通过完整校验的热更程序集负载。</summary>
    public sealed class LoadedHotUpdateBundle
    {
        public LoadedHotUpdateBundle(
            HotUpdateBundleManifest manifest,
            IReadOnlyList<HotUpdateAssemblyPayload> assemblies)
        {
            Manifest = manifest;
            Assemblies = assemblies;
        }

        public HotUpdateBundleManifest Manifest { get; }

        public IReadOnlyList<HotUpdateAssemblyPayload> Assemblies { get; }
    }

    /// <summary>
    /// 构建管线（Editor/CI）与启动加载器（AOT Runtime）共享的热更包协议与布局规范。
    /// </summary>
    public static class HotUpdatePackage
    {
        /// <summary>默认 YooAsset 资源包名。</summary>
        public const string DefaultPackageName = "DefaultPackage";

        /// <summary>随包或补丁目录名。</summary>
        public const string DirectoryName = "HotUpdate";

        /// <summary>AOT 裁剪补充元数据子目录名。</summary>
        public const string AotDirectoryName = "AOT";

        /// <summary>热更包总清单文件名（JSON）。</summary>
        public const string ManifestFileName = "hotupdate-manifest.json";

        /// <summary>兼容与可读性保留的 AOT 程序集名清单文件。</summary>
        public const string MetadataList = "AotAssemblies.txt";

        /// <summary>热更入口类全名（位于 <c>AIFramework.Adapters.Unity</c>，由 AOT 反射拉起）。</summary>
        public const string EntryTypeName = "AIFramework.Adapters.Unity.HotUpdateEntry";

        /// <summary>热更入口静态异步方法名。</summary>
        public const string EntryMethodName = "StartAsync";

        /// <summary>
        /// 全部热更程序集按拓扑加载顺序排列：
        /// <c>Contracts</c> → <c>Core / Kernel.Turn / Kernel.Realtime / Features</c> → <c>Adapters.Unity</c>。
        /// </summary>
        public static readonly string[] HotUpdateAssemblies =
        {
            "AIFramework.Contracts",
            "AIFramework.Core",
            "AIFramework.Kernel.Turn",
            "AIFramework.Kernel.Realtime",
            "AIFramework.Features",
            "AIFramework.Adapters.Unity"
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>将 6 个热更程序集、AOT 元数据列表与清单写入目标目录。</summary>
        public static HotUpdateBundleManifest WriteBundle(
            string destination,
            string version,
            IReadOnlyList<string> aotAssemblies,
            IReadOnlyList<HotUpdateAssemblyPayload> hotUpdatePayloads)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new ArgumentException("目标目录不能为空。", nameof(destination));
            }

            if (string.IsNullOrWhiteSpace(version))
            {
                throw new ArgumentException("版本号不能为空。", nameof(version));
            }

            if (aotAssemblies == null)
            {
                throw new ArgumentNullException(nameof(aotAssemblies));
            }

            if (hotUpdatePayloads == null)
            {
                throw new ArgumentNullException(nameof(hotUpdatePayloads));
            }

            ValidateCanonicalAssemblyOrder(hotUpdatePayloads.Count, i => hotUpdatePayloads[i].AssemblyName);

            Directory.CreateDirectory(destination);

            var cleanAot = new List<string>(aotAssemblies.Count);
            for (int i = 0; i < aotAssemblies.Count; i++)
            {
                string name = aotAssemblies[i];
                if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name || !name.EndsWith(".dll", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("AOT 元数据清单中的程序集名无效：" + name);
                }

                cleanAot.Add(name);
            }

            var entries = new List<HotUpdateAssemblyEntry>(hotUpdatePayloads.Count);
            for (int i = 0; i < hotUpdatePayloads.Count; i++)
            {
                HotUpdateAssemblyPayload item = hotUpdatePayloads[i];
                if (item.Bytes == null || item.Bytes.Length == 0)
                {
                    throw new InvalidDataException("热更程序集为空：" + item.AssemblyName);
                }

                string fileName = GetAssemblyFileName(item.AssemblyName);
                string sha256 = ComputeSha256(item.Bytes);
                File.WriteAllBytes(Path.Combine(destination, fileName), item.Bytes);
                entries.Add(new HotUpdateAssemblyEntry(item.AssemblyName, fileName, sha256, item.Bytes.Length));
            }

            var manifest = new HotUpdateBundleManifest(version.Trim(), cleanAot, entries);
            File.WriteAllText(Path.Combine(destination, ManifestFileName), SerializeManifest(manifest), Utf8NoBom);
            File.WriteAllLines(Path.Combine(destination, MetadataList), cleanAot, Utf8NoBom);
            return manifest;
        }

        /// <summary>从目录读取 <c>hotupdate-manifest.json</c> 及全部热更程序集字节，逐个校验长度、SHA-256 与拓扑顺序。</summary>
        public static LoadedHotUpdateBundle ReadBundle(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new ArgumentException("目录不能为空。", nameof(directory));
            }

            string manifestPath = Path.Combine(directory, ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                throw new FileNotFoundException("找不到热更清单：" + manifestPath, manifestPath);
            }

            HotUpdateBundleManifest manifest = ParseManifest(File.ReadAllText(manifestPath, Utf8NoBom));
            ValidateCanonicalAssemblyOrder(
                manifest.HotUpdateAssemblies.Count,
                i => manifest.HotUpdateAssemblies[i].Name);

            var assemblies = new List<HotUpdateAssemblyPayload>(manifest.HotUpdateAssemblies.Count);
            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                HotUpdateAssemblyEntry entry = manifest.HotUpdateAssemblies[i];
                string filePath = Path.Combine(directory, entry.FileName);
                if (!File.Exists(filePath))
                {
                    throw new FileNotFoundException("缺少热更程序集文件：" + filePath, filePath);
                }

                byte[] bytes = File.ReadAllBytes(filePath);
                VerifyAssemblyBytes(bytes, entry.Sha256, entry.ByteLength, entry.Name);
                assemblies.Add(new HotUpdateAssemblyPayload(entry.Name, bytes));
            }

            return new LoadedHotUpdateBundle(manifest, assemblies);
        }

        /// <summary>校验热更程序集字节长度与 SHA-256 摘要，不匹配即抛 <see cref="InvalidDataException"/>。</summary>
        public static void VerifyAssemblyBytes(byte[] bytes, string expectedSha256, long expectedLength, string assemblyName)
        {
            if (bytes == null || bytes.Length == 0 || bytes.LongLength != expectedLength)
            {
                throw new InvalidDataException(
                    "热更程序集 '" + assemblyName + "' 字节长度不符：期望 " + expectedLength
                    + "，实际 " + (bytes == null ? 0 : bytes.LongLength) + "。");
            }

            string actualSha256 = ComputeSha256(bytes);
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "热更程序集 '" + assemblyName + "' SHA-256 校验失败：期望 " + expectedSha256
                    + "，实际 " + actualSha256 + "。");
            }
        }

        public static string GetAssemblyFileName(string assemblyName)
        {
            return assemblyName + ".dll.bytes";
        }

        public static string ComputeSha256(byte[] data)
        {
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(data);
                return BitConverter.ToString(hash).Replace("-", string.Empty);
            }
        }

        public static string SerializeManifest(HotUpdateBundleManifest manifest)
        {
            var sb = new StringBuilder(1024);
            sb.Append("{\n");
            sb.Append("  \"version\": \"");
            AppendJsonEscaped(sb, manifest.Version);
            sb.Append("\",\n");

            sb.Append("  \"aotAssemblies\": [");
            if (manifest.AotAssemblies.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < manifest.AotAssemblies.Count; i++)
                {
                    sb.Append("    \"");
                    AppendJsonEscaped(sb, manifest.AotAssemblies[i]);
                    sb.Append('"');
                    if (i + 1 < manifest.AotAssemblies.Count)
                    {
                        sb.Append(',');
                    }

                    sb.Append('\n');
                }

                sb.Append("  ");
            }

            sb.Append("],\n");
            sb.Append("  \"hotUpdateAssemblies\": [\n");
            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                HotUpdateAssemblyEntry entry = manifest.HotUpdateAssemblies[i];
                sb.Append("    {\n");
                sb.Append("      \"name\": \"");
                AppendJsonEscaped(sb, entry.Name);
                sb.Append("\",\n");
                sb.Append("      \"fileName\": \"");
                AppendJsonEscaped(sb, entry.FileName);
                sb.Append("\",\n");
                sb.Append("      \"sha256\": \"");
                AppendJsonEscaped(sb, entry.Sha256);
                sb.Append("\",\n");
                sb.Append("      \"byteLength\": ");
                sb.Append(entry.ByteLength.ToString(CultureInfo.InvariantCulture));
                sb.Append('\n');
                sb.Append("    }");
                if (i + 1 < manifest.HotUpdateAssemblies.Count)
                {
                    sb.Append(',');
                }

                sb.Append('\n');
            }

            sb.Append("  ]\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static HotUpdateBundleManifest ParseManifest(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("hotupdate-manifest.json 为空。");
            }

            var parser = new MinimalJsonReader(json);
            var root = parser.ReadRootObject();

            string version = parser.ReadRequiredString(root, "version");
            var aotRaw = parser.ReadRequiredArray(root, "aotAssemblies");
            var aot = new List<string>(aotRaw.Count);
            for (int i = 0; i < aotRaw.Count; i++)
            {
                if (!(aotRaw[i] is string s) || string.IsNullOrWhiteSpace(s)
                    || Path.GetFileName(s) != s || !s.EndsWith(".dll", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("aotAssemblies 包含无效项。");
                }

                aot.Add(s);
            }

            var hotRaw = parser.ReadRequiredArray(root, "hotUpdateAssemblies");
            var hot = new List<HotUpdateAssemblyEntry>(hotRaw.Count);
            for (int i = 0; i < hotRaw.Count; i++)
            {
                if (!(hotRaw[i] is Dictionary<string, object?> obj))
                {
                    throw new InvalidDataException("hotUpdateAssemblies 条目必须是对象。");
                }

                string name = parser.ReadRequiredString(obj, "name");
                string fileName = parser.ReadRequiredString(obj, "fileName");
                if (fileName != GetAssemblyFileName(name))
                {
                    throw new InvalidDataException("热更程序集文件名不匹配：" + name);
                }
                string sha256 = parser.ReadRequiredString(obj, "sha256");
                long byteLength = parser.ReadRequiredInt64(obj, "byteLength");
                hot.Add(new HotUpdateAssemblyEntry(name, fileName, sha256, byteLength));
            }

            ValidateCanonicalAssemblyOrder(hot.Count, i => hot[i].Name);
            return new HotUpdateBundleManifest(version, aot, hot);
        }

        private static void ValidateCanonicalAssemblyOrder(int count, Func<int, string> getName)
        {
            if (count != HotUpdateAssemblies.Length)
            {
                throw new InvalidDataException(
                    "热更程序集数量不匹配：期望 " + HotUpdateAssemblies.Length + "，实际 " + count + "。");
            }

            for (int i = 0; i < HotUpdateAssemblies.Length; i++)
            {
                string actual = getName(i);
                if (!string.Equals(actual, HotUpdateAssemblies[i], StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "热更程序集拓扑顺序错误：位置 " + i + " 期望 '" + HotUpdateAssemblies[i] + "'，实际 '" + actual + "'。");
                }
            }
        }

        private static void AppendJsonEscaped(StringBuilder sb, string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }
        }

        private sealed class MinimalJsonReader
        {
            private readonly string _text;
            private int _pos;

            public MinimalJsonReader(string text)
            {
                _text = text;
                _pos = 0;
            }

            public Dictionary<string, object?> ReadRootObject()
            {
                SkipWhitespace();
                var obj = ReadObject();
                SkipWhitespace();
                if (_pos != _text.Length)
                {
                    throw new InvalidDataException("清单 JSON 尾部存在多余字符。");
                }

                return obj;
            }

            public string ReadRequiredString(Dictionary<string, object?> obj, string key)
            {
                if (!obj.TryGetValue(key, out object? raw) || !(raw is string s) || string.IsNullOrWhiteSpace(s))
                {
                    throw new InvalidDataException("清单缺少非空字符串字段 '" + key + "'。");
                }

                return s;
            }

            public List<object?> ReadRequiredArray(Dictionary<string, object?> obj, string key)
            {
                if (!obj.TryGetValue(key, out object? raw) || !(raw is List<object?> list))
                {
                    throw new InvalidDataException("清单缺少数组字段 '" + key + "'。");
                }

                return list;
            }

            public long ReadRequiredInt64(Dictionary<string, object?> obj, string key)
            {
                if (!obj.TryGetValue(key, out object? raw) || !(raw is long number) || number <= 0)
                {
                    throw new InvalidDataException("清单缺少正整数字段 '" + key + "'。");
                }

                return number;
            }

            private object? ReadValue()
            {
                SkipWhitespace();
                if (_pos >= _text.Length)
                {
                    throw new InvalidDataException("清单 JSON 意外结束。");
                }

                char c = _text[_pos];
                if (c == '{')
                {
                    return ReadObject();
                }

                if (c == '[')
                {
                    return ReadArray();
                }

                if (c == '"')
                {
                    return ReadString();
                }

                if (c == '-' || (c >= '0' && c <= '9'))
                {
                    return ReadInt64();
                }

                throw new InvalidDataException("清单 JSON 出现未预期字符 '" + c + "'。");
            }

            private Dictionary<string, object?> ReadObject()
            {
                Expect('{');
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                SkipWhitespace();
                if (Peek('}'))
                {
                    _pos++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    string key = ReadString();
                    SkipWhitespace();
                    Expect(':');
                    object? value = ReadValue();
                    dict[key] = value;

                    SkipWhitespace();
                    if (Peek('}'))
                    {
                        _pos++;
                        return dict;
                    }

                    Expect(',');
                }
            }

            private List<object?> ReadArray()
            {
                Expect('[');
                var list = new List<object?>();
                SkipWhitespace();
                if (Peek(']'))
                {
                    _pos++;
                    return list;
                }

                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    if (Peek(']'))
                    {
                        _pos++;
                        return list;
                    }

                    Expect(',');
                }
            }

            private string ReadString()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c == '\\')
                    {
                        if (_pos >= _text.Length)
                        {
                            throw new InvalidDataException("清单 JSON 字符串转义不完整。");
                        }

                        char esc = _text[_pos++];
                        switch (esc)
                        {
                            case '"':
                            case '\\':
                            case '/':
                                sb.Append(esc);
                                break;
                            case 'n':
                                sb.Append('\n');
                                break;
                            case 'r':
                                sb.Append('\r');
                                break;
                            case 't':
                                sb.Append('\t');
                                break;
                            default:
                                throw new InvalidDataException("清单 JSON 不支持的转义字符 '\\" + esc + "'。");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                throw new InvalidDataException("清单 JSON 字符串未闭合。");
            }

            private long ReadInt64()
            {
                int start = _pos;
                if (_text[_pos] == '-')
                {
                    _pos++;
                }

                while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9')
                {
                    _pos++;
                }

                string slice = _text.Substring(start, _pos - start);
                if (!long.TryParse(slice, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
                {
                    throw new InvalidDataException("清单 JSON 整数格式非法：" + slice);
                }

                return value;
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
                {
                    _pos++;
                }
            }

            private bool Peek(char expected)
            {
                return _pos < _text.Length && _text[_pos] == expected;
            }

            private void Expect(char expected)
            {
                if (_pos >= _text.Length || _text[_pos] != expected)
                {
                    throw new InvalidDataException("清单 JSON 语法错误：期望 '" + expected + "'。");
                }

                _pos++;
            }
        }
    }
}
