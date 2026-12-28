using Tobiso.Web.App.Services;
using Xunit;

namespace Tobiso.Web.Tests;

public class SubscriptShorthandTests
{
    [Theory]
    [InlineData("M = F_g × d", "M = F<sub>g</sub> × d")]
    [InlineData("v_0 a m_1", "v<sub>0</sub> a m<sub>1</sub>")]
    [InlineData("F_{max}, Δv_x", "F<sub>max</sub>, Δv<sub>x</sub>")]
    [InlineData("**F_tř**", "**F<sub>tř</sub>**")]
    [InlineData("```\nF_g = m × g\n```", "```\nF<sub>g</sub> = m × g\n```")]
    public void Converts_subscripts(string input, string expected) =>
        Assert.Equal(expected, SubscriptShorthand.Replace(input));

    [Theory]
    [InlineData("moje_promenna a snake_case_name")]
    [InlineData("_kurzíva_ a __tučně__")]
    [InlineData(@"F\_g")]
    [InlineData("`a_i`")]
    [InlineData("```python\nv_x = 1\n```")]
    [InlineData("[odkaz](a_b.md) ![obr](images/x_1.png)")]
    [InlineData("https://example.com/a_b a_b@example.com")]
    [InlineData("<span data-math=\"F_g\"></span>")]
    public void Leaves_other_underscores_alone(string input) =>
        Assert.Equal(input, SubscriptShorthand.Replace(input));

    [Fact]
    public void Renders_inside_fractions() =>
        Assert.Contains("F_{g}", FractionMath.Replace(SubscriptShorthand.Replace("{F_g}/{2}")));
}
