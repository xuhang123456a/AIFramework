#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Boot.AOT;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class HotUpdatePackageTests : IDisposable
    {
        private const string PackageVersion = "1.2.3";
        private const string PatchVersion = "1.2.4";

        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aifw-hot-update-tests-");
        private readonly string _motherDir;
        private readonly string _patchDir;

        public HotUpdatePackageTests()
        {
            _motherDir = Path.Combine(_root.FullName, "mother");
            _patchDir = Path.Combine(_root.FullName, "patch");
        }

        [Fact]
        public void MotherAnchor_RoundTripsWithAotPayloadsAndDigest()
        {
            AotAssemblyPayload[] aot = BuildAotPayloads();
            HotUpdateAssemblyPayload[] hot = BuildCanonicalPayloads(1);

            HotUpdateBundleManifest written = HotUpdatePackage.WriteMotherAnchor(
                _motherDir,
                HotUpdateTarget.AndroidArm64,
                PackageVersion,
                aot,
                hot);

            Assert.Equal(HotUpdatePackage.ProtocolVersion, written.ProtocolVersion);
            Assert.Equal(2, HotUpdatePackage.ProtocolVersion);
            Assert.Equal(HotUpdateTarget.AndroidArm64, written.Target);
            Assert.Equal(PackageVersion, written.Version);
            Assert.True(written.IsMotherAnchor);
            Assert.Equal(3, written.AotAssemblies.Count);
            Assert.Equal(HotUpdatePackage.HotUpdateAssemblies.Length, written.HotUpdateAssemblies.Count);
            Assert.Matches("^mother-androidarm64-[0-9a-f]{12}$", written.MotherId);
            Assert.Equal(HotUpdatePackage.ComputeMotherId(HotUpdateTarget.AndroidArm64, written.AotDigest), written.MotherId);
            Assert.Equal(64, written.AotDigest.Length);
            Assert.Equal(64, written.BundleDigest.Length);

            Assert.True(File.Exists(Path.Combine(_motherDir, HotUpdatePackage.ManifestFileName)));
            foreach (AotAssemblyPayload payload in aot)
            {
                string aotPath = Path.Combine(_motherDir, HotUpdatePackage.AotDirectoryName, HotUpdatePackage.GetAotFileName(payload.FileName));
                Assert.Equal(payload.Bytes, File.ReadAllBytes(aotPath));
            }

            string metadataListPath = Path.Combine(_motherDir, HotUpdatePackage.MetadataList);
            Assert.True(File.Exists(metadataListPath));
            Assert.Equal(new[] { "mscorlib.dll", "System.dll", "System.Core.dll" }, File.ReadAllLines(metadataListPath));

            LoadedHotUpdateBundle loaded = HotUpdatePackage.ReadBundle(_motherDir, readAotPayloads: true);
            Assert.True(loaded.Manifest.IsMotherAnchor);
            Assert.Equal(written.MotherId, loaded.Manifest.MotherId);
            Assert.Equal(written.AotDigest, loaded.Manifest.AotDigest);
            Assert.Equal(written.BundleDigest, loaded.Manifest.BundleDigest);
            Assert.Equal(3, loaded.AotPayloads.Count);
            foreach (AotAssemblyPayload payload in aot)
            {
                AotAssemblyPayload actual = Assert.Single(loaded.AotPayloads, p => p.FileName == payload.FileName);
                Assert.Equal(payload.Bytes, actual.Bytes);
            }

            AssertAssembliesEqual(hot, loaded.Assemblies);
        }

        [Fact]
        public void PatchBundle_RoundTripsWithoutAotPayloads()
        {
            AotAssemblyPayload[] aot = BuildAotPayloads();
            HotUpdateBundleManifest mother = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, aot, BuildCanonicalPayloads(1));
            HotUpdateAssemblyPayload[] patchPayloads = BuildCanonicalPayloads(2);

            HotUpdateBundleManifest patch = HotUpdatePackage.WritePatchBundle(
                _patchDir,
                HotUpdateTarget.Windows64,
                mother.MotherId,
                PatchVersion,
                mother.AotDigest,
                patchPayloads);

            Assert.Equal(HotUpdatePackage.ProtocolVersion, patch.ProtocolVersion);
            Assert.False(patch.IsMotherAnchor);
            Assert.Empty(patch.AotAssemblies);
            Assert.Equal(mother.MotherId, patch.MotherId);
            Assert.Equal(mother.AotDigest, patch.AotDigest);
            Assert.Equal(PatchVersion, patch.Version);
            Assert.False(Directory.Exists(Path.Combine(_patchDir, HotUpdatePackage.AotDirectoryName)));
            Assert.False(File.Exists(Path.Combine(_patchDir, HotUpdatePackage.MetadataList)));

            LoadedHotUpdateBundle loaded = HotUpdatePackage.ReadBundle(_patchDir);
            Assert.False(loaded.Manifest.IsMotherAnchor);
            Assert.Empty(loaded.AotPayloads);
            AssertAssembliesEqual(patchPayloads, loaded.Assemblies);

            // 补丁包不含 AOT 负载，要求读取 AOT 时必须拒绝。
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_patchDir, readAotPayloads: true));
            // ParseManifest 只接受带 AOT 锚点的 v2 清单。
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ParseManifest(File.ReadAllText(Path.Combine(_patchDir, HotUpdatePackage.ManifestFileName))));
        }

        [Fact]
        public void WriteMotherAnchor_HonorsExplicitMotherIdAndRejectsInvalidId()
        {
            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1), "mother-custom-01");
            Assert.Equal("mother-custom-01", manifest.MotherId);
            Assert.Equal("mother-custom-01", HotUpdatePackage.ReadBundle(_motherDir).Manifest.MotherId);

            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WriteMotherAnchor(
                Path.Combine(_root.FullName, "bad"), HotUpdateTarget.Windows64, PackageVersion,
                BuildAotPayloads(), BuildCanonicalPayloads(1), "../escape"));
        }

        [Fact]
        public void MotherAnchor_RejectsInvalidInputs()
        {
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, Array.Empty<AotAssemblyPayload>(), BuildCanonicalPayloads(1)));

            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, "Linux64", PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1)));

            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, "windows64", PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1)));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion,
                new[] { new AotAssemblyPayload("mscorlib.dll", new byte[] { 1 }), new AotAssemblyPayload("mscorlib.dll", new byte[] { 2 }) },
                BuildCanonicalPayloads(1)));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion,
                new[] { new AotAssemblyPayload("../mscorlib.dll", new byte[] { 1 }) },
                BuildCanonicalPayloads(1)));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion,
                new[] { new AotAssemblyPayload("AOT/mscorlib.dll", new byte[] { 1 }) },
                BuildCanonicalPayloads(1)));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion,
                new[] { new AotAssemblyPayload("mscorlib.txt", new byte[] { 1 }) },
                BuildCanonicalPayloads(1)));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion,
                new[] { new AotAssemblyPayload("mscorlib.dll", Array.Empty<byte>()) },
                BuildCanonicalPayloads(1)));

            HotUpdateAssemblyPayload[] reversed = BuildCanonicalPayloads(1);
            Array.Reverse(reversed);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), reversed));

            HotUpdateAssemblyPayload[] emptyPayload = BuildCanonicalPayloads(1);
            emptyPayload[2] = new HotUpdateAssemblyPayload(emptyPayload[2].AssemblyName, Array.Empty<byte>());
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), emptyPayload));

            // 校验失败不得留下半写目录。
            Assert.False(Directory.Exists(_motherDir));
        }

        [Fact]
        public void WritePatchBundle_RejectsInvalidInputs()
        {
            string digest = new string('A', 64);
            string validMotherId = HotUpdatePackage.ComputeMotherId(HotUpdateTarget.Windows64, digest);

            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, validMotherId, PatchVersion, "ABC", BuildCanonicalPayloads(2)));
            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, validMotherId, PatchVersion, new string('Z', 64), BuildCanonicalPayloads(2)));
            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, validMotherId, " ", digest, BuildCanonicalPayloads(2)));
            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, "iOS", validMotherId, PatchVersion, digest, BuildCanonicalPayloads(2)));
            Assert.Throws<ArgumentException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, "", PatchVersion, digest, BuildCanonicalPayloads(2)));

            HotUpdateAssemblyPayload[] reversed = BuildCanonicalPayloads(2);
            Array.Reverse(reversed);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, validMotherId, PatchVersion, digest, reversed));
            Assert.False(Directory.Exists(_patchDir));
        }

        [Fact]
        public void ComputeDigests_AreDeterministicAndOrderIndependent()
        {
            AotAssemblyPayload[] aot = BuildAotPayloads();
            HotUpdateBundleManifest written = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, aot, BuildCanonicalPayloads(1));

            // AOT 摘要：按 Name Ordinal 排序后拼接 name|byteLength|sha256\n。
            List<AotAssemblyEntry> reversed = written.AotAssemblies.Reverse().ToList();
            Assert.Equal(written.AotDigest, HotUpdatePackage.ComputeAotDigest(reversed));
            string expectedPayload = string.Concat(aot
                .OrderBy(p => p.FileName, StringComparer.Ordinal)
                .Select(p => p.FileName + "|" + p.Bytes.LongLength + "|" + HotUpdatePackage.ComputeSha256(p.Bytes) + "\n"));
            Assert.Equal(HotUpdatePackage.ComputeSha256(Encoding.UTF8.GetBytes(expectedPayload)), written.AotDigest);

            Assert.Equal("039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81", HotUpdatePackage.ComputeSha256(new byte[] { 1, 2, 3 }));

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ComputeAotDigest(Array.Empty<AotAssemblyEntry>()));
            Assert.Equal(
                HotUpdatePackage.ComputeMotherId(HotUpdateTarget.Windows64, written.AotDigest),
                "mother-windows64-" + written.AotDigest.Substring(0, 12).ToLowerInvariant());

            // 内容变化必须改变 AOT 摘要与母包 ID。
            var changedAot = new[]
            {
                new AotAssemblyPayload("mscorlib.dll", new byte[] { 1, 2, 3, 4 }),
                BuildAotPayloads()[1],
                BuildAotPayloads()[2]
            };
            HotUpdateBundleManifest changed = HotUpdatePackage.WriteMotherAnchor(
                Path.Combine(_root.FullName, "mother2"), HotUpdateTarget.Windows64, PackageVersion, changedAot, BuildCanonicalPayloads(1));
            Assert.NotEqual(written.AotDigest, changed.AotDigest);
            Assert.NotEqual(written.MotherId, changed.MotherId);
        }

        [Fact]
        public void ValidateCandidateAgainstMother_AcceptsOnlyCompatibleCandidates()
        {
            HotUpdateBundleManifest mother = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.AndroidArm64, PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1));
            HotUpdateAssemblyPayload[] patchPayloads = BuildCanonicalPayloads(2);
            HotUpdateBundleManifest candidate = HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.AndroidArm64, mother.MotherId, PatchVersion, mother.AotDigest, patchPayloads);

            HotUpdatePackage.ValidateCandidateAgainstMother(mother, candidate, PatchVersion);

            // 版本不一致
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, candidate, "1.2.5"));

            // 目标平台不一致
            HotUpdateBundleManifest wrongTarget = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "p-wrong-target"), HotUpdateTarget.Windows64, mother.MotherId, PatchVersion, mother.AotDigest, patchPayloads);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, wrongTarget, PatchVersion));

            // MotherId 不一致（同平台同摘要，但绑定到另一母包）
            HotUpdateBundleManifest wrongMother = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "p-wrong-mother"), HotUpdateTarget.AndroidArm64, "mother-other-000000000000", PatchVersion, mother.AotDigest, patchPayloads);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, wrongMother, PatchVersion));

            // AotDigest 不一致
            string otherDigest = new string('B', 64);
            HotUpdateBundleManifest wrongAot = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "p-wrong-aot"), HotUpdateTarget.AndroidArm64, mother.MotherId, PatchVersion, otherDigest, patchPayloads);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, wrongAot, PatchVersion));

            // 候选不得携带 AOT 补充元数据
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, mother, PackageVersion));

            // ProtocolVersion 不一致（未校验摘要的原样篡改对象）
            HotUpdateBundleManifest wrongProtocol = WithProtocolVersion(candidate, 1);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, wrongProtocol, PatchVersion));

            // BundleDigest 不一致
            // 另一份合法补丁（内容不同，Version 与 BundleDigest 均不同）
            HotUpdateBundleManifest otherPatch = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "p-other-bundle"), HotUpdateTarget.AndroidArm64, mother.MotherId, "1.2.5", mother.AotDigest, BuildCanonicalPayloads(3));
            Assert.NotEqual(candidate.BundleDigest, otherPatch.BundleDigest);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, otherPatch, PatchVersion));
            // 只改 bundleDigest 字段（其余绑定信息不变）也必须拒绝
            HotUpdateBundleManifest flippedBundleDigest = WithBundleDigest(
                candidate, FlipHex(candidate.BundleDigest));
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, flippedBundleDigest, PatchVersion));
            HotUpdateBundleManifest flippedAotDigest = WithAotDigest(
                candidate, FlipHex(candidate.AotDigest));
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, flippedAotDigest, PatchVersion));

            // 热更 DLL 拓扑序错误
            HotUpdateAssemblyEntry[] reversedEntries = candidate.HotUpdateAssemblies.Reverse().ToArray();
            var wrongOrder = new HotUpdateBundleManifest(
                candidate.ProtocolVersion,
                candidate.Target,
                candidate.MotherId,
                candidate.Version,
                candidate.AotDigest,
                candidate.BundleDigest,
                candidate.AotAssemblies,
                reversedEntries);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, wrongOrder, PatchVersion));
        }

        [Theory]
        [InlineData("AIFramework.Core.dll.bytes", "AIFramework.Contracts.dll.bytes")]
        [InlineData("mscorlib.dll.bytes", "../mscorlib.dll.bytes")]
        [InlineData("mscorlib.dll", "../mscorlib.dll")]
        [InlineData("mscorlib.dll", "mscorlib.txt")]
        [InlineData("\"target\": \"Windows64\"", "\"target\": \"Linux64\"")]
        [InlineData("\"protocolVersion\": 2", "\"protocolVersion\": 1")]
        [InlineData("\"protocolVersion\": 2", "\"protocolVersion\": 3")]
        public void ParseManifest_RejectsTamperedOrUnsupportedFields(string original, string replacement)
        {
            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1));
            string json = HotUpdatePackage.SerializeManifest(manifest);
            Assert.Contains(original, json);
            string tampered = json.Replace(original, replacement);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(tampered));
        }

        [Fact]
        public void ParseManifest_RejectsMissingFieldsWrongDigestsAndPathTraversal()
        {
            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1));
            string json = HotUpdatePackage.SerializeManifest(manifest);
            HotUpdateBundleManifest parsed = HotUpdatePackage.ParseManifest(json);
            Assert.Equal(manifest.MotherId, parsed.MotherId);
            Assert.Equal(manifest.BundleDigest, parsed.BundleDigest);
            Assert.Equal(manifest.AotDigest, parsed.AotDigest);

            // 缺字段
            foreach (string field in new[] { "protocolVersion", "target", "motherId", "version", "aotDigest", "bundleDigest", "aotAssemblies", "hotUpdateAssemblies" })
            {
                var lines = json.Split('\n').Where(l => !l.Contains("\"" + field + "\"", StringComparison.Ordinal));
                string without = string.Join("\n", lines);
                Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(without));
            }

            // aotDigest 篡改
            string badAot = json.Replace(manifest.AotDigest, FlipHex(manifest.AotDigest));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(badAot));

            // bundleDigest 篡改
            string badBundle = json.Replace(manifest.BundleDigest, FlipHex(manifest.BundleDigest));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(badBundle));

            // aotAssemblies 为空
            string noAot = SerializeManifestWithEmptyAot(manifest);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(noAot));

            // 路径穿越 / 非法程序集名
            string traversal = json.Replace("\"name\": \"AIFramework.Core\"", "\"name\": \"../AIFramework.Core\"");
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(traversal));
            string traversalFile = json.Replace("\"fileName\": \"mscorlib.dll.bytes\"", "\"fileName\": \"AOT\\\\..\\\\mscorlib.dll.bytes\"");
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(traversalFile));

            // 非对象 / 语法错误
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest("[]"));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest("{"));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(json + "{}"));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(string.Empty));
        }

        [Fact]
        public void ReadBundle_RejectsTamperedTruncatedOrMissingFiles()
        {
            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.ReadBundle(_motherDir));

            HotUpdateBundleManifest manifest = HotUpdatePackage.WriteMotherAnchor(
                _motherDir, HotUpdateTarget.Windows64, PackageVersion, BuildAotPayloads(), BuildCanonicalPayloads(1));
            HotUpdatePackage.ReadBundle(_motherDir, readAotPayloads: true);

            // 热更 DLL 篡改（同长度）
            string corePath = Path.Combine(_motherDir, HotUpdatePackage.GetAssemblyFileName("AIFramework.Core"));
            byte[] original = File.ReadAllBytes(corePath);
            byte[] tampered = (byte[])original.Clone();
            tampered[0] ^= 0xFF;
            File.WriteAllBytes(corePath, tampered);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_motherDir));

            // 热更 DLL 截断
            File.WriteAllBytes(corePath, original.Take(original.Length - 1).ToArray());
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_motherDir));
            File.WriteAllBytes(corePath, original);
            HotUpdatePackage.ReadBundle(_motherDir);

            // AOT 元数据篡改：不读 AOT 负载时通过，要求读取 AOT 时拒绝
            string aotPath = Path.Combine(_motherDir, HotUpdatePackage.AotDirectoryName, HotUpdatePackage.GetAotFileName("System.dll"));
            byte[] originalAot = File.ReadAllBytes(aotPath);
            byte[] tamperedAot = (byte[])originalAot.Clone();
            tamperedAot[tamperedAot.Length - 1] ^= 0x01;
            File.WriteAllBytes(aotPath, tamperedAot);
            HotUpdatePackage.ReadBundle(_motherDir);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_motherDir, readAotPayloads: true));

            // AOT 元数据缺失
            File.Delete(aotPath);
            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.ReadBundle(_motherDir, readAotPayloads: true));

            // 清单摘要不匹配
            File.WriteAllBytes(aotPath, originalAot);
            string manifestPath = Path.Combine(_motherDir, HotUpdatePackage.ManifestFileName);
            File.WriteAllText(manifestPath, File.ReadAllText(manifestPath).Replace(manifest.AotDigest, FlipHex(manifest.AotDigest)));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_motherDir));

            // 清单缺失
            File.Delete(manifestPath);
            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.ReadBundle(_motherDir));
        }

        [Fact]
        public async Task ReadAndVerifyMotherAnchorAsync_ReadsAllFilesThroughDelegate()
        {
            AotAssemblyPayload[] aot = BuildAotPayloads();
            HotUpdateAssemblyPayload[] hot = BuildCanonicalPayloads(1);
            HotUpdatePackage.WriteMotherAnchor(_motherDir, HotUpdateTarget.Windows64, PackageVersion, aot, hot);

            var requests = new List<string>();
            Func<string, CancellationToken, Task<byte[]>> reader = (relativePath, _) =>
            {
                requests.Add(relativePath);
                return Task.FromResult(ReadUnderRoot(_motherDir, relativePath));
            };

            LoadedHotUpdateBundle bundle = await HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(reader);

            Assert.Equal(HotUpdateTarget.Windows64, bundle.Manifest.Target);
            Assert.Equal(aot.Length + hot.Length + 1, requests.Count);
            Assert.Equal("HotUpdate/hotupdate-manifest.json", requests[0]);
            Assert.Contains("HotUpdate/AOT/mscorlib.dll.bytes", requests);
            Assert.Contains("HotUpdate/AIFramework.Adapters.Unity.dll.bytes", requests);
            Assert.True(requests.All(r => r.StartsWith("HotUpdate/", StringComparison.Ordinal) && !r.Contains('\\')));
            Assert.Equal(3, bundle.AotPayloads.Count);
            AssertAssembliesEqual(hot, bundle.Assemblies);

            // 读取委托遇到被篡改的 AOT 元数据必须拒绝
            Func<string, CancellationToken, Task<byte[]>> tamperAot = (relativePath, _) =>
            {
                byte[] bytes = ReadUnderRoot(_motherDir, relativePath);
                if (relativePath.EndsWith("System.dll.bytes", StringComparison.Ordinal))
                {
                    bytes[0] ^= 0xFF;
                }

                return Task.FromResult(bytes);
            };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(tamperAot));

            // 读取委托遇到被截断的热更 DLL 必须拒绝
            Func<string, CancellationToken, Task<byte[]>> truncateDll = (relativePath, _) =>
            {
                byte[] bytes = ReadUnderRoot(_motherDir, relativePath);
                if (relativePath.EndsWith("AIFramework.Features.dll.bytes", StringComparison.Ordinal))
                {
                    bytes = bytes.Take(bytes.Length - 1).ToArray();
                }

                return Task.FromResult(bytes);
            };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(truncateDll));

            // 读取委托缺少文件时透传异常
            Func<string, CancellationToken, Task<byte[]>> missing = (relativePath, _) =>
                relativePath.EndsWith("mscorlib.dll.bytes", StringComparison.Ordinal)
                    ? Task.FromException<byte[]>(new FileNotFoundException("missing", relativePath))
                    : Task.FromResult(ReadUnderRoot(_motherDir, relativePath));
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(missing));

            // 已取消的令牌立即取消
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(reader, cts.Token));
        }

        [Fact]
        public async Task ReadAndVerifyMotherAnchorAsync_RejectsPatchBundleAsAnchor()
        {
            HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.Windows64, "mother-windows64-0123456789ab", PatchVersion, new string('A', 64), BuildCanonicalPayloads(2));
            Func<string, CancellationToken, Task<byte[]>> reader = (relativePath, _) =>
                Task.FromResult(ReadUnderRoot(_patchDir, relativePath));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(reader));
        }

        [Fact]
        public async Task ReadAndVerifyCandidateAsync_BindsCandidateToMotherAndVerifiesAllDlls()
        {
            AotAssemblyPayload[] aot = BuildAotPayloads();
            HotUpdatePackage.WriteMotherAnchor(_motherDir, HotUpdateTarget.AndroidArm64, PackageVersion, aot, BuildCanonicalPayloads(1));
            Func<string, CancellationToken, Task<byte[]>> motherReader = (relativePath, _) =>
                Task.FromResult(ReadUnderRoot(_motherDir, relativePath));
            LoadedHotUpdateBundle mother = await HotUpdatePackage.ReadAndVerifyMotherAnchorAsync(motherReader);

            HotUpdateAssemblyPayload[] patchPayloads = BuildCanonicalPayloads(2);
            HotUpdatePackage.WritePatchBundle(
                _patchDir, HotUpdateTarget.AndroidArm64, mother.Manifest.MotherId, PatchVersion, mother.Manifest.AotDigest, patchPayloads);

            var requests = new List<string>();
            Func<string, CancellationToken, Task<byte[]>> patchReader = (relativePath, _) =>
            {
                requests.Add(relativePath);
                return Task.FromResult(ReadUnderRoot(_patchDir, relativePath));
            };

            LoadedHotUpdateBundle candidate = await HotUpdatePackage.ReadAndVerifyCandidateAsync(
                mother.Manifest, PatchVersion, patchReader);
            Assert.Equal(PatchVersion, candidate.Manifest.Version);
            Assert.Equal(HotUpdatePackage.HotUpdateAssemblies.Length + 1, requests.Count);
            Assert.Equal("HotUpdate/hotupdate-manifest.json", requests[0]);
            AssertAssembliesEqual(patchPayloads, candidate.Assemblies);
            Assert.Empty(candidate.AotPayloads);

            // 期望版本不一致
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(mother.Manifest, "1.2.9", patchReader));

            // 候选 DLL 被篡改
            Func<string, CancellationToken, Task<byte[]>> tamperDll = (relativePath, _) =>
            {
                byte[] bytes = ReadUnderRoot(_patchDir, relativePath);
                if (relativePath.EndsWith("AIFramework.Core.dll.bytes", StringComparison.Ordinal))
                {
                    bytes[1] ^= 0xFF;
                }

                return Task.FromResult(bytes);
            };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(mother.Manifest, PatchVersion, tamperDll));

            // 候选清单被篡改（版本与摘要同时改动但 bundleDigest 不再是合法值）
            Func<string, CancellationToken, Task<byte[]>> tamperManifest = (relativePath, _) =>
            {
                if (relativePath.EndsWith(HotUpdatePackage.ManifestFileName, StringComparison.Ordinal))
                {
                    string text = Encoding.UTF8.GetString(ReadUnderRoot(_patchDir, relativePath));
                    return Task.FromResult(Encoding.UTF8.GetBytes(text.Replace(PatchVersion, "9.9.9")));
                }

                return Task.FromResult(ReadUnderRoot(_patchDir, relativePath));
            };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(mother.Manifest, "9.9.9", tamperManifest));
        }

        [Fact]
        public void PublicConstants_KeepStableValues()
        {
            Assert.Equal("DefaultPackage", HotUpdatePackage.DefaultPackageName);
            Assert.Equal("HotUpdate", HotUpdatePackage.DirectoryName);
            Assert.Equal("AOT", HotUpdatePackage.AotDirectoryName);
            Assert.Equal("hotupdate-manifest.json", HotUpdatePackage.ManifestFileName);
            Assert.Equal("AotAssemblies.txt", HotUpdatePackage.MetadataList);
            Assert.Equal("AIFramework.Adapters.Unity", HotUpdatePackage.EntryAssemblyName);
            Assert.Equal("AIFramework.Adapters.Unity.HotUpdateEntry", HotUpdatePackage.EntryTypeName);
            Assert.Equal("StartAsync", HotUpdatePackage.EntryMethodName);
            Assert.Equal(
                new[]
                {
                    "AIFramework.Contracts",
                    "AIFramework.Core",
                    "AIFramework.Kernel.Turn",
                    "AIFramework.Kernel.Realtime",
                    "AIFramework.Features",
                    "AIFramework.Adapters.Unity.Core",
                    "AIFramework.Adapters.Unity"
                },
                HotUpdatePackage.HotUpdateAssemblies);
            Assert.Equal("Windows64", HotUpdateTarget.Windows64);
            Assert.Equal("AndroidArm64", HotUpdateTarget.AndroidArm64);
            Assert.True(HotUpdateTarget.IsSupported("Windows64"));
            Assert.True(HotUpdateTarget.IsSupported("AndroidArm64"));
            Assert.False(HotUpdateTarget.IsSupported("windows64"));
            Assert.False(HotUpdateTarget.IsSupported("Linux64"));
            Assert.False(HotUpdateTarget.IsSupported(null));
            Assert.Equal("mscorlib.dll.bytes", HotUpdatePackage.GetAotFileName("mscorlib.dll"));
            Assert.Equal("AIFramework.Core.dll.bytes", HotUpdatePackage.GetAssemblyFileName("AIFramework.Core"));
        }

        [Fact]
        public async Task ExternalProductCustomAssemblies_RoundTripsAndRejectsMismatchedCandidate()
        {
            string[] productAssemblies =
            {
                "AIFramework.Contracts",
                "AIFramework.Core",
                "GameHub.Product.Abstractions",
                "GameHub.Gameplay.Mahjong",
                "GameHub.Composition"
            };

            HotUpdateAssemblyPayload[] motherPayloads = productAssemblies
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, new byte[] { (byte)(idx + 10), 0x42, 0x99 }))
                .ToArray();
            HotUpdateAssemblyPayload[] patchPayloads = productAssemblies
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, new byte[] { (byte)(idx + 20), 0x43, 0x88 }))
                .ToArray();

            HotUpdateBundleManifest mother = HotUpdatePackage.WriteMotherAnchor(
                _motherDir,
                HotUpdateTarget.AndroidArm64,
                PackageVersion,
                BuildAotPayloads(),
                motherPayloads,
                expectedHotUpdateAssemblies: productAssemblies);

            Assert.Equal(productAssemblies, mother.HotUpdateAssemblies.Select(x => x.Name).ToArray());

            LoadedHotUpdateBundle readMother = HotUpdatePackage.ReadBundle(_motherDir, readAotPayloads: true);
            AssertAssembliesEqual(motherPayloads, readMother.Assemblies);

            HotUpdateBundleManifest patch = HotUpdatePackage.WritePatchBundle(
                _patchDir,
                HotUpdateTarget.AndroidArm64,
                mother.MotherId,
                PatchVersion,
                mother.AotDigest,
                patchPayloads,
                expectedHotUpdateAssemblies: productAssemblies);

            HotUpdatePackage.ValidateCandidateAgainstMother(mother, patch, PatchVersion);

            LoadedHotUpdateBundle verifiedCandidate = await HotUpdatePackage.ReadAndVerifyCandidateAsync(
                mother,
                PatchVersion,
                (rel, _) => Task.FromResult(ReadUnderRoot(_patchDir, rel)));
            AssertAssembliesEqual(patchPayloads, verifiedCandidate.Assemblies);

            // 补丁缺少程序集或顺序改变必须被母包锚点拒绝
            string[] reordered = productAssemblies.Reverse().ToArray();
            HotUpdateAssemblyPayload[] reorderedPayloads = reordered
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, new byte[] { (byte)(idx + 30), 0x44 }))
                .ToArray();
            HotUpdateBundleManifest reorderedPatch = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "patch-reordered"),
                HotUpdateTarget.AndroidArm64,
                mother.MotherId,
                PatchVersion,
                mother.AotDigest,
                reorderedPayloads,
                expectedHotUpdateAssemblies: reordered);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, reorderedPatch, PatchVersion));

            string[] subset = productAssemblies.Take(productAssemblies.Length - 1).ToArray();
            HotUpdateAssemblyPayload[] subsetPayloads = subset
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, new byte[] { (byte)(idx + 40), 0x45 }))
                .ToArray();
            HotUpdateBundleManifest subsetPatch = HotUpdatePackage.WritePatchBundle(
                Path.Combine(_root.FullName, "patch-subset"),
                HotUpdateTarget.AndroidArm64,
                mother.MotherId,
                PatchVersion,
                mother.AotDigest,
                subsetPayloads,
                expectedHotUpdateAssemblies: subset);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.ValidateCandidateAgainstMother(mother, subsetPatch, PatchVersion));

            // 非法自定义列表（空或重复）必须拒绝
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                Path.Combine(_root.FullName, "empty-custom"),
                HotUpdateTarget.AndroidArm64,
                PackageVersion,
                BuildAotPayloads(),
                Array.Empty<HotUpdateAssemblyPayload>(),
                expectedHotUpdateAssemblies: Array.Empty<string>()));
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.WriteMotherAnchor(
                Path.Combine(_root.FullName, "dup-custom"),
                HotUpdateTarget.AndroidArm64,
                PackageVersion,
                BuildAotPayloads(),
                new[]
                {
                    new HotUpdateAssemblyPayload("GameHub.A", new byte[] { 1 }),
                    new HotUpdateAssemblyPayload("GameHub.A", new byte[] { 2 })
                },
                expectedHotUpdateAssemblies: new[] { "GameHub.A", "GameHub.A" }));
        }

        public void Dispose()
        {
            if (_root.Exists)
            {
                _root.Delete(recursive: true);
            }
        }

        private static void AssertAssembliesEqual(
            IReadOnlyList<HotUpdateAssemblyPayload> expected,
            IReadOnlyList<HotUpdateAssemblyPayload> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].AssemblyName, actual[i].AssemblyName);
                Assert.Equal(expected[i].Bytes, actual[i].Bytes);
            }
        }

        private static HotUpdateAssemblyPayload[] BuildCanonicalPayloads(int seed)
        {
            var list = new List<HotUpdateAssemblyPayload>(HotUpdatePackage.HotUpdateAssemblies.Length);
            for (int i = 0; i < HotUpdatePackage.HotUpdateAssemblies.Length; i++)
            {
                list.Add(new HotUpdateAssemblyPayload(
                    HotUpdatePackage.HotUpdateAssemblies[i],
                    new byte[] { (byte)(i + 1), (byte)seed, 0x10, 0x20, (byte)(i + 99 + seed) }));
            }

            return list.ToArray();
        }

        private static AotAssemblyPayload[] BuildAotPayloads()
        {
            return new[]
            {
                new AotAssemblyPayload("mscorlib.dll", new byte[] { 0x4D, 0x5A, 0x01 }),
                new AotAssemblyPayload("System.dll", new byte[] { 0x4D, 0x5A, 0x02, 0x03 }),
                new AotAssemblyPayload("System.Core.dll", new byte[] { 0x4D, 0x5A, 0x04 })
            };
        }

        private static byte[] ReadUnderRoot(string root, string relativePath)
        {
            string prefix = HotUpdatePackage.DirectoryName + "/";
            Assert.True(
                relativePath.StartsWith(prefix, StringComparison.Ordinal),
                "相对路径必须以 HotUpdate/ 开头：" + relativePath);
            Assert.DoesNotContain("\\", relativePath);
            string path = Path.Combine(root, relativePath.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("缺少文件：" + relativePath, path);
            }

            return File.ReadAllBytes(path);
        }

        private static string FlipHex(string digest)
        {
            char first = digest[0] == '0' ? '1' : '0';
            return first + digest.Substring(1);
        }

        private static HotUpdateBundleManifest WithProtocolVersion(HotUpdateBundleManifest m, int protocolVersion)
        {
            return new HotUpdateBundleManifest(
                protocolVersion,
                m.Target,
                m.MotherId,
                m.Version,
                m.AotDigest,
                m.BundleDigest,
                m.AotAssemblies,
                m.HotUpdateAssemblies);
        }

        private static HotUpdateBundleManifest WithBundleDigest(HotUpdateBundleManifest m, string bundleDigest)
        {
            return new HotUpdateBundleManifest(
                m.ProtocolVersion,
                m.Target,
                m.MotherId,
                m.Version,
                m.AotDigest,
                bundleDigest,
                m.AotAssemblies,
                m.HotUpdateAssemblies);
        }

        private static HotUpdateBundleManifest WithAotDigest(HotUpdateBundleManifest m, string aotDigest)
        {
            return new HotUpdateBundleManifest(
                m.ProtocolVersion,
                m.Target,
                m.MotherId,
                m.Version,
                aotDigest,
                m.BundleDigest,
                m.AotAssemblies,
                m.HotUpdateAssemblies);
        }

        private static string SerializeManifestWithEmptyAot(HotUpdateBundleManifest m)
        {
            var empty = new HotUpdateBundleManifest(
                m.ProtocolVersion,
                m.Target,
                m.MotherId,
                m.Version,
                m.AotDigest,
                HotUpdatePackage.ComputeBundleDigest(
                    m.ProtocolVersion, m.Target, m.MotherId, m.Version, m.AotDigest, m.HotUpdateAssemblies),
                Array.Empty<AotAssemblyEntry>(),
                m.HotUpdateAssemblies);
            return HotUpdatePackage.SerializeManifest(empty);
        }
    }
}
