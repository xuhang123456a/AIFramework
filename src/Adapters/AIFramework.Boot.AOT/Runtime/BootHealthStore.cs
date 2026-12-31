#nullable enable
using System;
using System.IO;
using System.Text;

namespace AIFramework.Boot.AOT
{
    /// <summary><see cref="BootHealthStore.Load"/> 的读取结果。</summary>
    public sealed class BootHealthLoadResult
    {
        public BootHealthLoadResult(
            BootHealthLedger ledger,
            bool corrupted,
            bool recoveredFromBackup,
            string? errorMessage)
        {
            Ledger = ledger;
            Corrupted = corrupted;
            RecoveredFromBackup = recoveredFromBackup;
            ErrorMessage = errorMessage;
        }

        /// <summary>解析成功的账本；主备均损坏或均不存在时为 <see cref="BootHealthGuard.CreateEmpty"/>。</summary>
        public BootHealthLedger Ledger { get; }

        /// <summary>主文件与备份均损坏（或主文件损坏且备份不可用）。</summary>
        public bool Corrupted { get; }

        /// <summary>是否从 <c>ledger.json.bak</c> 恢复。</summary>
        public bool RecoveredFromBackup { get; }

        public string? ErrorMessage { get; }
    }

    /// <summary>
    /// 启动健康账本的持久化存储（纯 <see cref="System.IO"/>，不依赖 Unity）：
    /// 独占启动锁、主文件 + 备份文件读取回退、写临时文件 → 备份 → 原子替换。
    /// 损坏文件永不删除或覆盖，由调用方按 <see cref="BootColdStartDecision.PreserveCorruptFiles"/> 处理。
    /// </summary>
    public sealed class BootHealthStore
    {
        public const string LedgerFileName = "ledger.json";

        public const string BackupFileName = "ledger.json.bak";

        public const string LockFileName = "boot.lock";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly string _directoryPath;

        public BootHealthStore(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                throw new ArgumentException("账本目录不能为空。", nameof(directoryPath));
            }

            _directoryPath = directoryPath;
        }

        public string DirectoryPath
        {
            get { return _directoryPath; }
        }

        public string LedgerPath
        {
            get { return Path.Combine(_directoryPath, LedgerFileName); }
        }

        public string BackupPath
        {
            get { return Path.Combine(_directoryPath, BackupFileName); }
        }

        public string LockPath
        {
            get { return Path.Combine(_directoryPath, LockFileName); }
        }

        /// <summary>
        /// 在 <c>boot.lock</c> 上以 <see cref="FileShare.None"/> 独占打开并返回释放句柄；
        /// 已被其他实例持有时抛 <see cref="IOException"/>。
        /// </summary>
        public IDisposable AcquireBootLock()
        {
            Directory.CreateDirectory(_directoryPath);
            FileStream stream;
            try
            {
                stream = new FileStream(
                    LockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException e)
            {
                throw new IOException("启动锁被占用：" + LockPath, e);
            }

            return stream;
        }

        /// <summary>
        /// 读取账本：主文件不存在时尝试备份；主文件解析失败时回退备份；
        /// 主备均损坏时返回 <c>Corrupted=true</c> 且不触碰任何文件。
        /// </summary>
        public BootHealthLoadResult Load()
        {
            bool primaryExists = File.Exists(LedgerPath);
            bool backupExists = File.Exists(BackupPath);
            if (!primaryExists && !backupExists)
            {
                return new BootHealthLoadResult(BootHealthGuard.CreateEmpty(), false, false, null);
            }

            string? primaryError = null;
            if (primaryExists)
            {
                try
                {
                    string json = ReadAllTextStrict(LedgerPath);
                    return new BootHealthLoadResult(BootHealthGuard.ParseLedger(json), false, false, null);
                }
                catch (Exception e) when (e is InvalidDataException || e is IOException || e is ArgumentException)
                {
                    primaryError = e.Message;
                }
            }

            if (backupExists)
            {
                try
                {
                    string json = ReadAllTextStrict(BackupPath);
                    // 主账本缺失或损坏时，备份仅用于诊断/历史视图，绝不将异常状态降级为正常远端更新模式。
                    return new BootHealthLoadResult(
                        BootHealthGuard.ParseLedger(json),
                        corrupted: true,
                        recoveredFromBackup: true,
                        errorMessage: "主账本异常（" + (primaryError ?? "缺失") + "），已保留损坏现场并强制内置");
                }
                catch (Exception e) when (e is InvalidDataException || e is IOException || e is ArgumentException)
                {
                    return new BootHealthLoadResult(
                        BootHealthGuard.CreateEmpty(),
                        true,
                        false,
                        "主账本：" + (primaryError ?? "缺失") + "；备份：" + e.Message);
                }
            }

            return new BootHealthLoadResult(
                BootHealthGuard.CreateEmpty(),
                true,
                false,
                "主账本损坏且无可用备份：" + primaryError);
        }

        /// <summary>
        /// 原子保存：创建目录 → 写同目录临时文件并 <c>Flush(true)</c> → 旧主文件复制到备份 → 替换主文件。
        /// </summary>
        public void Save(BootHealthLedger ledger)
        {
            if (ledger == null)
            {
                throw new ArgumentNullException(nameof(ledger));
            }

            string json = BootHealthGuard.SerializeLedger(ledger);
            byte[] bytes = Utf8NoBom.GetBytes(json);

            Directory.CreateDirectory(_directoryPath);

            string tempPath = Path.Combine(_directoryPath, LedgerFileName + ".tmp." + Guid.NewGuid().ToString("N"));
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(LedgerPath))
                {
                    string backupTempPath = Path.Combine(
                        _directoryPath, BackupFileName + ".tmp." + Guid.NewGuid().ToString("N"));
                    try
                    {
                        File.Copy(LedgerPath, backupTempPath, overwrite: true);
                        ReplaceFile(backupTempPath, BackupPath);
                    }
                    finally
                    {
                        TryDelete(backupTempPath);
                    }
                }

                ReplaceFile(tempPath, LedgerPath);
            }
            finally
            {
                TryDelete(tempPath);
            }
        }

        private static string ReadAllTextStrict(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
            {
                throw new InvalidDataException("健康账本文件为空：" + path);
            }

            int offset = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                offset = 3;
            }

            return Utf8NoBom.GetString(bytes, offset, bytes.Length - offset);
        }

        private static void ReplaceFile(string source, string destination)
        {
            if (File.Exists(destination))
            {
                File.Replace(source, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(source, destination);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // 清理临时文件失败不影响主流程；残留文件不会覆盖主文件。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
