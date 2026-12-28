using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Tobiso.Web.Api.Services.Pdf;

/// <summary>The article diagrams are styled by the site's CSS (classes and <c>var(--color-…)</c>), which an
/// SVG inside a PDF does not have. This writes the light-theme values onto the elements.</summary>
internal static class SvgForPrint
{
    private static readonly Dictionary<string, string> Vars = new()
    {
        ["--color-bg"] = "#f5ead8", ["--color-surface"] = "#ebddc5", ["--color-text"] = "#201e1d",
        ["--color-divider"] = "#d8d0c2",
        ["--color-accent-100"] = "#fdf3ec", ["--color-accent-200"] = "#fde3ca", ["--color-accent-300"] = "#f9c499",
        ["--color-accent-400"] = "#e8935c", ["--color-accent-500"] = "#cb7039", ["--color-accent-600"] = "#b2622d",
        ["--color-accent-700"] = "#954f23", ["--color-accent-800"] = "#7a3d1b", ["--color-accent-900"] = "#5c2b11",
        ["--color-accent-2-100"] = "#f0f5e6", ["--color-accent-2-200"] = "#e1eecc", ["--color-accent-2-300"] = "#c9e0a4",
        ["--color-accent-2-400"] = "#9fbf74", ["--color-accent-2-500"] = "#7a9a56", ["--color-accent-2-600"] = "#607c43",
        ["--color-accent-2-700"] = "#4e6535", ["--color-accent-2-800"] = "#4a5534", ["--color-accent-2-900"] = "#2f3820",
        ["--color-neutral-100"] = "#ede3d0", ["--color-neutral-200"] = "#e0d4bc", ["--color-neutral-300"] = "#cfc0a6",
        ["--color-neutral-400"] = "#bcaa8e", ["--color-neutral-500"] = "#a89078", ["--color-neutral-600"] = "#907860",
        ["--color-neutral-700"] = "#72604c", ["--color-neutral-800"] = "#544438", ["--color-neutral-900"] = "#38302a",
    };

    // Mirrors the diagram rules in the app's organic.css. Later rows win.
    private static readonly (string Class, string Style)[] Rules =
    [
        ("pg-grid", "stroke:--color-divider"), ("pg-axis", "stroke:--color-neutral-700"),
        ("pg-arrow", "fill:--color-neutral-700"), ("pg-tick", "fill:--color-neutral-700"),
        ("pg-label", "fill:--color-text"), ("pg-point-label", "fill:--color-text"), ("pg-point", "stroke:#ffffff"),
        ("fc-node", "fill:--color-accent-100;stroke:--color-accent-600;stroke-width:2"),
        ("fc-node--terminal", "fill:--color-accent-2-100;stroke:--color-accent-2-600"),
        ("fc-node--decision", "fill:--color-surface;stroke:--color-neutral-700"),
        ("fc-node--io", "fill:--color-bg;stroke:--color-neutral-700"),
        ("fc-text", "fill:--color-text"), ("fc-edge", "fill:none;stroke:--color-neutral-700;stroke-width:2"),
        ("fc-arrowhead", "fill:--color-neutral-700"), ("fc-label-bg", "fill:#ffffff"), ("fc-edge-label", "fill:--color-text"),
        ("er-entity-body", "fill:--color-surface"), ("er-entity-head", "fill:--color-accent-100"),
        ("er-entity-border", "fill:none;stroke:--color-accent-600;stroke-width:2"),
        ("er-entity-sep", "stroke:--color-accent-600;stroke-width:1.5"), ("er-entity-name", "fill:--color-accent-900"),
        ("er-attr", "fill:--color-text"), ("er-attr-type", "fill:--color-neutral-600"), ("er-key", "fill:--color-accent-2-700"),
        ("er-edge", "fill:none;stroke:--color-neutral-700;stroke-width:2"),
        ("er-mark", "fill:none;stroke:--color-neutral-700;stroke-width:2"), ("er-edge--dashed", "stroke-dasharray:7 5"),
        ("er-mark-circle", "fill:#ffffff;stroke:--color-neutral-700;stroke-width:2"), ("er-label-bg", "fill:#ffffff"),
        ("er-row-bg", "fill:none"), ("er-type-bg", "fill:--color-accent-2-100;stroke:--color-accent-2-600;stroke-width:1.25"),
        ("er-type", "fill:--color-accent-2-900"), ("er-edge-label", "fill:--color-text"),
        ("venn-circle", "fill-opacity:0.28;stroke-opacity:0.9;stroke-width:2.5"),
        ("venn-universe", "fill:none;stroke:--color-neutral-600;stroke-width:1.5"),
        ("venn-universe-label", "fill:--color-text"), ("venn-text", "fill:--color-text"),
    ];

    public static string? Prepare(string markup, bool grayscale, out float width, out float height)
    {
        width = height = 0;
        XElement svg;
        try { svg = XElement.Parse(markup); }
        catch (System.Xml.XmlException) { return null; }

        // HtmlAgilityPack lowercases nothing in OuterHtml, but accept either spelling.
        var viewBox = (string?)svg.Attribute("viewBox") ?? (string?)svg.Attribute("viewbox");
        var parts = viewBox?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 4 }
            || !float.TryParse(parts[2], CultureInfo.InvariantCulture, out width)
            || !float.TryParse(parts[3], CultureInfo.InvariantCulture, out height)
            || width <= 0 || height <= 0) return null;

        // An operation preselected by the author: its regions are filled, the rest is faded.
        var highlighted = ((string?)svg.Attribute("class"))?.Contains("venn-active") == true;
        foreach (var element in svg.DescendantsAndSelf().ToList()) Apply(element, highlighted);
        ArrowHeads(svg);
        foreach (var text in svg.Descendants().Where(e => e.Name.LocalName == "text"))
            text.SetAttributeValue("font-family", "Lato");
        if (grayscale)
            foreach (var attribute in svg.DescendantsAndSelf().Attributes().ToList())
                if (attribute.Name.LocalName is "fill" or "stroke" or "stop-color")
                    attribute.Value = Grayscale.Of(attribute.Value);
        return svg.ToString(SaveOptions.DisableFormatting);
    }

    // The PDF renderer ignores SVG markers, so each arrow head is drawn as a triangle at the path's end.
    private static void ArrowHeads(XElement svg)
    {
        foreach (var path in svg.Descendants().Where(e => e.Attribute("marker-end") != null).ToList())
        {
            path.SetAttributeValue("marker-end", null);
            var numbers = Regex.Matches((string?)path.Attribute("d") ?? "", @"-?\d+(\.\d+)?")
                .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
            if (numbers.Count < 4) continue;

            var (x, y) = (numbers[^2], numbers[^1]);
            var (dx, dy) = (x - numbers[^4], y - numbers[^3]);
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.01) continue;
            (dx, dy) = (dx / length, dy / length);

            string Point(double back, double side) => string.Create(CultureInfo.InvariantCulture,
                $"{x - dx * back - dy * side:0.##},{y - dy * back + dx * side:0.##}");
            path.AddAfterSelf(new XElement(path.Name.Namespace + "polygon",
                new XAttribute("points", $"{Point(-1, 0)} {Point(10, 5.5)} {Point(10, -5.5)}"),
                new XAttribute("fill", (string?)path.Attribute("stroke") ?? "#72604c")));
        }
    }

    private static void Apply(XElement element, bool highlighted)
    {
        var classes = ((string?)element.Attribute("class"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var inline = (string?)element.Attribute("style");
        element.SetAttributeValue("style", null);

        foreach (var (name, style) in Rules)
            if (classes.Contains(name)) Set(element, style);

        if (classes.Contains("venn-region"))
        {
            var lit = classes.Contains("venn-hl");
            Set(element, lit ? "opacity:0.62;fill:--color-accent-500" : "opacity:0");
        }
        if (highlighted && classes.Contains("venn-circle")) Set(element, "fill-opacity:0.05;stroke-opacity:0.6");

        // The element's own style attribute beats the class rules, as it does on the site.
        if (inline != null) Set(element, inline);

        foreach (var attribute in element.Attributes().ToList())
            if (attribute.Value.Contains("var(")) attribute.Value = Resolve(attribute.Value);
    }

    private static void Set(XElement element, string style)
    {
        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = declaration.IndexOf(':');
            if (colon < 0) continue;
            var property = declaration[..colon].Trim();
            var value = declaration[(colon + 1)..].Trim();
            if (property.StartsWith("--") || property == "max-width") continue;
            if (value.StartsWith("--")) value = Vars.GetValueOrDefault(value, "#201e1d");
            element.SetAttributeValue(property, Resolve(value));
        }
    }

    private static string Resolve(string value) =>
        Regex.Replace(value, @"var\((--[\w-]+)[^)]*\)", m => Vars.GetValueOrDefault(m.Groups[1].Value, "#201e1d"));
}
