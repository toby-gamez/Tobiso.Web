using System.Text.RegularExpressions;

namespace Tobiso.Web.Shared.Helpers;

/// <summary>One table-of-contents line. <paramref name="Text"/> is the heading (null for an example
/// listed on its own), <paramref name="Example"/> the number of the worked example it stands for.</summary>
public record TocEntry(string? Text, string Anchor, int? Example);

/// <summary>Builds the article's table of contents from rendered HTML: the h2 headings and the
/// <see cref="TaskBlocks"/> examples, in document order.</summary>
public static class TocBuilder
{
    private static readonly Regex EntryRx = new(
        @"<h2 id=""(?<anchor>[^""]*)"">(?<text>.*?)</h2>|<div class=""task-box"" id=""priklad-(?<example>\d+)"">",
        RegexOptions.Singleline);

    public static List<TocEntry> Build(string html)
    {
        var entries = new List<TocEntry>();
        var matches = EntryRx.Matches(html);

        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.Groups["example"].Success)
            {
                var number = int.Parse(m.Groups["example"].Value);
                entries.Add(new TocEntry(null, $"priklad-{number}", number));
                continue;
            }

            var text = Regex.Replace(m.Groups["text"].Value, "<[^>]+>", "").Trim();
            int? merged = null;

            // A section that opens with its one and only example gets a single line for both.
            if (i + 1 < matches.Count && matches[i + 1].Groups["example"] is { Success: true } next
                && (i + 2 >= matches.Count || !matches[i + 2].Groups["example"].Success)
                && string.IsNullOrWhiteSpace(html[(m.Index + m.Length)..matches[i + 1].Index]))
            {
                merged = int.Parse(next.Value);
                i++;
            }

            entries.Add(new TocEntry(text, m.Groups["anchor"].Value, merged));
        }

        return entries;
    }
}
