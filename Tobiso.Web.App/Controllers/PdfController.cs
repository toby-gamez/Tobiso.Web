using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Text.RegularExpressions;
using Tobiso.Web.Api.Services;
using Tobiso.Web.Shared.DTOs;
using Tobiso.Web.Shared.Interfaces;

namespace Tobiso.Web.App.Controllers;

[ApiController]
[Route("api/[controller]")]
// PDF rendering is CPU-heavy and the cheat sheet calls OpenAI - throttle the anonymous endpoints.
[EnableRateLimiting("pdf")]
public class PdfController : ControllerBase
{
    private readonly IPdfService _pdfService;
    private readonly IPostService _postService;
    private readonly IAiService _aiService;
    private readonly Tobiso.Web.App.Services.IAiUsageGuard _usageGuard;

    public PdfController(IPdfService pdfService, IPostService postService, IAiService aiService,
        Tobiso.Web.App.Services.IAiUsageGuard usageGuard)
    {
        _pdfService = pdfService;
        _postService = postService;
        _aiService = aiService;
        _usageGuard = usageGuard;
    }

    // Admin only: renders caller-supplied HTML and downloads every <img src> in it server-side,
    // so anonymously it was an SSRF primitive (fetching internal/metadata URLs).
    [HttpPost("generate")]
    [Authorize]
    public IActionResult Generate([FromBody] PdfRequestDto req)
    {
        if (req == null || string.IsNullOrEmpty(req.Html))
            return BadRequest("Missing HTML content");

        var fileName = string.IsNullOrEmpty(req.FileName) ? "document.pdf" : req.FileName;
        var bytes = _pdfService.GeneratePdf(req);
        if (bytes == null || bytes.Length == 0) return BadRequest("Failed to generate PDF");

        return new FileContentResult(bytes, "application/pdf") { FileDownloadName = fileName };
    }

    // Generate PDF for a post and return as a downloadable file (no JS required)
    [HttpGet("generate/post/{id}")]
    public async Task<IActionResult> GenerateFromPost(int id, [FromQuery] string? fileName, [FromQuery] bool grayscale = false)
    {
        var post = await _postService.GetById(id);
        if (post == null) return NotFound();

        var safeTitle = string.IsNullOrWhiteSpace(post.Title) ? "post" : string.Join('_', post.Title.Split(Path.GetInvalidFileNameChars()).Select(s => s.Trim()).Where(s => s.Length > 0));
        var outputName = string.IsNullOrEmpty(fileName) ? $"{safeTitle}_{DateTime.UtcNow:yyyyMMdd}.pdf" : fileName;

        // Content lives in Versions[]: GetById without gradeId returns all versions;
        // use the first (highest grade) as the canonical content for the PDF.
        var versionContent = post.Versions.FirstOrDefault()?.Content ?? string.Empty;
        string contentHtml;
        if (!string.IsNullOrEmpty(post.FilePath) && post.FilePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            contentHtml = Tobiso.Web.App.Services.PdfArticleHtml.Build(versionContent);
        }
        else
        {
            contentHtml = versionContent;
        }

        // Preserve the original characters in the title (do not HtmlEncode to entities).
        var titleHtml = string.IsNullOrWhiteSpace(post.Title)
            ? string.Empty
            : Markdig.Markdown.ToHtml(post.Title ?? string.Empty);

        // Markdig wraps plain text in <p>..</p>; if so, extract inner text to use inside <h1>.
        if (titleHtml.StartsWith("<p>", StringComparison.OrdinalIgnoreCase) && titleHtml.EndsWith("</p>", StringComparison.OrdinalIgnoreCase))
        {
            titleHtml = titleHtml.Substring(3, titleHtml.Length - 7);
        }

        var wrapper = $"<div><h1>{titleHtml}</h1>{contentHtml}</div>";
        var req = new PdfRequestDto { Html = wrapper, FileName = outputName, Grayscale = grayscale };
        var bytes = _pdfService.GeneratePdf(req);
        if (bytes == null || bytes.Length == 0) return BadRequest("Failed to generate PDF");

        return new FileContentResult(bytes, "application/pdf") { FileDownloadName = outputName };
    }

    // Generate a compact cheat-sheet PDF for a post using AI summarization
    [HttpGet("cheatsheet/{id}")]
    public async Task<IActionResult> GenerateCheatSheet(int id, [FromQuery] string ratio = "1x1")
    {
        // Sanitise ratio to avoid injection; only allow known values
        if (ratio != "1x1" && ratio != "1x2" && ratio != "2x1" && ratio != "2x2") ratio = "1x1";

        // Cheat-sheet generation calls OpenAI. Gate it through the same global + per-IP AI caps as
        // /api/ai/* so this anonymous endpoint can't be used to drive OpenAI spend past the daily
        // budget (the "pdf" rate limiter alone allows far more calls than the AI circuit breaker).
        var aiDecision = await _usageGuard.TryConsumeAsync(User, anonymousKey: "pdf-cheatsheet");
        if (!aiDecision.Allowed)
            return StatusCode(429, new { message = aiDecision.DeniedMessage ?? "Denní limit AI dotazů byl vyčerpán." });

        var post = await _postService.GetById(id);
        if (post == null) return NotFound();

        // Use best version content
        var versionContent = post.Versions
            .OrderByDescending(v => v.GradeLevel ?? int.MinValue)
            .FirstOrDefault()?.Content ?? string.Empty;

        // Strip Markdown/HTML down to plain text for AI consumption
        string plainText;
        if (!string.IsNullOrEmpty(post.FilePath) && post.FilePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            var html = Markdig.Markdown.ToHtml(versionContent);
            plainText = Regex.Replace(html, "<[^>]+>", " ");
            plainText = Regex.Replace(plainText, @"\s{2,}", " ").Trim();
        }
        else
        {
            plainText = Regex.Replace(versionContent, "<[^>]+>", " ");
            plainText = Regex.Replace(plainText, @"\s{2,}", " ").Trim();
        }

        string bulletText;
        try
        {
            bulletText = await _aiService.GenerateCheatSheetAsync(post.Title ?? string.Empty, plainText, ratio);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PdfController] Cheat sheet AI failed: {ex.Message}");
            return StatusCode(500, "Cheat sheet generation failed.");
        }

        if (string.IsNullOrWhiteSpace(bulletText))
            return BadRequest("AI returned empty cheat sheet content.");

        var bytes = _pdfService.GenerateCheatSheetPdf(post.Title ?? string.Empty, bulletText, ratio);
        if (bytes == null || bytes.Length == 0)
            return BadRequest("Failed to generate cheat sheet PDF.");

        var safeTitle = string.IsNullOrWhiteSpace(post.Title)
            ? "tahak"
            : string.Join("_", post.Title.Split(Path.GetInvalidFileNameChars()).Select(s => s.Trim()).Where(s => s.Length > 0));
        var fileName = $"tahak_{safeTitle}_{ratio}_{DateTime.UtcNow:yyyyMMdd}.pdf";

        return new FileContentResult(bytes, "application/pdf") { FileDownloadName = fileName };
    }
}
