#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIFramework.Boot.AOT
{
    /// <summary>热更协议支持的目标平台标识。</summary>
    public static class HotUpdateTarget
    {
        public const string Windows64 = "Windows64";

        public const string AndroidArm64 = "AndroidArm64";

        public static bool IsSupported(string? target)
        {
            return string.Equals(target, Windows64, StringComparison.Ordinal)
                || string.Equals(target, AndroidArm64, StringComparison.Ordinal);
        }
    }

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

    /// <summary>单个 AOT 裁剪补充元数据程序集的待写入字节负载。</summary>
    public readonly struct AotAssemblyPayload
    {
        public AotAssemblyPayload(string fileName, byte[] bytes)
        {
            FileName = fileName;
            Bytes = bytes;
        }

        /// <summary>元数据 DLL 文件名，例如 <c>mscorlib.dll</c>。</summary>
        public string FileName { get; }

        public byte[] Bytes { get; }
    }

    /// <summary>清单中单个 AOT 补充元数据程序集的完整性元数据。</summary>
    public sealed class AotAssemblyEntry
    {
        public AotAssemblyEntry(string name, string fileName, string sha256, long byteLength)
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

    /// <summary>
    /// 热更包清单（协议 v2）：描述母包绑定信息（目标平台、母包 ID、AOT 摘要）、
    /// 母包锚点内嵌的 AOT 补充元数据清单，以及 6 个热更程序集的拓扑序与校验信息。
    /// </summary>
    public sealed class HotUpdateBundleManifest
    {
        public HotUpdateBundleManifest(
            int protocolVersion,
            string target,
            string motherId,
            string version,
            string aotDigest,
            string bundleDigest,
            IReadOnlyList<AotAssemblyEntry> aotAssemblies,
            IReadOnlyList<HotUpdateAssemblyEntry> hotUpdateAssemblies)
        {
            ProtocolVersion = protocolVersion;
            Target = target;
            MotherId = motherId;
            Version = version;
            AotDigest = aotDigest;
            BundleDigest = bundleDigest;
            AotAssemblies = aotAssemblies;
            HotUpdateAssemblies = hotUpdateAssemblies;
        }

        public int ProtocolVersion { get; }

        public string Target { get; }

        public string MotherId { get; }

        public string Version { get; }

        public string AotDigest { get; }

        public string BundleDigest { get; }

        public IReadOnlyList<AotAssemblyEntry> AotAssemblies { get; }

        public IReadOnlyList<HotUpdateAssemblyEntry> HotUpdateAssemblies { get; }

        /// <summary>是否携带母包锚点的 AOT 补充元数据（补丁包为空列表）。</summary>
        public bool IsMotherAnchor
        {
            get { return AotAssemblies.Count > 0; }
        }
    }

    /// <summary>已读取并通过完整校验的热更程序集（及可选 AOT 元数据）负载。</summary>
    public sealed class LoadedHotUpdateBundle
    {
        public LoadedHotUpdateBundle(
            HotUpdateBundleManifest manifest,
            IReadOnlyList<HotUpdateAssemblyPayload> assemblies,
            IReadOnlyList<AotAssemblyPayload>? aotPayloads = null)
        {
            Manifest = manifest;
            Assemblies = assemblies;
            AotPayloads = aotPayloads ?? Array.Empty<AotAssemblyPayload>();
        }

        public HotUpdateBundleManifest Manifest { get; }

        public IReadOnlyList<HotUpdateAssemblyPayload> Assemblies { get; }

        public IReadOnlyList<AotAssemblyPayload> AotPayloads { get; }
    }

    /// <summary>
    /// 构建管线（Editor/CI）与启动加载器（AOT Runtime）共享的热更包协议（v2）与布局规范。
    /// 仅依赖 BCL，构建管线编译进增量热更 DLL 后仍可与脚本一致。
    /// </summary>
    public static class HotUpdatePackage
    {
        /// <summary>当前热更包清单协议版本。</summary>
        public const int ProtocolVersion = 2;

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

        /// <summary>热更入口静态异步方法名约定。</summary>
        public const string EntryMethodName = "StartAsync";

        /// <summary>
        /// AIFramework 基础热更程序集按拓扑加载顺序排列：
        /// <c>Contracts</c> → <c>Core</c> → <c>Adapters.Unity.Core</c>。
        /// 外部产品通过 <see cref="WriteMotherAnchor"/> / <see cref="WritePatchBundle"/> 的
        /// <c>expectedHotUpdateAssemblies</c> 参数声明完整有序热更程序集拓扑。
        /// </summary>
        public static readonly string[] HotUpdateAssemblies =
        {
            "AIFramework.Contracts",
            "AIFramework.Core",
            "AIFramework.Adapters.Unity.Core"
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>
        /// 写入母包锚点（v2）：全部 AOT 补充元数据（<c>AOT/&lt;name&gt;.bytes</c>）、按拓扑顺序排列的热更 DLL、
        /// <c>hotupdate-manifest.json</c> 与 <c>AotAssemblies.txt</c>。
        /// <paramref name="expectedHotUpdateAssemblies"/> 为 <c>null</c> 时按 <see cref="HotUpdateAssemblies"/> 校验；
        /// 外部产品可传入自有有序热更程序集清单。
        /// </summary>
        public static HotUpdateBundleManifest WriteMotherAnchor(
            string destination,
            string target,
            string version,
            IReadOnlyList<AotAssemblyPayload> aotPayloads,
            IReadOnlyList<HotUpdateAssemblyPayload> hotUpdatePayloads,
            string? explicitMotherId = null,
            IReadOnlyList<string>? expectedHotUpdateAssemblies = null)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new ArgumentException("目标目录不能为空。", nameof(destination));
            }

            ValidateTarget(target, nameof(target));
            string cleanVersion = ValidateVersion(version);
            if (aotPayloads == null)
            {
                throw new ArgumentNullException(nameof(aotPayloads));
            }

            if (aotPayloads.Count == 0)
            {
                throw new InvalidDataException("母包锚点必须至少包含一个 AOT 补充元数据程序集。");
            }

            if (hotUpdatePayloads == null)
            {
                throw new ArgumentNullException(nameof(hotUpdatePayloads));
            }

            string? cleanExplicitMotherId = null;
            if (explicitMotherId != null)
            {
                if (string.IsNullOrWhiteSpace(explicitMotherId)
                    || !string.Equals(explicitMotherId, explicitMotherId.Trim(), StringComparison.Ordinal)
                    || !IsSafeToken(explicitMotherId))
                {
                    throw new ArgumentException("显式母包 ID 无效：" + explicitMotherId, nameof(explicitMotherId));
                }

                cleanExplicitMotherId = explicitMotherId;
            }

            // 先完成全部校验，再落盘，避免半写状态。
            IReadOnlyList<string> expectedOrder = ResolveExpectedAssemblyOrder(expectedHotUpdateAssemblies);
            ValidateExpectedAssemblyOrder(expectedOrder, hotUpdatePayloads.Count, i => hotUpdatePayloads[i].AssemblyName);
            var cleanAotPayloads = new List<AotAssemblyPayload>(aotPayloads.Count);
            var seenAotNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < aotPayloads.Count; i++)
            {
                AotAssemblyPayload payload = aotPayloads[i];
                string aotName = ValidateAotFileName(payload.FileName);
                if (!seenAotNames.Add(aotName))
                {
                    throw new InvalidDataException("AOT 补充元数据程序集重复：" + aotName);
                }

                if (payload.Bytes == null || payload.Bytes.Length == 0)
                {
                    throw new InvalidDataException("AOT 补充元数据程序集为空：" + aotName);
                }

                cleanAotPayloads.Add(payload);
            }

            var aotEntries = new List<AotAssemblyEntry>(cleanAotPayloads.Count);
            for (int i = 0; i < cleanAotPayloads.Count; i++)
            {
                AotAssemblyPayload payload = cleanAotPayloads[i];
                aotEntries.Add(new AotAssemblyEntry(
                    payload.FileName,
                    GetAotFileName(payload.FileName),
                    ComputeSha256(payload.Bytes),
                    payload.Bytes.LongLength));
            }

            string aotDigest = ComputeAotDigest(aotEntries);
            string motherId = cleanExplicitMotherId ?? ComputeMotherId(target, aotDigest);
            List<HotUpdateAssemblyEntry> hotEntries = BuildHotUpdateEntries(hotUpdatePayloads);
            string bundleDigest = ComputeBundleDigest(ProtocolVersion, target, motherId, cleanVersion, aotDigest, hotEntries);

            var manifest = new HotUpdateBundleManifest(
                ProtocolVersion,
                target,
                motherId,
                cleanVersion,
                aotDigest,
                bundleDigest,
                aotEntries,
                hotEntries);

            WriteBundleFiles(destination, manifest, cleanAotPayloads, hotUpdatePayloads);
            return manifest;
        }

        /// <summary>
        /// 写入补丁包（v2）：热更 DLL 与清单；清单的 <c>aotAssemblies</c> 为空数组，
        /// 并绑定目标母包 ID 与 AOT 摘要。
        /// </summary>
        public static HotUpdateBundleManifest WritePatchBundle(
            string destination,
            string target,
            string motherId,
            string version,
            string aotDigest,
            IReadOnlyList<HotUpdateAssemblyPayload> hotUpdatePayloads,
            IReadOnlyList<string>? expectedHotUpdateAssemblies = null)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                throw new ArgumentException("目标目录不能为空。", nameof(destination));
            }

            ValidateTarget(target, nameof(target));
            ValidateSafeId(motherId, nameof(motherId), "母包 ID");
            string cleanVersion = ValidateVersion(version);
            ValidateHexDigest(aotDigest, nameof(aotDigest), "AOT 摘要");
            if (hotUpdatePayloads == null)
            {
                throw new ArgumentNullException(nameof(hotUpdatePayloads));
            }

            IReadOnlyList<string> expectedOrder = ResolveExpectedAssemblyOrder(expectedHotUpdateAssemblies);
            ValidateExpectedAssemblyOrder(expectedOrder, hotUpdatePayloads.Count, i => hotUpdatePayloads[i].AssemblyName);
            List<HotUpdateAssemblyEntry> hotEntries = BuildHotUpdateEntries(hotUpdatePayloads);
            string bundleDigest = ComputeBundleDigest(ProtocolVersion, target, motherId, cleanVersion, aotDigest, hotEntries);

            var manifest = new HotUpdateBundleManifest(
                ProtocolVersion,
                target,
                motherId,
                cleanVersion,
                aotDigest,
                bundleDigest,
                Array.Empty<AotAssemblyEntry>(),
                hotEntries);

            WriteBundleFiles(destination, manifest, Array.Empty<AotAssemblyPayload>(), hotUpdatePayloads);
            return manifest;
        }

        /// <summary>
        /// 从目录读取 <c>hotupdate-manifest.json</c> 并完整校验（协议 v2、摘要、6 个热更 DLL）。
        /// <paramref name="readAotPayloads"/> 为 true 时同时读取并校验母包锚点内全部 AOT 元数据与 <c>aotDigest</c>。
        /// </summary>
        public static LoadedHotUpdateBundle ReadBundle(string directory, bool readAotPayloads = false)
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

            HotUpdateBundleManifest manifest = ParseAndValidateManifest(File.ReadAllText(manifestPath, Utf8NoBom));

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

            var aotPayloads = new List<AotAssemblyPayload>();
            if (readAotPayloads)
            {
                if (!manifest.IsMotherAnchor)
                {
                    throw new InvalidDataException("清单不包含母包锚点 AOT 元数据，无法读取 AOT 负载。");
                }

                string aotDirectory = Path.Combine(directory, AotDirectoryName);
                for (int i = 0; i < manifest.AotAssemblies.Count; i++)
                {
                    AotAssemblyEntry entry = manifest.AotAssemblies[i];
                    string filePath = Path.Combine(aotDirectory, entry.FileName);
                    if (!File.Exists(filePath))
                    {
                        throw new FileNotFoundException("缺少 AOT 补充元数据文件：" + filePath, filePath);
                    }

                    byte[] bytes = File.ReadAllBytes(filePath);
                    VerifyAssemblyBytes(bytes, entry.Sha256, entry.ByteLength, entry.Name);
                    aotPayloads.Add(new AotAssemblyPayload(entry.Name, bytes));
                }
            }

            return new LoadedHotUpdateBundle(manifest, assemblies, aotPayloads);
        }

        /// <summary>
        /// 异步读取并校验母包锚点：<c>hotupdate-manifest.json</c>、全部 AOT 元数据字节与全部 6 个内置 DLL。
        /// 相对路径统一以 <c>/</c> 分隔，读取委托需同时兼容 Windows 文件系统与 Android <c>jar:file://</c>。
        /// </summary>
        public static async Task<LoadedHotUpdateBundle> ReadAndVerifyMotherAnchorAsync(
            Func<string, CancellationToken, Task<byte[]>> readRelativeBytes,
            CancellationToken cancellationToken = default)
        {
            if (readRelativeBytes == null)
            {
                throw new ArgumentNullException(nameof(readRelativeBytes));
            }

            cancellationToken.ThrowIfCancellationRequested();

            byte[] manifestBytes = await ReadRelativeAsync(
                readRelativeBytes, DirectoryName + "/" + ManifestFileName, cancellationToken).ConfigureAwait(false);
            HotUpdateBundleManifest manifest = ParseAndValidateManifest(DecodeUtf8(manifestBytes));
            if (!manifest.IsMotherAnchor)
            {
                throw new InvalidDataException("母包锚点清单必须包含至少一个 AOT 补充元数据程序集。");
            }

            var aotPayloads = new List<AotAssemblyPayload>(manifest.AotAssemblies.Count);
            for (int i = 0; i < manifest.AotAssemblies.Count; i++)
            {
                AotAssemblyEntry entry = manifest.AotAssemblies[i];
                byte[] bytes = await ReadRelativeAsync(
                    readRelativeBytes,
                    DirectoryName + "/" + AotDirectoryName + "/" + entry.FileName,
                    cancellationToken).ConfigureAwait(false);
                VerifyAssemblyBytes(bytes, entry.Sha256, entry.ByteLength, entry.Name);
                aotPayloads.Add(new AotAssemblyPayload(entry.Name, bytes));
            }

            List<HotUpdateAssemblyPayload> assemblies = await ReadVerifiedAssembliesAsync(
                manifest, readRelativeBytes, cancellationToken).ConfigureAwait(false);
            return new LoadedHotUpdateBundle(manifest, assemblies, aotPayloads);
        }

        /// <summary>
        /// 异步读取并校验候选补丁：可选发布者数字签名校验 → 读取候选清单 → <see cref="ValidateCandidateAgainstMother"/> →
        /// 读取并校验全部有序热更 DLL。
        /// </summary>
        public static async Task<LoadedHotUpdateBundle> ReadAndVerifyCandidateAsync(
            HotUpdateBundleManifest motherAnchor,
            string expectedPackageVersion,
            Func<string, CancellationToken, Task<byte[]>> readRelativeBytes,
            CancellationToken cancellationToken = default,
            IReadOnlyList<HotUpdateTrustedKey>? trustedPublicKeys = null,
            bool requireSignature = false)
        {
            if (motherAnchor == null)
            {
                throw new ArgumentNullException(nameof(motherAnchor));
            }

            if (readRelativeBytes == null)
            {
                throw new ArgumentNullException(nameof(readRelativeBytes));
            }

            cancellationToken.ThrowIfCancellationRequested();

            byte[] manifestBytes = await ReadRelativeAsync(
                readRelativeBytes, DirectoryName + "/" + ManifestFileName, cancellationToken).ConfigureAwait(false);
            if (requireSignature || (trustedPublicKeys != null && trustedPublicKeys.Count > 0))
            {
                byte[] signatureBytes = await ReadRelativeAsync(
                    readRelativeBytes, DirectoryName + "/" + HotUpdateSignature.SignatureFileName, cancellationToken).ConfigureAwait(false);
                HotUpdateSignature.VerifyManifestBytes(manifestBytes, signatureBytes, trustedPublicKeys);
            }

            HotUpdateBundleManifest candidate = ParseAndValidateManifest(DecodeUtf8(manifestBytes));
            ValidateCandidateAgainstMother(motherAnchor, candidate, expectedPackageVersion);

            List<HotUpdateAssemblyPayload> assemblies = await ReadVerifiedAssembliesAsync(
                candidate, readRelativeBytes, cancellationToken).ConfigureAwait(false);
            return new LoadedHotUpdateBundle(candidate, assemblies);
        }

        /// <summary>
        /// 严格校验候选补丁清单与母包锚点、期望包版本的绑定关系；任一不一致即抛 <see cref="InvalidDataException"/>。
        /// </summary>
        public static void ValidateCandidateAgainstMother(
            HotUpdateBundleManifest motherAnchor,
            HotUpdateBundleManifest candidate,
            string expectedPackageVersion)
        {
            if (motherAnchor == null)
            {
                throw new ArgumentNullException(nameof(motherAnchor));
            }

            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            if (string.IsNullOrWhiteSpace(expectedPackageVersion))
            {
                throw new ArgumentException("期望包版本不能为空。", nameof(expectedPackageVersion));
            }

            if (motherAnchor.ProtocolVersion != ProtocolVersion)
            {
                throw new InvalidDataException("母包锚点协议版本不支持：" + motherAnchor.ProtocolVersion.ToString(CultureInfo.InvariantCulture) + "。");
            }

            ValidateManifestIntegrity(motherAnchor, true, "母包锚点");
            ValidateManifestIntegrity(candidate, false, "候选补丁");
            if (candidate.AotAssemblies == null)
            {
                throw new InvalidDataException("候选补丁清单 aotAssemblies 不能为空引用。");
            }

            if (candidate.IsMotherAnchor)
            {
                throw new InvalidDataException("候选补丁清单不得内嵌 AOT 补充元数据（aotAssemblies 必须为空）。");
            }

            if (!string.Equals(candidate.Target, motherAnchor.Target, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "候选补丁目标平台不兼容：母包 '" + motherAnchor.Target + "'，候选 '" + candidate.Target + "'。");
            }

            if (!string.Equals(candidate.MotherId, motherAnchor.MotherId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "候选补丁母包 ID 不兼容：母包 '" + motherAnchor.MotherId + "'，候选 '" + candidate.MotherId + "'。");
            }

            if (!string.Equals(candidate.AotDigest, motherAnchor.AotDigest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "候选补丁 AOT 摘要不兼容：母包 '" + motherAnchor.AotDigest + "'，候选 '" + candidate.AotDigest + "'。");
            }

            if (!string.Equals(candidate.Version, expectedPackageVersion, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "候选补丁版本不匹配：期望 '" + expectedPackageVersion + "'，实际 '" + candidate.Version + "'。");
            }

            if (candidate.HotUpdateAssemblies.Count != motherAnchor.HotUpdateAssemblies.Count)
            {
                throw new InvalidDataException(
                    "候选补丁热更程序集数量与母包锚点不一致：母包 "
                    + motherAnchor.HotUpdateAssemblies.Count + "，候选 "
                    + candidate.HotUpdateAssemblies.Count + "。");
            }

            for (int i = 0; i < motherAnchor.HotUpdateAssemblies.Count; i++)
            {
                string expectedName = motherAnchor.HotUpdateAssemblies[i].Name;
                string actualName = candidate.HotUpdateAssemblies[i].Name;
                if (!string.Equals(actualName, expectedName, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "候选补丁热更程序集拓扑顺序与母包锚点不一致：位置 " + i
                        + " 期望 '" + expectedName + "'，实际 '" + actualName + "'。");
                }
            }
        }

        /// <summary>校验热更程序集字节长度与 SHA-256 摘要，不匹配即抛 <see cref="InvalidDataException"/>。</summary>
        public static void VerifyAssemblyBytes(byte[] bytes, string expectedSha256, long expectedLength, string assemblyName)
        {
            if (bytes == null || bytes.Length == 0 || bytes.LongLength != expectedLength)
            {
                throw new InvalidDataException(
                    "程序集 '" + assemblyName + "' 字节长度不符：期望 " + expectedLength
                    + "，实际 " + (bytes == null ? 0 : bytes.LongLength) + "。");
            }

            string actualSha256 = ComputeSha256(bytes);
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "程序集 '" + assemblyName + "' SHA-256 校验失败：期望 " + expectedSha256
                    + "，实际 " + actualSha256 + "。");
            }
        }

        public static string GetAssemblyFileName(string assemblyName)
        {
            return assemblyName + ".dll.bytes";
        }

        /// <summary>AOT 补充元数据相对 <c>AOT/</c> 子目录的文件名，例如 <c>mscorlib.dll</c> → <c>mscorlib.dll.bytes</c>。</summary>
        public static string GetAotFileName(string assemblyFileName)
        {
            return assemblyFileName + ".bytes";
        }

        /// <summary>计算 SHA-256，返回 64 位大写十六进制字符串。</summary>
        public static string ComputeSha256(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(data);
                return ToUpperHex(hash);
            }
        }

        /// <summary>
        /// 按 <c>Name</c> Ordinal 排序后拼接 <c>name|byteLength|sha256\n</c> 计算 AOT 摘要（64 位大写十六进制）。
        /// </summary>
        public static string ComputeAotDigest(IReadOnlyList<AotAssemblyEntry> aotAssemblies)
        {
            if (aotAssemblies == null)
            {
                throw new ArgumentNullException(nameof(aotAssemblies));
            }

            if (aotAssemblies.Count == 0)
            {
                throw new InvalidDataException("AOT 程序集清单为空，无法计算 AOT 摘要。");
            }

            var copy = new List<AotAssemblyEntry>(aotAssemblies.Count);
            for (int i = 0; i < aotAssemblies.Count; i++)
            {
                AotAssemblyEntry? entry = aotAssemblies[i];
                if (entry == null)
                {
                    throw new InvalidDataException("AOT 程序集条目不能为空。");
                }

                copy.Add(entry);
            }

            copy.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            var sb = new StringBuilder(copy.Count * 96);
            for (int i = 0; i < copy.Count; i++)
            {
                AotAssemblyEntry entry = copy[i];
                sb.Append(entry.Name);
                sb.Append('|');
                sb.Append(entry.ByteLength.ToString(CultureInfo.InvariantCulture));
                sb.Append('|');
                sb.Append(entry.Sha256);
                sb.Append('\n');
            }

            return ComputeSha256(Utf8NoBom.GetBytes(sb.ToString()));
        }

        /// <summary>计算补丁绑定摘要（64 位大写十六进制）。</summary>
        public static string ComputeBundleDigest(
            int protocolVersion,
            string target,
            string motherId,
            string version,
            string aotDigest,
            IReadOnlyList<HotUpdateAssemblyEntry> hotUpdateAssemblies)
        {
            if (hotUpdateAssemblies == null)
            {
                throw new ArgumentNullException(nameof(hotUpdateAssemblies));
            }

            var sb = new StringBuilder(256);
            sb.Append(protocolVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');
            sb.Append(target);
            sb.Append('\n');
            sb.Append(motherId);
            sb.Append('\n');
            sb.Append(version);
            sb.Append('\n');
            sb.Append(aotDigest);
            sb.Append('\n');
            for (int i = 0; i < hotUpdateAssemblies.Count; i++)
            {
                HotUpdateAssemblyEntry entry = hotUpdateAssemblies[i];
                sb.Append(entry.Name);
                sb.Append('|');
                sb.Append(entry.FileName);
                sb.Append('|');
                sb.Append(entry.ByteLength.ToString(CultureInfo.InvariantCulture));
                sb.Append('|');
                sb.Append(entry.Sha256);
                sb.Append('\n');
            }

            return ComputeSha256(Utf8NoBom.GetBytes(sb.ToString()));
        }

        /// <summary>由目标平台与 AOT 摘要派生母包 ID：<c>mother-&lt;target 小写&gt;-&lt;aotDigest 前 12 位小写&gt;</c>。</summary>
        public static string ComputeMotherId(string target, string aotDigest)
        {
            ValidateTarget(target, nameof(target));
            ValidateHexDigest(aotDigest, nameof(aotDigest), "AOT 摘要");
            return "mother-" + target.ToLowerInvariant() + "-" + aotDigest.Substring(0, 12).ToLowerInvariant();
        }

        public static string SerializeManifest(HotUpdateBundleManifest manifest)
        {
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }

            var sb = new StringBuilder(1024);
            sb.Append("{\n");
            sb.Append("  \"protocolVersion\": ");
            sb.Append(manifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\n");

            sb.Append("  \"target\": \"");
            AppendJsonEscaped(sb, manifest.Target);
            sb.Append("\",\n");

            sb.Append("  \"motherId\": \"");
            AppendJsonEscaped(sb, manifest.MotherId);
            sb.Append("\",\n");

            sb.Append("  \"version\": \"");
            AppendJsonEscaped(sb, manifest.Version);
            sb.Append("\",\n");

            sb.Append("  \"aotDigest\": \"");
            AppendJsonEscaped(sb, manifest.AotDigest);
            sb.Append("\",\n");

            sb.Append("  \"bundleDigest\": \"");
            AppendJsonEscaped(sb, manifest.BundleDigest);
            sb.Append("\",\n");

            sb.Append("  \"aotAssemblies\": [");
            if (manifest.AotAssemblies.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < manifest.AotAssemblies.Count; i++)
                {
                    AotAssemblyEntry entry = manifest.AotAssemblies[i];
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

        /// <summary>
        /// 严格解析并校验母包锚点清单：拒绝缺失字段、非 v2 协议、不支持的 target、路径穿越、
        /// 错误 <c>bundleDigest</c> 或 <c>aotDigest</c>。补丁包清单请经
        /// <see cref="ReadAndVerifyCandidateAsync"/> / <see cref="ValidateCandidateAgainstMother"/> 校验。
        /// </summary>
        public static HotUpdateBundleManifest ParseManifest(string json)
        {
            HotUpdateBundleManifest manifest = ParseManifestCore(json);
            if (!manifest.IsMotherAnchor)
            {
                throw new InvalidDataException("清单 aotAssemblies 不能为空（v2 清单必须携带母包锚点 AOT 元数据）。");
            }

            string expectedAotDigest = ComputeAotDigest(manifest.AotAssemblies);
            if (!string.Equals(expectedAotDigest, manifest.AotDigest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "清单 aotDigest 校验失败：期望 " + expectedAotDigest + "，实际 " + manifest.AotDigest + "。");
            }

            return manifest;
        }

        private static HotUpdateBundleManifest ParseAndValidateManifest(string json)
        {
            HotUpdateBundleManifest manifest = ParseManifestCore(json);
            if (manifest.IsMotherAnchor)
            {
                string expectedAotDigest = ComputeAotDigest(manifest.AotAssemblies);
                if (!string.Equals(expectedAotDigest, manifest.AotDigest, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "清单 aotDigest 校验失败：期望 " + expectedAotDigest + "，实际 " + manifest.AotDigest + "。");
                }
            }

            return manifest;
        }

        private static HotUpdateBundleManifest ParseManifestCore(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("hotupdate-manifest.json 为空。");
            }

            var parser = new MinimalJsonReader(json);
            var root = parser.ReadRootObject();

            long protocolVersion = parser.ReadRequiredInt64(root, "protocolVersion");
            if (protocolVersion != ProtocolVersion)
            {
                throw new InvalidDataException(
                    "不支持的清单协议版本：" + protocolVersion.ToString(CultureInfo.InvariantCulture)
                    + "（仅支持 " + ProtocolVersion.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            string target = parser.ReadRequiredString(root, "target");
            if (!HotUpdateTarget.IsSupported(target))
            {
                throw new InvalidDataException("不支持的目标平台：" + target);
            }

            string motherId = parser.ReadRequiredString(root, "motherId");
            if (!IsSafeToken(motherId))
            {
                throw new InvalidDataException("母包 ID 非法：" + motherId);
            }

            string version = parser.ReadRequiredString(root, "version");
            if (!string.Equals(version, version.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidDataException("清单版本号包含首尾空白。");
            }

            string aotDigest = parser.ReadRequiredString(root, "aotDigest");
            if (!IsHexDigest(aotDigest))
            {
                throw new InvalidDataException("清单 aotDigest 格式非法。");
            }

            List<object?> aotRaw = parser.ReadRequiredArray(root, "aotAssemblies");
            var aot = new List<AotAssemblyEntry>(aotRaw.Count);
            var seenAot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < aotRaw.Count; i++)
            {
                if (!(aotRaw[i] is Dictionary<string, object?> obj))
                {
                    throw new InvalidDataException("aotAssemblies 条目必须是对象。");
                }

                string name = parser.ReadRequiredString(obj, "name");
                if (IsUnsafeFileName(name) || !name.EndsWith(".dll", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("aotAssemblies 包含无效项。");
                }

                string fileName = parser.ReadRequiredString(obj, "fileName");
                if (!string.Equals(fileName, GetAotFileName(name), StringComparison.Ordinal))
                {
                    throw new InvalidDataException("AOT 程序集文件名不匹配：" + name);
                }

                if (!seenAot.Add(name))
                {
                    throw new InvalidDataException("aotAssemblies 包含重复项：" + name);
                }

                string sha256 = parser.ReadRequiredString(obj, "sha256");
                if (!IsHexDigest(sha256))
                {
                    throw new InvalidDataException("aotAssemblies 摘要格式非法：" + name);
                }

                long byteLength = parser.ReadRequiredPositiveInt64(obj, "byteLength");
                aot.Add(new AotAssemblyEntry(name, fileName, sha256, byteLength));
            }

            List<object?> hotRaw = parser.ReadRequiredArray(root, "hotUpdateAssemblies");
            var hot = new List<HotUpdateAssemblyEntry>(hotRaw.Count);
            for (int i = 0; i < hotRaw.Count; i++)
            {
                if (!(hotRaw[i] is Dictionary<string, object?> obj))
                {
                    throw new InvalidDataException("hotUpdateAssemblies 条目必须是对象。");
                }

                string name = parser.ReadRequiredString(obj, "name");
                if (IsUnsafeFileName(name))
                {
                    throw new InvalidDataException("hotUpdateAssemblies 程序集名非法：" + name);
                }

                string fileName = parser.ReadRequiredString(obj, "fileName");
                if (!string.Equals(fileName, GetAssemblyFileName(name), StringComparison.Ordinal)
                    || IsUnsafeFileName(fileName))
                {
                    throw new InvalidDataException("热更程序集文件名不匹配：" + name);
                }

                string sha256 = parser.ReadRequiredString(obj, "sha256");
                if (!IsHexDigest(sha256))
                {
                    throw new InvalidDataException("hotUpdateAssemblies 摘要格式非法：" + name);
                }

                long byteLength = parser.ReadRequiredPositiveInt64(obj, "byteLength");
                hot.Add(new HotUpdateAssemblyEntry(name, fileName, sha256, byteLength));
            }

            ValidateHotUpdateAssemblyList(hot.Count, i => hot[i].Name);

            string bundleDigest = parser.ReadRequiredString(root, "bundleDigest");
            if (!IsHexDigest(bundleDigest))
            {
                throw new InvalidDataException("清单 bundleDigest 格式非法。");
            }

            string expectedBundleDigest = ComputeBundleDigest(
                ProtocolVersion, target, motherId, version, aotDigest, hot);
            if (!string.Equals(expectedBundleDigest, bundleDigest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "清单 bundleDigest 校验失败：期望 " + expectedBundleDigest + "，实际 " + bundleDigest + "。");
            }

            return new HotUpdateBundleManifest(
                ProtocolVersion, target, motherId, version, aotDigest, bundleDigest, aot, hot);
        }

        /// <summary>校验内存中清单对象的结构完整性（不依赖 JSON 文本）。</summary>
        private static void ValidateManifestIntegrity(HotUpdateBundleManifest manifest, bool requireMotherAnchor, string label)
        {
            if (manifest.ProtocolVersion != ProtocolVersion)
            {
                throw new InvalidDataException(
                    label + "协议版本不支持：" + manifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture) + "。");
            }

            if (!HotUpdateTarget.IsSupported(manifest.Target))
            {
                throw new InvalidDataException(label + "目标平台不受支持：" + manifest.Target);
            }

            if (!IsSafeToken(manifest.MotherId))
            {
                throw new InvalidDataException(label + "母包 ID 非法。");
            }

            if (string.IsNullOrWhiteSpace(manifest.Version) || !string.Equals(manifest.Version, manifest.Version.Trim(), StringComparison.Ordinal))
            {
                throw new InvalidDataException(label + "版本号非法。");
            }

            if (!IsHexDigest(manifest.AotDigest) || !IsHexDigest(manifest.BundleDigest))
            {
                throw new InvalidDataException(label + "摘要格式非法。");
            }

            if (manifest.AotAssemblies == null || manifest.HotUpdateAssemblies == null)
            {
                throw new InvalidDataException(label + "程序集清单不能为空引用。");
            }

            if (requireMotherAnchor && manifest.AotAssemblies.Count == 0)
            {
                throw new InvalidDataException(label + "必须包含母包锚点 AOT 补充元数据。");
            }

            if (manifest.AotAssemblies.Count > 0)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < manifest.AotAssemblies.Count; i++)
                {
                    AotAssemblyEntry? entry = manifest.AotAssemblies[i];
                    if (entry == null
                        || IsUnsafeFileName(entry.Name)
                        || !entry.Name.EndsWith(".dll", StringComparison.Ordinal)
                        || !string.Equals(entry.FileName, GetAotFileName(entry.Name), StringComparison.Ordinal)
                        || !seen.Add(entry.Name)
                        || !IsHexDigest(entry.Sha256)
                        || entry.ByteLength <= 0)
                    {
                        throw new InvalidDataException(label + " aotAssemblies 条目无效：" + i.ToString(CultureInfo.InvariantCulture));
                    }
                }

                string expectedAotDigest = ComputeAotDigest(manifest.AotAssemblies);
                if (!string.Equals(expectedAotDigest, manifest.AotDigest, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(label + " aotDigest 与 AOT 程序集元数据不一致。");
                }
            }

            ValidateHotUpdateAssemblyList(manifest.HotUpdateAssemblies.Count, i =>
            {
                HotUpdateAssemblyEntry? entry = manifest.HotUpdateAssemblies[i];
                if (entry == null
                    || IsUnsafeFileName(entry.Name)
                    || IsUnsafeFileName(entry.FileName)
                    || !string.Equals(entry.FileName, GetAssemblyFileName(entry.Name), StringComparison.Ordinal)
                    || !IsHexDigest(entry.Sha256)
                    || entry.ByteLength <= 0)
                {
                    throw new InvalidDataException(label + " hotUpdateAssemblies 条目无效：" + i.ToString(CultureInfo.InvariantCulture));
                }

                return entry.Name;
            });

            string expectedBundleDigest = ComputeBundleDigest(
                manifest.ProtocolVersion,
                manifest.Target,
                manifest.MotherId,
                manifest.Version,
                manifest.AotDigest,
                manifest.HotUpdateAssemblies);
            if (!string.Equals(expectedBundleDigest, manifest.BundleDigest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(label + " bundleDigest 校验失败。");
            }
        }

        private static List<HotUpdateAssemblyEntry> BuildHotUpdateEntries(
            IReadOnlyList<HotUpdateAssemblyPayload> hotUpdatePayloads)
        {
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
                entries.Add(new HotUpdateAssemblyEntry(item.AssemblyName, fileName, sha256, item.Bytes.LongLength));
            }

            return entries;
        }

        private static void WriteBundleFiles(
            string destination,
            HotUpdateBundleManifest manifest,
            IReadOnlyList<AotAssemblyPayload> aotPayloads,
            IReadOnlyList<HotUpdateAssemblyPayload> hotUpdatePayloads)
        {
            Directory.CreateDirectory(destination);

            if (aotPayloads.Count > 0)
            {
                string aotDirectory = Path.Combine(destination, AotDirectoryName);
                Directory.CreateDirectory(aotDirectory);
                for (int i = 0; i < aotPayloads.Count; i++)
                {
                    AotAssemblyPayload payload = aotPayloads[i];
                    File.WriteAllBytes(Path.Combine(aotDirectory, GetAotFileName(payload.FileName)), payload.Bytes);
                }
            }

            for (int i = 0; i < hotUpdatePayloads.Count; i++)
            {
                HotUpdateAssemblyPayload payload = hotUpdatePayloads[i];
                File.WriteAllBytes(
                    Path.Combine(destination, GetAssemblyFileName(payload.AssemblyName)), payload.Bytes);
            }

            File.WriteAllText(Path.Combine(destination, ManifestFileName), SerializeManifest(manifest), Utf8NoBom);

            if (manifest.AotAssemblies.Count > 0)
            {
                string[] names = new string[manifest.AotAssemblies.Count];
                for (int i = 0; i < names.Length; i++)
                {
                    names[i] = manifest.AotAssemblies[i].Name;
                }

                File.WriteAllLines(Path.Combine(destination, MetadataList), names, Utf8NoBom);
            }
        }

        private static async Task<List<HotUpdateAssemblyPayload>> ReadVerifiedAssembliesAsync(
            HotUpdateBundleManifest manifest,
            Func<string, CancellationToken, Task<byte[]>> readRelativeBytes,
            CancellationToken cancellationToken)
        {
            var assemblies = new List<HotUpdateAssemblyPayload>(manifest.HotUpdateAssemblies.Count);
            for (int i = 0; i < manifest.HotUpdateAssemblies.Count; i++)
            {
                HotUpdateAssemblyEntry entry = manifest.HotUpdateAssemblies[i];
                byte[] bytes = await ReadRelativeAsync(
                    readRelativeBytes, DirectoryName + "/" + entry.FileName, cancellationToken).ConfigureAwait(false);
                VerifyAssemblyBytes(bytes, entry.Sha256, entry.ByteLength, entry.Name);
                assemblies.Add(new HotUpdateAssemblyPayload(entry.Name, bytes));
            }

            return assemblies;
        }

        private static Task<byte[]> ReadRelativeAsync(
            Func<string, CancellationToken, Task<byte[]>> readRelativeBytes,
            string relativePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<byte[]> task = readRelativeBytes(relativePath, cancellationToken);
            if (task == null)
            {
                throw new InvalidOperationException("字节读取委托返回了空任务：" + relativePath);
            }

            return task;
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new InvalidDataException("清单文件读取结果为 null。");
            }

            return Encoding.UTF8.GetString(bytes);
        }

        private static string ValidateVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                throw new ArgumentException("版本号不能为空。", nameof(version));
            }

            string trimmed = version.Trim();
            if (trimmed.Length > 64 || !IsSafeToken(trimmed))
            {
                throw new ArgumentException("版本号包含非法字符：" + version, nameof(version));
            }

            return trimmed;
        }

        private static void ValidateTarget(string? target, string paramName)
        {
            if (!HotUpdateTarget.IsSupported(target))
            {
                throw new ArgumentException("不支持的目标平台：" + (target ?? "<null>"), paramName);
            }
        }

        private static void ValidateSafeId(string? value, string paramName, string label)
        {
            if (string.IsNullOrWhiteSpace(value) || value!.Length > 128 || !IsSafeToken(value))
            {
                throw new ArgumentException(label + "非法：" + (value ?? "<null>"), paramName);
            }
        }

        private static bool IsSafeToken(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            if (value!.Length > 128 || value[0] == '.' || value[value.Length - 1] == '.'
                || value.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '-' || c == '_' || c == '.';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsUnsafeFileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name!.Length > 200)
            {
                return true;
            }

            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0
                || name == "." || name == ".." || name.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
        }

        private static string ValidateAotFileName(string? fileName)
        {
            if (IsUnsafeFileName(fileName)
                || !fileName!.EndsWith(".dll", StringComparison.Ordinal)
                || fileName.Length <= ".dll".Length)
            {
                throw new InvalidDataException("AOT 补充元数据程序集文件名无效：" + (fileName ?? "<null>"));
            }

            return fileName;
        }

        private static bool IsHexDigest(string? value)
        {
            if (value == null || value.Length != 64)
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex)
                {
                    return false;
                }
            }

            return true;
        }

        private static void ValidateHexDigest(string? value, string paramName, string label)
        {
            if (!IsHexDigest(value))
            {
                throw new ArgumentException(label + "必须为 64 位十六进制字符串。", paramName);
            }
        }

        private static IReadOnlyList<string> ResolveExpectedAssemblyOrder(IReadOnlyList<string>? expectedHotUpdateAssemblies)
        {
            if (expectedHotUpdateAssemblies == null)
            {
                return HotUpdateAssemblies;
            }

            ValidateHotUpdateAssemblyList(expectedHotUpdateAssemblies.Count, i => expectedHotUpdateAssemblies[i]);
            return expectedHotUpdateAssemblies;
        }

        private static void ValidateHotUpdateAssemblyList(int count, Func<int, string> getName)
        {
            if (count <= 0)
            {
                throw new InvalidDataException("热更程序集清单不能为空。");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                string name = getName(i);
                if (IsUnsafeFileName(name) || !IsSafeToken(name))
                {
                    throw new InvalidDataException("热更程序集名称无效：" + (name ?? "<null>"));
                }

                if (!seen.Add(name))
                {
                    throw new InvalidDataException("热更程序集清单包含重复项：" + name);
                }
            }
        }

        private static void ValidateExpectedAssemblyOrder(IReadOnlyList<string> expected, int count, Func<int, string> getName)
        {
            if (count != expected.Count)
            {
                throw new InvalidDataException(
                    "热更程序集数量不匹配：期望 " + expected.Count + "，实际 " + count + "。");
            }

            for (int i = 0; i < expected.Count; i++)
            {
                string actual = getName(i);
                if (!string.Equals(actual, expected[i], StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "热更程序集拓扑顺序错误：位置 " + i + " 期望 '" + expected[i] + "'，实际 '" + actual + "'。");
                }
            }
        }

        private static string ToUpperHex(byte[] hash)
        {
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("X2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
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
    }

    /// <summary>Boot.AOT 内部使用的极简严格 JSON 读取器（仅支持对象/数组/字符串/整数/布尔/null）。</summary>
    internal sealed class MinimalJsonReader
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
                throw new InvalidDataException("JSON 尾部存在多余字符。");
            }

            return obj;
        }

        public string ReadRequiredString(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || !(raw is string s) || string.IsNullOrWhiteSpace(s))
            {
                throw new InvalidDataException("缺少非空字符串字段 '" + key + "'。");
            }

            return s;
        }

        public List<object?> ReadRequiredArray(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || !(raw is List<object?> list))
            {
                throw new InvalidDataException("缺少数组字段 '" + key + "'。");
            }

            return list;
        }

        public long ReadRequiredInt64(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || !(raw is long number))
            {
                throw new InvalidDataException("缺少整数字段 '" + key + "'。");
            }

            return number;
        }

        public long ReadRequiredPositiveInt64(Dictionary<string, object?> obj, string key)
        {
            long number = ReadRequiredInt64(obj, key);
            if (number <= 0)
            {
                throw new InvalidDataException("字段 '" + key + "' 必须为正整数。");
            }

            return number;
        }

        public long ReadRequiredInt64InRange(Dictionary<string, object?> obj, string key, long min, long max)
        {
            long number = ReadRequiredInt64(obj, key);
            if (number < min || number > max)
            {
                throw new InvalidDataException("字段 '" + key + "' 超出允许范围。");
            }

            return number;
        }

        public bool ReadRequiredBool(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw) || !(raw is bool value))
            {
                throw new InvalidDataException("缺少布尔字段 '" + key + "'。");
            }

            return value;
        }

        private object? ReadValue()
        {
            SkipWhitespace();
            if (_pos >= _text.Length)
            {
                throw new InvalidDataException("JSON 意外结束。");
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

            if (MatchLiteral("true"))
            {
                return true;
            }

            if (MatchLiteral("false"))
            {
                return false;
            }

            if (MatchLiteral("null"))
            {
                return null;
            }

            throw new InvalidDataException("JSON 出现未预期字符 '" + c + "'。");
        }

        private bool MatchLiteral(string literal)
        {
            if (_pos + literal.Length > _text.Length
                || string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
            {
                return false;
            }

            if (_pos + literal.Length < _text.Length)
            {
                char next = _text[_pos + literal.Length];
                if ((next >= 'a' && next <= 'z') || (next >= 'A' && next <= 'Z') || (next >= '0' && next <= '9')
                    || next == '_')
                {
                    return false;
                }
            }

            _pos += literal.Length;
            return true;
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
                if (dict.ContainsKey(key))
                {
                    throw new InvalidDataException("JSON 对象包含重复字段 '" + key + "'。");
                }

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

                if (c < 0x20)
                {
                    throw new InvalidDataException("JSON 字符串包含未转义控制字符。");
                }

                if (c == '\\')
                {
                    if (_pos >= _text.Length)
                    {
                        throw new InvalidDataException("JSON 字符串转义不完整。");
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
                        case 'b':
                            sb.Append('\b');
                            break;
                        case 'f':
                            sb.Append('\f');
                            break;
                        default:
                            throw new InvalidDataException("JSON 不支持的转义字符 '\\" + esc + "'。");
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            throw new InvalidDataException("JSON 字符串未闭合。");
        }

        private long ReadInt64()
        {
            int start = _pos;
            if (_text[_pos] == '-')
            {
                _pos++;
            }

            int digitsStart = _pos;
            while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9')
            {
                _pos++;
            }

            if (_pos == digitsStart)
            {
                throw new InvalidDataException("JSON 整数格式非法。");
            }

            if (_pos < _text.Length && (_text[_pos] == '.' || _text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                throw new InvalidDataException("JSON 不支持浮点数字面量。");
            }

            string slice = _text.Substring(start, _pos - start);
            if (!long.TryParse(slice, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            {
                throw new InvalidDataException("JSON 整数格式非法：" + slice);
            }

            return value;
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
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
                throw new InvalidDataException("JSON 语法错误：期望 '" + expected + "'。");
            }

            _pos++;
        }
    }
}
