using Tobiso.Web.Api.Services;
using Tobiso.Web.Api.Services.Pdf;
using Tobiso.Web.App.Services;
using Tobiso.Web.Shared.DTOs;
using Xunit;

namespace Tobiso.Web.Tests;

public class PdfExportTests
{
    private static readonly string Article = string.Join("\n",
        "...Krátký úvod k tlaku, F_g působí dolů...", "",
        "## Tlak obecně", "",
        "!!!priklad",
        "Máme 2 razníky A a B, oba razí se sílou 100 N, první na plochu 2 cm², druhý na 10 cm².",
        "!!!", "",
        "p = F/S (Pa; N, m²)", "",
        "2 cm² = 0,0002 m²  ", "10 cm² = 0,001 m²", "",
        "pA = F/S  ", "pA = 100/0,0002  ", "pA = 500 000 Pa = **500 kPa**", "",
        "p = {F<sub>g</sub>}/{S} = {m<sub>1</sub> · g}/{a · b} a F_{max}, x<sup>2</sup>, #s#škrtnuto#s#, A -> B", "",
        "Odkaz na [web](https://example.com).", "",
        "Vzorec $E_k = \\frac{1}{2} m v^2$ a $\\sqrt{2} \\cdot \\pi$, voda $\\ce{H2O}$.", "",
        "!!!otazka Jaký tlak působí razník B? !!!", "",
        "!!!tip", "Převeď si *jednotky* na m².", "!!!", "",
        "!!!sidefact", "Pascal byl i filozof.", "!!!", "",
        "- první F_1", "- druhá 3/4", "    - vnořená", "", "1. jedna", "2. dvě", "",
        "| Veličina | Značka |", "|---|---|", "| síla | F_g |", "| tlak | {F}/{S} |", "",
        "| Počítač |", "  | Hardware |", "  | Software :: programy |", "",
        "```", "F_g = m · g", "  odsazeno", "```", "",
        "[graf1]", "title: Graf", "x: 0-10", "y: 0-20", "curve(name: dráha): [0;0] [5;10] [10;20]", "[/graf1]", "",
        "[vyvoj1]", "start(id: s): Začátek", "decision(id: d): Je tlak velký?", "end(id: e): Konec", "s -> d", "d -> e (ano) GREEN", "[/vyvoj1]", "",
        "[venn1]", "set(name: A): 1; 2; 3", "set(name: B): 3; 4", "[/venn1]", "",
        "[er1]", "entity(id: z, name: Žák): PK id, jméno", "entity(id: t, name: Třída): PK id", "t 1--N z : má", "[/er1]");

    [Fact]
    public void Html_keeps_every_construct()
    {
        var html = PdfArticleHtml.Build(Article);

        Assert.DoesNotContain("!!!", html);
        Assert.DoesNotContain("#s#", html);
        foreach (var expected in new[]
                 {
                     "task-box", "task-question", "callout-tip", "callout-sidefact", "post-lead", "<br />",
                     "F<sub>g</sub>", "<del>", "md-table", "box-tree", "post-graph-svg", "fc-svg", "venn-svg", "er-svg",
                 })
            Assert.Contains(expected, html);
    }

    [Theory]
    [InlineData(@"\sqrt{2}", "√2")]
    [InlineData(@"\sqrt{a+b}", "√(a+b)")]
    [InlineData(@"2 \cdot \pi", "2 · π")]
    [InlineData(@"\text{kg}", "kg")]
    public void Math_symbols_become_text(string latex, string expected) =>
        Assert.Equal(expected, string.Concat(MathParser.Parse(latex).OfType<MathText>().Select(t => t.Text)));

    [Fact]
    public void Fraction_sides_keep_subscripts()
    {
        var fraction = Assert.IsType<MathFraction>(Assert.Single(MathParser.Parse(@"\frac{F_{g}}{S^2}")));
        Assert.Contains(new MathText("g", Script.Sub), fraction.Numerator);
        Assert.Contains(new MathText("2", Script.Sup), fraction.Denominator);
    }

    [Fact]
    public void Shorthand_leaves_latex_math_alone() =>
        Assert.Equal("$E_k$ a F<sub>g</sub>", SubscriptShorthand.Replace("$E_k$ a F_g"));

    [Theory]
    [InlineData("#ff0000", "#363636")]
    [InlineData("#fff", "#ffffff")]
    [InlineData("none", "none")]
    public void Grayscale_keeps_luminance(string color, string expected) => Assert.Equal(expected, Grayscale.Of(color));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exports_a_pdf(bool grayscale)
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var html = $"<div><h1>Tlak</h1>{PdfArticleHtml.Build(Article)}</div>";

        var bytes = new PdfService().GeneratePdf(new PdfRequestDto { Html = html, Grayscale = grayscale });

        if (Environment.GetEnvironmentVariable("PDF_DUMP") is { Length: > 0 } dump)
            File.WriteAllBytes($"{dump}-{(grayscale ? "bw" : "color")}.pdf", bytes);
        Assert.True(bytes.Length > 1000);
    }
}
