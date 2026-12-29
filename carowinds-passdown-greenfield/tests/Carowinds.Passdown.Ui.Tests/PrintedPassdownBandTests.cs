using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Preferences;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Infrastructure.PdfOutput;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The pixels Windows printing sends for real Passdown documents (every template, one and several pages, at the 600 DPI print
/// resolution), drawn into one reused buffer, are the same as when every band had its own bitmap. The printer itself (GDI) is checked on
/// Windows: docs/windows-validation-rc18.md.
/// </summary>
public class PrintedPassdownBandTests
{
    private const int Flags = PdfiumNative.FPDF_ANNOT | PdfiumNative.FPDF_PRINTING;
    private static readonly DateOnly Day = new(2026, 8, 21);
    private static readonly AssociatePassdownPdfExportService Export = new(new AssociatePassdownPdfGenerator());

    [Theory]
    [InlineData(2)]
    [InlineData(80)]
    public void EveryTemplate_PrintsTheSamePixels_FromOneBuffer(int notes)
    {
        byte[]? buffer = null; // kept across documents, so every page also meets what another one left behind
        foreach (var template in Enum.GetValues<AssociatePassdownTemplate>())
        {
            var workspace = FakeAssociatePassdownService.DefaultWorkspace(Day) with
            {
                Draft = AssociateDraftPayload.CreateDefault() with
                {
                    ProjectedAttendance = 23456,
                    OperationalNotes = Enumerable.Range(1, notes).Select(i => $"Synthetic note {i}: a deliberately long line of text so that a long Passdown continues onto another page.").ToList(),
                },
            };
            using var document = (PdfiumPdfRasterizer.PdfiumRasterDocument)new PdfiumPdfRasterizer().Open(
                Export.GeneratePdf(workspace, new DateTimeOffset(2026, 8, 21, 15, 0, 0, TimeSpan.Zero), template).PdfBytes!);
            Assert.Equal(notes > 2, document.PageCount > 1);

            for (var page = 0; page < document.PageCount; page++)
            {
                var size = document.GetPageSize(page);
                var (width, height) = ((int)Math.Round(size.WidthPoints / 72 * PrintLayoutMath.MaxRenderDpi), (int)Math.Round(size.HeightPoints / 72 * PrintLayoutMath.MaxRenderDpi));
                var bandHeight = PrintLayoutMath.BandHeightFor(width);
                buffer ??= new byte[width * 4 * bandHeight];
                for (var top = 0; top < height; top += bandHeight)
                {
                    var rows = Math.Min(bandHeight, height - top);
                    var expected = OwnBitmap(document.Handle, page, width, height, top, rows);
                    PrintLayoutMath.ToBgr24InPlace(expected, width, rows);

                    PdfiumPdfRasterizer.RenderBandInto(document.Handle, page, width, height, top, rows, Flags, buffer);
                    var length = PrintLayoutMath.ToBgr24InPlace(buffer, width, rows);

                    Assert.True(expected.AsSpan(0, length).SequenceEqual(buffer.AsSpan(0, length)), $"{template}, page {page + 1}, row {top}");
                }
            }
        }
    }

    private static byte[] OwnBitmap(IntPtr document, int pageIndex, int width, int height, int top, int rows)
    {
        lock (PdfiumNative.Sync)
        {
            var page = PdfiumNative.FPDF_LoadPage(document, pageIndex);
            try
            {
                var band = PdfiumPdfRasterizer.RenderLocked(page, width, rows, 0, -top, width, height, Flags);
                Assert.Equal(width * 4, band.Stride);
                return band.Bgra;
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        }
    }
}
