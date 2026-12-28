using System.Globalization;

namespace Tobiso.Web.Api.Services.Pdf;

/// <summary>Colours for black-and-white printing: each becomes the grey of the same luminance.</summary>
public static class Grayscale
{
    /// <param name="color">"#rgb" or "#rrggbb"; anything else ("none", "black"…) is returned unchanged.</param>
    public static string Of(string color)
    {
        var hex = color.StartsWith('#') ? color[1..] : string.Empty;
        if (hex.Length == 3) hex = string.Concat(hex.SelectMany(c => new[] { c, c }));
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return color;

        var grey = (int)Math.Round(0.2126 * (rgb >> 16) + 0.7152 * ((rgb >> 8) & 255) + 0.0722 * (rgb & 255));
        return $"#{grey:x2}{grey:x2}{grey:x2}";
    }

    /// <summary>A downloaded picture wrapped in an SVG that desaturates it, with its pixel size.
    /// Null when the format is not recognised.</summary>
    public static (string Svg, float Width, float Height)? Picture(byte[] bytes)
    {
        if (Size(bytes) is not var (width, height, mime) || width <= 0 || height <= 0) return null;

        var svg = string.Create(CultureInfo.InvariantCulture,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 {width} {height}\"><defs><filter id=\"grey\"><feColorMatrix type=\"matrix\" values=\"0.2126 0.7152 0.0722 0 0 0.2126 0.7152 0.0722 0 0 0.2126 0.7152 0.0722 0 0 0 0 0 1 0\"/></filter></defs><image filter=\"url(#grey)\" width=\"{width}\" height=\"{height}\" xlink:href=\"data:{mime};base64,{Convert.ToBase64String(bytes)}\"/></svg>");
        return (svg, width, height);
    }

    // Pixel size from the file header: PNG, GIF, JPEG and WebP, the formats articles use.
    internal static (int Width, int Height, string Mime)? Size(byte[] b)
    {
        int Big16(int i) => (b[i] << 8) | b[i + 1];
        int Little16(int i) => b[i] | (b[i + 1] << 8);
        int Little24(int i) => Little16(i) | (b[i + 2] << 16);

        if (b.Length < 30) return null;
        if (b[0] == 0x89 && b[1] == 'P') return ((Big16(16) << 16) | Big16(18), (Big16(20) << 16) | Big16(22), "image/png");
        if (b[0] == 'G' && b[1] == 'I') return (Little16(6), Little16(8), "image/gif");

        if (b[0] == 'R' && b[8] == 'W')
            return (char)b[15] switch
            {
                'X' => (Little24(24) + 1, Little24(27) + 1, "image/webp"),
                'L' => ((Little16(21) & 0x3FFF) + 1, (((b[22] >> 6) | (b[23] << 2) | ((b[24] & 0x0F) << 10))) + 1, "image/webp"),
                _ => (Little16(26) & 0x3FFF, Little16(28) & 0x3FFF, "image/webp"),
            };

        if (b[0] == 0xFF && b[1] == 0xD8)
            for (var i = 2; i + 9 < b.Length && b[i] == 0xFF;)
            {
                var marker = b[i + 1];
                // Start-of-frame markers carry the size; C4, C8 and CC are other tables.
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return (Big16(i + 7), Big16(i + 5), "image/jpeg");
                i += 2 + Big16(i + 2);
            }

        return null;
    }
}
