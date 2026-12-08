using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Documents;

/// <summary>
/// 面单附加信息合成（任务字段 footer）：新建一页纸张大小的 PDF，先用 PDFium 找出面单第一页实际内容的边界、裁掉四周空白，
/// 再把面单内容等比缩放后水平居中、贴顶，在内容下方隔开 <see cref="GapMm"/> 写附加信息；
/// 信息区最高占页面的 <see cref="MaxFooterRatio"/>，放不下的行省略为「… +N」。
/// 面单其余页原样追加，打印时照常由 SumatraPDF 缩放到纸张。合成后的第一页与纸张同尺寸，一张面单只打一页。
/// </summary>
public static class LabelComposer
{
    public const double MaxFooterRatio = 0.35;
    public const double GapMm = 3;

    private const double PointsPerMm = 72.0 / 25.4;
    private const double LineHeightRatio = 1.3;
    private const double MarginPt = 2 * PointsPerMm;
    private const double GapPt = GapMm * PointsPerMm;
    private const double ColumnGapPt = 3 * PointsPerMm;
    private const string Ellipsis = "…";

    public static byte[] Compose(byte[] sourcePdf, LabelFooter footer, double widthMm, double heightMm)
    {
        if (!(widthMm > 0 && heightMm > 0 && double.IsFinite(widthMm) && double.IsFinite(heightMm)))
        {
            throw new DocumentException("纸张尺寸必须大于 0");
        }
        FooterFont.EnsureRegistered();
        try
        {
            return ComposeCore(sourcePdf, footer, widthMm * PointsPerMm, heightMm * PointsPerMm);
        }
        catch (DocumentException)
        {
            throw;
        }
        catch (Exception error)
        {
            throw new DocumentException($"面单 PDF 无法读取（可能已加密或损坏），不能附加 SKU / 库位信息：{error.Message}。可以不勾选附加信息重新打印");
        }
    }

    private static byte[] ComposeCore(byte[] sourcePdf, LabelFooter footer, double pageWidth, double pageHeight)
    {
        using var output = new PdfDocument();
        var page = output.AddPage();
        page.Width = XUnit.FromPoint(pageWidth);
        page.Height = XUnit.FromPoint(pageHeight);

        var content = PdfContentBounds.Find(sourcePdf) ?? ContentBox.Full;
        using (var gfx = XGraphics.FromPdfPage(page))
        using (var form = XPdfForm.FromStream(new MemoryStream(sourcePdf)))
        {
            var fontSize = footer.EffectiveFontSizePt;
            var lineHeight = fontSize * LineHeightRatio;
            var font = new XFont(FooterFont.Family, fontSize);
            var lines = BuildLines(footer, pageHeight, lineHeight);
            var footerHeight = GapPt + (lines.Count * lineHeight) + MarginPt;

            // 只画面单内容区域：整页按同一比例缩放后平移，再裁剪到内容框，四周空白不占版面
            form.PageNumber = 1;
            var cropX = content.Left * form.PointWidth;
            var cropY = content.Top * form.PointHeight;
            var cropWidth = content.Width * form.PointWidth;
            var cropHeight = content.Height * form.PointHeight;
            var scale = Math.Min((pageWidth - (2 * MarginPt)) / cropWidth, (pageHeight - MarginPt - footerHeight) / cropHeight);
            var drawWidth = cropWidth * scale;
            var drawHeight = cropHeight * scale;
            var x = (pageWidth - drawWidth) / 2;
            gfx.Save();
            gfx.IntersectClip(new XRect(x, MarginPt, drawWidth, drawHeight));
            gfx.DrawImage(form, x - (cropX * scale), MarginPt - (cropY * scale), form.PointWidth * scale, form.PointHeight * scale);
            gfx.Restore();

            DrawLines(gfx, font, lines, MarginPt + drawHeight + GapPt, lineHeight, pageWidth - (2 * MarginPt));
        }

        using (var source = PdfReader.Open(new MemoryStream(sourcePdf), PdfDocumentOpenMode.Import))
        {
            for (var index = 1; index < source.PageCount; index++)
            {
                output.AddPage(source.Pages[index]);
            }
        }

        using var stream = new MemoryStream();
        output.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    /// <summary>一行一个数组：标题、表头只有整行一格或按列；超出信息区最大高度的数据行省略成「… +N」。</summary>
    internal static List<Line> BuildLines(LabelFooter footer, double pageHeight, double lineHeight)
    {
        var fixedLines = new List<Line>();
        if (!string.IsNullOrWhiteSpace(footer.Title))
        {
            fixedLines.Add(new Line([footer.Title.Trim()], IsTable: false));
        }
        if (footer.Columns is { Count: > 0 })
        {
            fixedLines.Add(new Line([.. footer.Columns], IsTable: true));
        }
        var rows = (footer.Rows ?? []).Select(row => new Line([.. row], IsTable: true)).ToList();

        var capacity = Math.Max(1, (int)Math.Floor(((pageHeight * MaxFooterRatio) - GapPt - MarginPt) / lineHeight));
        var lines = new List<Line>(fixedLines);
        if (fixedLines.Count + rows.Count <= capacity)
        {
            lines.AddRange(rows);
            return lines;
        }
        var shown = Math.Max(0, capacity - fixedLines.Count - 1);
        lines.AddRange(rows.Take(shown));
        lines.Add(new Line([$"{Ellipsis} +{rows.Count - shown}"], IsTable: false));
        return lines;
    }

    private static void DrawLines(XGraphics gfx, XFont font, List<Line> lines, double top, double lineHeight, double availableWidth)
    {
        var widths = ColumnWidths(gfx, font, lines, availableWidth);
        var y = top;
        foreach (var line in lines)
        {
            var x = MarginPt;
            for (var index = 0; index < line.Cells.Length; index++)
            {
                var width = line.IsTable && line.Cells.Length > 1 ? widths[index] : availableWidth;
                var text = Fit(gfx, font, line.Cells[index], width);
                gfx.DrawString(text, font, XBrushes.Black, new XRect(x, y, width, lineHeight), XStringFormats.TopLeft);
                x += width + ColumnGapPt;
            }
            y += lineHeight;
        }
    }

    /// <summary>列宽按各列最长文字分配；总宽放不下时按比例压缩，压缩后的格子用省略号截断。</summary>
    private static double[] ColumnWidths(XGraphics gfx, XFont font, List<Line> lines, double availableWidth)
    {
        var table = lines.Where(line => line.IsTable && line.Cells.Length > 1).ToList();
        if (table.Count == 0)
        {
            return [];
        }
        var count = table.Max(line => line.Cells.Length);
        var natural = new double[count];
        foreach (var line in table)
        {
            for (var index = 0; index < line.Cells.Length; index++)
            {
                natural[index] = Math.Max(natural[index], gfx.MeasureString(line.Cells[index], font).Width);
            }
        }
        var room = availableWidth - (ColumnGapPt * (count - 1));
        var total = natural.Sum();
        if (total <= room || total <= 0)
        {
            return natural;
        }
        return [.. natural.Select(width => width * room / total)];
    }

    private static string Fit(XGraphics gfx, XFont font, string text, double width)
    {
        if (gfx.MeasureString(text, font).Width <= width)
        {
            return text;
        }
        var length = text.Length;
        while (length > 0 && gfx.MeasureString(text[..length] + Ellipsis, font).Width > width)
        {
            length--;
        }
        return text[..length] + Ellipsis;
    }

    internal sealed record Line(string[] Cells, bool IsTable);
}

/// <summary>
/// 附加信息字体：优先用 Windows 自带、含中文的微软雅黑，没有时依次退到宋体、黑体、Arial（Arial 不含中文）。
/// PDFsharp 的字体解析器是全局的，只注册一次；TdPrint 只有这里画文字。
/// </summary>
internal static class FooterFont
{
    public const string Family = "TdPrintFooter";

    private static readonly string[] Candidates = ["msyh.ttc", "msyh.ttf", "simsun.ttc", "simhei.ttf", "arial.ttf"];
    private static readonly Lock Gate = new();

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (GlobalFontSettings.FontResolver is Resolver)
            {
                return;
            }
            var path = FindFontFile()
                ?? throw new DocumentException("系统里找不到可用字体（微软雅黑、宋体、黑体或 Arial），无法附加 SKU / 库位信息");
            GlobalFontSettings.FontResolver = new Resolver(TrueTypeCollection.FirstFont(File.ReadAllBytes(path)));
        }
    }

    private static string? FindFontFile()
    {
        var directories = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"),
        }.Where(directory => !string.IsNullOrEmpty(directory)).Distinct();
        return directories
            .SelectMany(directory => Candidates.Select(name => Path.Combine(directory, name)))
            .FirstOrDefault(File.Exists);
    }

    private sealed class Resolver(byte[] font) : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) => new(Family);

        public byte[]? GetFont(string faceName) => font;
    }
}
