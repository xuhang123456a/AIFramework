#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using AIFramework.Contracts.Ports;

namespace AIFramework.Features.Mail
{
    /// <summary>
    /// 邮件子表行（纯数据）：一封邮件的静态定义，不含任何运行时状态。
    /// 运行时的"是否已领 / 收件天序号"由 <see cref="MailHandler"/> 按本行派生，禁止回写本结构。
    /// </summary>
    public readonly struct MailDef
    {
        public MailDef(int mailId, int rewardItemId, int rewardCount, int sendDayOffset)
        {
            MailId = mailId;
            RewardItemId = rewardItemId;
            RewardCount = rewardCount;
            SendDayOffset = sendDayOffset;
        }

        /// <summary>邮件唯一 ID（子表内不允许重复）。</summary>
        public int MailId { get; }

        /// <summary>附件道具 ID。</summary>
        public int RewardItemId { get; }

        /// <summary>附件数量，必须大于 0。</summary>
        public int RewardCount { get; }

        /// <summary>相对于"今天"第几天发的（0 = 今天，1 = 昨天…），用于生成收件时间。</summary>
        public int SendDayOffset { get; }
    }

    /// <summary>
    /// 本切片专属子表入口。表缺失或校验不过一律显式抛异常，禁止静默按空表继续。
    /// 布局（Phase 1 夹具）：小端 <c>[int32 rowCount]</c> + <c>rowCount × { int32 mailId; int32 rewardItemId; int32 rewardCount; int32 sendDayOffset; }</c>，单行 16 字节。
    /// </summary>
    public sealed class MailTables
    {
        private const string TableNameValue = "TbMail";

        private readonly MailDef[] _rows;

        public MailTables(IBinaryTableLoader loader)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            byte[]? payload = loader.Load(TableNameValue);
            if (payload == null)
            {
                throw new InvalidOperationException("邮件子表 '" + TableNameValue + "' 不存在，切片拒绝启用。");
            }

            _rows = Parse(payload);
        }

        /// <summary>子表行数（即邮箱初始邮件数）。</summary>
        public int Count
        {
            get { return _rows.Length; }
        }

        /// <summary>按子表物理下标取行；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
        public MailDef Get(int index)
        {
            if (index < 0 || index >= _rows.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index),
                    index,
                    "邮件子表下标必须在 0.." + (_rows.Length - 1) + " 之间。");
            }

            return _rows[index];
        }

        private static MailDef[] Parse(byte[] payload)
        {
            TbMailRow[] rawRows = TbMailReader.Parse(payload);
            MailDef[] rows = new MailDef[rawRows.Length];
            HashSet<int> seenMailIds = new HashSet<int>();
            for (int i = 0; i < rawRows.Length; i++)
            {
                TbMailRow raw = rawRows[i];
                int mailId = raw.MailId;
                int rewardItemId = raw.RewardItemId;
                int rewardCount = raw.RewardCount;
                int sendDayOffset = raw.SendDayOffset;

                if (!seenMailIds.Add(mailId))
                {
                    throw new InvalidDataException("邮件子表 mailId 重复：" + mailId + "。");
                }

                if (rewardCount <= 0)
                {
                    throw new InvalidDataException(
                        "邮件子表 rewardCount 必须大于 0，mailId " + mailId + " 实际为 " + rewardCount + "。");
                }

                rows[i] = new MailDef(mailId, rewardItemId, rewardCount, sendDayOffset);
            }

            return rows;
        }
    }
}
