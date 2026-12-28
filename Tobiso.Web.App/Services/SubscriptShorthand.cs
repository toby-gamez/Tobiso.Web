using System.Text.RegularExpressions;

namespace Tobiso.Web.App.Services;

/// <summary>
/// Authoring shorthand for subscripts: <c>F_g</c> and <c>F_{max}</c> become <c>F&lt;sub&gt;g&lt;/sub&gt;</c>.
/// The base is a single letter (optionally after Δ), so snake_case names stay as written. Inline code,
/// fenced code with a language, <c>$...$</c> math, HTML tags, link targets, URLs and e-mail addresses are left alone;
/// fenced code without a language is converted, because formulas are written there.
/// Run before <see cref="FractionMath"/>, which turns the tags into LaTeX inside fractions.
/// </summary>
public static class SubscriptShorthand
{
    private static readonly Regex Pattern = new(
        @"(?<keep>" +
            @"^[ \t]*```[^\s`][^\n]*\n(?s:.*?)^[ \t]*```" + // fenced code with a language
            @"|(?<!`)`(?!`)[^`\n]+`(?!`)" +                 // inline code
            @"|\$\$[^$]+\$\$|\$[^$\n]+\$" +                 // LaTeX math, where _ is already a subscript
            @"|<[/!a-zA-Z][^<>]*>" +                        // HTML tag, including its attributes
            @"|\]\([^)\n]*\)" +                             // link / image target
            @"|(?:https?://|www\.)\S+" +
            @"|[\w.+-]+@[\w-]+\.\w+" +
        @")" +
        @"|(?<![\p{L}\p{Nd}_])(?<base>Δ?\p{L})_" +
        // "&#225;" is how MathText's HTML-encoded input spells letters such as "á".
        @"(?:\{(?<index>[\p{L}\p{Nd}, ]+)\}|(?<index>(?:[\p{L}\p{Nd}]|&\#\d+;)+))(?![\p{L}\p{Nd}_])",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    public static string Replace(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains('_')) return input ?? string.Empty;

        try
        {
            return Pattern.Replace(input, m => m.Groups["keep"].Success
                ? m.Value
                : $"{m.Groups["base"].Value}<sub>{m.Groups["index"].Value}</sub>");
        }
        catch (RegexMatchTimeoutException)
        {
            return input;
        }
    }
}
