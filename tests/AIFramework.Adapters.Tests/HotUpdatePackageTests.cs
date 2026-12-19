#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Boot.AOT;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class HotUpdatePackageTests : IDisposable
    {
        private readonly DirectoryInfo _package = Directory.CreateTempSubdirectory("aifw-hot-update-tests-");

        [Fact]
        public void BundleRoundTripsAllSixHotUpdateAssembliesWithManifest()
        {
            var payloads = BuildCanonicalPayloads();
            var aotAssemblies = new[] { "mscorlib.dll", "System.Core.dll" };

            HotUpdateBundleManifest written = HotUpdatePackage.WriteBundle(
                _package.FullName,
                "0.2.0",
                aotAssemblies,
                payloads);

            Assert.Equal("0.2.0", written.Version);
            Assert.Equal(aotAssemblies, written.AotAssemblies);
            Assert.Equal(6, written.HotUpdateAssemblies.Count);

            LoadedHotUpdateBundle loaded = HotUpdatePackage.ReadBundle(_package.FullName);
            Assert.Equal("0.2.0", loaded.Manifest.Version);
            Assert.Equal(aotAssemblies, loaded.Manifest.AotAssemblies);
            Assert.Equal(6, loaded.Assemblies.Count);
            for (int i = 0; i < payloads.Length; i++)
            {
                Assert.Equal(payloads[i].AssemblyName, loaded.Assemblies[i].AssemblyName);
                Assert.Equal(payloads[i].Bytes, loaded.Assemblies[i].Bytes);
            }

            string metadataListPath = Path.Combine(_package.FullName, HotUpdatePackage.MetadataList);
            Assert.True(File.Exists(metadataListPath));
            Assert.Equal(aotAssemblies, File.ReadAllLines(metadataListPath));
        }

        [Fact]
        public void StandalonePatchWithoutAotMetadata_RoundTripsAllAssemblies()
        {
            HotUpdatePackage.WriteBundle(_package.FullName, "0.2.1", Array.Empty<string>(), BuildCanonicalPayloads());
            LoadedHotUpdateBundle patch = HotUpdatePackage.ReadBundle(_package.FullName);
            Assert.Empty(patch.Manifest.AotAssemblies);
            Assert.Equal(6, patch.Assemblies.Count);
            Assert.Equal("0.2.1", patch.Manifest.Version);
        }

        [Theory]
        [InlineData("AIFramework.Core.dll.bytes", "AIFramework.Contracts.dll.bytes")]
        [InlineData("mscorlib.dll", "../mscorlib.dll")]
        [InlineData("mscorlib.dll", "mscorlib.txt")]
        public void Manifest_RejectsMisdirectedFiles(string original, string replacement)
        {
            var manifest = HotUpdatePackage.WriteBundle(
                _package.FullName, "0.2.0", new[] { "mscorlib.dll" }, BuildCanonicalPayloads());
            string json = HotUpdatePackage.SerializeManifest(manifest).Replace(original, replacement);
            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ParseManifest(json));
        }

        [Fact]
        public void ReadBundle_RejectsTamperedAssemblyBytes()
        {
            var payloads = BuildCanonicalPayloads();
            HotUpdatePackage.WriteBundle(_package.FullName, "0.2.0", Array.Empty<string>(), payloads);

            string adapterDllPath = Path.Combine(
                _package.FullName,
                HotUpdatePackage.GetAssemblyFileName("AIFramework.Adapters.Unity"));
            byte[] tampered = File.ReadAllBytes(adapterDllPath);
            tampered[0] ^= 0xFF;
            File.WriteAllBytes(adapterDllPath, tampered);

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.ReadBundle(_package.FullName));
        }

        [Fact]
        public void ReadBundle_RejectsMissingManifestOrMissingAssembly()
        {
            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.ReadBundle(_package.FullName));

            var payloads = BuildCanonicalPayloads();
            HotUpdatePackage.WriteBundle(_package.FullName, "0.2.0", Array.Empty<string>(), payloads);
            File.Delete(Path.Combine(_package.FullName, HotUpdatePackage.GetAssemblyFileName("AIFramework.Features")));

            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.ReadBundle(_package.FullName));
        }

        [Fact]
        public void WriteBundle_RejectsWrongTopologicalOrderOrEmptyPayload()
        {
            var reversed = BuildCanonicalPayloads();
            Array.Reverse(reversed);
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.WriteBundle(_package.FullName, "0.2.0", Array.Empty<string>(), reversed));

            var emptyPayload = BuildCanonicalPayloads();
            emptyPayload[0] = new HotUpdateAssemblyPayload(emptyPayload[0].AssemblyName, Array.Empty<byte>());
            Assert.Throws<InvalidDataException>(() =>
                HotUpdatePackage.WriteBundle(_package.FullName, "0.2.0", Array.Empty<string>(), emptyPayload));
        }

        public void Dispose()
        {
            _package.Delete(recursive: true);
        }

        private static HotUpdateAssemblyPayload[] BuildCanonicalPayloads()
        {
            var list = new List<HotUpdateAssemblyPayload>(HotUpdatePackage.HotUpdateAssemblies.Length);
            for (int i = 0; i < HotUpdatePackage.HotUpdateAssemblies.Length; i++)
            {
                list.Add(new HotUpdateAssemblyPayload(
                    HotUpdatePackage.HotUpdateAssemblies[i],
                    new byte[] { (byte)(i + 1), 0x10, 0x20, (byte)(i + 99) }));
            }

            return list.ToArray();
        }
    }
}
