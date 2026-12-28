using Tobiso.Web.Shared.Helpers;

namespace Tobiso.Web.Tests;

public class TaskBlocksTests
{
    private static string Html(string md, bool plain = false) =>
        Markdig.Markdown.ToHtml(TaskBlocks.Transform(md, plain));

    [Fact]
    public void Numbers_examples_but_not_questions()
    {
        var html = Html("!!!priklad A !!!\n!!!otazka B !!!\n!!!otázka C !!!\n\n!!!příklad D !!!");

        Assert.Contains("id=\"priklad-1\">\n<div class=\"task-label\">příklad #1<", html);
        Assert.Contains("id=\"priklad-2\">\n<div class=\"task-label\">příklad #2<", html);
        Assert.Equal(2, html.Split(">otázka<").Length - 1);
        Assert.DoesNotContain("!!!", html);
    }

    [Fact]
    public void Body_spans_paragraphs_and_stays_markdown()
    {
        var html = Html("!!!priklad\nMáme **písty**.\n\nVypočítejte sílu.\n!!!\n\nŘešení");

        Assert.Contains("<strong>písty</strong>", html);
        Assert.Contains("<p>Vypočítejte sílu.</p>\n</div>", html);
        Assert.Contains("<p>Řešení</p>", html);
    }

    [Fact]
    public void Nested_callout_does_not_close_the_block()
    {
        var result = TaskBlocks.Transform("!!!priklad Zadání\n!!!tip rada !!!\nkonec !!!");

        Assert.EndsWith("konec\n\n</div>\n</div>", result);
    }

    [Theory]
    [InlineData("!!!priklad bez konce\n\ntext")]
    [InlineData("```\n!!!priklad x !!!\n```")]
    [InlineData("!!!tip rada !!!")]
    public void Leaves_other_text_alone(string md) => Assert.Equal(md, TaskBlocks.Transform(md));

    [Fact]
    public void Plain_mode_has_no_wrappers()
    {
        var html = Html("!!!priklad A !!!\n!!!otazka B? !!!", plain: true);

        Assert.DoesNotContain("<div", html);
        Assert.Contains("<em>OTÁZKA</em>", html);
    }
}
