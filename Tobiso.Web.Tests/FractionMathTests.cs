using Tobiso.Web.App.Services;
using Xunit;

namespace Tobiso.Web.Tests;

public class FractionMathTests
{
    [Theory]
    [InlineData("Zařízení I/O je rychlé.")]
    [InlineData("I / O")]
    [InlineData("A/D převodník")]
    [InlineData("D/A, N/A, R/W, Y/N, A/V, P/N, S/N")]
    public void Abbreviations_StayPlainText(string input)
    {
        Assert.Equal(input, FractionMath.Replace(input));
    }

    [Theory]
    [InlineData("1/2")]
    [InlineData("a/b")]
    [InlineData("i/o")]
    [InlineData("{I}/{O}")]
    public void Fractions_StillRender(string input)
    {
        Assert.Contains("math-inline", FractionMath.Replace(input));
    }
}
