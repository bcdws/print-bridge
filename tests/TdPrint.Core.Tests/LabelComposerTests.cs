using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using TdPrint.Core.Config;
using TdPrint.Core.Documents;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Tests;

public class LabelComposerTests
{
    private const double PointsPerMm = 72.0 / 25.4;

    private static LabelFooter Footer(int rows) => new()
    {
        Rows = [.. Enumerable.Range(1, rows).Select(index => new List<string> { $"SKU-{index} * 1", $"楼梯口-{index}*1" })],
    };

    [Fact]
    public void FirstPageIsPaperSizedAndRemainingPagesAreKept()
    {
        var source = TwoPagePdf();

        var composed = LabelComposer.Compose(source, Footer(2), 100, 150);

        using var document = PdfReader.Open(new MemoryStream(composed), PdfDocumentOpenMode.Import);
        Assert.Equal(2, document.PageCount);
        Assert.Equal(100 * PointsPerMm, document.Pages[0].Width.Point, 1);
        Assert.Equal(150 * PointsPerMm, document.Pages[0].Height.Point, 1);
        Assert.Equal(76 * PointsPerMm, document.Pages[1].Width.Point, 1);
    }

    [Fact]
    public void ImageLabelsAreComposedThroughANativePage()
    {
        var composed = LabelComposer.Compose(ImagePdf.CreateNative(TestImages.Png(40, 60)), Footer(1), 76, 130);

        using var document = PdfReader.Open(new MemoryStream(composed), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
        Assert.Equal(130 * PointsPerMm, document.Pages[0].Height.Point, 1);
    }

    [Fact]
    public void RowsBeyondTheFooterAreaAreSummarized()
    {
        var pageHeight = 150 * PointsPerMm;

        var lines = LabelComposer.BuildLines(new LabelFooter { Title = "O1", Columns = ["SKU", "Location"], Rows = Footer(50).Rows }, pageHeight, 8 * 1.3);

        Assert.True(lines.Count < 52);
        Assert.Equal("O1", lines[0].Cells[0]);
        Assert.Equal(["SKU", "Location"], lines[1].Cells);
        var shownRows = lines.Count - 3;
        Assert.Equal($"… +{50 - shownRows}", Assert.Single(lines[^1].Cells));
    }

    [Fact]
    public void FewRowsAreAllShown()
    {
        var lines = LabelComposer.BuildLines(Footer(3), 150 * PointsPerMm, 8 * 1.3);

        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.True(line.IsTable));
    }

    [Fact]
    public void BrokenPdfFailsWithAReadableMessage()
    {
        var error = Assert.Throws<DocumentException>(() => LabelComposer.Compose(Encoding.ASCII.GetBytes("%PDF-1.4 broken"), Footer(1), 100, 150));
        Assert.Contains("SKU / 库位", error.Message);
    }

    [Fact]
    public void TrueTypeCollectionYieldsAStandaloneFont()
    {
        var font = new byte[] { 0, 1, 0, 0, 0, 1, 0, 16, 0, 0, 0, 0, (byte)'t', (byte)'e', (byte)'s', (byte)'t', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3 };
        var collection = new byte[16 + font.Length + 3];
        Encoding.ASCII.GetBytes("ttcf").CopyTo(collection, 0);
        collection[15] = 16;
        font.CopyTo(collection, 16);
        collection[16 + 12 + 11] = (byte)(16 + font.Length);
        "abc"u8.ToArray().CopyTo(collection, 16 + font.Length);

        var extracted = TrueTypeCollection.FirstFont(collection);

        Assert.Equal(font.Length + 4, extracted.Length);
        Assert.Equal(font.Length, extracted[12 + 11]);
        Assert.Equal("abc", Encoding.ASCII.GetString(extracted, font.Length, 3));
    }

    [Fact]
    public async Task WorkerPrintsTheComposedPage()
    {
        using var agent = new TestAgent();
        agent.Configure(config =>
        {
            config.Printing.DefaultPrinter = "LABEL";
            config.Printing.DefaultPaper = new EffectivePaper(100, 150);
        });
        var job = new PrintJobInput
        {
            JobId = "J1",
            Format = SupportedFormat.Pdf,
            FileUrl = "data:application/pdf;base64," + Convert.ToBase64String(TwoPagePdf()),
            Footer = Footer(2),
        };
        agent.Queue.AcceptJob("r1", job, null);

        await agent.ProcessNextAsync();

        var (_, printed) = Assert.Single(agent.Backend.PrintedPdfs);
        using var document = PdfReader.Open(new MemoryStream(printed), PdfDocumentOpenMode.Import);
        Assert.Equal(2, document.PageCount);
        Assert.Equal(150 * PointsPerMm, document.Pages[0].Height.Point, 1);
    }

    [Fact]
    public void ContentBoundsFindTheInkedArea()
    {
        var bounds = PdfContentBounds.Find(PdfWithRect(new XRect(10, 10, 80, 40)));

        Assert.NotNull(bounds);
        Assert.InRange(bounds.Value.Left, 0.05, 0.10);
        Assert.InRange(bounds.Value.Top, 0.05, 0.10);
        Assert.InRange(bounds.Value.Right, 0.90, 0.95);
        Assert.InRange(bounds.Value.Bottom, 0.50, 0.56);
    }

    [Fact]
    public void BlankPageHasNoContentBounds() => Assert.Null(PdfContentBounds.Find(PdfWithRect(null)));

    [Fact]
    public void BrokenPdfHasNoContentBounds() => Assert.Null(PdfContentBounds.Find(Encoding.ASCII.GetBytes("%PDF-1.4 broken")));

    /// <summary>100×100 pt 的一页，可选画一个黑色矩形（坐标原点左上角）。</summary>
    private static byte[] PdfWithRect(XRect? rect)
    {
        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(100);
        page.Height = XUnit.FromPoint(100);
        if (rect is { } area)
        {
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.Black, area);
        }
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    /// <summary>两页面单：第一页 A4，第二页 76×130（校准页）。</summary>
    private static byte[] TwoPagePdf()
    {
        using var output = new PdfSharp.Pdf.PdfDocument();
        foreach (var pdf in new[] { Printing.CalibrationPdf.Create(210, 297), Printing.CalibrationPdf.Create(76, 130) })
        {
            using var source = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
            output.AddPage(source.Pages[0]);
        }
        using var stream = new MemoryStream();
        output.Save(stream, closeStream: false);
        return stream.ToArray();
    }
}
