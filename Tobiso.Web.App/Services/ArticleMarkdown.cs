using System.Text;
using System.Text.RegularExpressions;

namespace Tobiso.Web.App.Services;

/// <summary>Article markup rules shared by the web renderer (<c>MarkdownContent</c>) and the PDF export,
/// so both understand the same syntax. A new authoring rule belongs here.</summary>
public static class ArticleMarkdown
{
    // Figure caption/source lines only, so bare URLs become links.
    private static readonly Markdig.MarkdownPipeline _captionPipeline =
        Markdig.MarkdownExtensions.UseAutoLinks(new Markdig.MarkdownPipelineBuilder()).Build();

    public static string ReplaceArrows(string content) => content
        .Replace(" -> ", " <i data-lucide=\"arrow-right\"></i> ")
        .Replace("->", "<i data-lucide=\"arrow-right\"></i>");

    /// <summary><c>!!!tip</c> / <c>!!!sidefact</c> callouts, matched on the rendered HTML.</summary>
    public static string ApplyCallouts(string html)
    {
        // Callout blocks: !!!tip ... !!! and !!!sidefact ... !!!
        // These are regex-matched on the rendered HTML (similar to the intro pattern above).
        // Authors write !!!tip some tip content !!! in the markdown source.
        // Structure mirrors docs/design/PostBody.dc.html: an icon badge next to a
        // stacked label+body column, using Lucide icons (Organic design system).
        var tipRegex = new Regex(@"!!!tip\s+(.*?)\s*!!!", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = tipRegex.Replace(html, m =>
            $"<div class=\"callout-tip\"><div class=\"callout-tip-icon\"><i data-lucide=\"lightbulb\"></i></div><div><div class=\"callout-label\">Tip</div>{m.Groups[1].Value}</div></div>");
        // Clean up empty <p> tags that may wrap the opening/closing markers
        html = Regex.Replace(html, @"<p>\s*!!!tip\s*</p>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<p>\s*!!!\s*</p>", "");

        var sidefactRegex = new Regex(@"!!!sidefact\s+(.*?)\s*!!!", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = sidefactRegex.Replace(html, m =>
            $"<div class=\"callout-sidefact\"><div class=\"callout-sidefact-icon\"><i data-lucide=\"info\"></i></div><div><div class=\"callout-label\">Zajímavost</div>{m.Groups[1].Value}</div></div>");
        html = Regex.Replace(html, @"<p>\s*!!!sidefact\s*</p>", "", RegexOptions.IgnoreCase);

        return html;
    }

    /// <summary>Turns fraction placeholders and sub/sup tags that Markdig escaped inside code back into markup.</summary>
    public static string RestoreMathInCode(string html)
    {
        // Unescape math placeholders inside HTML-escaped <code> blocks
        try
        {
            var codeRx = new Regex("<code([^>]*)>(.*?)</code>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            // Only the fraction placeholder spans and attribute-less <sub>/<sup> tags are un-escaped;
            // any other escaped markup in code stays literal.
            var escapedMathRx = new Regex(@"&lt;span class='math-inline' data-math=&quot;(.*?)&quot;&gt;&lt;/span&gt;", RegexOptions.Singleline);
            var escapedSubSupRx = new Regex(@"&lt;(/?)(sub|sup)&gt;", RegexOptions.IgnoreCase);
            html = codeRx.Replace(html, m =>
            {
                var codeAttrs = m.Groups[1].Value;
                var inner = m.Groups[2].Value;
                var restored = escapedMathRx.Replace(inner, sm =>
                    $"<span class='math-inline' data-math=\"{System.Net.WebUtility.HtmlDecode(sm.Groups[1].Value)}\"></span>");
                restored = escapedSubSupRx.Replace(restored, sm => $"<{sm.Groups[1].Value}{sm.Groups[2].Value.ToLowerInvariant()}>");
                if (restored != inner)
                    return $"<code{codeAttrs}>{restored}</code>";
                return m.Value;
            });
        }
        catch { }
        return html;
    }

    public static (string, Dictionary<string, string>) ProtectCodeRegions(string input)
    {
        var regions = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(input)) return (string.Empty, regions);

        int counter = 0;
        var rx = new Regex(@"(?ms)(```.*?```)", RegexOptions.Singleline);
        var result = rx.Replace(input, m =>
        {
            var key = $"__PROTECTED_CODE_{counter}__";
            regions[key] = m.Value;
            counter++;
            return key;
        });

        return (result, regions);
    }

    public static string RestoreCodeRegions(string input, Dictionary<string, string> regions)
    {
        if (regions == null || regions.Count == 0) return input;
        var result = input;
        foreach (var kv in regions)
            result = result.Replace(kv.Key, kv.Value);
        return result;
    }


    // ──────────────────────────────────────────────────────────────────────────
    // Strikethrough syntax: #s#text#s# → <del>text</del>
    // ──────────────────────────────────────────────────────────────────────────

    public static string ReplaceStrikethroughSyntax(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains("#s#")) return input ?? string.Empty;
        var (protectedText, regions) = ProtectCodeRegions(input);
        var rx = new Regex(@"#s#(.*?)#s#", RegexOptions.Singleline);
        var result = rx.Replace(protectedText, m => $"<del>{m.Groups[1].Value}</del>");
        return RestoreCodeRegions(result, regions);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Mailto link normalisation
    // ──────────────────────────────────────────────────────────────────────────

    public static string ReplaceMarkdownMailtoInText(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains("mailto:", StringComparison.OrdinalIgnoreCase))
            return input ?? string.Empty;

        var mdMailtoRegex = new Regex(@"\[([^\]]+)\]\((mailto:([^\)\s]+)(\?[^\)]*)?)\)", RegexOptions.IgnoreCase);
        return mdMailtoRegex.Replace(input, match =>
        {
            try
            {
                var linkText = match.Groups[1].Value;
                var full = match.Groups[2].Value;
                var mailto = full.Substring("mailto:".Length);
                var parts = mailto.Split('?', 2);
                var address = parts[0] ?? "";
                var encodedQuery = "";
                if (parts.Length > 1 && !string.IsNullOrEmpty(parts[1]))
                {
                    encodedQuery = string.Join("&",
                        parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries)
                            .Select(p =>
                            {
                                var kv = p.Split('=', 2);
                                var k = kv[0];
                                var v = kv.Length > 1 ? kv[1] : "";
                                return $"{Uri.EscapeDataString(k)}={Uri.EscapeDataString(Uri.UnescapeDataString(v))}";
                            })
                    );
                }
                var href = "mailto:" + address + (string.IsNullOrEmpty(encodedQuery) ? "" : "?" + encodedQuery);
                return $"[{linkText}]({href})";
            }
            catch
            {
                return match.Value;
            }
        });
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Image group pre-processing
    // ──────────────────────────────────────────────────────────────────────────

    public static string PreprocessImageGroups(string content)
    {
        if (string.IsNullOrEmpty(content)) return content;

        var paras = Regex.Split(content, @"\r?\n[ \t]*\r?\n")
                         .Select(p => p.Trim('\r', '\n', ' ', '\t'))
                         .ToList();

        var imgRx = new Regex(@"^!\[([^\]]*)\]\(([^)]+)\)\s*$");
        var result = new List<string>();
        int i = 0;

        while (i < paras.Count)
        {
            var para = paras[i];
            if (string.IsNullOrWhiteSpace(para)) { i++; continue; }

            var imgM = imgRx.Match(para);
            if (!imgM.Success) { result.Add(para); i++; continue; }

            int srcIdx = -1;
            for (int j = i + 1; j < paras.Count && j <= i + 3; j++)
            {
                if (string.IsNullOrWhiteSpace(paras[j])) continue;
                if (paras[j].StartsWith("Zdroj") || paras[j].StartsWith("Autor"))
                { srcIdx = j; break; }
            }

            var imgSrc = imgM.Groups[2].Value;
            var imgAlt = System.Net.WebUtility.HtmlEncode(imgM.Groups[1].Value);

            if (srcIdx < 0)
            {
                result.Add($"<figure class=\"post-figure\"><div class=\"washed\"><img src=\"{imgSrc}\" alt=\"{imgAlt}\" /></div></figure>");
                i++;
                continue;
            }

            // Caption paragraphs sit between the image and the "Zdroj:"/"Autor:" line.
            var captionParts = new List<string>();
            for (int j = i + 1; j < srcIdx; j++)
            {
                if (!string.IsNullOrWhiteSpace(paras[j]))
                    captionParts.Add(paras[j].Trim());
            }
            var captionRaw = string.Join(" ", captionParts);
            var sourceRaw = paras[srcIdx].Trim();

            // data-caption/data-source feed the click-to-enlarge lightbox (plain text, HTML-encoded).
            var captionAttr = System.Net.WebUtility.HtmlEncode(captionRaw);
            var sourceAttr = System.Net.WebUtility.HtmlEncode(sourceRaw);

            // The visible figcaption runs through Markdig so authored links/bold still work.
            var captionHtml = StripParagraphTag(Markdig.Markdown.ToHtml(captionRaw, _captionPipeline));
            var sourceHtml = StripParagraphTag(Markdig.Markdown.ToHtml(sourceRaw, _captionPipeline));

            // Images sourced "Zdroj: Tobiso" are our own renders/diagrams and stay full-width/inline
            // rather than floating right with wrapped text, per editorial convention.
            var isTobisoSource = sourceRaw.Contains("Zdroj: Tobiso", StringComparison.OrdinalIgnoreCase);
            var figureClass = isTobisoSource ? "post-figure post-figure--static" : "post-figure";

            var sb = new System.Text.StringBuilder();
            sb.Append($"<figure class=\"{figureClass}\">");
            sb.Append($"<div class=\"washed\"><img src=\"{imgSrc}\" alt=\"{imgAlt}\" data-caption=\"{captionAttr}\" data-source=\"{sourceAttr}\" /></div>");
            if (!string.IsNullOrWhiteSpace(captionHtml) || !string.IsNullOrWhiteSpace(sourceHtml))
            {
                sb.Append("<figcaption>");
                if (!string.IsNullOrWhiteSpace(captionHtml))
                    sb.Append($"<span class=\"post-figure-caption\">{captionHtml}</span>");
                if (!string.IsNullOrWhiteSpace(sourceHtml))
                    sb.Append($"<span class=\"post-figure-source\">{sourceHtml}</span>");
                sb.Append("</figcaption>");
            }
            sb.Append("</figure>");
            result.Add(sb.ToString());

            i = srcIdx + 1;
        }

        return string.Join("\n\n", result.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    public static string StripParagraphTag(string html)
    {
        html = html.Trim();
        if (html.StartsWith("<p>") && html.EndsWith("</p>"))
            return html.Substring(3, html.Length - 7);
        return html;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Video / document embed pre-processing:
    //   *[alt videa](videos/x.mp4)               -> <video> block
    //   _[jméno odkazu pro download](documents/x.docx) -> download link
    // Each must be its own paragraph (blank line before/after), same authoring
    // convention as the "![alt](images/x.png)" syntax handled by PreprocessImageGroups.
    // ──────────────────────────────────────────────────────────────────────────

    public static string PreprocessMediaEmbeds(string content)
    {
        if (string.IsNullOrEmpty(content)) return content;

        var paras = Regex.Split(content, @"\r?\n[ \t]*\r?\n")
                         .Select(p => p.Trim('\r', '\n', ' ', '\t'));

        var videoRx = new Regex(@"^\*\[([^\]]*)\]\(([^)]+)\)\s*$");
        var docRx = new Regex(@"^_\[([^\]]*)\]\(([^)]+)\)\s*$");

        var result = paras.Select(para =>
        {
            var videoM = videoRx.Match(para);
            if (videoM.Success)
            {
                var alt = System.Net.WebUtility.HtmlEncode(videoM.Groups[1].Value);
                var src = videoM.Groups[2].Value;
                return $"<div class=\"post-video\"><video controls preload=\"metadata\" src=\"{src}\" aria-label=\"{alt}\"></video></div>";
            }

            var docM = docRx.Match(para);
            if (docM.Success)
            {
                var label = System.Net.WebUtility.HtmlEncode(docM.Groups[1].Value);
                var src = docM.Groups[2].Value;
                return $"<a href=\"{src}\" class=\"post-document-link\" download><i data-lucide=\"file-down\"></i>{label}</a>";
            }

            return para;
        });

        return string.Join("\n\n", result.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Box-stack diagrams:
    //   | Uživatelské programy |
    //   | GUI |
    //   | jádro :: řídí přístup k hardwaru |
    //   ...
    // A paragraph where every line is "| ... |" renders as a vertical stack of
    // boxes (layered/architecture diagrams). ":: " after the title adds an
    // optional description inside the box. Runs BEFORE Markdig, same reasoning
    // as images/media above, so it never competes with ConvertMarkdownTablesToHtml,
    // which only fires on paragraphs that have a "---" header-separator row -
    // box-stack blocks never have one, so real tables are unaffected.
    // Leading/trailing commas next to the pipes (a leftover from hand-drawn
    // ASCII diagrams, e.g. "|, jádro |") are stripped as punctuation noise.
    //
    // Box-tree diagrams - the same lines, but indented to show hierarchy:
    //   | Počítač |
    //     | Hardware |
    //       | CPU |
    //       | RAM |
    //     | Software |
    // As soon as the lines don't all share the same indentation, the block
    // renders as a tree (org-chart style): each line is a child of the closest
    // less-indented line above it. Only relative indentation matters (a tab
    // counts as 4 spaces), so any consistent step works.
    // ──────────────────────────────────────────────────────────────────────────

    private sealed class BoxNode
    {
        public string Html = string.Empty;
        public List<BoxNode> Children { get; } = [];
    }

    public static string PreprocessBoxStacks(string content)
    {
        if (string.IsNullOrEmpty(content)) return content;

        var paras = Regex.Split(content, @"\r?\n[ \t]*\r?\n");
        var rowRx = new Regex(@"^\|(.*)\|$");
        var separatorRx = new Regex(@"^[\|\s:\-]+$");

        var result = paras.Select(para =>
        {
            var rawLines = Regex.Split(para.Trim('\r', '\n'), @"\r?\n")
                                .Where(l => l.Trim().Length > 0)
                                .ToList();
            var lines = rawLines.Select(l => l.Trim()).ToList();

            if (lines.Count == 0 || !lines.All(l => rowRx.IsMatch(l))) return para;
            if (lines.Any(l => separatorRx.IsMatch(l) && l.Contains('-'))) return para;

            var items = new List<(int Indent, string Html)>();
            for (var i = 0; i < lines.Count; i++)
            {
                var html = RenderBoxItem(rowRx.Match(lines[i]).Groups[1].Value);
                if (html != null) items.Add((MeasureIndent(rawLines[i]), html));
            }
            if (items.Count == 0) return para;

            if (items.Select(it => it.Indent).Distinct().Count() > 1)
                return RenderBoxTree(items);

            var sb = new StringBuilder();
            sb.Append("<div class=\"box-stack\">");
            foreach (var item in items) sb.Append(item.Html);
            sb.Append("</div>");
            return sb.ToString();
        });

        return string.Join("\n\n", result.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static int MeasureIndent(string line)
    {
        var width = 0;
        foreach (var c in line)
        {
            if (c == ' ') width++;
            else if (c == '\t') width += 4;
            else break;
        }
        return width;
    }

    // Returns the box markup for one "| title :: desc |" row's inner text, or null when it's empty.
    public static string? RenderBoxItem(string inner)
    {
        inner = inner.Trim();
        if (inner.StartsWith(",")) inner = inner.Substring(1).TrimStart();
        if (inner.EndsWith(",")) inner = inner.Substring(0, inner.Length - 1).TrimEnd();
        if (inner.Length == 0) return null;

        var parts = inner.Split(["::"], 2, StringSplitOptions.None);
        var title = System.Net.WebUtility.HtmlEncode(parts[0].Trim());

        var sb = new StringBuilder();
        sb.Append("<div class=\"box-stack-item\">");
        sb.Append($"<span class=\"box-stack-title\">{title}</span>");
        if (parts.Length > 1)
        {
            var desc = System.Net.WebUtility.HtmlEncode(parts[1].Trim());
            if (desc.Length > 0)
                sb.Append($"<span class=\"box-stack-desc\">{desc}</span>");
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    public static string RenderBoxTree(List<(int Indent, string Html)> items)
    {
        var roots = new List<BoxNode>();
        var stack = new Stack<(int Indent, BoxNode Node)>();
        foreach (var (indent, html) in items)
        {
            while (stack.Count > 0 && stack.Peek().Indent >= indent) stack.Pop();
            var node = new BoxNode { Html = html };
            (stack.Count > 0 ? stack.Peek().Node.Children : roots).Add(node);
            stack.Push((indent, node));
        }

        var sb = new StringBuilder();
        sb.Append("<div class=\"box-tree\">");
        AppendBoxTreeLevel(sb, roots);
        sb.Append("</div>");
        return sb.ToString();
    }

    private static void AppendBoxTreeLevel(StringBuilder sb, List<BoxNode> nodes)
    {
        sb.Append("<ul>");
        foreach (var node in nodes)
        {
            sb.Append("<li>").Append(node.Html);
            if (node.Children.Count > 0) AppendBoxTreeLevel(sb, node.Children);
            sb.Append("</li>");
        }
        sb.Append("</ul>");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // False nested-list-marker prevention:
    //   "- 5. tridu ma tato skola"  ->  "- 5\. tridu ma tato skola"
    //   "- - poznamka k bodu"       ->  "- \- poznamka k bodu"
    // Without escaping, Markdig reads the leading "5." / "-" of the item's own
    // text as the start of a nested <ol>/<ul> inside that <li>. Escaping only the
    // marker punctuation keeps the visible text identical while forcing it to
    // render as plain text instead of a sub-list.
    // ──────────────────────────────────────────────────────────────────────────

    public static string PreventFalseNestedListMarkers(string input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? string.Empty;

        var (protectedText, regions) = ProtectCodeRegions(input);

        var itemRx = new Regex(@"^(?<indent>[ \t]*)(?<marker>[-*+]|\d+[.)])(?<sep>[ \t]+)(?<content>.*)$");
        var nestedMarkerRx = new Regex(@"^(?<inner>[-*+]|\d+[.)])(?<innersep>[ \t]+)");

        var lines = protectedText.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = itemRx.Match(lines[i]);
            if (!m.Success) continue;

            var content = m.Groups["content"].Value;
            var innerM = nestedMarkerRx.Match(content);
            if (!innerM.Success) continue;

            var inner = innerM.Groups["inner"].Value;
            var escapedInner = inner.Length == 1
                ? "\\" + inner
                : inner.Substring(0, inner.Length - 1) + "\\" + inner[^1];

            var newContent = escapedInner + content.Substring(inner.Length);
            lines[i] = $"{m.Groups["indent"].Value}{m.Groups["marker"].Value}{m.Groups["sep"].Value}{newContent}";
        }

        return RestoreCodeRegions(string.Join("\n", lines), regions);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Markdown table → HTML table conversion (fallback for Markdig misses)
    // ──────────────────────────────────────────────────────────────────────────

    public static string ConvertMarkdownTablesToHtml(string html)
    {
        var tableRegex = new Regex(@"<p>(\s*\|.*(?:<br\s*/?>\s*\|.*)+)</p>", RegexOptions.Singleline);
        html = tableRegex.Replace(html, match =>
        {
            var tableContent = match.Groups[1].Value.Trim();
            var lines = Regex.Split(tableContent, @"<br\s*/?>")
                             .Select(l => l.Trim())
                             .Where(l => !string.IsNullOrEmpty(l) && l.Contains("|"))
                             .ToList();

            if (lines.Count < 2) return match.Value;

            int separatorIndex = lines.FindIndex(line =>
                Regex.IsMatch(line, @"^\|?(\s*:?-+:?\s*\|)+\s*:?-+:?\s*\|?$"));
            if (separatorIndex < 1) return match.Value;

            var headerLine = lines[separatorIndex - 1];
            var bodyLines = lines.Skip(separatorIndex + 1).ToList();
            var headerCells = ParseTableRow(headerLine);

            var sb = new System.Text.StringBuilder();
            sb.Append("<table class=\"md-table\"><thead><tr>");
            foreach (var cell in headerCells) sb.Append($"<th>{cell}</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (var bodyLine in bodyLines)
            {
                var bodyCells = ParseTableRow(bodyLine);
                sb.Append("<tr>");
                for (int i = 0; i < headerCells.Count; i++)
                    sb.Append($"<td>{(i < bodyCells.Count ? bodyCells[i] : "")}</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table>");
            return sb.ToString();
        });

        var universalTableRegex = new Regex(@"<p>((?:\|[^\n]+\n)+\|[^\n]+)</p>", RegexOptions.Singleline);
        html = universalTableRegex.Replace(html, match =>
        {
            var tableContent = match.Groups[1].Value.Trim();
            var lines = Regex.Split(tableContent, @"\r?\n|<br\s*/?>")
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l) && l.Contains("|"))
                .ToList();
            if (lines.Count < 2) return match.Value;
            int separatorIndex = lines.FindIndex(line =>
                Regex.IsMatch(line, @"^\|?([\-: ]+\|)+[\-: ]*\|?$"));
            if (separatorIndex < 1) return match.Value;
            var headerCells = ParseTableRow(lines[separatorIndex - 1]);
            var bodyLines = lines.Skip(separatorIndex + 1).ToList();
            var sb = new System.Text.StringBuilder();
            sb.Append("<table class=\"md-table\"><thead><tr>");
            foreach (var cell in headerCells) sb.Append($"<th>{cell}</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (var bodyLine in bodyLines)
            {
                var bodyCells = ParseTableRow(bodyLine);
                sb.Append("<tr>");
                for (int i = 0; i < headerCells.Count; i++)
                    sb.Append($"<td>{(i < bodyCells.Count ? bodyCells[i] : "")}</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table>");
            return sb.ToString();
        });

        return html;
    }

    private static List<string> ParseTableRow(string rowText)
    {
        var clean = rowText;
        if (clean.StartsWith("|")) clean = clean.Substring(1);
        if (clean.EndsWith("|")) clean = clean.Substring(0, clean.Length - 1);
        return clean.Split('|', StringSplitOptions.None).Select(s => s.Trim()).ToList();
    }
}
