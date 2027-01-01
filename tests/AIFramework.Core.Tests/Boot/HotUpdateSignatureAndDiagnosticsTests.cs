#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIFramework.Adapters.Unity;
using AIFramework.Boot.AOT;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Services;
using Xunit;

namespace AIFramework.Core.Tests.Boot
{
    public sealed class HotUpdateSignatureAndDiagnosticsTests : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aifw-sig-diag-tests-");

        [Fact]
        public async Task CandidateSignature_RoundTripRotationAndTamperRejection()
        {
            string motherDir = Path.Combine(_root.FullName, "mother");
            string patchDir = Path.Combine(_root.FullName, "patch");

            HotUpdateSigningKeyPair keyV1 = HotUpdateSigningKeyPair.Generate("release-2027-v1");
            HotUpdateSigningKeyPair keyV2 = HotUpdateSigningKeyPair.Generate("release-2027-v2");
            HotUpdateSigningKeyPair roundTrippedKeyV2 = HotUpdateSigningKeyPair.FromJson(keyV2.ToJson());

            AotAssemblyPayload[] aot = { new AotAssemblyPayload("mscorlib.dll", Encoding.UTF8.GetBytes("aot-mscorlib")) };
            HotUpdateAssemblyPayload[] motherHot = HotUpdatePackage.HotUpdateAssemblies
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, Encoding.UTF8.GetBytes("mother-" + name + "-" + idx)))
                .ToArray();
            HotUpdateAssemblyPayload[] patchHot = HotUpdatePackage.HotUpdateAssemblies
                .Select((name, idx) => new HotUpdateAssemblyPayload(name, Encoding.UTF8.GetBytes("patch-" + name + "-" + idx)))
                .ToArray();

            HotUpdateBundleManifest mother = HotUpdatePackage.WriteMotherAnchor(
                motherDir, HotUpdateTarget.AndroidArm64, "1.0.0", aot, motherHot);
            HotUpdatePackage.WritePatchBundle(
                patchDir, HotUpdateTarget.AndroidArm64, mother.MotherId, "1.0.1", mother.AotDigest, patchHot);
            HotUpdateSignature.WriteSignatureFile(patchDir, roundTrippedKeyV2);

            Func<string, CancellationToken, Task<byte[]>> readPatch = (rel, _) =>
            {
                string trimmed = rel.StartsWith(HotUpdatePackage.DirectoryName + "/", StringComparison.Ordinal)
                    ? rel.Substring(HotUpdatePackage.DirectoryName.Length + 1)
                    : rel;
                return Task.FromResult(File.ReadAllBytes(Path.Combine(patchDir, trimmed)));
            };

            // 多公钥平滑轮换：包含 v1 和 v2 公钥，校验 v2 签名的补丁通过
            HotUpdateTrustedKey[] rotatedTrust = { keyV1.ExportPublicKey(), keyV2.ExportPublicKey() };
            LoadedHotUpdateBundle verified = await HotUpdatePackage.ReadAndVerifyCandidateAsync(
                mother, "1.0.1", readPatch, CancellationToken.None, rotatedTrust, requireSignature: true);
            Assert.Equal("1.0.1", verified.Manifest.Version);

            // 吊销 v2 公钥（只信任 v1）：必须 fail-closed 拒绝
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(
                    mother, "1.0.1", readPatch, CancellationToken.None, new[] { keyV1.ExportPublicKey() }, requireSignature: true));

            // 要求验签但公钥表为空：必须 fail-closed 拒绝
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(
                    mother, "1.0.1", readPatch, CancellationToken.None, Array.Empty<HotUpdateTrustedKey>(), requireSignature: true));

            // 篡改清单任一字节（即便 JSON 合法）：签名校验必败
            Func<string, CancellationToken, Task<byte[]>> tamperedRead = async (rel, ct) =>
            {
                byte[] data = await readPatch(rel, ct);
                if (rel.EndsWith(HotUpdatePackage.ManifestFileName, StringComparison.Ordinal))
                {
                    return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data) + " ");
                }

                return data;
            };
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(
                    mother, "1.0.1", tamperedRead, CancellationToken.None, rotatedTrust, requireSignature: true));

            // 缺少签名文件且要求验签：必败
            File.Delete(Path.Combine(patchDir, HotUpdateSignature.SignatureFileName));
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                HotUpdatePackage.ReadAndVerifyCandidateAsync(
                    mother, "1.0.1", readPatch, CancellationToken.None, rotatedTrust, requireSignature: true));
        }

        [Fact]
        public void BootDiagnosticsLog_RotatesAcrossSessionsRedactsQueryAndCapsSize()
        {
            string logDir = Path.Combine(_root.FullName, "boot-logs");
            var log = new BootDiagnosticsLog(logDir, maxFileBytes: 1024);

            log.BeginSession("first-boot");
            log.WriteTelemetry(
                kind: "ResourceUpdateFailed",
                elapsedMs: 120,
                packageName: "DefaultPackage",
                target: HotUpdateTarget.AndroidArm64,
                motherId: "mother-androidarm64-0123456789ab",
                mode: "Remote",
                version: "1.0.1",
                reason: "HostFailed",
                detail: "url=https://cdn.example.com/pkg?token=secret123&sig=abc");

            string firstContent = log.ReadCurrentLog();
            Assert.Contains("first-boot", firstContent);
            Assert.Contains("[REDACTED_QUERY]", firstContent);
            Assert.DoesNotContain("secret123", firstContent);

            // 第二次冷启自动轮转上一轮到 boot-prev.log
            log.BeginSession("second-boot");
            Assert.Contains("first-boot", log.ReadPreviousLog());
            Assert.Contains("second-boot", log.ReadCurrentLog());

            // 写入超限时自动轮转，单文件不无限增长
            string filler = new string('X', 200);
            for (int i = 0; i < 12; i++)
            {
                log.Write("STEP", filler + i);
            }

            Assert.True(File.Exists(log.PreviousLogPath));
            Assert.True(new FileInfo(log.CurrentLogPath).Length < 2048);
        }

        [Fact]
        public void FileDiagnosticSink_PersistsRedactedCorrelatedEntriesWithRollingCap()
        {
            string diagDir = Path.Combine(_root.FullName, "diag-logs");
            var sink = new FileDiagnosticSink(diagDir, maxFileBytes: 2048);
            var correlation = new CorrelationContext("session-abc");
            var logger = new StructuredDiagnosticLogger(new FakeTime(), correlation, sink: sink, capacity: 16);

            using (correlation.BeginScope(new CorrelationId("session-abc")))
            {
                logger.Log(DiagnosticLogLevel.Info, "http", "req", "GET /profile?token=supersecret999");
            }
            string content = sink.ReadCurrentLog();
            Assert.Contains("session-abc", content);
            Assert.DoesNotContain("supersecret999", content);

            string payload = new string('A', 256);
            for (int i = 0; i < 15; i++)
            {
                logger.Log(DiagnosticLogLevel.Warning, "stress", "tick", payload + i);
            }

            Assert.True(File.Exists(sink.PreviousLogPath));
            Assert.True(new FileInfo(sink.CurrentLogPath).Length < 4096);
        }

        public void Dispose()
        {
            try { _root.Delete(recursive: true); } catch { }
        }

        private sealed class FakeTime : ITimeProvider
        {
            public double ElapsedSeconds => 12.345;
            public DateTime UtcNow => new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
    }
}
