#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AIFramework.Boot.AOT
{
    /// <summary>一组可唯一标识远端补丁的身份：目标平台、母包 ID、包版本与补丁绑定摘要。</summary>
    public sealed class BootPatchIdentity
    {
        public BootPatchIdentity(string target, string motherId, string packageVersion, string bundleDigest)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                throw new ArgumentException("目标平台不能为空。", nameof(target));
            }

            if (string.IsNullOrWhiteSpace(motherId))
            {
                throw new ArgumentException("母包 ID 不能为空。", nameof(motherId));
            }

            if (string.IsNullOrWhiteSpace(packageVersion))
            {
                throw new ArgumentException("包版本不能为空。", nameof(packageVersion));
            }

            if (string.IsNullOrWhiteSpace(bundleDigest))
            {
                throw new ArgumentException("补丁绑定摘要不能为空。", nameof(bundleDigest));
            }

            Target = target;
            MotherId = motherId;
            PackageVersion = packageVersion;
            BundleDigest = bundleDigest;
        }

        public string Target { get; }

        public string MotherId { get; }

        public string PackageVersion { get; }

        public string BundleDigest { get; }
    }

    /// <summary>一次进行中的热更激活尝试（冷启动时若仍存在，说明上次激活未提交健康）。</summary>
    public sealed class BootPendingActivation
    {
        public BootPendingActivation(
            string target,
            string motherId,
            string packageVersion,
            string bundleDigest,
            string attemptId)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                throw new ArgumentException("目标平台不能为空。", nameof(target));
            }

            if (string.IsNullOrWhiteSpace(motherId))
            {
                throw new ArgumentException("母包 ID 不能为空。", nameof(motherId));
            }

            if (string.IsNullOrWhiteSpace(packageVersion))
            {
                throw new ArgumentException("包版本不能为空。", nameof(packageVersion));
            }

            if (string.IsNullOrWhiteSpace(bundleDigest))
            {
                throw new ArgumentException("补丁绑定摘要不能为空。", nameof(bundleDigest));
            }

            if (string.IsNullOrWhiteSpace(attemptId))
            {
                throw new ArgumentException("激活尝试 ID 不能为空。", nameof(attemptId));
            }

            Target = target;
            MotherId = motherId;
            PackageVersion = packageVersion;
            BundleDigest = bundleDigest;
            AttemptId = attemptId;
        }

        public string Target { get; }

        public string MotherId { get; }

        public string PackageVersion { get; }

        public string BundleDigest { get; }

        public string AttemptId { get; }

        public BootPatchIdentity ToIdentity()
        {
            return new BootPatchIdentity(Target, MotherId, PackageVersion, BundleDigest);
        }
    }

    /// <summary>启动健康账本：记录进行中的激活、最近已知健康补丁、隔离补丁与远端更新熔断状态。</summary>
    public sealed class BootHealthLedger
    {
        public BootHealthLedger(
            int schemaVersion,
            BootPendingActivation? pending,
            BootPatchIdentity? lastKnownGood,
            IReadOnlyList<BootPatchIdentity> quarantined,
            bool remoteUpdatesDisabled)
        {
            SchemaVersion = schemaVersion;
            Pending = pending;
            LastKnownGood = lastKnownGood;
            Quarantined = quarantined ?? throw new ArgumentNullException(nameof(quarantined));
            RemoteUpdatesDisabled = remoteUpdatesDisabled;
        }

        public int SchemaVersion { get; }

        public BootPendingActivation? Pending { get; }

        public BootPatchIdentity? LastKnownGood { get; }

        public IReadOnlyList<BootPatchIdentity> Quarantined { get; }

        public bool RemoteUpdatesDisabled { get; }
    }

    /// <summary>冷启动守卫的裁决结果。</summary>
    public sealed class BootColdStartDecision
    {
        public BootColdStartDecision(
            bool forceBuiltinOnly,
            string reason,
            BootHealthLedger ledger,
            bool ledgerChanged,
            string? quarantinedVersion = null,
            bool preserveCorruptFiles = false)
        {
            ForceBuiltinOnly = forceBuiltinOnly;
            Reason = reason;
            Ledger = ledger;
            LedgerChanged = ledgerChanged;
            QuarantinedVersion = quarantinedVersion;
            PreserveCorruptFiles = preserveCorruptFiles;
        }

        /// <summary>是否必须只运行内置资源（禁止使用远端热更）。</summary>
        public bool ForceBuiltinOnly { get; }

        /// <summary>裁决原因代码，例如 <c>LedgerCorrupted</c>、<c>PreviousActivationFailed</c>、<c>QuarantineCapReached</c>、<c>Normal</c>。</summary>
        public string Reason { get; }

        /// <summary>裁决后应持久化的新账本。</summary>
        public BootHealthLedger Ledger { get; }

        /// <summary>账本相对输入是否发生变化（调用方据此决定是否 <see cref="BootHealthStore.Save"/>）。</summary>
        public bool LedgerChanged { get; }

        /// <summary>因上次激活失败刚被隔离的补丁版本（仅 <c>PreviousActivationFailed</c> 时非空）。</summary>
        public string? QuarantinedVersion { get; }

        /// <summary>为 true 时必须保留损坏的账本文件，不得覆盖（防止坏文件被清空后放行远端）。</summary>
        public bool PreserveCorruptFiles { get; }
    }

    /// <summary>
    /// 启动健康守卫（纯函数）：根据上次启动账本裁决本次冷启动是否强制内置资源，
    /// 并维护隔离列表、激活前写入 Pending、健康后提交 LastKnownGood 的状态机。
    /// </summary>
    public static class BootHealthGuard
    {
        public const int CurrentSchemaVersion = 1;

        public const int MaxQuarantined = 16;

        public static BootHealthLedger CreateEmpty()
        {
            return new BootHealthLedger(CurrentSchemaVersion, null, null, new BootPatchIdentity[0], false);
        }

        /// <summary>
        /// 冷启动裁决：
        /// 1. 账本损坏 → 强制内置且不得覆写坏文件；
        /// 2. 存在属于当前母包与平台的 Pending → 该补丁上次激活失败，转入隔离并强制内置；
        /// 3. 存在属于旧母包或其他平台的 Pending → 清理陈旧 Pending，不阻断当前母包；
        /// 4. 远端更新已因隔离上限熔断 → 强制内置。
        /// </summary>
        public static BootColdStartDecision BeginColdStart(
            BootHealthLedger? loaded,
            bool ledgerCorrupted,
            string currentMotherId,
            string currentTarget)
        {
            if (ledgerCorrupted)
            {
                return new BootColdStartDecision(
                    true,
                    "LedgerCorrupted",
                    CreateEmpty(),
                    false,
                    null,
                    true);
            }

            if (loaded == null)
            {
                return new BootColdStartDecision(false, "Normal", CreateEmpty(), false);
            }

            if (string.IsNullOrWhiteSpace(currentMotherId))
            {
                throw new ArgumentException("当前母包 ID 不能为空。", nameof(currentMotherId));
            }

            if (string.IsNullOrWhiteSpace(currentTarget))
            {
                throw new ArgumentException("当前目标平台不能为空。", nameof(currentTarget));
            }

            BootHealthLedger ledger = loaded;
            bool changed = false;
            bool forceBuiltinOnly = ledger.RemoteUpdatesDisabled;
            string reason = forceBuiltinOnly ? "QuarantineCapReached" : "Normal";
            string? quarantinedVersion = null;

            if (ledger.Pending != null)
            {
                BootPendingActivation pending = ledger.Pending;
                if (string.Equals(pending.MotherId, currentMotherId, StringComparison.Ordinal)
                    && string.Equals(pending.Target, currentTarget, StringComparison.Ordinal))
                {
                    ledger = AddQuarantined(ledger, pending.ToIdentity(), clearPending: true, out _);
                    changed = true;
                    forceBuiltinOnly = true;
                    reason = "PreviousActivationFailed";
                    quarantinedVersion = pending.PackageVersion;
                }
                else
                {
                    ledger = new BootHealthLedger(
                        ledger.SchemaVersion,
                        null,
                        ledger.LastKnownGood,
                        ledger.Quarantined,
                        ledger.RemoteUpdatesDisabled);
                    changed = true;
                }
            }

            return new BootColdStartDecision(
                forceBuiltinOnly,
                reason,
                ledger,
                changed,
                quarantinedVersion);
        }

        /// <summary>按 (MotherId, Target, PackageVersion) 精确匹配隔离列表；同版本更换摘要仍视为隔离。</summary>
        public static bool IsVersionQuarantined(
            BootHealthLedger ledger,
            string motherId,
            string target,
            string packageVersion)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            for (int i = 0; i < ledger.Quarantined.Count; i++)
            {
                BootPatchIdentity item = ledger.Quarantined[i];
                if (string.Equals(item.MotherId, motherId, StringComparison.Ordinal)
                    && string.Equals(item.Target, target, StringComparison.Ordinal)
                    && string.Equals(item.PackageVersion, packageVersion, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 远端候选在预加载/校验阶段判定不可用：无条件按 <c>(MotherId, Target, PackageVersion)</c> 加入隔离列表
        /// （离线内置包不经过远端版本过滤，因此不会阻断内置启动）；满 <see cref="MaxQuarantined"/> 条时置
        /// <c>RemoteUpdatesDisabled</c> 且不淘汰旧项。
        /// </summary>
        public static BootHealthLedger RecordPreloadFailure(
            BootHealthLedger ledger,
            BootPatchIdentity candidate)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            return AddQuarantined(ledger, candidate, clearPending: false, out _);
        }

        /// <summary>激活前写入 Pending（崩溃/强杀后下次冷启动即判定上次激活失败）。</summary>
        public static BootHealthLedger BeginActivation(
            BootHealthLedger ledger,
            BootPatchIdentity candidate,
            string attemptId)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            if (string.IsNullOrWhiteSpace(attemptId))
            {
                throw new ArgumentException("激活尝试 ID 不能为空。", nameof(attemptId));
            }

            var pending = new BootPendingActivation(
                candidate.Target,
                candidate.MotherId,
                candidate.PackageVersion,
                candidate.BundleDigest,
                attemptId);

            return new BootHealthLedger(
                ledger.SchemaVersion,
                pending,
                ledger.LastKnownGood,
                ledger.Quarantined,
                ledger.RemoteUpdatesDisabled);
        }

        /// <summary>
        /// 热更入口报告健康：
        /// 内置路径直接更新 <c>LastKnownGood</c> 并不触及其他 Pending；
        /// 远端路径仅当 <c>Pending.AttemptId</c> 精确匹配 <paramref name="attemptId"/> 时才清空 Pending 并提交，
        /// 过期或重复回调直接忽略。返回 <c>changed=false</c> 时应丢弃返回的新账本。
        /// </summary>
        public static BootCommitResult CommitHealthy(
            BootHealthLedger ledger,
            string? attemptId,
            bool isBuiltin,
            BootPatchIdentity activeIdentity)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            if (activeIdentity == null)
            {
                throw new ArgumentNullException(nameof(activeIdentity));
            }

            if (isBuiltin)
            {
                return new BootCommitResult(
                    new BootHealthLedger(
                        ledger.SchemaVersion,
                        ledger.Pending,
                        activeIdentity,
                        ledger.Quarantined,
                        ledger.RemoteUpdatesDisabled),
                    true);
            }

            if (string.IsNullOrEmpty(attemptId)
                || ledger.Pending == null
                || !string.Equals(ledger.Pending.AttemptId, attemptId, StringComparison.Ordinal))
            {
                return new BootCommitResult(ledger, false);
            }

            BootPendingActivation pending = ledger.Pending;
            var committed = new BootPatchIdentity(
                pending.Target,
                pending.MotherId,
                pending.PackageVersion,
                pending.BundleDigest);

            return new BootCommitResult(
                new BootHealthLedger(
                    ledger.SchemaVersion,
                    null,
                    committed,
                    ledger.Quarantined,
                    ledger.RemoteUpdatesDisabled),
                true);
        }

        /// <summary>严格序列化账本为 JSON（UTF-8 无 BOM）。</summary>
        public static string SerializeLedger(BootHealthLedger ledger)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"schemaVersion\": ");
            sb.Append(ledger.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\n");

            sb.Append("  \"pending\": ");
            if (ledger.Pending == null)
            {
                sb.Append("null");
            }
            else
            {
                sb.Append("{\n");
                AppendIdentityFields(
                    sb,
                    ledger.Pending.Target,
                    ledger.Pending.MotherId,
                    ledger.Pending.PackageVersion,
                    ledger.Pending.BundleDigest,
                    "    ",
                    hasTrailingComma: true);
                sb.Append("      \"attemptId\": \"");
                AppendJsonEscaped(sb, ledger.Pending.AttemptId);
                sb.Append("\"\n    }");
            }

            sb.Append(",\n");
            sb.Append("  \"lastKnownGood\": ");
            if (ledger.LastKnownGood == null)
            {
                sb.Append("null");
            }
            else
            {
                sb.Append("{\n");
                AppendIdentityFields(
                    sb,
                    ledger.LastKnownGood.Target,
                    ledger.LastKnownGood.MotherId,
                    ledger.LastKnownGood.PackageVersion,
                    ledger.LastKnownGood.BundleDigest,
                    "    ",
                    hasTrailingComma: false);
                sb.Append("    }");
            }

            sb.Append(",\n");
            sb.Append("  \"quarantined\": [");
            if (ledger.Quarantined.Count > 0)
            {
                sb.Append('\n');
                for (int i = 0; i < ledger.Quarantined.Count; i++)
                {
                    BootPatchIdentity item = ledger.Quarantined[i];
                    sb.Append("    {\n");
                    AppendIdentityFields(
                        sb, item.Target, item.MotherId, item.PackageVersion, item.BundleDigest, "      ", hasTrailingComma: false);
                    sb.Append("    }");
                    if (i + 1 < ledger.Quarantined.Count)
                    {
                        sb.Append(',');
                    }

                    sb.Append('\n');
                }

                sb.Append("  ");
            }

            sb.Append("],\n");
            sb.Append("  \"remoteUpdatesDisabled\": ");
            sb.Append(ledger.RemoteUpdatesDisabled ? "true" : "false");
            sb.Append('\n');
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>严格解析账本 JSON；语法错误、缺字段、未知 schemaVersion 均抛 <see cref="InvalidDataException"/>。</summary>
        public static BootHealthLedger ParseLedger(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("健康账本 JSON 为空。");
            }

            var parser = new MinimalJsonReader(json);
            var root = parser.ReadRootObject();

            long schemaVersion = parser.ReadRequiredInt64(root, "schemaVersion");
            if (schemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    "不支持的健康账本 schemaVersion：" + schemaVersion.ToString(CultureInfo.InvariantCulture)
                    + "（仅支持 " + CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            BootPendingActivation? pending = null;
            object? pendingRaw = ReadNullableField(root, "pending");
            if (pendingRaw != null)
            {
                if (!(pendingRaw is Dictionary<string, object?> pendingObject))
                {
                    throw new InvalidDataException("健康账本字段 pending 必须是对象或 null。");
                }

                ReadIdentityFields(parser, pendingObject, "pending", out string pTarget, out string pMotherId, out string pVersion, out string pDigest);
                string attemptId = parser.ReadRequiredString(pendingObject, "attemptId");
                pending = new BootPendingActivation(pTarget, pMotherId, pVersion, pDigest, attemptId);
            }

            BootPatchIdentity? lastKnownGood = null;
            object? lkgRaw = ReadNullableField(root, "lastKnownGood");
            if (lkgRaw != null)
            {
                if (!(lkgRaw is Dictionary<string, object?> lkgObject))
                {
                    throw new InvalidDataException("健康账本字段 lastKnownGood 必须是对象或 null。");
                }

                ReadIdentityFields(parser, lkgObject, "lastKnownGood", out string lTarget, out string lMotherId, out string lVersion, out string lDigest);
                lastKnownGood = new BootPatchIdentity(lTarget, lMotherId, lVersion, lDigest);
            }

            List<object?> quarantinedRaw = parser.ReadRequiredArray(root, "quarantined");
            var quarantined = new List<BootPatchIdentity>(quarantinedRaw.Count);
            for (int i = 0; i < quarantinedRaw.Count; i++)
            {
                if (!(quarantinedRaw[i] is Dictionary<string, object?> item))
                {
                    throw new InvalidDataException("健康账本 quarantined 条目必须是对象。");
                }

                ReadIdentityFields(parser, item, "quarantined", out string qTarget, out string qMotherId, out string qVersion, out string qDigest);
                var identity = new BootPatchIdentity(qTarget, qMotherId, qVersion, qDigest);
                if (!ContainsIdentity(quarantined, identity))
                {
                    quarantined.Add(identity);
                }
            }

            bool remoteUpdatesDisabled = parser.ReadRequiredBool(root, "remoteUpdatesDisabled");

            return new BootHealthLedger(
                CurrentSchemaVersion,
                pending,
                lastKnownGood,
                quarantined,
                remoteUpdatesDisabled);
        }

        private static BootHealthLedger AddQuarantined(
            BootHealthLedger ledger,
            BootPatchIdentity identity,
            bool clearPending,
            out bool capped)
        {
            capped = ledger.Quarantined.Count >= MaxQuarantined;
            if (capped)
            {
                // 满 16 条：不淘汰旧项，保留现有隔离列表并熔断远端更新。
                if (ledger.RemoteUpdatesDisabled && !clearPending)
                {
                    return ledger;
                }

                return new BootHealthLedger(
                    ledger.SchemaVersion,
                    clearPending ? null : ledger.Pending,
                    ledger.LastKnownGood,
                    ledger.Quarantined,
                    true);
            }

            if (ContainsIdentity(ledger.Quarantined, identity))
            {
                if (!clearPending)
                {
                    return ledger;
                }

                return new BootHealthLedger(
                    ledger.SchemaVersion,
                    null,
                    ledger.LastKnownGood,
                    ledger.Quarantined,
                    ledger.RemoteUpdatesDisabled);
            }

            var list = new List<BootPatchIdentity>(ledger.Quarantined.Count + 1);
            for (int i = 0; i < ledger.Quarantined.Count; i++)
            {
                list.Add(ledger.Quarantined[i]);
            }

            list.Add(identity);
            bool disabled = ledger.RemoteUpdatesDisabled || list.Count >= MaxQuarantined;
            return new BootHealthLedger(
                ledger.SchemaVersion,
                clearPending ? null : ledger.Pending,
                ledger.LastKnownGood,
                list,
                disabled);
        }

        private static bool ContainsIdentity(IReadOnlyList<BootPatchIdentity> list, BootPatchIdentity identity)
        {
            for (int i = 0; i < list.Count; i++)
            {
                BootPatchIdentity item = list[i];
                if (string.Equals(item.MotherId, identity.MotherId, StringComparison.Ordinal)
                    && string.Equals(item.Target, identity.Target, StringComparison.Ordinal)
                    && string.Equals(item.PackageVersion, identity.PackageVersion, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static object? ReadNullableField(Dictionary<string, object?> obj, string key)
        {
            if (!obj.TryGetValue(key, out object? raw))
            {
                throw new InvalidDataException("健康账本缺少字段 '" + key + "'。");
            }

            return raw;
        }

        private static void ReadIdentityFields(
            MinimalJsonReader parser,
            Dictionary<string, object?> obj,
            string scope,
            out string target,
            out string motherId,
            out string packageVersion,
            out string bundleDigest)
        {
            try
            {
                target = parser.ReadRequiredString(obj, "target");
                motherId = parser.ReadRequiredString(obj, "motherId");
                packageVersion = parser.ReadRequiredString(obj, "packageVersion");
                bundleDigest = parser.ReadRequiredString(obj, "bundleDigest");
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException("健康账本 " + scope + " 字段无效：" + e.Message);
            }
        }

        private static void AppendIdentityFields(
            StringBuilder sb,
            string target,
            string motherId,
            string packageVersion,
            string bundleDigest,
            string indent,
            bool hasTrailingComma)
        {
            sb.Append(indent);
            sb.Append("\"target\": \"");
            AppendJsonEscaped(sb, target);
            sb.Append("\",\n");
            sb.Append(indent);
            sb.Append("\"motherId\": \"");
            AppendJsonEscaped(sb, motherId);
            sb.Append("\",\n");
            sb.Append(indent);
            sb.Append("\"packageVersion\": \"");
            AppendJsonEscaped(sb, packageVersion);
            sb.Append("\",\n");
            sb.Append(indent);
            sb.Append("\"bundleDigest\": \"");
            AppendJsonEscaped(sb, bundleDigest);
            sb.Append('"');
            if (hasTrailingComma)
            {
                sb.Append(",\n");
            }
            else
            {
                sb.Append('\n');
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
    }

    /// <summary><see cref="BootHealthGuard.CommitHealthy"/> 的结果。</summary>
    public sealed class BootCommitResult
    {
        public BootCommitResult(BootHealthLedger ledger, bool committed)
        {
            Ledger = ledger;
            Committed = committed;
        }

        /// <summary>提交后的新账本；<c>Committed=false</c> 时为原账本。</summary>
        public BootHealthLedger Ledger { get; }

        /// <summary>是否接受并应用了本次提交（过期/重复回调为 false）。</summary>
        public bool Committed { get; }
    }
}
