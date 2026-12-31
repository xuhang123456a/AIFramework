#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AIFramework.Boot.AOT;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class BootHealthGuardTests : IDisposable
    {
        private const string Target = "Windows64";
        private const string MotherId = "mother-windows64-0123456789ab";
        private const string BuiltinVersion = "1.0.0";

        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("aifw-boot-health-tests-");

        [Fact]
        public void EmptyLedger_SerializesAndParsesRoundTrip()
        {
            BootHealthLedger empty = BootHealthGuard.CreateEmpty();
            Assert.Equal(BootHealthGuard.CurrentSchemaVersion, empty.SchemaVersion);
            Assert.Null(empty.Pending);
            Assert.Null(empty.LastKnownGood);
            Assert.Empty(empty.Quarantined);
            Assert.False(empty.RemoteUpdatesDisabled);

            string json = BootHealthGuard.SerializeLedger(empty);
            BootHealthLedger parsed = BootHealthGuard.ParseLedger(json);
            Assert.Equal(empty.SchemaVersion, parsed.SchemaVersion);
            Assert.Null(parsed.Pending);
            Assert.Null(parsed.LastKnownGood);
            Assert.Empty(parsed.Quarantined);
            Assert.False(parsed.RemoteUpdatesDisabled);
        }

        [Fact]
        public void FullLedger_SerializesAndParsesRoundTrip()
        {
            BootPatchIdentity lkg = Identity("1.0.1", "digest-lkg");
            BootPendingActivation pending = new BootPendingActivation(Target, MotherId, "1.0.2", "digest-pending", "attempt-7");
            var quarantined = new[]
            {
                Identity("1.1.0", "digest-q1"),
                new BootPatchIdentity("AndroidArm64", "mother-androidarm64-abcdef012345", "2.0.0", "digest-q2")
            };
            var ledger = new BootHealthLedger(1, pending, lkg, quarantined, true);

            string json = BootHealthGuard.SerializeLedger(ledger);
            BootHealthLedger parsed = BootHealthGuard.ParseLedger(json);

            Assert.Equal(ledger.SchemaVersion, parsed.SchemaVersion);
            Assert.True(parsed.RemoteUpdatesDisabled);
            Assert.NotNull(parsed.LastKnownGood);
            Assert.Equal(lkg.Target, parsed.LastKnownGood!.Target);
            Assert.Equal(lkg.MotherId, parsed.LastKnownGood.MotherId);
            Assert.Equal(lkg.PackageVersion, parsed.LastKnownGood.PackageVersion);
            Assert.Equal(lkg.BundleDigest, parsed.LastKnownGood.BundleDigest);
            Assert.NotNull(parsed.Pending);
            Assert.Equal(pending.Target, parsed.Pending!.Target);
            Assert.Equal(pending.MotherId, parsed.Pending.MotherId);
            Assert.Equal(pending.PackageVersion, parsed.Pending.PackageVersion);
            Assert.Equal(pending.BundleDigest, parsed.Pending.BundleDigest);
            Assert.Equal(pending.AttemptId, parsed.Pending.AttemptId);
            Assert.Equal(2, parsed.Quarantined.Count);
            Assert.Equal("1.1.0", parsed.Quarantined[0].PackageVersion);
            Assert.Equal("AndroidArm64", parsed.Quarantined[1].Target);
            Assert.Equal("digest-q2", parsed.Quarantined[1].BundleDigest);
        }

        [Fact]
        public void ParseLedger_RejectsUnknownSchemaMissingFieldsAndMalformedJson()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            string json = BootHealthGuard.SerializeLedger(ledger);

            // 未知 schemaVersion
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2")));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 0")));

            // 缺字段
            foreach (string field in new[] { "schemaVersion", "pending", "lastKnownGood", "quarantined", "remoteUpdatesDisabled" })
            {
                string without = string.Join("\n", json.Split('\n').Where(l => !l.Contains("\"" + field + "\"", StringComparison.Ordinal)));
                Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(without));
            }

            // 类型错误
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json.Replace("\"remoteUpdatesDisabled\": false", "\"remoteUpdatesDisabled\": \"false\"")));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json.Replace("\"quarantined\": []", "\"quarantined\": {}")));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json.Replace("\"pending\": null", "\"pending\": []")));

            // pending 缺 attemptId
            string withPending = BootHealthGuard.SerializeLedger(
                BootHealthGuard.BeginActivation(ledger, Identity("1.0.1", "digest"), "attempt-1"));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(
                string.Join("\n", withPending.Split('\n').Where(l => !l.Contains("\"attemptId\"", StringComparison.Ordinal)))));

            // 语法错误 / 空
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(string.Empty));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger("not json"));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger(json + "x"));
            Assert.Throws<InvalidDataException>(() => BootHealthGuard.ParseLedger("{\"schemaVersion\":1.5}"));
        }

        [Fact]
        public void BeginColdStart_WithoutLedgerOrPending_IsNormal()
        {
            BootColdStartDecision fresh = BootHealthGuard.BeginColdStart(null, false, MotherId, Target);
            Assert.False(fresh.ForceBuiltinOnly);
            Assert.Equal("Normal", fresh.Reason);
            Assert.False(fresh.LedgerChanged);
            Assert.False(fresh.PreserveCorruptFiles);
            Assert.Null(fresh.QuarantinedVersion);

            BootColdStartDecision clean = BootHealthGuard.BeginColdStart(BootHealthGuard.CreateEmpty(), false, MotherId, Target);
            Assert.False(clean.ForceBuiltinOnly);
            Assert.Equal("Normal", clean.Reason);
            Assert.False(clean.LedgerChanged);
            Assert.Empty(clean.Ledger.Quarantined);
        }

        [Fact]
        public void BeginColdStart_CorruptedLedger_ForcesBuiltinAndPreservesFiles()
        {
            BootHealthLedger loaded = BootHealthGuard.CreateEmpty();
            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(loaded, true, MotherId, Target);

            Assert.True(decision.ForceBuiltinOnly);
            Assert.Equal("LedgerCorrupted", decision.Reason);
            Assert.False(decision.LedgerChanged);
            Assert.True(decision.PreserveCorruptFiles);
            Assert.Empty(decision.Ledger.Quarantined);
            Assert.Null(decision.Ledger.Pending);

            // 即使传入 null 账本也必须按损坏处理。
            BootColdStartDecision nullCorrupted = BootHealthGuard.BeginColdStart(null, true, MotherId, Target);
            Assert.True(nullCorrupted.ForceBuiltinOnly);
            Assert.True(nullCorrupted.PreserveCorruptFiles);
            Assert.Equal("LedgerCorrupted", nullCorrupted.Reason);
        }

        [Fact]
        public void BeginColdStart_PendingForCurrentMother_QuarantinesAndForcesBuiltin()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            ledger = BootHealthGuard.BeginActivation(ledger, Identity("1.0.1", "digest-a"), "attempt-a");
            string persisted = BootHealthGuard.SerializeLedger(ledger);
            BootHealthLedger reloaded = BootHealthGuard.ParseLedger(persisted);

            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(reloaded, false, MotherId, Target);

            Assert.True(decision.ForceBuiltinOnly);
            Assert.Equal("PreviousActivationFailed", decision.Reason);
            Assert.True(decision.LedgerChanged);
            Assert.Equal("1.0.1", decision.QuarantinedVersion);
            Assert.Null(decision.Ledger.Pending);
            BootPatchIdentity quarantined = Assert.Single(decision.Ledger.Quarantined);
            Assert.Equal(MotherId, quarantined.MotherId);
            Assert.Equal(Target, quarantined.Target);
            Assert.Equal("1.0.1", quarantined.PackageVersion);
            Assert.Equal("digest-a", quarantined.BundleDigest);
            Assert.True(BootHealthGuard.IsVersionQuarantined(decision.Ledger, MotherId, Target, "1.0.1"));
            Assert.False(BootHealthGuard.IsVersionQuarantined(decision.Ledger, MotherId, Target, "1.0.2"));

            // 下一次冷启动：Pending 已清空，不再重复改写账本。
            BootColdStartDecision second = BootHealthGuard.BeginColdStart(decision.Ledger, false, MotherId, Target);
            Assert.False(second.ForceBuiltinOnly);
            Assert.False(second.LedgerChanged);
            Assert.Single(second.Ledger.Quarantined);
        }

        [Fact]
        public void Quarantine_SameVersionWithDifferentDigestStillBlocked_NewVersionAllowed()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            ledger = BootHealthGuard.BeginActivation(ledger, Identity("1.0.1", "digest-old"), "attempt-1");
            ledger = BootHealthGuard.BeginColdStart(ledger, false, MotherId, Target).Ledger;
            Assert.Single(ledger.Quarantined);

            // 同版本重新打包（摘要变化）仍被隔离
            BootPatchIdentity repacked = Identity("1.0.1", "digest-new");
            Assert.True(BootHealthGuard.IsVersionQuarantined(ledger, repacked.MotherId, repacked.Target, repacked.PackageVersion));
            BootHealthLedger afterRepack = BootHealthGuard.RecordPreloadFailure(ledger, repacked);
            BootPatchIdentity only = Assert.Single(afterRepack.Quarantined);
            Assert.Equal("digest-old", only.BundleDigest);

            // 升版本号放行：未被隔离，且激活预检会写入新的 Pending
            BootPatchIdentity upgraded = Identity("1.0.2", "digest-up");
            Assert.False(BootHealthGuard.IsVersionQuarantined(ledger, upgraded.MotherId, upgraded.Target, upgraded.PackageVersion));
            BootHealthLedger activating = BootHealthGuard.BeginActivation(ledger, upgraded, "attempt-2");
            Assert.Equal("1.0.2", activating.Pending!.PackageVersion);
            Assert.Equal("attempt-2", activating.Pending.AttemptId);

            // 不同母包的同一版本号不受影响
            Assert.False(BootHealthGuard.IsVersionQuarantined(ledger, "mother-other-000000000000", Target, "1.0.1"));
            Assert.False(BootHealthGuard.IsVersionQuarantined(ledger, MotherId, "AndroidArm64", "1.0.1"));
        }

        [Fact]
        public void RecordPreloadFailure_QuarantinesRemoteCandidateUnconditionallyIncludingSameVersionAsBuiltin()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            // 远端若出现与母包内置同版本的损坏候选，也必须进入远端隔离表（离线内置包不经过远端版本过滤）。
            BootPatchIdentity sameVersionRemote = Identity(BuiltinVersion, "preload-failed:InvalidDataException");
            BootHealthLedger quarantinedSame = BootHealthGuard.RecordPreloadFailure(ledger, sameVersionRemote);
            BootPatchIdentity q0 = Assert.Single(quarantinedSame.Quarantined);
            Assert.Equal(BuiltinVersion, q0.PackageVersion);
            Assert.True(BootHealthGuard.IsVersionQuarantined(quarantinedSame, MotherId, Target, BuiltinVersion));

            // 其他版本正常隔离
            BootHealthLedger next = BootHealthGuard.RecordPreloadFailure(quarantinedSame, Identity("1.0.1", "digest-bad"));
            Assert.Equal(2, next.Quarantined.Count);
            Assert.True(BootHealthGuard.IsVersionQuarantined(next, MotherId, Target, "1.0.1"));
        }

        [Fact]
        public void Quarantine_FullAtSixteen_DisablesRemoteUpdatesWithoutEvictingOldEntries()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            for (int i = 0; i < BootHealthGuard.MaxQuarantined; i++)
            {
                ledger = BootHealthGuard.RecordPreloadFailure(ledger, Identity("1.0." + (i + 1), "digest-" + i));
            }

            Assert.Equal(16, ledger.Quarantined.Count);
            Assert.True(ledger.RemoteUpdatesDisabled);
            Assert.Equal("1.0.1", ledger.Quarantined[0].PackageVersion);
            Assert.Equal("1.0.16", ledger.Quarantined[15].PackageVersion);

            // 第 17 个坏包加入时：不淘汰旧项且保持熔断
            BootHealthLedger afterOverflow = BootHealthGuard.RecordPreloadFailure(ledger, Identity("1.0.17", "digest-16"));
            Assert.Equal(16, afterOverflow.Quarantined.Count);
            Assert.True(afterOverflow.RemoteUpdatesDisabled);
            Assert.Equal("1.0.1", afterOverflow.Quarantined[0].PackageVersion);
            Assert.Equal("1.0.16", afterOverflow.Quarantined[15].PackageVersion);

            // 熔断后冷启动强制内置
            BootHealthLedger persisted = BootHealthGuard.ParseLedger(BootHealthGuard.SerializeLedger(afterOverflow));
            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(persisted, false, MotherId, Target);
            Assert.True(decision.ForceBuiltinOnly);
            Assert.Equal("QuarantineCapReached", decision.Reason);
            Assert.Equal(16, decision.Ledger.Quarantined.Count);

            // 重复隔离同一版本不会增长
            BootHealthLedger duplicate = BootHealthGuard.RecordPreloadFailure(afterOverflow, Identity("1.0.3", "digest-other"));
            Assert.Equal(16, duplicate.Quarantined.Count);
            Assert.True(duplicate.RemoteUpdatesDisabled);
        }

        [Fact]
        public void BeginColdStart_PendingFromOldMotherOrOtherTarget_IsClearedWithoutBlocking()
        {
            BootHealthLedger baseLedger = BootHealthGuard.CreateEmpty();
            BootHealthLedger oldMotherPending = BootHealthGuard.BeginActivation(
                baseLedger, new BootPatchIdentity(Target, "mother-windows64-aaaaaaaaaaaa", "1.0.1", "digest-x"), "attempt-old");

            BootColdStartDecision switched = BootHealthGuard.BeginColdStart(oldMotherPending, false, MotherId, Target);
            Assert.False(switched.ForceBuiltinOnly);
            Assert.Equal("Normal", switched.Reason);
            Assert.True(switched.LedgerChanged);
            Assert.Null(switched.Ledger.Pending);
            Assert.Empty(switched.Ledger.Quarantined);
            Assert.Null(switched.QuarantinedVersion);

            BootHealthLedger otherTargetPending = BootHealthGuard.BeginActivation(
                baseLedger, new BootPatchIdentity("AndroidArm64", MotherId, "1.0.1", "digest-x"), "attempt-target");
            BootColdStartDecision targetChanged = BootHealthGuard.BeginColdStart(otherTargetPending, false, MotherId, Target);
            Assert.False(targetChanged.ForceBuiltinOnly);
            Assert.True(targetChanged.LedgerChanged);
            Assert.Null(targetChanged.Ledger.Pending);
            Assert.Empty(targetChanged.Ledger.Quarantined);

            // 陈旧 Pending 清理保留既有 LastKnownGood 与隔离列表
            BootPatchIdentity good = Identity("1.0.0", "digest-good");
            var withHistory = new BootHealthLedger(1, oldMotherPending.Pending, good, new[] { Identity("0.9.0", "digest-q") }, false);
            BootColdStartDecision kept = BootHealthGuard.BeginColdStart(withHistory, false, MotherId, Target);
            Assert.False(kept.ForceBuiltinOnly);
            Assert.Null(kept.Ledger.Pending);
            Assert.Same(good, kept.Ledger.LastKnownGood);
            Assert.Single(kept.Ledger.Quarantined);
        }

        [Fact]
        public void BeginActivation_ValidatesArguments()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            Assert.Throws<ArgumentNullException>(() => BootHealthGuard.BeginActivation(null!, Identity("1.0.1", "d"), "a"));
            Assert.Throws<ArgumentNullException>(() => BootHealthGuard.BeginActivation(ledger, null!, "a"));
            Assert.Throws<ArgumentException>(() => BootHealthGuard.BeginActivation(ledger, Identity("1.0.1", "d"), ""));
            Assert.Throws<ArgumentException>(() => BootHealthGuard.BeginActivation(ledger, Identity("1.0.1", "d"), "   "));
            Assert.Throws<ArgumentException>(() => new BootPatchIdentity("", MotherId, "1.0.1", "d"));
            Assert.Throws<ArgumentException>(() => new BootPatchIdentity(Target, MotherId, "1.0.1", ""));
            Assert.Throws<ArgumentException>(() => new BootPendingActivation(Target, MotherId, "1.0.1", "d", " "));
        }

        [Fact]
        public void CommitHealthy_RemoteCommit_RequiresMatchingAttemptId()
        {
            BootHealthLedger ledger = BootHealthGuard.CreateEmpty();
            BootPatchIdentity candidate = Identity("1.0.1", "digest-1");
            ledger = BootHealthGuard.BeginActivation(ledger, candidate, "attempt-1");

            // 过期/缺失 attemptId 被忽略
            BootCommitResult stale = BootHealthGuard.CommitHealthy(ledger, "attempt-0", false, candidate);
            Assert.False(stale.Committed);
            Assert.Same(ledger, stale.Ledger);
            Assert.NotNull(stale.Ledger.Pending);

            BootCommitResult noAttempt = BootHealthGuard.CommitHealthy(ledger, null, false, candidate);
            Assert.False(noAttempt.Committed);
            Assert.Same(ledger, noAttempt.Ledger);

            // 匹配时清空 Pending 并提交 LastKnownGood
            BootCommitResult committed = BootHealthGuard.CommitHealthy(ledger, "attempt-1", false, candidate);
            Assert.True(committed.Committed);
            Assert.Null(committed.Ledger.Pending);
            Assert.NotNull(committed.Ledger.LastKnownGood);
            Assert.Equal(candidate.PackageVersion, committed.Ledger.LastKnownGood!.PackageVersion);
            Assert.Equal(candidate.BundleDigest, committed.Ledger.LastKnownGood.BundleDigest);

            // 重复回调被忽略
            BootCommitResult duplicate = BootHealthGuard.CommitHealthy(committed.Ledger, "attempt-1", false, candidate);
            Assert.False(duplicate.Committed);
            Assert.Same(committed.Ledger, duplicate.Ledger);

            // 无 Pending 时的远端提交被忽略
            BootCommitResult orphan = BootHealthGuard.CommitHealthy(BootHealthGuard.CreateEmpty(), "attempt-1", false, candidate);
            Assert.False(orphan.Committed);
            Assert.Null(orphan.Ledger.LastKnownGood);

            // 两次激活之间，旧 attemptId 不能提交新激活
            BootHealthLedger second = BootHealthGuard.BeginActivation(committed.Ledger, Identity("1.0.2", "digest-2"), "attempt-2");
            BootCommitResult wrong = BootHealthGuard.CommitHealthy(second, "attempt-1", false, Identity("1.0.2", "digest-2"));
            Assert.False(wrong.Committed);
            Assert.Equal("attempt-2", wrong.Ledger.Pending!.AttemptId);
        }

        [Fact]
        public void CommitHealthy_BuiltinCommit_UpdatesLastKnownGoodWithoutTouchingPending()
        {
            BootPatchIdentity candidate = Identity("1.0.1", "digest-1");
            BootHealthLedger withPending = BootHealthGuard.BeginActivation(BootHealthGuard.CreateEmpty(), candidate, "attempt-1");
            BootPatchIdentity builtin = Identity(BuiltinVersion, "digest-builtin");

            BootCommitResult builtinCommit = BootHealthGuard.CommitHealthy(withPending, null, true, builtin);
            Assert.True(builtinCommit.Committed);
            Assert.Equal(BuiltinVersion, builtinCommit.Ledger.LastKnownGood!.PackageVersion);
            Assert.Equal("digest-builtin", builtinCommit.Ledger.LastKnownGood.BundleDigest);
            Assert.NotNull(builtinCommit.Ledger.Pending);
            Assert.Equal("attempt-1", builtinCommit.Ledger.Pending!.AttemptId);

            BootCommitResult onEmpty = BootHealthGuard.CommitHealthy(BootHealthGuard.CreateEmpty(), null, true, builtin);
            Assert.True(onEmpty.Committed);
            Assert.Equal(builtin.PackageVersion, onEmpty.Ledger.LastKnownGood!.PackageVersion);
            Assert.Null(onEmpty.Ledger.Pending);
        }

        [Fact]
        public void BeginColdStart_ActivationTimeoutThenCommit_EndToEndFlow()
        {
            BootPatchIdentity good = Identity("1.0.1", "digest-good");
            BootPatchIdentity bad = Identity("1.0.2", "digest-bad");

            // 首次安装：内置提交
            BootHealthLedger ledger = BootHealthGuard.CommitHealthy(BootHealthGuard.CreateEmpty(), null, true, Identity(BuiltinVersion, "digest-builtin")).Ledger;
            // 1.0.1 激活并提交健康
            ledger = BootHealthGuard.BeginActivation(ledger, good, "a1");
            ledger = BootHealthGuard.CommitHealthy(ledger, "a1", false, good).Ledger;
            Assert.Equal("1.0.1", ledger.LastKnownGood!.PackageVersion);

            // 1.0.2 激活中途崩溃：仅写入 Pending 后重载
            BootHealthLedger crashed = BootHealthGuard.ParseLedger(
                BootHealthGuard.SerializeLedger(BootHealthGuard.BeginActivation(ledger, bad, "a2")));
            BootColdStartDecision recovery = BootHealthGuard.BeginColdStart(crashed, false, MotherId, Target);
            Assert.True(recovery.ForceBuiltinOnly);
            Assert.Equal("PreviousActivationFailed", recovery.Reason);
            Assert.Equal("1.0.2", recovery.QuarantinedVersion);
            Assert.True(BootHealthGuard.IsVersionQuarantined(recovery.Ledger, MotherId, Target, "1.0.2"));
            Assert.Equal("1.0.1", recovery.Ledger.LastKnownGood!.PackageVersion);
            Assert.Null(recovery.Ledger.Pending);
        }

        [Fact]
        public void Store_Load_WhenNoFilesExist_ReturnsEmptyLedger()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "missing"));
            BootHealthLoadResult result = store.Load();
            Assert.False(result.Corrupted);
            Assert.False(result.RecoveredFromBackup);
            Assert.Null(result.ErrorMessage);
            BootHealthLedger ledger = result.Ledger;
            Assert.Null(ledger.Pending);
            Assert.Null(ledger.LastKnownGood);
            Assert.False(ledger.RemoteUpdatesDisabled);
            Assert.Empty(ledger.Quarantined);
            Assert.False(Directory.Exists(store.DirectoryPath));
        }

        [Fact]
        public void Store_SaveAndLoad_RoundTripsAtomically()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "state"));
            BootPatchIdentity first = Identity("1.0.1", "digest-1");
            BootHealthLedger ledger1 = BootHealthGuard.CommitHealthy(
                BootHealthGuard.BeginActivation(BootHealthGuard.CreateEmpty(), first, "a1"), "a1", false, first).Ledger;

            store.Save(ledger1);
            Assert.True(File.Exists(store.LedgerPath));
            Assert.False(File.Exists(store.BackupPath));
            Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.tmp.*"));

            BootHealthLoadResult loaded1 = store.Load();
            Assert.False(loaded1.Corrupted);
            Assert.False(loaded1.RecoveredFromBackup);
            Assert.Equal("1.0.1", loaded1.Ledger.LastKnownGood!.PackageVersion);
            Assert.Null(loaded1.Ledger.Pending);

            // 第二次保存：旧主文件成为备份
            BootPatchIdentity second = Identity("1.0.2", "digest-2");
            BootHealthLedger ledger2 = BootHealthGuard.BeginActivation(loaded1.Ledger, second, "a2");
            string savedLedger1 = File.ReadAllText(store.LedgerPath);
            store.Save(ledger2);
            Assert.True(File.Exists(store.BackupPath));
            Assert.Equal(savedLedger1, File.ReadAllText(store.BackupPath));
            Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.tmp.*"));

            BootHealthLoadResult loaded2 = store.Load();
            Assert.False(loaded2.Corrupted);
            Assert.False(loaded2.RecoveredFromBackup);
            Assert.Equal("a2", loaded2.Ledger.Pending!.AttemptId);
            Assert.Equal("1.0.1", loaded2.Ledger.LastKnownGood!.PackageVersion);
        }

        [Fact]
        public void Store_Load_CorruptPrimaryWithValidBackup_StaysCorruptedAndForcesBuiltin()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "recover"));
            BootHealthLedger v1 = BootHealthGuard.CommitHealthy(
                BootHealthGuard.CreateEmpty(), null, true, Identity(BuiltinVersion, "digest-builtin")).Ledger;
            store.Save(v1);
            store.Save(BootHealthGuard.BeginActivation(v1, Identity("1.0.1", "digest-1"), "a1"));

            const string garbage = "{ this is not valid json";
            File.WriteAllText(store.LedgerPath, garbage);

            BootHealthLoadResult result = store.Load();
            Assert.True(result.Corrupted);
            Assert.True(result.RecoveredFromBackup);
            Assert.Equal("1.0.0", result.Ledger.LastKnownGood!.PackageVersion);
            Assert.Null(result.Ledger.Pending);
            Assert.NotNull(result.ErrorMessage);
            Assert.Equal(garbage, File.ReadAllText(store.LedgerPath));

            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(result.Ledger, result.Corrupted, MotherId, Target);
            Assert.True(decision.ForceBuiltinOnly);
            Assert.True(decision.PreserveCorruptFiles);
            Assert.Equal("LedgerCorrupted", decision.Reason);
        }

        [Fact]
        public void Store_Load_PrimaryMissingWithBackup_StaysCorruptedAndForcesBuiltin()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "missing-primary"));
            BootHealthLedger v1 = BootHealthGuard.CreateEmpty();
            store.Save(v1);
            store.Save(BootHealthGuard.RecordPreloadFailure(v1, Identity("1.0.1", "digest-1")));
            File.Delete(store.LedgerPath);

            BootHealthLoadResult result = store.Load();
            Assert.True(result.Corrupted);
            Assert.True(result.RecoveredFromBackup);
            Assert.Empty(result.Ledger.Quarantined);

            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(result.Ledger, result.Corrupted, MotherId, Target);
            Assert.True(decision.ForceBuiltinOnly);
            Assert.True(decision.PreserveCorruptFiles);
        }

        [Fact]
        public void Store_Load_BothCorrupt_PreservesFilesAndForcesBuiltinOnColdStart()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "both-corrupt"));
            Directory.CreateDirectory(store.DirectoryPath);
            const string primaryGarbage = "corrupt-primary";
            const string backupGarbage = "{\"schemaVersion\":99}";
            File.WriteAllText(store.LedgerPath, primaryGarbage);
            File.WriteAllText(store.BackupPath, backupGarbage);

            BootHealthLoadResult result = store.Load();
            Assert.True(result.Corrupted);
            Assert.False(result.RecoveredFromBackup);
            Assert.NotNull(result.ErrorMessage);
            Assert.Equal("corrupt-primary", File.ReadAllText(store.LedgerPath));
            Assert.Equal(backupGarbage, File.ReadAllText(store.BackupPath));

            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(result.Ledger, result.Corrupted, MotherId, Target);
            Assert.True(decision.ForceBuiltinOnly);
            Assert.Equal("LedgerCorrupted", decision.Reason);
            Assert.True(decision.PreserveCorruptFiles);
            Assert.False(decision.LedgerChanged);

            // 裁决结果为保留坏文件：不调用 Save，文件保持原样。
            Assert.Equal("corrupt-primary", File.ReadAllText(store.LedgerPath));
            Assert.Equal(backupGarbage, File.ReadAllText(store.BackupPath));
        }

        [Fact]
        public void Store_Load_UnknownSchemaVersionOnlyCorrupts()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "unknown-schema"));
            Directory.CreateDirectory(store.DirectoryPath);
            string future = BootHealthGuard.SerializeLedger(BootHealthGuard.CreateEmpty())
                .Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2");
            File.WriteAllText(store.LedgerPath, future);

            BootHealthLoadResult result = store.Load();
            Assert.True(result.Corrupted);
            Assert.False(result.RecoveredFromBackup);
            Assert.Equal(future, File.ReadAllText(store.LedgerPath));

            BootColdStartDecision decision = BootHealthGuard.BeginColdStart(result.Ledger, result.Corrupted, MotherId, Target);
            Assert.True(decision.ForceBuiltinOnly);
            Assert.True(decision.PreserveCorruptFiles);
        }

        [Fact]
        public void Store_Load_CorruptPrimaryAndMissingBackup_IsCorrupted()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "corrupt-no-backup"));
            Directory.CreateDirectory(store.DirectoryPath);
            File.WriteAllBytes(store.LedgerPath, Array.Empty<byte>());

            BootHealthLoadResult result = store.Load();
            Assert.True(result.Corrupted);
            Assert.False(result.RecoveredFromBackup);
            Assert.True(File.Exists(store.LedgerPath));
        }

        [Fact]
        public void Store_AcquireBootLock_ExclusiveUntilDisposed()
        {
            var store = new BootHealthStore(Path.Combine(_root.FullName, "lock"));
            using (IDisposable first = store.AcquireBootLock())
            {
                Assert.True(File.Exists(store.LockPath));
                Assert.Throws<IOException>(() => store.AcquireBootLock());

                // 另一个 Store 实例（独立上下文）同样不能抢锁
                var other = new BootHealthStore(store.DirectoryPath);
                Assert.Throws<IOException>(() => other.AcquireBootLock());

                // 持锁期间可正常保存与读取
                store.Save(BootHealthGuard.CreateEmpty());
                Assert.False(store.Load().Corrupted);
            }

            using (IDisposable again = store.AcquireBootLock())
            {
                Assert.NotNull(again);
            }
        }

        [Fact]
        public void Store_ValidatesDirectoryPath()
        {
            Assert.Throws<ArgumentException>(() => new BootHealthStore(""));
            Assert.Throws<ArgumentException>(() => new BootHealthStore("   "));
            var store = new BootHealthStore(Path.Combine(_root.FullName, "validate"));
            Assert.Throws<ArgumentNullException>(() => store.Save(null!));
        }

        public void Dispose()
        {
            if (_root.Exists)
            {
                _root.Delete(recursive: true);
            }
        }

        private static BootPatchIdentity Identity(string version, string digest)
        {
            return new BootPatchIdentity(Target, MotherId, version, digest);
        }
    }
}
