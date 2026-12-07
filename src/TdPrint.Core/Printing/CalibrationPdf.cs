using System.Globalization;
using System.Text;

namespace TdPrint.Core.Printing;

/// <summary>
/// 生成测试打印用的校准页：边框、中心十字线和尺寸文字。手写最小 PDF，不依赖第三方库。
/// 版式与旧版 document.rs 的 calibration_page_to_pdf 一致。
/// </summary>
public static class CalibrationPdf
{
    private const double PointsPerMm = 72.0 / 25.4;

    public static byte[] Create(double widthMm, double heightMm)
    {
        if (!(widthMm > 0 && heightMm > 0 && double.IsFinite(widthMm) && double.IsFinite(heightMm)))
        {
            throw new ArgumentException("paper dimensions must be positive");
        }
        var minSide = Math.Min(widthMm, heightMm);
        var margin = Math.Min(Math.Clamp(minSide * 0.08, 0.2, 4.0), minSide / 3.0);
        var textSize = Math.Clamp(minSide * 0.13, 1.0, 8.0);
        var label = PaperMatcher.FormatSize(widthMm, heightMm);

        var content = new StringBuilder();
        void Line(string text) => content.Append(text).Append('\n');
        string P(double mm) => (mm * PointsPerMm).ToString("0.###", CultureInfo.InvariantCulture);

        Line("q 0 G 0.7 w");
        Line($"{P(margin)} {P(margin)} {P(widthMm - 2 * margin)} {P(heightMm - 2 * margin)} re S");
        Line("0.35 w 0.35 G");
        Line($"{P(widthMm / 2)} {P(margin)} m {P(widthMm / 2)} {P(heightMm - margin)} l S");
        Line($"{P(margin)} {P(heightMm / 2)} m {P(widthMm - margin)} {P(heightMm / 2)} l S");
        // Helvetica 字宽约 0.5 em，按此估算让文字在中心线上方居中。
        var textWidthMm = label.Length * textSize * 0.5;
        var textX = Math.Max(margin * 2, widthMm / 2 - textWidthMm / 2);
        var textY = heightMm / 2 + margin;
        Line($"BT 0 g /F1 {(textSize * PointsPerMm).ToString("0.###", CultureInfo.InvariantCulture)} Tf {P(textX)} {P(textY)} Td ({label}) Tj ET");
        Line("Q");

        return Build(P(widthMm), P(heightMm), content.ToString());
    }

    private static byte[] Build(string width, string height, string content)
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
