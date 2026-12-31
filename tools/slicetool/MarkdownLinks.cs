using System.Text;
using System.Text.RegularExpressions;

namespace AIFramework.SliceTool;

// 文档链接守卫：检查 AGENTS.md、README.md、unity/README.md、Doc/*.md 与全部切片 CONTRACT.md 的相对链接。
// 忽略围栏代码块与等长反引号配对的行内代码，避免把规范示例当成链接。
public static class MarkdownLinks
{
    private static readonly Regex External = new(@"\A[A-Za-z][A-Za-z0-9+.-]*:", RegexOptions.CultureInvariant);
    private static readonly Regex DrivePath = new(@"\A[A-Za-z]:", RegexOptions.CultureInvariant);

    public sealed record Link(int Line, string Target);

    public static string[] BrokenLinks(string repoRoot)
    {
        var fullRoot = Path.GetFullPath(repoRoot);
        var targets = DocumentFiles(fullRoot);
        var errors = new List<string>();
        foreach (string relative in targets)
        {
            string text = File.ReadAllText(Path.Combine(fullRoot, relative));
            string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            foreach (var link in Parse(text))
            {
                if (IsExternal(link.Target)) continue;
                string? problem = Resolve(fullRoot, directory, link.Target, out _);
                if (problem != null) errors.Add($"{relative}:{link.Line} -> {link.Target}（{problem}）");
            }
        }
        return errors.ToArray();
    }

    public static void Check(string repoRoot)
    {
        var errors = BrokenLinks(repoRoot);
        if (errors.Length > 0)
            throw new InvalidDataException("文档断链：\n" + string.Join("\n", errors));
    }

    internal static string[] DocumentFiles(string repoRoot)
    {
        var files = new List<string>();
        foreach (string entry in new[] { "AGENTS.md", "README.md", "unity/README.md" })
            if (File.Exists(Path.Combine(repoRoot, entry))) files.Add(entry);
        void Add(string directory, string pattern)
        {
            string path = Path.Combine(repoRoot, directory);
            if (!Directory.Exists(path)) return;
            foreach (string file in Directory.GetFiles(path, pattern, SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(repoRoot, p).Replace('\\', '/')).Order(StringComparer.Ordinal))
                files.Add(file);
        }
        Add("Doc", "*.md");
        string features = Path.Combine(repoRoot, "src/AIFramework.Features");
        Add("src/AIFramework.Features", "CONTRACT.md");
        return files.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static bool IsExternal(string target)
    {
        if (target.StartsWith("//", StringComparison.Ordinal) || target.StartsWith('#') || target.Length == 0) return true;
        return !DrivePath.IsMatch(target) && External.IsMatch(target);
    }

    // 返回 null 表示合法；否则返回原因。resolved 为相对仓库根的路径（目录时可能为空串）。
    internal static string? Resolve(string repoRoot, string directory, string target, out string resolved)
    {
        resolved = "";
        string path = target;
        int cut = path.IndexOfAny(['#', '?']);
        if (cut >= 0) path = path[..cut];
        if (path.Length == 0) return null;
        if (path.Contains('\\')) return "不允许反斜杠";
        if (path.StartsWith('/') || DrivePath.IsMatch(path)) return "不允许绝对路径";
        var segments = new List<string>();
        if (directory.Length > 0) segments.AddRange(directory.Split('/'));
        foreach (string segment in path.Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) return "越出仓库根目录";
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        resolved = string.Join("/", segments);
        string full = Path.GetFullPath(Path.Combine(repoRoot, resolved));
        string rootFull = Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return "越出仓库根目录";
        if (!File.Exists(full) && !Directory.Exists(full)) return "目标不存在";
        return null;
    }

    // 整篇流式解析：保留行号映射，先遮蔽围栏代码块与跨行等长反引号行内代码，再提取可跨行的 [text](target)。
    public static Link[] Parse(string markdown)
    {
        string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        string withoutFences = MaskFencedCodeBlocks(normalized);
        string visible = MaskInlineCode(withoutFences);
        var links = new List<Link>();
        int position = 0;
        while (position < visible.Length)
        {
            int open = -1;
            for (int i = visible.IndexOf('[', position); i >= 0; i = visible.IndexOf('[', i + 1))
            {
                int slashes = 0;
                while (i - slashes - 1 >= 0 && visible[i - slashes - 1] == '\\') slashes++;
                if (slashes % 2 == 0) { open = i; break; }
            }
            if (open < 0) break;
            if (TryReadLink(visible, open, out string destination, out int end))
            {
                links.Add(new Link(LineOf(visible, open), destination));
                position = end;
            }
            else position = open + 1;
        }
        return links.ToArray();
    }

    private static int LineOf(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    private static string MaskFencedCodeBlocks(string text)
    {
        var lines = text.Split('\n');
        var sb = new StringBuilder(text.Length);
        string? fence = null;
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append('\n');
            string line = lines[i];
            string trimmed = line.TrimStart();
            var match = Regex.Match(trimmed, @"^(`{3,}|~{3,})");
            if (fence != null)
            {
                if (match.Success && match.Groups[1].Value[0] == fence[0] &&
                    match.Groups[1].Value.Length >= fence.Length &&
                    trimmed[match.Length..].Trim().Length == 0) fence = null;
                sb.Append(' ', line.Length);
                continue;
            }
            if (match.Success && (match.Groups[1].Value[0] == '~' || !trimmed[match.Length..].Contains('`')))
            {
                fence = match.Groups[1].Value;
                sb.Append(' ', line.Length);
                continue;
            }
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static string MaskInlineCode(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] != '`') { sb.Append(text[i++]); continue; }
            int run = 0;
            while (i + run < text.Length && text[i + run] == '`') run++;
            int search = i + run;
            int close = -1;
            while (search < text.Length)
            {
                if (text[search] == '\n' && search + 1 < text.Length && text[search + 1] == '\n') break;
                if (text[search] != '`') { search++; continue; }
                int closeRun = 0;
                while (search + closeRun < text.Length && text[search + closeRun] == '`') closeRun++;
                if (closeRun == run) { close = search; break; }
                search += closeRun;
            }
            if (close < 0)
            {
                sb.Append(text, i, run);
                i += run;
                continue;
            }
            int spanEnd = close + run;
            for (int k = i; k < spanEnd; k++) sb.Append(text[k] == '\n' ? '\n' : ' ');
            i = spanEnd;
        }
        return sb.ToString();
    }

    // open 为 '[' 的位置；返回 true 表示 [text](target) 完整解析，end 为右括号之后。
    private static bool TryReadLink(string visible, int open, out string destination, out int end)
    {
        destination = "";
        end = open + 1;
        int closeOffset = MatchingBracket(visible, open);
        if (closeOffset < 0 || closeOffset + 1 >= visible.Length || visible[closeOffset + 1] != '(') return false;
        return TryReadDestination(visible, closeOffset, out destination, out end);
    }

    // close 为 ']' 的位置。
    private static bool TryReadDestination(string line, int close, out string destination, out int end)
    {
        destination = "";
        end = close + 1;
        int start = close + 2;
        while (start < line.Length && char.IsWhiteSpace(line[start])) start++;
        int cursor;
        if (start < line.Length && line[start] == '<')
        {
            int angle = line.IndexOf('>', start + 1);
            if (angle < 0) return false;
            destination = line[(start + 1)..angle];
            cursor = angle + 1;
        }
        else
        {
            int depth = 0;
            cursor = start;
            while (cursor < line.Length)
            {
                char c = line[cursor];
                if (char.IsWhiteSpace(c)) break;
                if (c == '(') depth++;
                else if (c == ')')
                {
                    if (depth == 0) break;
                    depth--;
                }
                cursor++;
            }
            destination = line[start..cursor];
            // 可选的 "title" 紧随目标之后：跳过空白与引号包裹的标题，直到右括号。
            int after = cursor;
            while (after < line.Length && char.IsWhiteSpace(line[after])) after++;
            if (after < line.Length && after > cursor && line[after] is '\"' or '\'')
            {
                char quote = line[after];
                int titleEnd = line.IndexOf(quote, after + 1);
                if (titleEnd < 0) return false;
                cursor = titleEnd + 1;
                while (cursor < line.Length && char.IsWhiteSpace(line[cursor])) cursor++;
                if (cursor >= line.Length || line[cursor] != ')') return false;
                end = cursor + 1;
                return true;
            }
        }
        while (cursor < line.Length && char.IsWhiteSpace(line[cursor])) cursor++;
        if (cursor >= line.Length || line[cursor] != ')') return false;
        end = cursor + 1;
        return true;
    }

    private static int MatchingBracket(string line, int open)
    {
        int depth = 0;
        for (int i = open; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\n' && i + 1 < line.Length && line[i + 1] == '\n') return -1;
            if (c == '\\') { i++; continue; }
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }
}
