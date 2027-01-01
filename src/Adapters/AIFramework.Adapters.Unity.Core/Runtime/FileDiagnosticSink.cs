#nullable enable
using System;
using System.IO;
using System.Text;
using AIFramework.Contracts.Ports;

namespace AIFramework.Adapters.Unity
{
    /// <summary>
    /// 热更层定容滚动诊断落盘实现（实现 <see cref="ILogger"/>，可直接注入 <c>StructuredDiagnosticLogger</c> 作为 <c>sink</c>）：
    /// 将已脱敏的结构化诊断条目写入本地受限滚动日志（<c>diag-current.log</c> / <c>diag-prev.log</c>），
    /// 供线上故障排查与主动上报导出；所有 I/O 错误内部吞并，不阻断游戏主循环。
    /// </summary>
    public sealed class FileDiagnosticSink : ILogger
    {
        public const string CurrentFileName = "diag-current.log";
        public const string PreviousFileName = "diag-prev.log";
        public const long DefaultMaxFileBytes = 256 * 1024;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _sync = new object();
        private readonly string _directory;
        private readonly string _currentPath;
        private readonly string _previousPath;
        private readonly long _maxFileBytes;
        private readonly ILogger? _mirror;

        public FileDiagnosticSink(
            string directory,
            long maxFileBytes = DefaultMaxFileBytes,
            ILogger? mirror = null)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new ArgumentException("诊断日志目录不能为空。", nameof(directory));
            }

            _directory = Path.GetFullPath(directory.Trim());
            _currentPath = Path.Combine(_directory, CurrentFileName);
            _previousPath = Path.Combine(_directory, PreviousFileName);
            _maxFileBytes = maxFileBytes < 2048 ? 2048 : maxFileBytes;
            _mirror = mirror;
        }

        public string CurrentLogPath => _currentPath;
        public string PreviousLogPath => _previousPath;

        public void Info(string message)
        {
            AppendLineSafe("INFO", message);
            _mirror?.Info(message);
        }

        public void Warn(string message)
        {
            AppendLineSafe("WARN", message);
            _mirror?.Warn(message);
        }

        public void Error(string message)
        {
            AppendLineSafe("ERROR", message);
            _mirror?.Error(message);
        }

        public string ReadCurrentLog() => ReadSafe(_currentPath);
        public string ReadPreviousLog() => ReadSafe(_previousPath);

        private void AppendLineSafe(string level, string message)
        {
            string line = "[" + DateTime.UtcNow.ToString("O") + "] [" + level + "] "
                + (string.IsNullOrEmpty(message) ? string.Empty : message.Replace("\r", " ").Replace("\n", " "))
                + "\n";

            lock (_sync)
            {
                try
                {
                    Directory.CreateDirectory(_directory);
                    if (File.Exists(_currentPath) && new FileInfo(_currentPath).Length >= _maxFileBytes)
                    {
                        if (File.Exists(_previousPath))
                        {
                            File.Delete(_previousPath);
                        }

                        File.Move(_currentPath, _previousPath);
                    }

                    File.AppendAllText(_currentPath, line, Utf8NoBom);
                }
                catch (Exception)
                {
                    // 磁盘故障不得影响业务主循环。
                }
            }
        }

        private string ReadSafe(string path)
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
    }
}
