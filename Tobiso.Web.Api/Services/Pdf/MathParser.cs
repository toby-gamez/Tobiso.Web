using System.Text;

namespace Tobiso.Web.Api.Services.Pdf;

public enum Script { Normal, Sub, Sup }

public abstract record MathNode;
public sealed record MathText(string Text, Script Script = Script.Normal, bool Strike = false) : MathNode;
public sealed record MathFraction(IReadOnlyList<MathNode> Numerator, IReadOnlyList<MathNode> Denominator, Script Script = Script.Normal) : MathNode;

/// <summary>
/// The subset of LaTeX that articles use, turned into text runs and stacked fractions so the PDF can
/// typeset it without KaTeX: <c>\frac</c>, <c>_</c>, <c>^</c>, <c>\sqrt</c>, <c>\text</c>, <c>\cancel</c>,
/// <c>\ce</c> and the common symbols. An unknown command stays as its name.
/// </summary>
public static class MathParser
{
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["cdot"] = "·", ["times"] = "×", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓",
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠",
        ["approx"] = "≈", ["equiv"] = "≡", ["sim"] = "∼", ["propto"] = "∝", ["infty"] = "∞",
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["leftrightarrow"] = "↔",
        ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["rightleftharpoons"] = "⇌",
        ["in"] = "∈", ["notin"] = "∉", ["subset"] = "⊂", ["subseteq"] = "⊆", ["cup"] = "∪", ["cap"] = "∩",
        ["emptyset"] = "∅", ["forall"] = "∀", ["exists"] = "∃", ["neg"] = "¬", ["wedge"] = "∧", ["vee"] = "∨",
        ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫", ["partial"] = "∂", ["nabla"] = "∇",
        ["degree"] = "°", ["circ"] = "°", ["angle"] = "∠", ["perp"] = "⊥", ["parallel"] = "∥", ["triangle"] = "△",
        ["ldots"] = "…", ["dots"] = "…", ["cdots"] = "⋯", ["prime"] = "′",
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε", ["varepsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["iota"] = "ι", ["kappa"] = "κ", ["lambda"] = "λ",
        ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["rho"] = "ρ", ["sigma"] = "σ", ["tau"] = "τ",
        ["phi"] = "φ", ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Pi"] = "Π", ["Sigma"] = "Σ",
        ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        ["quad"] = "  ", ["qquad"] = "    ", [","] = " ", [";"] = " ", [":"] = " ", [" "] = " ", ["!"] = "",
    };

    public static List<MathNode> Parse(string latex)
    {
        var nodes = new List<MathNode>();
        var i = 0;
        ParseInto(latex ?? string.Empty, ref i, nodes, Script.Normal, false, stopAtBrace: false, depth: 0);
        return nodes;
    }

    private static void ParseInto(string s, ref int i, List<MathNode> nodes, Script script, bool strike, bool stopAtBrace, int depth)
    {
        var text = new StringBuilder();
        void Flush()
        {
            if (text.Length == 0) return;
            nodes.Add(new MathText(text.ToString(), script, strike));
            text.Clear();
        }

        while (i < s.Length)
        {
            var c = s[i];
            if (c == '}')
            {
                i++;
                if (stopAtBrace) break;
                continue;
            }
            if (c == '{')
            {
                i++;
                Flush();
                if (depth < 20) ParseInto(s, ref i, nodes, script, strike, true, depth + 1);
                continue;
            }
            if (c is '_' or '^')
            {
                i++;
                Flush();
                Argument(s, ref i, nodes, c == '_' ? Script.Sub : Script.Sup, strike, depth);
                continue;
            }
            if (c == '\\')
            {
                i++;
                if (i >= s.Length) break;
                var start = i;
                while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
                if (i == start) i++;
                var command = s[start..i];

                switch (command)
                {
                    case "frac" or "dfrac" or "tfrac":
                        Flush();
                        var num = new List<MathNode>();
                        var den = new List<MathNode>();
                        Argument(s, ref i, num, Script.Normal, strike, depth);
                        Argument(s, ref i, den, Script.Normal, strike, depth);
                        nodes.Add(new MathFraction(num, den, script));
                        break;
                    case "sqrt":
                        Flush();
                        if (i < s.Length && s[i] == '[' && s.IndexOf(']', i) is var close and > 0)
                        {
                            nodes.Add(new MathText(s[(i + 1)..close], Script.Sup, strike));
                            i = close + 1;
                        }
                        var radicand = new List<MathNode>();
                        Argument(s, ref i, radicand, script, strike, depth);
                        var single = radicand is [MathText { Text.Length: <= 1 }]
                                     || radicand is [MathText t] && t.Text.All(char.IsDigit);
                        nodes.Add(new MathText(single ? "√" : "√(", script, strike));
                        nodes.AddRange(radicand);
                        if (!single) nodes.Add(new MathText(")", script, strike));
                        break;
                    case "cancel" or "bcancel" or "xcancel":
                        Flush();
                        Argument(s, ref i, nodes, script, true, depth);
                        break;
                    case "text" or "mathrm" or "textrm" or "operatorname" or "mbox":
                        text.Append(RawGroup(s, ref i));
                        break;
                    case "textbf" or "mathbf" or "mathit" or "vec" or "overline" or "bar" or "hat" or "boxed":
                        break;
                    case "ce":
                        Flush();
                        Chemistry(RawGroup(s, ref i), nodes);
                        break;
                    case "left" or "right" or "displaystyle":
                        if (i < s.Length && s[i] == '.') i++;
                        break;
                    case "\\":
                        text.Append('\n');
                        break;
                    default:
                        text.Append(Symbols.TryGetValue(command, out var symbol) ? symbol : command);
                        break;
                }
                continue;
            }

            text.Append(c == '~' ? ' ' : c);
            i++;
        }
        Flush();
    }

    // The next "{...}" group, or the single character / command that follows.
    private static void Argument(string s, ref int i, List<MathNode> nodes, Script script, bool strike, int depth)
    {
        while (i < s.Length && s[i] == ' ') i++;
        if (i >= s.Length || depth >= 20) return;

        if (s[i] == '{')
        {
            i++;
            ParseInto(s, ref i, nodes, script, strike, true, depth + 1);
            return;
        }

        var start = i++;
        if (s[start] == '\\')
            while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
        var j = 0;
        ParseInto(s[start..i], ref j, nodes, script, strike, false, depth + 1);
    }

    private static string RawGroup(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '{') return string.Empty;
        var depth = 0;
        for (var j = i; j < s.Length; j++)
        {
            if (s[j] == '{') depth++;
            else if (s[j] == '}' && --depth == 0)
            {
                var body = s[(i + 1)..j];
                i = j + 1;
                return body;
            }
        }
        var rest = s[(i + 1)..];
        i = s.Length;
        return rest;
    }

    // mhchem basics: atom counts become subscripts, ^ charges superscripts, "->" an arrow.
    private static void Chemistry(string s, List<MathNode> nodes)
    {
        s = s.Replace("<=>", "⇌").Replace("->", "→").Replace("<-", "←");
        var text = new StringBuilder();
        void Flush(Script script = Script.Normal)
        {
            if (text.Length > 0) nodes.Add(new MathText(text.ToString(), script));
            text.Clear();
        }

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var afterAtom = i > 0 && (char.IsLetter(s[i - 1]) || s[i - 1] is ')' or ']');
            if (char.IsDigit(c) && afterAtom)
            {
                Flush();
                while (i < s.Length && char.IsDigit(s[i])) text.Append(s[i++]);
                i--;
                Flush(Script.Sub);
            }
            else if (c == '^' || (c is '+' or '-' && afterAtom && (i + 1 == s.Length || s[i + 1] == ' ')))
            {
                Flush();
                if (c == '^') i++;
                while (i < s.Length && s[i] is not ' ') { if (s[i] is not ('{' or '}')) text.Append(s[i]); i++; }
                i--;
                Flush(Script.Sup);
            }
            else text.Append(c);
        }
        Flush();
    }
}
