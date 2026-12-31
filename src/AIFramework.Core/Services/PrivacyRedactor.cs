#nullable enable
using System;
using System.Text.RegularExpressions;

namespace AIFramework.Core.Services
{
    /// <summary>
    /// 纯确定性隐私脱敏器：在日志落盘、错误聚合与请求诊断前清除凭据、令牌、邮箱与长数字账号，
    /// 同时保留错误码、状态码、<c>CorrelationId</c>、<c>OperationId</c> 等排障信息。
    /// 不使用 <c>RegexOptions.Compiled</c>，确保 Android IL2CPP AOT 兼容且冷启开销最低。
    /// </summary>
    public static class PrivacyRedactor
    {
        public const string RedactedPlaceholder = "[REDACTED]";
        public const string RedactedJwtPlaceholder = "[REDACTED_JWT]";
        public const string RedactedEmailPlaceholder = "[REDACTED_EMAIL]";
        public const string RedactedNumberPlaceholder = "[REDACTED_NUM]";

        private static readonly string[] SensitiveHeaderNames =
        {
            "authorization",
            "proxy-authorization",
            "cookie",
            "set-cookie",
            "x-api-key",
            "x-auth-token",
            "x-session-token",
            "x-access-token",
            "x-secret",
            "x-refresh-token"
        };

        private static readonly Regex HeaderLineSecretPattern = new Regex(
            @"(?im)(^|[\r\n]\s*)(authorization|proxy-authorization|cookie|set-cookie|x-api-key|x-auth-token|x-session-token|x-access-token|x-refresh-token|x-secret)(\s*:\s*)([^\r\n]+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex BearerPattern = new Regex(
            @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]+",
            RegexOptions.CultureInvariant);

        private static readonly Regex JwtPattern = new Regex(
            @"\beyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\b",
            RegexOptions.CultureInvariant);

        // 支持 JSON 字符串内的转义引号（如 \"），避免在转义处提前截断导致后半段明文残留。
        private static readonly Regex JsonSecretPattern = new Regex(
            "(?i)(\"(?:password|passwd|pwd|secret|client_secret|secret_key|private_key|token|access_token|refresh_token|id_token|api_key|apikey|x-api-key|x-auth-token|x-session-token|x-access-token|x-refresh-token|x-secret|session_key|authorization|cookie|set-cookie)\"\\s*:\\s*\")((?:[^\"\\\\]|\\\\.)*)(\")",
            RegexOptions.CultureInvariant);

        private static readonly Regex KvSecretPattern = new Regex(
            @"(?i)(?<![A-Za-z0-9_-])(password|passwd|pwd|secret|client_secret|secret_key|private_key|token|access_token|refresh_token|id_token|api_key|apikey|x-api-key|x-auth-token|x-session-token|x-access-token|x-refresh-token|x-secret|session_key|authorization|cookie|set-cookie)(\s*[:=]\s*)([^\s&;,\]\}""']+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex EmailPattern = new Regex(
            @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
            RegexOptions.CultureInvariant);

        // 匹配手机号、银行卡号、身份证类 11~19 位连续纯数字（排除前后紧邻字母/数字/连字符/下划线的哈希或标识符片段）。
        private static readonly Regex LongDigitPattern = new Regex(
            @"(?<![A-Za-z0-9_-])\d{11,19}(?![A-Za-z0-9_-])",
            RegexOptions.CultureInvariant);

        /// <summary>判断 HTTP 请求/响应头是否属于敏感头。</summary>
        public static bool IsSensitiveHeader(string? headerName)
        {
            if (string.IsNullOrWhiteSpace(headerName))
            {
                return false;
            }

            string trimmed = headerName!.Trim();
            for (int i = 0; i < SensitiveHeaderNames.Length; i++)
            {
                if (string.Equals(trimmed, SensitiveHeaderNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>对单个头字段值进行脱敏：敏感头直接整体替换为 <see cref="RedactedPlaceholder"/>。</summary>
        public static string RedactHeaderValue(string? headerName, string? value)
        {
            if (IsSensitiveHeader(headerName))
            {
                return RedactedPlaceholder;
            }

            return Redact(value);
        }

        /// <summary>对诊断文本执行确定性隐私脱敏；<c>null</c> 返回空串。</summary>
        public static string Redact(string? input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            string text = input!;
            text = HeaderLineSecretPattern.Replace(text, "$1$2$3" + RedactedPlaceholder);
            text = BearerPattern.Replace(text, "$1 " + RedactedPlaceholder);
            text = JwtPattern.Replace(text, RedactedJwtPlaceholder);
            text = JsonSecretPattern.Replace(text, "$1" + RedactedPlaceholder + "$3");
            text = KvSecretPattern.Replace(text, "$1$2" + RedactedPlaceholder);
            text = EmailPattern.Replace(text, RedactedEmailPlaceholder);
            text = LongDigitPattern.Replace(text, RedactedNumberPlaceholder);
            return text;
        }
    }
}
