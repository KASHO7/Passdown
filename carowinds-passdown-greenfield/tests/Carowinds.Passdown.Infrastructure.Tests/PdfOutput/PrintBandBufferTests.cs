using System.Text;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Infrastructure.PdfOutput;

namespace Carowinds.Passdown.Infrastructure.Tests.PdfOutput;

/// <summary>
/// Printing renders every band of a job into one reused buffer. These tests compare that with the earlier path (a new
/// PDFium bitmap, a managed copy and a new 24-bit array per band), byte for byte. GDI itself runs only on Windows and is
/// not exercised here.
/// </summary>
public class PrintBandBufferTests
{
    private const int Flags = PdfiumNative.FPDF_ANNOT | PdfiumNative.FPDF_PRINTING;

    [Theory]
    [InlineData(850, 1100, 200)] // 100 DPI; the last band is shorter
    [InlineData(851, 1101, 97)] // odd width: padded rows
    [InlineData(2550, 3300, 822)]
    public void ReusedBuffer_GivesTheSameBytes_AsANewBitmapPerBand_ForEveryBandOfEveryPage(int width, int height, int bandHeight)
    {
        using var document = (PdfiumPdfRasterizer.PdfiumRasterDocument)new PdfiumPdfRasterizer().Open(TwoPagePdf());
        var buffer = new byte[width * 4 * bandHeight];
        Array.Fill(buffer, (byte)0xA5); // leftovers must never show
        var inkedBands = 0;

        for (var page = 0; page < document.PageCount; page++)
        {
            for (var top = 0; top < height; top += bandHeight)
            {
                var rows = Math.Min(bandHeight, height - top);
                var expected = EarlierPath(document.Handle, page, width, height, top, rows);

                PdfiumPdfRasterizer.RenderBandInto(document.Handle, page, width, height, top, rows, Flags, buffer);
                var length = PrintLayoutMath.ToBgr24InPlace(buffer, width, rows);

                Assert.True(expected.AsSpan().SequenceEqual(buffer.AsSpan(0, length)), $"page {page + 1}, band at row {top} differs");
                inkedBands += expected.AsSpan().IndexOfAnyExcept((byte)0xFF, (byte)0) >= 0 || expected.Contains((byte)0) ? 1 : 0;
            }
        }

        Assert.True(inkedBands > 1, "the synthetic pages must contain something to compare");
    }

    [Fact]
    public void ABufferThatIsTooSmall_IsRefused_BeforeAnythingIsWritten()
    {
        using var document = (PdfiumPdfRasterizer.PdfiumRasterDocument)new PdfiumPdfRasterizer().Open(TwoPagePdf());
        var handle = document.Handle;

        Assert.Throws<ArgumentException>(() => PdfiumPdfRasterizer.RenderBandInto(handle, 0, 100, 100, 0, 10, Flags, new byte[(100 * 4 * 10) - 1]));
        Assert.Throws<ArgumentException>(() => PrintLayoutMath.ToBgr24InPlace(new byte[11], 3, 1));
    }

    /// <summary>A page that can't be drawn ends its job. The buffer isn't harmed by it, and the document can be printed again, in any page order.</summary>
    [Fact]
    public void AfterAFailedPage_RepeatedPrinting_StillGivesTheSameBytes()
    {
        const int width = 851, height = 220;
        using var document = (PdfiumPdfRasterizer.PdfiumRasterDocument)new PdfiumPdfRasterizer().Open(TwoPagePdf());
        var buffer = new byte[width * 4 * height];

        Assert.Throws<PdfRasterizationException>(() => PdfiumPdfRasterizer.RenderBandInto(document.Handle, 7, width, height, 0, height, Flags, buffer));

        foreach (var page in new[] { 1, 0, 0, 1 })
        {
            PdfiumPdfRasterizer.RenderBandInto(document.Handle, page, width, height, 0, height, Flags, buffer);
            var length = PrintLayoutMath.ToBgr24InPlace(buffer, width, height);
            Assert.True(EarlierPath(document.Handle, page, width, height, 0, height).AsSpan().SequenceEqual(buffer.AsSpan(0, length)));
        }
    }

    /// <summary>What printing did before: PDFium's own bitmap, copied, then converted into a new array.</summary>
    private static byte[] EarlierPath(IntPtr document, int pageIndex, int width, int height, int top, int rows)
    {
        lock (PdfiumNative.Sync)
        {
            var page = PdfiumNative.FPDF_LoadPage(document, pageIndex);
            try
            {
                var band = PdfiumPdfRasterizer.RenderLocked(page, width, rows, 0, -top, width, height, Flags);
                var stride = ((width * 3) + 3) & ~3;
                var target = new byte[stride * rows];
                for (var row = 0; row < rows; row++)
                {
                    for (var column = 0; column < width; column++)
                    {
                        band.Bgra.AsSpan((row * band.Stride) + (column * 4), 3).CopyTo(target.AsSpan((row * stride) + (column * 3)));
                    }
                }

                return target;
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>A small synthetic Letter PDF: text, a coloured block and a thin line on each of two pages.</summary>
    private static byte[] TwoPagePdf()
    {
        static string Stream(string content) => $"<</Length {content.Length}>>stream\n{content}\nendstream";
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 7 0 R>>>>/Contents 5 0 R>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 7 0 R>>>>/Contents 6 0 R>>",
            Stream("0.8 0.1 0.3 rg 40 300 500 200 re f 0 g BT /F1 24 Tf 50 700 Td (Synthetic page one) Tj ET 0.4 w 30 30 m 580 760 l S"),
            Stream("0.1 0.4 0.7 rg 90 80 300 420 re f 0 g BT /F1 11 Tf 50 740 Td (Synthetic page two) Tj ET 0.4 w 580 30 m 30 760 l S"),
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        ];

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj{objects[i]}endobj\n");
        }

        var xref = pdf.Length;
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
