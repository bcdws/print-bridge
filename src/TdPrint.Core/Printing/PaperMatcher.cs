using System.Globalization;

namespace TdPrint.Core.Printing;

/// <summary>按尺寸在驱动纸型里选纸，并生成 SumatraPDF 的 -print-settings 参数。</summary>
public static class PaperMatcher
{
    /// <summary>
    /// 匹配容差（毫米）。驱动报告的尺寸单位是 0.1 mm，用户填写的多为整数毫米；
    /// 0.5 mm 足以吸收换算误差，又不会把相差 1 mm 的两种标签混在一起。
    /// </summary>
    public const double ToleranceMm = 0.5;

    public static PaperInfo? Find(IEnumerable<PaperInfo> papers, double widthMm, double heightMm) =>
        papers
            .Where(paper => Math.Abs(paper.WidthMm - widthMm) <= ToleranceMm
                && Math.Abs(paper.HeightMm - heightMm) <= ToleranceMm)
            .OrderBy(paper => Math.Abs(paper.WidthMm - widthMm) + Math.Abs(paper.HeightMm - heightMm))
            .FirstOrDefault();

    /// <summary>与旧版一致：份数、fit、方向（宽大于高为横向）、paperkind=驱动纸型编号。</summary>
    public static string SumatraSettings(PaperInfo paper, PrintOptions options)
    {
        var orientation = options.WidthMm > options.HeightMm ? "landscape" : "portrait";
        return string.Create(CultureInfo.InvariantCulture,
            $"{Math.Max(1, options.Copies)}x,fit,{orientation},paperkind={paper.Id}");
    }

    public static string FormatSize(double widthMm, double heightMm) =>
        string.Create(CultureInfo.InvariantCulture, $"{widthMm:0.##} x {heightMm:0.##} mm");

    /// <summary>找不到纸型时的提示：列出驱动现有纸张，排查时一眼能看出差在哪。</summary>
    public static string NotFoundMessage(string printerName, double widthMm, double heightMm, IReadOnlyList<PaperInfo> papers)
    {
        var available = papers.Count == 0
            ? "驱动没有报告任何纸张"
            : "驱动现有纸张：" + string.Join("、", papers.Take(30).Select(paper => $"{paper.Name}({FormatSize(paper.WidthMm, paper.HeightMm)})"));
        return $"打印机「{printerName}」没有 {FormatSize(widthMm, heightMm)} 的纸张，请先在打印机首选项里新建这个尺寸的标签。{available}";
    }
}
