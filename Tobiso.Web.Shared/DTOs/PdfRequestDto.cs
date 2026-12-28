namespace Tobiso.Web.Shared.DTOs
{
    public class PdfRequestDto
    {
        public string? Html { get; set; }
        public string? FileName { get; set; }
        /// <summary>Black-and-white printing: every colour, diagram and picture in shades of grey.</summary>
        public bool Grayscale { get; set; }
    }
}
