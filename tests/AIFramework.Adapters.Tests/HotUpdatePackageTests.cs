#nullable enable
using System;
using System.IO;
using AIFramework.Adapters.Unity.Scene;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class HotUpdatePackageTests : IDisposable
    {
        private const string DllFile = HotUpdatePackage.AssemblyName + ".dll.bytes";
        private readonly DirectoryInfo _package = Directory.CreateTempSubdirectory("aifw-hot-update-tests-");

        [Fact]
        public void PackageRoundTripsWithChecksum()
        {
            byte[] assembly = { 1, 2, 3 };
            HotUpdatePackage.Write(_package.FullName, assembly);

            Assert.Equal(assembly, HotUpdatePackage.Read(_package.FullName));
        }

        [Fact]
        public void PackageRejectsTamperedAssembly()
        {
            HotUpdatePackage.Write(_package.FullName, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(_package.FullName, DllFile), new byte[] { 1, 2, 4 });

            Assert.Throws<InvalidDataException>(() => HotUpdatePackage.Read(_package.FullName));
        }

        [Fact]
        public void PackageRejectsMissingChecksum()
        {
            File.WriteAllBytes(Path.Combine(_package.FullName, DllFile), new byte[] { 1, 2, 3 });

            Assert.Throws<FileNotFoundException>(() => HotUpdatePackage.Read(_package.FullName));
        }

        public void Dispose()
        {
            _package.Delete(recursive: true);
        }
    }
}
