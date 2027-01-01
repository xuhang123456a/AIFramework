#nullable enable
using System;
using System.IO;
using System.Text;

namespace AIFramework.Boot.AOT
{
    /// <summary>
    /// AOT 阶段零依赖、定容滚动启动诊断日志（写入 <c>persistentDataPath/aifw-boot/v1/logs/</c>）：
    /// <list type="bullet">
    /// <item>每次冷启动将上一轮 <c>boot-current.log</c> 轮转为 <c>boot-prev.log</c>，保证闪退/黑屏证据跨重启保留。</item>
    /// <item>单文件受 <see cref="MaxFileBytes"/> 上限保护（默认 64 KB），避免无限膨胀。</item>
    /// <item>所有 I/O 异常内部吞并，写日志失败绝不阻断或拖垮游戏冷启动。</item>
    /// </list>
    /// </summary>
    public sealed class BootDiagnosticsLog
    {
        public const string CurrentFileName = "boot-current.log";
        public const string PreviousFileName = "boot-prev.log";
        public const long DefaultMaxFileBytes = 64 * 1024;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _sync = new object();
        private readonly string _directory;
        private readonly string _currentPath;
        private readonly string _previousPath;
        private readonly long _maxFileBytes;

        public BootDiagnosticsLog(string directory, long maxFileBytes = DefaultMaxFileBytes)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new ArgumentException("日志目录不能为空。", nameof(directory));
            }

            _directory = Path.GetFullPath(directory.Trim());
            _currentPath = Path.Combine(_directory, CurrentFileName);
            _previousPath = Path.Combine(_directory, PreviousFileName);
            _maxFileBytes = maxFileBytes < 1024 ? 1024 : maxFileBytes;
        }

        public string CurrentLogPath => _currentPath;
        public string PreviousLogPath => _previousPath;
        public long MaxFileBytes => _maxFileBytes;

        /// <summary>开启新一轮冷启动日志会话（自动轮转上一轮日志为 <c>boot-prev.log</c>）。</summary>
        public void BeginSession(string? header = null)
        {
            lock (_sync)
            {
                try
                {
                    Directory.CreateDirectory(_directory);
                    RotateUnlocked();
                    string line = FormatLine("SESSION", string.IsNullOrWhiteSpace(header) ? "cold_start" : header!.Trim());
                    File.WriteAllText(_currentPath, line, Utf8NoBom);
                }
                catch (Exception)
                {
                    // 日志持久化失败不得阻断启动。
                }
            }
        }

        /// <summary>追加一条启动诊断记录；超限时自动轮转。</summary>
        public void Write(string category, string message)
        {
            lock (_sync)
            {
                try
                {
                    Directory.CreateDirectory(_directory);
                    if (File.Exists(_currentPath))
                    {
                        var info = new FileInfo(_currentPath);
                        if (info.Length >= _maxFileBytes)
                        {
                            RotateUnlocked();
                        }
                    }

                    string line = FormatLine(category, message);
                    File.AppendAllText(_currentPath, line, Utf8NoBom);
                }
                catch (Exception)
                {
                    // 日志持久化失败不得阻断启动。
                }
            }
        }

        /// <summary>持久化一条结构化启动遥测事件（纯 BCL 参数，零引擎依赖）。</summary>
        public void WriteTelemetry(
            string kind,
            long elapsedMs,
            string packageName,
            string? target = null,
            string? motherId = null,
            string? mode = null,
            string? version = null,
            string? reason = null,
            int quarantinedCount = 0,
            bool ledgerCorrupted = false,
            bool forcedBuiltin = false,
            string? detail = null)
        {
            var sb = new StringBuilder(160);
            sb.Append("kind=").Append(Sanitize(kind))
              .Append(" elapsedMs=").Append(elapsedMs)
              .Append(" pkg=").Append(Sanitize(packageName));
            if (!string.IsNullOrEmpty(target)) sb.Append(" target=").Append(Sanitize(target));
            if (!string.IsNullOrEmpty(motherId)) sb.Append(" motherId=").Append(Sanitize(motherId));
            if (!string.IsNullOrEmpty(mode)) sb.Append(" mode=").Append(Sanitize(mode));
            if (!string.IsNullOrEmpty(version)) sb.Append(" version=").Append(Sanitize(version));
            if (!string.IsNullOrEmpty(reason)) sb.Append(" reason=").Append(Sanitize(reason));
            sb.Append(" quarantined=").Append(quarantinedCount)
              .Append(" corrupted=").Append(ledgerCorrupted)
              .Append(" forcedBuiltin=").Append(forcedBuiltin);
            if (!string.IsNullOrEmpty(detail)) sb.Append(" detail=").Append(Sanitize(detail));
            Write("TELEMETRY", sb.ToString());
        }

        /// <summary>读取当前轮次日志文本（不存在或不可读时返回空串）。</summary>
        public string ReadCurrentLog()
        {
            return ReadFileSafe(_currentPath);
        }

        /// <summary>读取上一轮冷启动日志文本（用于闪退/异常重启后上报或排查）。</summary>
        public string ReadPreviousLog()
        {
            return ReadFileSafe(_previousPath);
        }

        private void RotateUnlocked()
        {
            if (!File.Exists(_currentPath))
            {
                return;
            }

            if (File.Exists(_previousPath))
            {
                File.Delete(_previousPath);
            }

            File.Move(_currentPath, _previousPath);
        }

        private string ReadFileSafe(string path)
        {
            lock (_sync)
            {
                try
                {
                    return File.Exists(path) ? File.ReadAllText(path, Utf8NoBom) : string.Empty;
                }
                catch (Exception)
                {
                    return string.Empty;
                }
            }
        }

        private static string FormatLine(string category, string message)
        {
            string cleanCat = string.IsNullOrWhiteSpace(category) ? "INFO" : Sanitize(category);
            string cleanMsg = Sanitize(message);
            return "[" + DateTime.UtcNow.ToString("O") + "] [" + cleanCat + "] " + cleanMsg + "\n";
        }

        private static string Sanitize(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string clean = value!.Replace("\r", " ").Replace("\n", " ");
            return RedactTokens(clean);
        }

        private static string RedactTokens(string input)
        {
            // 对 URL 查询参数中的 token/key/sig/auth 做基础脱敏，避免启动日志泄露凭据。
            int queryIndex = input.IndexOf('?');
            if (queryIndex < 0)
            {
                return input;
            }

            var sb = new StringBuilder(input.Length);
            int cursor = 0;
            while (cursor < input.Length)
            {
                int q = input.IndexOf('?', cursor);
                if (q < 0)
                {
                    sb.Append(input, cursor, input.Length - cursor);
                    break;
                }

                sb.Append(input, cursor, q - cursor + 1);
                int end = q + 1;
                while (end < input.Length && !char.IsWhiteSpace(input[end]))
                {
                    end++;
                }

                sb.Append("[REDACTED_QUERY]");
                cursor = end;
            }

            return sb.ToString();
        }
    }
}
