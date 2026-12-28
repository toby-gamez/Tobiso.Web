using Tobiso.Web.Shared.Helpers;

namespace Tobiso.Web.Tests;

public class TocBuilderTests
{
    private static string H2(string text) => $"<h2 id=\"{text}\">{text}</h2>\n";
    private static string Example(int n) => $"<div class=\"task-box\" id=\"priklad-{n}\">\n</div>\n";

    [Fact]
    public void Merges_the_only_example_that_opens_a_section()
    {
        var toc = TocBuilder.Build(H2("Skříň") + Example(1) + "<p>výpočet</p>\n" + H2("Podlaha"));

        Assert.Equal([new TocEntry("Skříň", "Skříň", 1), new TocEntry("Podlaha", "Podlaha", null)], toc);
    }

    [Fact]
    public void Keeps_examples_apart_when_text_comes_first_or_there_are_more()
    {
        var toc = TocBuilder.Build(H2("A") + "<p>text</p>\n" + Example(1) + H2("B") + Example(2) + Example(3));

        Assert.Equal(
            [
                new TocEntry("A", "A", null), new TocEntry(null, "priklad-1", 1),
                new TocEntry("B", "B", null), new TocEntry(null, "priklad-2", 2), new TocEntry(null, "priklad-3", 3),
            ],
            toc);
    }
}
