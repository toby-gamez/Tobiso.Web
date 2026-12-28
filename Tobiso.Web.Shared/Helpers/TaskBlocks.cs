using System.Text;
using System.Text.RegularExpressions;

namespace Tobiso.Web.Shared.Helpers;

/// <summary>
/// Article authoring blocks for worked examples:
/// <c>!!!priklad assignment !!!</c> and <c>!!!otazka sub-question !!!</c> (diacritics optional).
/// Both may span several lines and paragraphs; the closing <c>!!!</c> ends a line.
/// Examples are numbered through the article ("Příklad #1") and get an anchor for the table of
/// contents; sub-questions stay unnumbered.
/// Runs on the markdown source, before Markdig, so the block body stays ordinary markdown.
/// </summary>
public static class TaskBlocks
{
    private static readonly Regex OpenRx = new(@"^[ \t]*!!!(?<kind>p[řr][íi]klad|ot[áa]zka)(?![\p{L}\d])[ \t]*(?<rest>.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex NestedOpenRx = new(@"^[ \t]*!!!(tip|sidefact)\b", RegexOptions.IgnoreCase);

    /// <param name="content">Markdown source.</param>
    /// <param name="plain">Emit bold labels only, without wrapper elements (for the PDF export).</param>
    public static string Transform(string content, bool plain = false)
    {
        if (string.IsNullOrEmpty(content) || !content.Contains("!!!")) return content;

        var lines = content.Replace("\r\n", "\n").Split('\n');
        var result = new StringBuilder();
        var inCode = false;
        var examples = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```")) inCode = !inCode;

            var open = inCode ? Match.Empty : OpenRx.Match(lines[i]);
            if (!open.Success || !TryReadBody(lines, i, open.Groups["rest"].Value, out var body, out var end))
            {
                result.Append(lines[i]).Append('\n');
                continue;
            }

            var isExample = open.Groups["kind"].Value.StartsWith("p", StringComparison.OrdinalIgnoreCase);
            AppendBlock(result, isExample ? ++examples : null, body, plain);

            i = end;
        }

        return result.ToString().TrimEnd('\n');
    }

    // Collects the lines up to the closing "!!!". An unclosed block is left in the text as written.
    private static bool TryReadBody(string[] lines, int start, string first, out string body, out int end)
    {
        var collected = new List<string>();
        var nested = 0;
        var inCode = false;

        for (var i = start; i < lines.Length; i++)
        {
            var line = i == start ? first : lines[i];
            var trimmed = line.TrimEnd();
            if (trimmed.TrimStart().StartsWith("```")) inCode = !inCode;

            if (!inCode)
            {
                // The next example/question starts before this one was closed.
                if (i > start && OpenRx.IsMatch(line)) break;

                var opensNested = NestedOpenRx.IsMatch(line);
                if (opensNested) nested++;

                // A lone "!!!tip" line opens a callout rather than closing anything.
                if (trimmed.EndsWith("!!!") && !(opensNested && NestedOpenRx.Replace(trimmed, "").Length == 0))
                {
                    if (nested == 0)
                    {
                        collected.Add(trimmed[..^3]);
                        body = string.Join("\n", collected).Trim('\n', ' ', '\t');
                        end = i;
                        return true;
                    }
                    nested--;
                }
            }

            collected.Add(line);
        }

        body = string.Empty;
        end = start;
        return false;
    }

    // Blank lines around the body end the raw HTML blocks, so Markdig parses the body as markdown.
    private static void AppendBlock(StringBuilder sb, int? example, string body, bool plain)
    {
        var label = example is null ? "otázka" : $"příklad #{example}";
        if (plain)
        {
            sb.Append($"\n*{label.ToUpperInvariant()}*\n\n{body}\n\n");
            return;
        }

        sb.Append(example is null ? "\n<div class=\"task-question\">\n" : $"\n<div class=\"task-box\" id=\"priklad-{example}\">\n");
        sb.Append($"<div class=\"task-label\">{label}</div>\n");
        sb.Append("<div class=\"task-body\">\n\n");
        sb.Append(body);
        sb.Append("\n\n</div>\n</div>\n\n");
    }
}
