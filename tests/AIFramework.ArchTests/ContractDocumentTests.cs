using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace AIFramework.ArchTests
{
    /// <summary>
    /// 切片边界契约卡守卫：每个 <c>src/AIFramework.Features/Feature.*</c> 目录必须有 <c>CONTRACT.md</c>，
    /// 内容不超过 60 个非空内容行，并包含稳定的职责、依赖/输入输出、禁止边界章节与本切片验收命令。
    /// <c>Interactions/</c> 是双边收口区，不是切片，跳过。
    /// 路径一律由 <see cref="CallerFilePathAttribute"/> 在编译期注入并回溯仓根，
    /// 严禁使用 <c>Environment.CurrentDirectory</c>（dotnet test 的工作目录在 bin/ 下）。
    /// </summary>
    public sealed class ContractDocumentTests
    {
        /// <summary>CONTRACT.md 的内容行数上限（空行不计入内容行）。</summary>
        private const int MaxContractContentLines = 60;

        private const string ContractFileName = "CONTRACT.md";
        private const string FeatureDirectoryPrefix = "Feature.";
        private const string InteractionsDirectoryName = "Interactions";
        private const string VerifySliceCommandPrefix = "pwsh tools/verify-slice.ps1 -Id ";

        [Fact]
        public void FeatureSliceScan_IsNotEmpty_AndSkipsInteractions()
        {
            string[] sliceDirectories = GetFeatureSliceDirectories();

            // 扫描静默失效（目录名规则变了、路径回溯错了）必须直接失败，不能 0 目录还绿。
            Assert.NotEmpty(sliceDirectories);

            foreach (string sliceDirectory in sliceDirectories)
            {
                string directoryName = Path.GetFileName(sliceDirectory);
                Assert.StartsWith(FeatureDirectoryPrefix, directoryName, StringComparison.Ordinal);
                Assert.NotEqual(InteractionsDirectoryName, directoryName);
            }
        }

        [Fact]
        public void EveryFeatureSlice_HasContractDocument()
        {
            foreach (string sliceDirectory in GetFeatureSliceDirectories())
            {
                string contractPath = Path.Combine(sliceDirectory, ContractFileName);
                Assert.True(
                    File.Exists(contractPath),
                    "切片缺少边界契约卡：" + ToRepoRelativePath(contractPath));
            }
        }

        [Fact]
        public void EveryContractDocument_StaysWithinLineBudget()
        {
            foreach (string sliceDirectory in GetFeatureSliceDirectories())
            {
                string contractPath = Path.Combine(sliceDirectory, ContractFileName);
                Assert.True(
                    File.Exists(contractPath),
                    "切片缺少边界契约卡，无法校验行数：" + ToRepoRelativePath(contractPath));

                int contentLineCount = CountContentLines(contractPath);
                Assert.True(
                    contentLineCount <= MaxContractContentLines,
                    "契约卡超出行数预算：" + ToRepoRelativePath(contractPath)
                    + " 内容行 " + contentLineCount + " > " + MaxContractContentLines);
            }
        }

        [Fact]
        public void EveryContractDocument_HasRequiredSectionsAndExactVerifyCommand()
        {
            foreach (string sliceDirectory in GetFeatureSliceDirectories())
            {
                string contractPath = Path.Combine(sliceDirectory, ContractFileName);
                Assert.True(
                    File.Exists(contractPath),
                    "切片缺少边界契约卡，无法校验结构：" + ToRepoRelativePath(contractPath));

                string sliceId = Path.GetFileName(sliceDirectory).Substring(FeatureDirectoryPrefix.Length);
                string markdown = File.ReadAllText(contractPath);
                IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, sliceId);
                Assert.True(
                    problems.Count == 0,
                    "契约卡结构不完整：" + ToRepoRelativePath(contractPath) + Environment.NewLine
                    + string.Join(Environment.NewLine, problems));
            }
        }

        [Fact]
        public void ValidateContractDocument_AcceptsMinimalCardAndBodyVerifyCommand()
        {
            const string markdown = @"
## 职责

只负责本切片内的确定性规则。

## 依赖与输出

依赖 Contracts 中的只读契约并输出意图。

## 禁止边界

禁止跨切片直接引用。

`pwsh tools/verify-slice.ps1 -Id ReplayBrowser`
";

            IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, "ReplayBrowser");

            Assert.Empty(problems);
        }

        [Fact]
        public void ValidateContractDocument_AcceptsNewSliceTemplateHeadings()
        {
            const string markdown = @"
# Feature.Template 切片边界契约

## 职责与状态

说明状态所有权。

## 输入与输出

说明命令、查询与输出。

## 禁止事项

说明禁止依赖。

## 验收

说明正常路径与边界反例。

`pwsh tools/verify-slice.ps1 -Id Template`
";

            IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, "Template");

            Assert.Empty(problems);
        }

        [Fact]
        public void ParseMarkdownSections_NormalizesOptionalHeadingNumbers()
        {
            const string markdown = @"
## 1. 职责定位

正文。

## 02. 输入与输出

正文。

## 3. 明确不做

正文。
";

            IReadOnlyList<ContractSection> sections = ParseMarkdownSections(markdown);

            Assert.Equal(3, sections.Count);
            Assert.Equal("职责定位", sections[0].Title);
            Assert.Equal("输入与输出", sections[1].Title);
            Assert.Equal("明确不做", sections[2].Title);
        }

        [Fact]
        public void ParseMarkdownSections_IgnoresFakeHeadingsInsideCodeFences()
        {
            const string markdown = @"
## 职责

真实职责正文。

```markdown
## 禁止边界
这段是代码块中的伪章节。
```

## 依赖

真实依赖正文。
";

            IReadOnlyList<ContractSection> sections = ParseMarkdownSections(markdown);

            Assert.Equal(2, sections.Count);
            Assert.Equal("职责", sections[0].Title);
            Assert.Equal("依赖", sections[1].Title);
        }

        [Theory]
        [InlineData("职责类", 0)]
        [InlineData("依赖/输入输出类", 1)]
        [InlineData("禁止边界类", 2)]
        public void ValidateContractDocument_RejectsMissingStableSection(
            string expectedCategory,
            int missingIndex)
        {
            var sections = new List<string>
            {
                "## 职责\n职责正文。",
                "## 依赖\n依赖正文。",
                "## 禁止\n禁止正文。",
                "## 验收\n`pwsh tools/verify-slice.ps1 -Id Sample`",
            };
            sections.RemoveAt(missingIndex);
            string markdown = string.Join("\n\n", sections);

            IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, "Sample");

            string problem = Assert.Single(problems);
            Assert.Contains(expectedCategory, problem, StringComparison.Ordinal);
            Assert.Contains("缺少", problem, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("职责类", 0, "## 职责")]
        [InlineData("依赖/输入输出类", 1, "## 依赖")]
        [InlineData("禁止边界类", 2, "## 禁止")]
        public void ValidateContractDocument_RejectsEmptyStableSection(
            string expectedCategory,
            int emptyIndex,
            string emptyHeading)
        {
            var sections = new List<string>
            {
                "## 职责\n职责正文。",
                "## 依赖\n依赖正文。",
                "## 禁止\n禁止正文。",
                "## 验收\n`pwsh tools/verify-slice.ps1 -Id Sample`",
            };
            sections[emptyIndex] = emptyHeading;
            string markdown = string.Join("\n\n", sections);

            IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, "Sample");

            string problem = Assert.Single(problems);
            Assert.Contains(expectedCategory, problem, StringComparison.Ordinal);
            Assert.Contains("没有非空正文", problem, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("Other")]
        [InlineData("SampleExtra")]
        public void ValidateContractDocument_RejectsInexactVerifySliceCommand(string actualSliceId)
        {
            string markdown = string.Join(
                "\n\n",
                "## 职责\n职责正文。",
                "## 依赖\n依赖正文。",
                "## 禁止\n禁止正文。",
                "## 验收\n`pwsh tools/verify-slice.ps1 -Id " + actualSliceId + "`");

            IReadOnlyList<string> problems = FindContractDocumentProblems(markdown, "Sample");

            string problem = Assert.Single(problems);
            Assert.Contains("verify-slice", problem, StringComparison.Ordinal);
        }

        /// <summary>
        /// 编译期拿到本文件绝对路径，向上两级即仓根：tests/AIFramework.ArchTests → tests → 仓根。
        /// </summary>
        private static string RepoRoot([CallerFilePath] string callerFile = "")
        {
            string? directory = Path.GetDirectoryName(callerFile);
            if (string.IsNullOrEmpty(directory))
            {
                throw new InvalidOperationException("无法从 CallerFilePath 得到测试源文件目录：" + callerFile);
            }

            return Path.GetFullPath(Path.Combine(directory, "..", ".."));
        }

        private static string[] GetFeatureSliceDirectories()
        {
            string featuresRoot = Path.Combine(RepoRoot(), "src", "AIFramework.Features");
            Assert.True(Directory.Exists(featuresRoot), "Features 工程目录不存在，路径回溯已失效：" + featuresRoot);

            var sliceDirectories = new List<string>();
            // 这里用「全量子目录 + 前缀过滤」而不是 Windows 通配符 "Feature.*"：
            // Win32 对 "名字.*" 这类模式的匹配语义有历史坑，前缀比较是确定行为。
            foreach (string directory in Directory.GetDirectories(featuresRoot))
            {
                if (Path.GetFileName(directory).StartsWith(FeatureDirectoryPrefix, StringComparison.Ordinal))
                {
                    sliceDirectories.Add(directory);
                }
            }

            sliceDirectories.Sort(StringComparer.Ordinal);
            return sliceDirectories.ToArray();
        }

        /// <summary>内容行 = 去掉首尾空白后非空的行；纯空行是排版分隔，不计入契约卡内容预算。</summary>
        private static int CountContentLines(string path)
        {
            int count = 0;
            foreach (string line in File.ReadLines(path))
            {
                if (line.Trim().Length > 0)
                {
                    count++;
                }
            }

            return count;
        }

        private static string ToRepoRelativePath(string path)
        {
            string root = RepoRoot() + Path.DirectorySeparatorChar;
            return path.StartsWith(root, StringComparison.Ordinal)
                ? path.Substring(root.Length).Replace('\\', '/')
                : path;
        }

        private static IReadOnlyList<string> FindContractDocumentProblems(string markdown, string sliceId)
        {
            IReadOnlyList<ContractSection> sections = ParseMarkdownSections(markdown);
            var problems = new List<string>();

            AddSectionProblems(
                sections,
                problems,
                "职责类",
                "职责/定位",
                IsResponsibilitySection);
            AddSectionProblems(
                sections,
                problems,
                "依赖/输入输出类",
                "依赖/契约/输入/输出",
                IsDependencyOrIoSection);
            AddSectionProblems(
                sections,
                problems,
                "禁止边界类",
                "禁止/禁区/不做",
                IsForbiddenBoundarySection);

            if (!ContainsExactVerifySliceCommand(markdown, sliceId))
            {
                problems.Add("缺少本切片的精确验收命令：" + VerifySliceCommandPrefix + sliceId);
            }

            return problems;
        }

        private static IReadOnlyList<ContractSection> ParseMarkdownSections(string markdown)
        {
            var sections = new List<ContractSection>();
            string? currentTitle = null;
            bool currentHasBody = false;
            bool inFence = false;
            char fenceMarker = '\0';
            int fenceLength = 0;

            using (var reader = new StringReader(markdown))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (TryReadCodeFence(
                        line,
                        out char marker,
                        out int length,
                        out bool hasTrailingContent))
                    {
                        if (!inFence)
                        {
                            inFence = true;
                            fenceMarker = marker;
                            fenceLength = length;
                            continue;
                        }

                        if (marker == fenceMarker && length >= fenceLength && !hasTrailingContent)
                        {
                            inFence = false;
                            fenceMarker = '\0';
                            fenceLength = 0;
                            continue;
                        }
                    }

                    if (inFence)
                    {
                        continue;
                    }

                    if (TryParseLevelTwoHeading(line, out string title))
                    {
                        if (currentTitle != null)
                        {
                            sections.Add(new ContractSection(currentTitle, currentHasBody));
                        }

                        currentTitle = title;
                        currentHasBody = false;
                        continue;
                    }

                    if (currentTitle != null && !IsAtxHeadingLine(line) && line.Trim().Length > 0)
                    {
                        currentHasBody = true;
                    }
                }
            }

            if (currentTitle != null)
            {
                sections.Add(new ContractSection(currentTitle, currentHasBody));
            }

            return sections;
        }

        private static void AddSectionProblems(
            IReadOnlyList<ContractSection> sections,
            IList<string> problems,
            string categoryName,
            string keywordHint,
            Func<string, bool> matchesTitle)
        {
            bool found = false;
            bool hasBody = false;

            foreach (ContractSection section in sections)
            {
                if (matchesTitle(section.Title))
                {
                    found = true;
                    if (section.HasBody)
                    {
                        hasBody = true;
                    }
                }
            }

            if (!found)
            {
                problems.Add("缺少" + categoryName + "章节（标题需含 " + keywordHint + "）");
            }
            else if (!hasBody)
            {
                problems.Add(categoryName + "章节没有非空正文");
            }
        }

        private static bool IsResponsibilitySection(string title)
        {
            return title.Contains("职责", StringComparison.Ordinal)
                || title.Contains("定位", StringComparison.Ordinal);
        }

        private static bool IsDependencyOrIoSection(string title)
        {
            return title.Contains("依赖", StringComparison.Ordinal)
                || title.Contains("契约", StringComparison.Ordinal)
                || title.Contains("输入", StringComparison.Ordinal)
                || title.Contains("输出", StringComparison.Ordinal);
        }

        private static bool IsForbiddenBoundarySection(string title)
        {
            return title.Contains("禁止", StringComparison.Ordinal)
                || title.Contains("禁区", StringComparison.Ordinal)
                || title.Contains("不做", StringComparison.Ordinal);
        }

        private static bool ContainsExactVerifySliceCommand(string markdown, string sliceId)
        {
            if (string.IsNullOrWhiteSpace(sliceId))
            {
                return false;
            }

            string command = VerifySliceCommandPrefix + sliceId;
            int searchStart = 0;
            while (searchStart < markdown.Length)
            {
                int commandIndex = markdown.IndexOf(command, searchStart, StringComparison.Ordinal);
                if (commandIndex < 0)
                {
                    return false;
                }

                int commandEnd = commandIndex + command.Length;
                if (commandEnd == markdown.Length
                    || !IsSliceIdContinuationCharacter(markdown[commandEnd]))
                {
                    return true;
                }

                searchStart = commandEnd;
            }

            return false;
        }

        private static bool IsSliceIdContinuationCharacter(char value)
        {
            return char.IsLetterOrDigit(value) || value == '_' || value == '-';
        }

        private static bool TryParseLevelTwoHeading(string line, out string title)
        {
            title = string.Empty;
            int leadingSpaces = 0;
            while (leadingSpaces < line.Length
                && leadingSpaces < 3
                && line[leadingSpaces] == ' ')
            {
                leadingSpaces++;
            }

            if (leadingSpaces + 1 >= line.Length
                || line[leadingSpaces] != '#'
                || line[leadingSpaces + 1] != '#')
            {
                return false;
            }

            int afterHashes = leadingSpaces + 2;
            if (afterHashes < line.Length
                && (line[afterHashes] == '#' || !char.IsWhiteSpace(line[afterHashes])))
            {
                return false;
            }

            string rawTitle = afterHashes < line.Length
                ? line.Substring(afterHashes).Trim()
                : string.Empty;
            rawTitle = TrimOptionalClosingHashes(rawTitle);
            title = StripOptionalHeadingNumbering(rawTitle);
            return true;
        }

        private static string TrimOptionalClosingHashes(string title)
        {
            int end = title.Length;
            while (end > 0 && title[end - 1] == '#')
            {
                end--;
            }

            if (end == title.Length)
            {
                return title;
            }

            if (end == 0)
            {
                return string.Empty;
            }

            return char.IsWhiteSpace(title[end - 1])
                ? title.Substring(0, end).TrimEnd()
                : title;
        }

        private static string StripOptionalHeadingNumbering(string title)
        {
            int digitEnd = 0;
            while (digitEnd < title.Length && char.IsDigit(title[digitEnd]))
            {
                digitEnd++;
            }

            if (digitEnd == 0 || digitEnd >= title.Length || title[digitEnd] != '.')
            {
                return title;
            }

            int contentStart = digitEnd + 1;
            while (contentStart < title.Length && char.IsWhiteSpace(title[contentStart]))
            {
                contentStart++;
            }

            return contentStart < title.Length ? title.Substring(contentStart) : title;
        }

        private static bool TryReadCodeFence(
            string line,
            out char marker,
            out int length,
            out bool hasTrailingContent)
        {
            marker = '\0';
            length = 0;
            hasTrailingContent = false;

            int leadingSpaces = 0;
            while (leadingSpaces < line.Length
                && leadingSpaces < 3
                && line[leadingSpaces] == ' ')
            {
                leadingSpaces++;
            }

            if (leadingSpaces >= line.Length
                || (line[leadingSpaces] != '`' && line[leadingSpaces] != '~'))
            {
                return false;
            }

            marker = line[leadingSpaces];
            int fenceEnd = leadingSpaces;
            while (fenceEnd < line.Length && line[fenceEnd] == marker)
            {
                fenceEnd++;
            }

            length = fenceEnd - leadingSpaces;
            if (length < 3)
            {
                return false;
            }

            hasTrailingContent = line.Substring(fenceEnd).Trim().Length > 0;
            return true;
        }

        private static bool IsAtxHeadingLine(string line)
        {
            int leadingSpaces = 0;
            while (leadingSpaces < line.Length
                && leadingSpaces < 3
                && line[leadingSpaces] == ' ')
            {
                leadingSpaces++;
            }

            if (leadingSpaces >= line.Length || line[leadingSpaces] != '#')
            {
                return false;
            }

            int hashEnd = leadingSpaces;
            while (hashEnd < line.Length && line[hashEnd] == '#')
            {
                hashEnd++;
            }

            int level = hashEnd - leadingSpaces;
            return level >= 1
                && level <= 6
                && (hashEnd == line.Length || char.IsWhiteSpace(line[hashEnd]));
        }

        private sealed class ContractSection
        {
            internal ContractSection(string title, bool hasBody)
            {
                Title = title;
                HasBody = hasBody;
            }

            internal string Title { get; }

            internal bool HasBody { get; }
        }
    }
}
