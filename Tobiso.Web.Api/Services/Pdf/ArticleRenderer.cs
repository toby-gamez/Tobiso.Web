using System.Text.RegularExpressions;
using HtmlAgilityPack;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Tobiso.Web.Api.Services.Pdf;

/// <summary>Lays out the article HTML in QuestPDF: block elements become column items, everything
/// inline is flattened into runs so text, formatting and fractions flow and wrap together.</summary>
internal sealed class ArticleRenderer(Func<string, byte[]?> downloadImage, bool grayscale)
{
    private const float BaseSize = 11f;

    private sealed record Style(float Size = BaseSize, bool Bold = false, bool Italic = false, bool Strike = false,
        Script Script = Script.Normal, string? Color = null, bool Code = false);

    private abstract record Run(Style Style);
    private sealed record TextRun(string Text, Style Style) : Run(Style);
    private sealed record FractionRun(MathFraction Fraction, Style Style) : Run(Style);
    private sealed record BreakRun(Style Style) : Run(Style);

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "div", "dl", "dd", "dt", "figure", "figcaption", "footer",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "img", "li", "main", "nav", "ol", "p", "pre",
        "section", "svg", "table", "ul", "video",
    };

    private static readonly string[] SkippedClasses = ["venn-ops", "er-hint"];

    private static readonly Regex InlineMath = new(@"\$\$(?<m>[^$]+)\$\$|\$(?<m>[^$\n]+)\$", RegexOptions.CultureInvariant);

    private string Tone(string color) => grayscale ? Grayscale.Of(color) : color;

    public void Render(ColumnDescriptor column, HtmlNode root) => Children(column, root, new Style(), center: false);

    // ── Blocks ───────────────────────────────────────────────────────────────

    private void Children(ColumnDescriptor column, HtmlNode parent, Style style, bool center)
    {
        var inline = new List<HtmlNode>();

        void Flush()
        {
            if (inline.Count == 0) return;
            var runs = Collect(inline, style);
            inline.Clear();
            if (runs.Count > 0) Paragraph(column.Item(), runs, center);
        }

        foreach (var node in parent.ChildNodes)
        {
            if (node.NodeType == HtmlNodeType.Comment) continue;
            if (node.NodeType == HtmlNodeType.Element && (BlockTags.Contains(node.Name) || HasBlockInside(node)))
            {
                Flush();
                Block(column, node, style, center);
            }
            else inline.Add(node);
        }
        Flush();
    }

    private static bool HasBlockInside(HtmlNode node) =>
        node.Descendants().Any(d => d.NodeType == HtmlNodeType.Element && BlockTags.Contains(d.Name));

    private void Block(ColumnDescriptor column, HtmlNode node, Style style, bool center)
    {
        if (SkippedClasses.Any(node.HasClass)) return;

        switch (node.Name.ToLowerInvariant())
        {
            case "h1":
                return;
            case "h2":
                Heading(column, node, style with { Size = 15 }, center);
                return;
            case "h3":
                Heading(column, node, style with { Size = 13 }, center);
                return;
            case "h4":
                Heading(column, node, style with { Size = 12 }, center);
                return;
            case "h5" or "h6":
                Heading(column, node, style, center);
                return;
            case "ul" or "ol":
                List(column, node, style, 0);
                return;
            case "table":
                Table(column, node, style);
                return;
            case "pre":
                Preformatted(column, node, style);
                return;
            case "hr":
                column.Item().PaddingVertical(4).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
                return;
            case "blockquote":
                column.Item().BorderLeft(2).BorderColor(Colors.Grey.Lighten1).PaddingLeft(10)
                    .Column(c => Children(c, node, style with { Italic = true }, center));
                return;
            case "img":
                Image(column, node.GetAttributeValue("src", ""), center);
                return;
            case "video":
                var name = HtmlEntity.DeEntitize(node.GetAttributeValue("aria-label", ""));
                Paragraph(column.Item(), [new TextRun(name.Length > 0 ? $"▶ Video: {name}" : "▶ Video", style)], center);
                return;
            case "svg":
                Diagram(column, node);
                return;
        }

        if (node.HasClass("task-box") || node.HasClass("task-question"))
            Task(column, node, style, node.HasClass("task-box") ? 0.5f : 0.25f);
        else if (node.HasClass("callout-tip"))
            Panel(column, node, style, "#fde3ca");
        else if (node.HasClass("callout-sidefact"))
            Panel(column, node, style, "#e1eecc");
        else if (node.HasClass("callout-label"))
            Paragraph(column.Item(), Collect(node.ChildNodes, style with { Bold = true }), center);
        else if (node.HasClass("box-stack"))
            foreach (var item in node.ChildNodes.Where(n => n.HasClass("box-stack-item"))) Box(column.Item(), item, style);
        else if (node.HasClass("box-tree"))
            Tree(column, node.Element("ul"), style, 0);
        else if (node.HasClass("post-graph-title"))
            Paragraph(column.Item(), Collect(node.ChildNodes, style with { Bold = true }), center: true);
        else if (node.HasClass("post-graph-legend"))
            Legend(column, node, style);
        else if (node.Name == "figcaption")
        {
            var caption = style with { Size = 9, Color = Tone("#72604c") };
            foreach (var part in node.ChildNodes)
            {
                var runs = Collect([part], caption);
                if (runs.Count > 0) Paragraph(column.Item(), runs, center);
            }
        }
        else if (node.Name == "figure")
            column.Item().Column(c =>
            {
                c.Spacing(3);
                Children(c, node, style, center: true);
            });
        else
            Children(column, node, style, center);
    }

    private void Heading(ColumnDescriptor column, HtmlNode node, Style style, bool center)
    {
        var runs = Collect(node.ChildNodes, style with { Bold = true });
        if (runs.Count > 0) Paragraph(column.Item().PaddingTop(4).EnsureSpace(40), runs, center);
    }

    private void Task(ColumnDescriptor column, HtmlNode node, Style style, float ruleWidth)
    {
        void Rule(ColumnDescriptor c)
        {
            var side = (1 - ruleWidth) / 2;
            c.Item().Row(row =>
            {
                row.RelativeItem(side);
                row.RelativeItem(ruleWidth).LineHorizontal(3).LineColor(Tone("#bcaa8e"));
                row.RelativeItem(side);
            });
        }

        column.Item().PaddingVertical(8).Column(c =>
        {
            c.Spacing(5);
            var label = node.ChildNodes.FirstOrDefault(n => n.HasClass("task-label"));
            if (label != null)
                Paragraph(c.Item(), [new TextRun(HtmlEntity.DeEntitize(label.InnerText).Trim().ToUpperInvariant(),
                    style with { Size = 9, Italic = true, Color = Tone("#907860") })], center: true);
            Rule(c);
            var body = node.ChildNodes.FirstOrDefault(n => n.HasClass("task-body"));
            if (body != null) Children(c, body, style, center: true);
            Rule(c);
        });
    }

    private void Panel(ColumnDescriptor column, HtmlNode node, Style style, string background)
    {
        // The callout's icon column is decoration only; the label and body sit in the other child.
        var content = node.ChildNodes.FirstOrDefault(n => n.Name == "div" && n.ChildNodes.Any(c => c.HasClass("callout-label"))) ?? node;
        column.Item().PaddingVertical(4).Background(Tone(background)).Padding(10).Column(c =>
        {
            c.Spacing(4);
            Children(c, content, style, center: false);
        });
    }

    private void Box(IContainer container, HtmlNode item, Style style)
    {
        container.Border(0.75f).BorderColor(Tone("#b2622d")).Background(Tone("#fde3ca")).Padding(6).Column(c =>
        {
            foreach (var part in item.ChildNodes)
            {
                var description = part.HasClass("box-stack-desc");
                var runs = Collect([part], style with
                {
                    Bold = !description, Size = description ? 9 : style.Size, Color = Tone(description ? "#954f23" : "#5c2b11"),
                });
                if (runs.Count > 0) Paragraph(c.Item(), runs, center: true);
            }
        });
    }

    private void Tree(ColumnDescriptor column, HtmlNode? list, Style style, int level)
    {
        if (list == null) return;
        foreach (var item in list.Elements("li"))
        {
            var box = item.ChildNodes.FirstOrDefault(n => n.HasClass("box-stack-item"));
            if (box != null) Box(column.Item().PaddingLeft(level * 22), box, style);
            Tree(column, item.Element("ul"), style, level + 1);
        }
    }

    private void List(ColumnDescriptor column, HtmlNode list, Style style, int level)
    {
        var ordered = list.Name.Equals("ol", StringComparison.OrdinalIgnoreCase);
        var number = list.GetAttributeValue("start", 1);
        foreach (var item in list.Elements("li"))
        {
            var prefix = ordered ? $"{number++}." : level == 0 ? "•" : "◦";
            column.Item().PaddingLeft(level * 15).Row(row =>
            {
                row.ConstantItem(ordered ? 20 : 12).Text(t => Span(t, new TextRun(prefix, style)));
                row.RelativeItem().Column(c =>
                {
                    c.Spacing(2);
                    var own = item.ChildNodes.Where(n => n.Name is not ("ul" or "ol")).ToList();
                    var wrapper = item.OwnerDocument.CreateElement("div");
                    foreach (var child in own) wrapper.AppendChild(child.CloneNode(true));
                    Children(c, wrapper, style, center: false);
                });
            });
            foreach (var nested in item.ChildNodes.Where(n => n.Name is "ul" or "ol"))
                List(column, nested, style, level + 1);
        }
    }

    private void Table(ColumnDescriptor column, HtmlNode node, Style style)
    {
        var rows = node.Descendants("tr").ToList();
        var cells = rows.Select(r => r.ChildNodes.Where(n => n.Name is "th" or "td").ToList()).Where(r => r.Count > 0).ToList();
        if (cells.Count == 0) return;
        var columns = cells.Max(r => r.Count);

        column.Item().Table(table =>
        {
            table.ColumnsDefinition(definition =>
            {
                for (var i = 0; i < columns; i++) definition.RelativeColumn();
            });

            for (var r = 0; r < cells.Count; r++)
            {
                for (var i = 0; i < columns; i++)
                {
                    var cell = i < cells[r].Count ? cells[r][i] : null;
                    var header = cell?.Name == "th";
                    var container = table.Cell().Row((uint)r + 1).Column((uint)i + 1)
                        .Border(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(5);
                    if (cell != null)
                        container.Column(c => Children(c, cell, style with { Size = 10, Bold = header }, center: false));
                }
            }
        });
    }

    private void Preformatted(ColumnDescriptor column, HtmlNode node, Style style)
    {
        var runs = Collect(node.ChildNodes, style with { Size = 9.5f, Code = true }, preserve: true);
        if (runs.Count > 0 && runs[^1] is TextRun last) runs[^1] = last with { Text = last.Text.TrimEnd() };
        if (runs.Count > 0) Paragraph(column.Item().Background(Tone("#f4f1ec")).Padding(8), runs, center: false);
    }

    private void Image(ColumnDescriptor column, string src, bool center)
    {
        if (string.IsNullOrEmpty(src)) return;
        var bytes = downloadImage(src);
        if (bytes == null || bytes.Length == 0) return;
        const float maxWidth = 300, maxHeight = 260;
        try
        {
            if (grayscale && Grayscale.Picture(bytes) is var (svg, width, height))
            {
                var scale = Math.Min(maxWidth / width, maxHeight / height);
                var box = column.Item();
                (center ? box.AlignCenter() : box).ShowEntire().Width(width * scale).Height(height * scale).Svg(svg);
                return;
            }
            var image = QuestPDF.Infrastructure.Image.FromBinaryData(bytes);
            var item = column.Item();
            (center ? item.AlignCenter() : item).MaxWidth(maxWidth).MaxHeight(maxHeight).Image(image).FitArea();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PdfService] Unsupported image {src}: {ex.Message}");
        }
    }

    private void Diagram(ColumnDescriptor column, HtmlNode node)
    {
        var svg = SvgForPrint.Prepare(node.OuterHtml, grayscale, out var width, out var height);
        if (svg == null) return;
        // Authored in screen pixels; shrink to a readable size on A4, never wider than the column.
        var scale = Math.Min(1f, Math.Min(400f / width, 420f / height));
        column.Item().ShowEntire().AlignCenter().Width(width * scale).Height(height * scale).Svg(svg);
    }

    private void Legend(ColumnDescriptor column, HtmlNode node, Style style)
    {
        var runs = new List<Run>();
        foreach (var item in node.ChildNodes.Where(n => n.HasClass("post-graph-legend-item")))
        {
            var swatch = item.FirstChild?.GetAttributeValue("style", "") ?? "";
            var color = Regex.Match(swatch, "#[0-9a-fA-F]{6}");
            if (runs.Count > 0) runs.Add(new TextRun("    ", style with { Size = 9 }));
            runs.Add(new TextRun("● ", style with { Size = 9, Color = color.Success ? Tone(color.Value) : null }));
            runs.Add(new TextRun(HtmlEntity.DeEntitize(item.InnerText).Trim(), style with { Size = 9 }));
        }
        if (runs.Count > 0) Paragraph(column.Item(), runs, center: true);
    }

    // ── Inline ───────────────────────────────────────────────────────────────

    private static List<Run> Collect(IEnumerable<HtmlNode> nodes, Style style, bool preserve = false)
    {
        var runs = new List<Run>();
        foreach (var node in nodes) Collect(node, style, runs, preserve);
        return preserve ? runs : Normalize(runs);
    }

    private static void Collect(HtmlNode node, Style style, List<Run> runs, bool preserve)
    {
        if (node.NodeType == HtmlNodeType.Comment) return;
        if (node.NodeType == HtmlNodeType.Text)
        {
            var text = HtmlEntity.DeEntitize(node.InnerText);
            if (preserve)
            {
                runs.Add(new TextRun(text, style));
                return;
            }
            var last = 0;
            foreach (Match match in InlineMath.Matches(text))
            {
                runs.Add(new TextRun(text[last..match.Index], style));
                AddMath(MathParser.Parse(match.Groups["m"].Value), style, runs);
                last = match.Index + match.Length;
            }
            runs.Add(new TextRun(text[last..], style));
            return;
        }

        var math = node.GetAttributeValue("data-math", "");
        if (math.Length > 0)
        {
            AddMath(MathParser.Parse(HtmlEntity.DeEntitize(math)), style, runs);
            return;
        }

        switch (node.Name.ToLowerInvariant())
        {
            case "br":
                runs.Add(new BreakRun(style));
                return;
            case "img" or "script" or "style" or "button":
                return;
            case "i" when node.GetAttributeValue("data-lucide", "") is { Length: > 0 } icon:
                if (icon == "arrow-right") runs.Add(new TextRun("→", style));
                return;
            case "strong" or "b":
                style = style with { Bold = true };
                break;
            case "em" or "i":
                style = style with { Italic = true };
                break;
            case "del" or "s":
                style = style with { Strike = true };
                break;
            case "sub":
                style = style with { Script = Script.Sub };
                break;
            case "sup":
                style = style with { Script = Script.Sup };
                break;
            case "code":
                style = style with { Code = true };
                break;
        }

        foreach (var child in node.ChildNodes) Collect(child, style, runs, preserve);
    }

    private static void AddMath(IEnumerable<MathNode> nodes, Style style, List<Run> runs)
    {
        foreach (var node in nodes)
        {
            if (node is MathText text)
                runs.Add(new TextRun(text.Text, style with
                {
                    Script = text.Script == Script.Normal ? style.Script : text.Script,
                    Strike = style.Strike || text.Strike,
                }));
            else if (node is MathFraction fraction)
                runs.Add(new FractionRun(fraction, style));
        }
    }

    // HTML whitespace rules: runs of whitespace are one space, none at the start or end of a line.
    private static List<Run> Normalize(List<Run> runs)
    {
        var result = new List<Run>();
        var lineStart = true;
        var space = false;

        void TrimEnd()
        {
            while (result.Count > 0 && result[^1] is TextRun t)
            {
                var trimmed = t.Text.TrimEnd(' ');
                if (trimmed.Length == t.Text.Length) break;
                if (trimmed.Length > 0) { result[^1] = t with { Text = trimmed }; break; }
                result.RemoveAt(result.Count - 1);
            }
        }

        foreach (var run in runs)
        {
            switch (run)
            {
                case TextRun t:
                    var text = Regex.Replace(t.Text, "[ \t\r\n]+", " ");
                    if (lineStart || space) text = text.TrimStart(' ');
                    if (text.Length == 0) break;
                    result.Add(t with { Text = text });
                    lineStart = false;
                    space = text[^1] == ' ';
                    break;
                case BreakRun:
                    TrimEnd();
                    result.Add(run);
                    lineStart = true;
                    space = false;
                    break;
                default:
                    result.Add(run);
                    lineStart = false;
                    space = false;
                    break;
            }
        }

        TrimEnd();
        while (result.Count > 0 && result[^1] is BreakRun) result.RemoveAt(result.Count - 1);
        return result;
    }

    private static void Paragraph(IContainer container, List<Run> runs, bool center)
    {
        container.Text(text =>
        {
            if (center) text.AlignCenter();
            foreach (var run in runs)
            {
                switch (run)
                {
                    case TextRun t:
                        Span(text, t);
                        break;
                    case BreakRun b:
                        text.Span("\n").FontSize(b.Style.Size);
                        break;
                    case FractionRun f:
                        text.Element(TextInjectedElementAlignment.Middle).PaddingHorizontal(1.5f)
                            .Element(c => Fraction(c, f.Fraction, f.Style));
                        break;
                }
            }
        });
    }

    private static void Span(TextDescriptor text, TextRun run)
    {
        var s = run.Style;
        var span = text.Span(run.Text);

        span.FontSize(s.Size);
        if (s.Code) span.FontFamily("Courier New", "DejaVu Sans Mono", "Liberation Mono", "Lato");
        if (s.Color != null) span.FontColor(s.Color);
        if (s.Bold) span.Bold();
        if (s.Italic) span.Italic();
        if (s.Strike) span.Strikethrough();
        if (s.Script == Script.Sub) span.Subscript();
        if (s.Script == Script.Sup) span.Superscript();
    }

    private static void Fraction(IContainer container, MathFraction fraction, Style style)
    {
        var inner = style with { Size = style.Size * 0.85f, Script = Script.Normal };

        void Side(IContainer side, IReadOnlyList<MathNode> nodes)
        {
            var runs = new List<Run>();
            AddMath(nodes, inner, runs);
            Paragraph(side.PaddingHorizontal(1.5f), runs, center: true);
        }

        // ShrinkWidth: the rule is only as long as the wider side.
        container.ShrinkHorizontal().Column(col =>
        {
            Side(col.Item(), fraction.Numerator);
            col.Item().LineHorizontal(0.6f).LineColor(style.Color ?? Colors.Black);
            Side(col.Item(), fraction.Denominator);
        });
    }
}
