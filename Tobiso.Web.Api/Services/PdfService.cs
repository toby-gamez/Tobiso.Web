using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using HtmlAgilityPack;
using QuestPDF;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Tobiso.Web.Shared.DTOs;

namespace Tobiso.Web.Api.Services
{
    public interface IPdfService
    {
        byte[] GeneratePdf(Tobiso.Web.Shared.DTOs.PdfRequestDto request);
        /// <param name="ratio">"1x1" for square 10×10 cm, "1x2" for portrait 10×20 cm.</param>
        byte[] GenerateCheatSheetPdf(string title, string bulletText, string ratio = "1x1");
    }

    public class PdfService : IPdfService
    {
        public PdfService()
        {
            // Configure QuestPDF license to Community so library skips paid-only checks at runtime
            // (required by QuestPDF to avoid the runtime exception in environments without a license file)
            try
            {
                // Try to set license via reflection in a robust way so we avoid compile-time dependency
                // on a specific enum/type name across QuestPDF versions.
                var settingsType = typeof(QuestPDF.Settings);
                var licenseProp = settingsType.GetProperty("License");
                if (licenseProp != null)
                {
                    var propType = licenseProp.PropertyType;
                    if (propType.IsEnum)
                    {
                        var names = Enum.GetNames(propType);
                        if (names.Contains("Community"))
                        {
                            var enumValue = Enum.Parse(propType, "Community");
                            licenseProp.SetValue(null, enumValue);
                        }
                    }
                    else if (propType == typeof(string))
                    {
                        licenseProp.SetValue(null, "Community");
                    }
                }
                else
                {
                    // If there's no License property, try to find an enum type in QuestPDF assembly
                    // that contains a 'Community' value and assign it to a static field/property named similarly.
                    var asm = settingsType.Assembly;
                    var enumType = asm.GetTypes().FirstOrDefault(t => t.IsEnum && t.GetEnumNames().Contains("Community"));
                    if (enumType != null)
                    {
                        var communityValue = Enum.Parse(enumType, "Community");
                        // Try to find any static property or field named 'License' or 'LicenseType'
                        var targetProp = settingsType.GetProperty("License") ?? settingsType.GetProperty("LicenseType");
                        if (targetProp != null && targetProp.PropertyType == enumType)
                        {
                            targetProp.SetValue(null, communityValue);
                        }
                        else
                        {
                            var field = settingsType.GetField("License") ?? settingsType.GetField("LicenseType");
                            if (field != null && field.FieldType == enumType)
                            {
                                field.SetValue(null, communityValue);
                            }
                        }
                    }
                }
            }
            catch
            {
                // If reflection fails, let QuestPDF throw its own informative exception at generation time.
            }

            // A character missing from the font must not fail the whole export.
            QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = false;
        }

        public byte[] GeneratePdf(PdfRequestDto request)
        {
            if (request == null || string.IsNullOrEmpty(request.Html)) return Array.Empty<byte>();

            var doc = new HtmlDocument();
            doc.OptionOutputOriginalCase = true; // SVG names such as viewBox are case-sensitive
            doc.LoadHtml(request.Html);

            var title = HtmlEntity.DeEntitize(doc.DocumentNode.SelectSingleNode("//h1")?.InnerText ?? string.Empty).Trim();
            var renderer = new Pdf.ArticleRenderer(DownloadImage, request.Grayscale);

            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(11).LineHeight(1.5f));

                    page.Header().ShowOnce().Element(h => h.Text(title).FontSize(18).Bold());
                    
                    page.Content().Column(col =>
                    {
                        col.Spacing(5);
                        renderer.Render(col, doc.DocumentNode);
                    });
                    
                    page.Footer().Element(f => 
                    {
                        f.AlignCenter().Column(col =>
                        {
                            col.Item().Text("Tento obsah pochází z Tobisa (tobiso.com)").FontSize(9);
                        });
                    });
                });
            });

            using var ms = new MemoryStream();
            document.GeneratePdf(ms);
            return ms.ToArray();
        }

        // SSRF defence: fetch only absolute http/https URLs whose host resolves exclusively to
        // public addresses. Blocks loopback, private (RFC1918), link-local (incl. the cloud
        // metadata address 169.254.169.254) and other non-public ranges. Applied to the initial
        // URL and re-applied to every redirect target, so an allowed URL can't 30x onto an
        // internal address.
        internal static bool IsAllowedImageUri(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

            IPAddress[] addresses;
            try { addresses = Dns.GetHostAddresses(uri.DnsSafeHost); }
            catch { return false; }
            if (addresses.Length == 0) return false;

            foreach (var ip in addresses)
                if (!IsPublicAddress(ip)) return false;
            return true;
        }

        private static bool IsPublicAddress(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return false;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                if (b[0] == 0) return false;                               // 0.0.0.0/8
                if (b[0] == 10) return false;                              // 10.0.0.0/8
                if (b[0] == 127) return false;                             // loopback
                if (b[0] == 169 && b[1] == 254) return false;              // link-local + 169.254.169.254 metadata
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false; // 172.16.0.0/12
                if (b[0] == 192 && b[1] == 168) return false;              // 192.168.0.0/16
                if (b[0] >= 224) return false;                             // multicast / reserved
                return true;
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv4MappedToIPv6) return IsPublicAddress(ip.MapToIPv4());
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return false;
                var b = ip.GetAddressBytes();
                if ((b[0] & 0xFE) == 0xFC) return false;                   // fc00::/7 unique-local
                return true;
            }

            return false;
        }

        private byte[]? DownloadImage(string url)
        {
            try
            {
                Console.WriteLine($"[PdfService] Downloading image: {url}");

                if (!IsAllowedImageUri(url))
                {
                    Console.WriteLine($"[PdfService] Blocked non-public image URL: {url}");
                    return null;
                }

                // Auto-redirect OFF so every hop is re-validated against the SSRF rules above.
                var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false
                };

                using var client = new HttpClient(handler);
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
                client.DefaultRequestHeaders.Add("Accept", "image/webp,image/apng,image/*,*/*;q=0.8");

                var currentUrl = url;
                var response = client.GetAsync(currentUrl).GetAwaiter().GetResult();
                Console.WriteLine($"[PdfService] Response status: {response.StatusCode}");

                // Follow up to 5 redirects manually, validating each target before fetching it.
                for (var hop = 0; hop < 5 && (int)response.StatusCode is >= 300 and < 400; hop++)
                {
                    if (response.Headers.Location == null) break;
                    var redirectUrl = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location.ToString()
                        : new Uri(new Uri(currentUrl), response.Headers.Location).ToString();
                    if (!IsAllowedImageUri(redirectUrl))
                    {
                        Console.WriteLine($"[PdfService] Blocked redirect to non-public URL: {redirectUrl}");
                        return null;
                    }
                    Console.WriteLine($"[PdfService] Following redirect to: {redirectUrl}");
                    currentUrl = redirectUrl;
                    response = client.GetAsync(currentUrl).GetAwaiter().GetResult();
                    Console.WriteLine($"[PdfService] Redirect response status: {response.StatusCode}");
                }

                if (response.IsSuccessStatusCode)
                {
                    var result = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    Console.WriteLine($"[PdfService] Downloaded {result.Length} bytes from {url}");
                    return result;
                }
                else
                {
                    Console.WriteLine($"[PdfService] Failed with status {response.StatusCode}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PdfService] Failed to download image {url}: {ex.Message}");
                return null;
            }
        }

        // Note: Node-based KaTeX rendering was removed (Plan B). Math rendering
        // now uses textual curly-brace fallbacks produced in ProcessNodeContent.

        // ── Cheat Sheet PDF ───────────────────────────────────────────────────────
        // Ratio codes: 1x* → 10 cm wide, 2x* → 18 cm wide.
        // Both width and height auto-fit to content (no trailing whitespace).

        private const float CheatSheetMarginMm = 4f;
        private const float CheatSheetFontSize  = 6.5f;
        private const float CheatSheetTitleSize = 8f;

        // Width in cm by ratio prefix
        private static float CheatSheetWidth(string ratio) =>
            ratio.StartsWith("2x", StringComparison.OrdinalIgnoreCase) ? 18f : 10f;

        private enum CheatLineKind { Section, Bullet }
        private record CheatLine(CheatLineKind Kind, string Text);

        public byte[] GenerateCheatSheetPdf(string title, string bulletText, string ratio = "1x1")
        {
            if (string.IsNullOrWhiteSpace(bulletText)) return Array.Empty<byte>();

            const float SectionSize = CheatSheetTitleSize - 0.5f;

            // Parse lines into typed entries (section headers vs bullet points)
            var lines = (bulletText ?? string.Empty)
                .Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Select(l =>
                {
                    if (l.StartsWith("###") || l.StartsWith("##"))
                    {
                        var text = System.Text.RegularExpressions.Regex.Replace(l, @"^#+\s*", "").Trim();
                        return new CheatLine(CheatLineKind.Section, text);
                    }
                    var bullet = System.Text.RegularExpressions.Regex.Replace(l, @"^[•\-\*]\s*", "").Trim();
                    return new CheatLine(CheatLineKind.Bullet, bullet);
                })
                .Where(l => !string.IsNullOrWhiteSpace(l.Text))
                .ToList();

            // ── Calculate page height to fit content exactly ──
            const float ptToMm = 25.4f / 72f;
            bool hasTitle = !string.IsNullOrWhiteSpace(title);

            float contentPt = 0f;
            if (hasTitle)
                contentPt += CheatSheetTitleSize * 1.25f + 1f;
            contentPt += 2f; // gap after title

            foreach (var l in lines)
            {
                contentPt += l.Kind == CheatLineKind.Section
                    ? SectionSize * 1.25f + 3f  // section header + top margin
                    : CheatSheetFontSize * 1.25f;
            }

            int colItems = (hasTitle ? 1 : 0) + 1 + lines.Count;
            contentPt += Math.Max(0, colItems - 1) * 1f;

            float footerMm = 4.5f * ptToMm + 1f;
            float heightMm = CheatSheetMarginMm + contentPt * ptToMm + CheatSheetMarginMm + footerMm + 2f;
            float heightCm = Math.Max(heightMm / 10f, 2f);
            float widthCm  = CheatSheetWidth(ratio);

            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(widthCm, heightCm, Unit.Centimetre);
                    page.Margin(CheatSheetMarginMm, Unit.Millimetre);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(CheatSheetFontSize).LineHeight(1.25f));

                    page.Content().Column(col =>
                    {
                        col.Spacing(1);

                        // Article title
                        if (!string.IsNullOrWhiteSpace(title))
                        {
                            col.Item()
                               .BorderBottom(0.4f)
                               .BorderColor(Colors.Grey.Lighten2)
                               .PaddingBottom(1)
                               .Text(title.Trim())
                               .FontSize(CheatSheetTitleSize)
                               .Bold();
                        }
                        col.Item().Height(2);

                        bool firstSection = true;
                        foreach (var line in lines)
                        {
                            if (line.Kind == CheatLineKind.Section)
                            {
                                // Extra top padding before section headers (except the first)
                                if (!firstSection)
                                    col.Item().Height(3);
                                firstSection = false;
                                col.Item()
                                   .Text(line.Text.ToUpperInvariant())
                                   .FontSize(SectionSize)
                                   .Bold()
                                   .FontColor("#4a90d9");
                            }
                            else
                            {
                                col.Item().Row(row =>
                                {
                                    row.AutoItem().Text("•").FontSize(CheatSheetFontSize);
                                    row.RelativeItem().PaddingLeft(2).Text(line.Text).FontSize(CheatSheetFontSize);
                                });
                            }
                        }
                    });

                    page.Footer().AlignRight().Text("Tobiso").FontSize(4.5f).FontColor("#DDDDDD");
                });
            });

            using var ms = new MemoryStream();
            document.GeneratePdf(ms);
            return ms.ToArray();
        }
    }
}
