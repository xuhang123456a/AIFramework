#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;

namespace AIFramework.Adapters.Unity.Scene
{
    /// <summary>File layout shared by the Windows build and its startup loader.</summary>
    public static class HotUpdatePackage
    {
        public const string AssemblyName = "AIFramework.HotUpdate";
        public const string DirectoryName = "HotUpdate";
        public const string MetadataList = "AotAssemblies.txt";
        private const string PayloadFile = AssemblyName + ".dll.bytes";
        private const string ChecksumFile = PayloadFile + ".sha256";

        public static void Write(string destination, byte[] assembly)
        {
            if (assembly.Length == 0)
            {
                throw new InvalidDataException("热更程序集为空。");
            }

            Directory.CreateDirectory(destination);
            File.WriteAllBytes(Path.Combine(destination, PayloadFile), assembly);
            File.WriteAllText(Path.Combine(destination, ChecksumFile), ComputeHash(assembly));
        }

        public static byte[] Read(string directory)
        {
            string expected = File.ReadAllText(Path.Combine(directory, ChecksumFile)).Trim();
            byte[] assembly = File.ReadAllBytes(Path.Combine(directory, PayloadFile));
            if (assembly.Length == 0 || !string.Equals(expected, ComputeHash(assembly), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("热更程序集为空或 SHA-256 校验失败：" + directory);
            }

            return assembly;
        }

        private static string ComputeHash(byte[] data)
        {
            using SHA256 sha256 = SHA256.Create();
            return BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", string.Empty);
        }
    }
}
