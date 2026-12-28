using System.Text.RegularExpressions;
using Tobiso.Web.Shared.Graphs;
using Tobiso.Web.Shared.Helpers;

namespace Tobiso.Web.App.Services;

/// <summary>Article markdown to the HTML that <c>PdfService</c> lays out. Mirrors the order of steps in
/// <c>MarkdownContent</c>; the rules themselves live in <see cref="ArticleMarkdown"/>. Math stays as
/// placeholder spans and <c>$...$</c>, which the PDF service typesets itself.</summary>
public static class PdfArticleHtml
{
    private const string FilesBase = "https://files.tobiso.com";

    public static string Build(string? content)
    {
        if (string.IsNullOrEmpty(content)) return string.Empty;

        // Diagrams first, parked behind placeholders so no text rule touches them.
        var graphs = new List<string>();
        var flowcharts = new List<string>();
        var venns = new List<string>();
        var ers = new List<string>();
        var (text, codeRegions) = ArticleMarkdown.ProtectCodeRegions(content);
        text = GraphRenderer.ExtractBlocks(text, graphs);
        text = FlowchartRenderer.ExtractBlocks(text, flowcharts);
        text = VennRenderer.ExtractBlocks(text, venns);
        text = ErRenderer.ExtractBlocks(text, ers);
        content = ArticleMarkdown.RestoreCodeRegions(text, codeRegions);

        content = ArticleMarkdown.ReplaceMarkdownMailtoInText(content);
        content = SubscriptShorthand.Replace(content);
        content = FractionMath.Replace(content);
        content = ArticleMarkdown.ReplaceStrikethroughSyntax(content);
        content = ArticleMarkdown.ReplaceArrows(content);
        content = ArticleMarkdown.PreprocessImageGroups(content);
        content = ArticleMarkdown.PreprocessMediaEmbeds(content);
        content = ArticleMarkdown.PreprocessBoxStacks(content);
        content = ArticleMarkdown.PreventFalseNestedListMarkers(content);
        content = TaskBlocks.Transform(content);

        var html = Markdig.Markdown.ToHtml(content);

        html = Regex.Replace(html, @"\(--DOD-\d+--\)", "", RegexOptions.IgnoreCase);
        html = AbsoluteSources(html);

        // The first "... ..." pair marks the lead paragraph.
        html = new Regex(@"((?<!\.)\.\.\.(?!\.)\s*)(.*?)(\s*(?<!\.)\.\.\.(?!\.))", RegexOptions.Singleline)
            .Replace(html, m => $"<div class=\"post-lead\">{m.Groups[2].Value}</div>", 1);
        html = Regex.Replace(html, @"<p>\s*\.\.\.\s*</p>", "");

        html = ArticleMarkdown.ApplyCallouts(html);
        html = ArticleMarkdown.RestoreMathInCode(html);
        html = ArticleMarkdown.ConvertMarkdownTablesToHtml(html);

        html = GraphRenderer.RestoreBlocks(html, graphs);
        html = FlowchartRenderer.RestoreBlocks(html, flowcharts);
        html = VennRenderer.RestoreBlocks(html, venns);
        return ErRenderer.RestoreBlocks(html, ers);
    }

    private static string Absolute(string url) => $"{FilesBase}/{url.TrimStart('/')}";

    private static string AbsoluteSources(string html) => Regex.Replace(
        html, "(<(?:img|video)\\b[^>]*?\\ssrc=\")([^\"]+)(\")",
        m => m.Groups[2].Value.Contains("http") || !(m.Groups[2].Value.Contains("images") || m.Groups[2].Value.Contains("videos"))
            ? m.Value
            : m.Groups[1].Value + Absolute(m.Groups[2].Value) + m.Groups[3].Value,
        RegexOptions.IgnoreCase);
}
