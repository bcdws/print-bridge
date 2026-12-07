using System.Text;
using TdPrint.Core.Printing;

namespace TdPrint.Core.Tests;

public class PrintingTests
{
    private static char[] Names(params string[] values) =>
        values.SelectMany(value => value.PadRight(64, '\0')[..64]).ToArray();

    [Fact]
    public void DecodesDriverPapersIncludingCustomLabels()
    {
        var papers = PaperDecoder.Decode(
            [9, 300, 0, 300],
            Names("A4", "76mm x 130mm", "zero", "dup"),
            [2100, 2970, 760, 1300, 500, 300, 760, 1300]);

        Assert.Equal(2, papers.Count);
        Assert.Equal(new PaperInfo("300", "76mm x 130mm", 76, 130), papers[1]);
    }

    [Fact]
    public void UnnamedPapersAreNamedBySize()
    {
        var papers = PaperDecoder.Decode([301], Names(""), [500, 300]);
        Assert.Equal("50 x 30 mm", papers[0].Name);
    }

    [Fact]
    public void MatchesWithinToleranceAndPrefersClosest()
    {
        PaperInfo[] papers = [new("1", "A", 76.2, 130.2), new("2", "B", 76.0, 130.0), new("3", "C", 100, 150)];
        Assert.Equal("2", PaperMatcher.Find(papers, 76, 130)!.Id);
        Assert.Null(PaperMatcher.Find(papers, 77, 130));
        // 方向不同不算匹配：76x130 的标签不能拿 130x76 的纸型去打。
        Assert.Null(PaperMatcher.Find(papers, 130, 76));
    }

    [Fact]
    public void SumatraSettingsUseDriverPaperKindAndOrientation()
    {
        var paper = new PaperInfo("300", "76mm x 130mm", 76, 130);
        Assert.Equal("2x,fit,portrait,paperkind=300", PaperMatcher.SumatraSettings(paper, new PrintOptions("LABEL", 76, 130, 2)));
        Assert.Equal("1x,fit,landscape,paperkind=300", PaperMatcher.SumatraSettings(paper, new PrintOptions("LABEL", 130, 76, 0)));
    }

    [Fact]
    public void NotFoundMessageListsDriverPapers()
    {
        var message = PaperMatcher.NotFoundMessage("LABEL", 100, 150, [new PaperInfo("300", "76mm x 130mm", 76, 130)]);
        Assert.Contains("100 x 150 mm", message);
        Assert.Contains("76mm x 130mm(76 x 130 mm)", message);
        Assert.Contains("驱动没有报告任何纸张", PaperMatcher.NotFoundMessage("LABEL", 100, 150, []));
    }

    [Fact]
    public void CalibrationPdfHasPageSizeInPoints()
    {
        var pdf = Encoding.ASCII.GetString(CalibrationPdf.Create(76, 130));
        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.Contains("/MediaBox [0 0 215.433 368.504]", pdf);
        Assert.Contains("(76 x 130 mm) Tj", pdf);
        Assert.EndsWith("%%EOF\n", pdf);

        var xref = int.Parse(pdf.Split("startxref\n")[1].Split('\n')[0]);
        Assert.StartsWith("xref", pdf[xref..]);
    }
}
