#nullable enable
using System;
using System.Collections.Generic;

namespace AIFramework.Features.Mail
{
    /// <summary>邮件面板视图接口：只负责展示与把领取/删除抛给 Presenter。</summary>
    public interface IMailView
    {
        /// <summary>点击领取（参数为邮件 ID）。</summary>
        event Action<int>? OnClaimClicked;

        /// <summary>点击删除（参数为邮件 ID）。</summary>
        event Action<int>? OnDeleteClicked;

        /// <summary>邮件列表（不含已过期）。</summary>
        void RenderMails(IReadOnlyList<MailItemViewData> mails);
    }
}
