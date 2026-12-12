#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace AIFramework.TableGen
{
    /// <summary>仓库布局推断：默认目标目录都相对仓库根解析，保证从任意工作目录跑结果一致。</summary>
    public static class RepoLayout
    {
        /// <summary>从给定目录向上找含 <c>AIFramework.Pure.sln</c> 的目录；找不到返回 <c>null</c>。</summary>
        /// <param name="startDirectory">起点目录。</param>
        /// <returns>仓库根绝对路径或 <c>null</c>。</returns>
        public static string? FindRoot(string startDirectory)
        {
            if (string.IsNullOrWhiteSpace(startDirectory))
            {
                return null;
            }

            DirectoryInfo? current;
            try
            {
                current = new DirectoryInfo(Path.GetFullPath(startDirectory));
            }
            catch (ArgumentException)
            {
                return null;
            }

            while (current != null)
            {
                if (File.Exists(Path.Combine(current.FullName, "AIFramework.Pure.sln")))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            return null;
        }
    }

    /// <summary>
    /// 命令行入口：<c>dotnet run --project tools/tablegen -- [选项]</c>。
    /// <para>
    /// 退出码与 <c>tools/viewgen</c> 对齐：<c>0</c> 成功、<c>1</c> 漂移（<c>--check</c> 不一致）、
    /// <c>2</c> 用法/环境错误、<c>3</c> 表定义不合法。CI 只关心 <c>0</c> 与非 <c>0</c>。
    /// </para>
    /// </summary>
    public static class TableGenCli
    {
        /// <summary>成功。</summary>
        public const int ExitSuccess = 0;

        /// <summary>漂移：重新生成的结果与目标目录不一致。</summary>
        public const int ExitDrift = 1;

        /// <summary>用法或环境错误（参数非法、目录不存在等）。</summary>
        public const int ExitUsage = 2;

        /// <summary>表定义不合法（未知列类型、行字段缺失、值类型不匹配等）。</summary>
        public const int ExitInvalidTable = 3;

        private static readonly string[] DefaultTargetRelativePaths =
        {
            Path.Combine("unity", "Assets", "StreamingAssets", "AIFrameworkDemo"),
            Path.Combine("src", "Adapters", "AIFramework.Adapters.Console", "DemoTables")
        };

        /// <summary>执行一次 CLI。</summary>
        /// <param name="args">命令行参数（不含 exe 名）。</param>
        /// <param name="output">标准输出（测试可注入 <see cref="StringWriter"/>）。</param>
        /// <param name="error">标准错误。</param>
        /// <param name="workingDirectory">解析相对路径的基准目录；默认当前工作目录。</param>
        /// <returns>退出码。</returns>
        public static int Run(string[] args, TextWriter output, TextWriter error, string? workingDirectory = null)
        {
            if (args == null)
            {
                throw new ArgumentNullException(nameof(args));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            if (error == null)
            {
                throw new ArgumentNullException(nameof(error));
            }

            string baseDirectory = Path.GetFullPath(workingDirectory ?? Directory.GetCurrentDirectory());

            string? tablesDirectory = null;
            string? luban = null;
            string? codeManifest = null;
            var targets = new List<string>();
            var verifyDirectories = new List<string>();
            bool check = false;
            bool genCode = false;
            bool checkCode = false;
            bool help = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "--check":
                        check = true;
                        break;

                    case "--gen-code":
                        genCode = true;
                        break;

                    case "--check-code":
                        checkCode = true;
                        break;

                    case "-h":
                    case "--help":
                        help = true;
                        break;

                    case "--tables":
                        if (i + 1 >= args.Length)
                        {
                            return Fail(error, "--tables 需要一个目录参数。");
                        }

                        tablesDirectory = args[++i];
                        break;

                    case "--code-manifest":
                        if (i + 1 >= args.Length)
                        {
                            return Fail(error, "--code-manifest 需要一个文件路径参数。");
                        }

                        codeManifest = args[++i];
                        break;

                    case "--out":
                        if (i + 1 >= args.Length)
                        {
                            return Fail(error, "--out 需要一个目录参数。");
                        }

                        targets.Add(args[++i]);
                        break;

                    case "--luban":
                        if (i + 1 >= args.Length)
                        {
                            return Fail(error, "--luban 需要 LubanRunner.dll 的路径。");
                        }

                        luban = args[++i];
                        break;

                    case "--verify-against":
                        if (i + 1 >= args.Length)
                        {
                            return Fail(error, "--verify-against 需要一个目录参数。");
                        }

                        verifyDirectories.Add(args[++i]);
                        break;

                    default:
                        return Fail(error, "未知参数：" + arg);
                }
            }

            if (help)
            {
                PrintUsage(output);
                return ExitSuccess;
            }

            string? repoRoot = RepoLayout.FindRoot(baseDirectory);

            if (tablesDirectory == null)
            {
                if (repoRoot == null)
                {
                    return Fail(error, "找不到仓库根（AIFramework.Pure.sln），请用 --tables 显式指定表定义目录。");
                }

                tablesDirectory = Path.Combine(repoRoot, "tables");
            }

            string resolvedTables = ResolvePath(baseDirectory, tablesDirectory);
            string codeRoot = repoRoot ?? baseDirectory;
            string resolvedManifest = codeManifest != null
                ? ResolvePath(baseDirectory, codeManifest)
                : Path.Combine(codeRoot, "tools", "tablegen", "table-codegen.json");

            if (genCode && checkCode)
            {
                return Fail(error, "--gen-code 与 --check-code 不能同时指定。");
            }

            bool codeOnly = (genCode || checkCode)
                && !check
                && targets.Count == 0
                && verifyDirectories.Count == 0
                && luban == null;

            if (codeOnly)
            {
                int codeExit = ExecuteCodeGenOrCheck(
                    genCode, checkCode, codeRoot, resolvedTables, resolvedManifest, output, error);
                return codeExit;
            }

            if (targets.Count == 0)
            {
                string root = repoRoot ?? baseDirectory;
                for (int i = 0; i < DefaultTargetRelativePaths.Length; i++)
                {
                    targets.Add(Path.Combine(root, DefaultTargetRelativePaths[i]));
                }
            }

            IReadOnlyList<SchemaExport> exports;
            try
            {
                exports = luban == null
                    ? TableExporter.ExportDirectory(resolvedTables)
                    : LubanExport.Export(resolvedTables, ResolvePath(baseDirectory, luban));
            }
            catch (DirectoryNotFoundException ex)
            {
                return Fail(error, ex.Message);
            }
            catch (TableGenException ex)
            {
                error.WriteLine("表定义不合法：" + ex.Message);
                return ExitInvalidTable;
            }
            catch (IOException ex)
            {
                return Fail(error, "读取表定义失败：" + ex.Message);
            }

            if (check)
            {
                int worst = ExitSuccess;
                for (int i = 0; i < targets.Count; i++)
                {
                    string target = ResolvePath(baseDirectory, targets[i]);
                    IReadOnlyList<TableDifference> differences = TableComparison.CompareDirectory(exports, target);
                    if (differences.Count == 0)
                    {
                        output.WriteLine("一致 " + target + "（" + exports.Count + " 张表）");
                        continue;
                    }

                    worst = ExitDrift;
                    error.WriteLine("配置表已漂移：" + target);
                    for (int k = 0; k < differences.Count; k++)
                    {
                        error.WriteLine("  - [" + KindLabel(differences[k].Kind) + "] " + differences[k].Detail);
                    }
                }

                if (worst != ExitSuccess)
                {
                    error.WriteLine("请执行：pwsh tools/export-tables.ps1 重新导出后提交 .bin。");
                    return worst;
                }

                output.WriteLine("--check 通过：" + exports.Count + " 张表 × " + targets.Count + " 个目标目录逐字节一致。");
            }
            else if (verifyDirectories.Count == 0)
            {
                // 只有在"既不 --check、也没有 --verify-against"时才是导出写盘模式。
                // 给了 --verify-against 就必须保持只读：否则会先把目标目录覆盖成正确内容，
                // 再去比对，等于自证（历史上就是这么错的，CI 里永远绿）。
                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        string target = ResolvePath(baseDirectory, targets[i]);
                        Directory.CreateDirectory(target);
                        for (int k = 0; k < exports.Count; k++)
                        {
                            File.WriteAllBytes(
                                Path.Combine(target, exports[k].TableName + ".bin"),
                                exports[k].Bytes);
                        }

                        output.WriteLine("已导出 " + exports.Count + " 张表 → " + target);
                        for (int k = 0; k < exports.Count; k++)
                        {
                            output.WriteLine(
                                "  " + exports[k].TableName + ".bin  " + exports[k].Bytes.Length
                                + " 字节, " + exports[k].RowCount + " 行");
                        }
                    }
                }
                catch (IOException ex)
                {
                    return Fail(error, "写入导出结果失败：" + ex.Message);
                }
                catch (UnauthorizedAccessException ex)
                {
                    return Fail(error, "写入导出结果被拒绝：" + ex.Message);
                }
            }

            // 只读比对既有产物目录：绝不写盘，漂移即返回 ExitDrift。
            for (int i = 0; i < verifyDirectories.Count; i++)
            {
                string verifyTarget = ResolvePath(baseDirectory, verifyDirectories[i]);
                IReadOnlyList<TableDifference> differences = TableComparison.CompareDirectory(exports, verifyTarget);
                output.WriteLine("与既有产物比对：" + verifyTarget);
                if (differences.Count == 0)
                {
                    output.WriteLine("  " + exports.Count + " 张表全部逐字节一致。");
                    continue;
                }

                error.WriteLine("与既有产物不一致：" + verifyTarget);
                for (int k = 0; k < differences.Count; k++)
                {
                    error.WriteLine("  - [" + KindLabel(differences[k].Kind) + "] " + differences[k].Detail);
                }

                return ExitDrift;
            }

            if (genCode || checkCode)
            {
                int codeExit = ExecuteCodeGenOrCheck(
                    genCode, checkCode, codeRoot, resolvedTables, resolvedManifest, output, error);
                if (codeExit != ExitSuccess)
                {
                    return codeExit;
                }
            }

            return ExitSuccess;
        }

        private static int ExecuteCodeGenOrCheck(
            bool genCode,
            bool checkCode,
            string repoRoot,
            string resolvedTables,
            string resolvedManifest,
            TextWriter output,
            TextWriter error)
        {
            try
            {
                if (genCode)
                {
                    IReadOnlyList<TableCodeGenFileResult> generated =
                        TableCodeGenerator.GenerateAll(repoRoot, resolvedTables, resolvedManifest);
                    output.WriteLine("已生成/校验 " + generated.Count + " 份强类型表读取器 (*Reader.g.cs)：");
                    for (int i = 0; i < generated.Count; i++)
                    {
                        string suffix = generated[i].CreatedMeta ? " (+ .meta)" : string.Empty;
                        output.WriteLine("  " + generated[i].TableName + "Reader.g.cs" + suffix);
                    }

                    return ExitSuccess;
                }

                if (checkCode)
                {
                    IReadOnlyList<string> drifts =
                        TableCodeGenerator.CheckAll(repoRoot, resolvedTables, resolvedManifest);
                    if (drifts.Count == 0)
                    {
                        output.WriteLine("--check-code 通过：全部强类型表读取器与表定义一致。");
                        return ExitSuccess;
                    }

                    error.WriteLine("强类型表读取器已漂移：");
                    for (int i = 0; i < drifts.Count; i++)
                    {
                        error.WriteLine("  - " + drifts[i]);
                    }

                    error.WriteLine("请执行：dotnet run --project tools/tablegen -- --gen-code 重新生成后提交。");
                    return ExitDrift;
                }

                return ExitSuccess;
            }
            catch (DirectoryNotFoundException ex)
            {
                return Fail(error, ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                return Fail(error, ex.Message);
            }
            catch (TableGenException ex)
            {
                error.WriteLine("表代码生成定义不合法：" + ex.Message);
                return ExitInvalidTable;
            }
            catch (IOException ex)
            {
                return Fail(error, "读写表代码生成产物失败：" + ex.Message);
            }
        }

        private static string KindLabel(TableDifferenceKind kind)
        {
            switch (kind)
            {
                case TableDifferenceKind.Missing:
                    return "缺失";
                case TableDifferenceKind.Content:
                    return "内容不一致";
                case TableDifferenceKind.Extra:
                    return "多余";
                default:
                    return kind.ToString();
            }
        }

        private static string ResolvePath(string baseDirectory, string path)
        {
            return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(baseDirectory, path));
        }

        private static int Fail(TextWriter error, string message)
        {
            error.WriteLine(message);
            error.WriteLine("用 --help 查看用法。");
            return ExitUsage;
        }

        /// <summary>打印用法。</summary>
        /// <param name="output">输出目标。</param>
        public static void PrintUsage(TextWriter output)
        {
            output.WriteLine("用法：dotnet run --project tools/tablegen -- [选项]");
            output.WriteLine();
            output.WriteLine("选项：");
            output.WriteLine("  --tables <dir>           JSON 表定义目录（默认：<仓库根>/tables）");
            output.WriteLine("  --out <dir>              输出目录，可重复；省略时写两个默认目标：");
            output.WriteLine("                             unity/Assets/StreamingAssets/AIFrameworkDemo");
            output.WriteLine("                             src/Adapters/AIFramework.Adapters.Console/DemoTables");
            output.WriteLine("  --check                  只校验：把 JSON 重新编码并与目标目录逐字节比对（漂移返回 1，不写盘）");
            output.WriteLine("  --gen-code               为全部表生成强类型 Tb*Reader.g.cs（含缺失 .meta）");
            output.WriteLine("  --check-code             校验全部 Tb*Reader.g.cs 与表定义一致性（漂移返回 1）");
            output.WriteLine("  --code-manifest <file>   表代码生成清单路径（默认：tools/tablegen/table-codegen.json）");
            output.WriteLine("  --luban <LubanRunner.dll> 通过 Luban 的 aifw-bin 目标导出框架二进制格式");
            output.WriteLine("  --verify-against <dir>   只读比对指定目录的既有产物，可重复；漂移返回 1，绝不写盘");
            output.WriteLine("                           （给了本选项即进入只读模式，不会再导出覆盖目标目录）");
            output.WriteLine("  -h, --help               打印本帮助");
            output.WriteLine();
            output.WriteLine("退出码：0 成功 / 1 漂移 / 2 用法或环境错误 / 3 表定义不合法");
        }
    }

    internal static class Program
    {
        private static int Main(string[] args)
        {
            return TableGenCli.Run(args, Console.Out, Console.Error);
        }
    }
}
