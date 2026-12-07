using System.Text;
using TdPrint.Core.Config;
using TdPrint.Core.Jobs;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Tests;

public class PrintWorkerTests
{
    private static PrintJobInput Job(SupportedFormat format, string id = "J1") => new() { JobId = id, Format = format };

    private static TestAgent ConfiguredAgent(Dictionary<string, byte[]>? files = null)
    {
        var agent = new TestAgent(files);
        agent.Configure(config =>
        {
            config.Printing.DefaultPrinter = "LABEL";
            config.Printing.DefaultPaper = new EffectivePaper(100, 150);
        });
        return agent;
    }

    private static string Statuses(IEnumerable<TaskLogEntry> entries) => string.Join(",", entries.Select(entry => entry.Status.Name()));

    [Fact]
    public async Task RawJobGoesStraightToTheSpooler()
    {
        using var agent = ConfiguredAgent();
        var job = Job(SupportedFormat.Raw);
        job.DataBase64 = Convert.ToBase64String("^XA^XZ"u8.ToArray());
        agent.Queue.AcceptJob("r1", job, null);

        var entries = await agent.ProcessNextAsync();

        Assert.Equal("queued,printing,submitted", Statuses(entries));
        Assert.Equal(["queued", "printing raw", "submitted to system print queue"], entries.Select(entry => entry.Message));
        var (printer, data) = Assert.Single(agent.Backend.PrintedRaw);
        Assert.Equal("LABEL", printer);
        Assert.Equal("^XA^XZ", Encoding.ASCII.GetString(data));
    }

    [Fact]
    public async Task PdfDataUrlIsPrintedWithJobPaperAndCopies()
    {
        using var agent = ConfiguredAgent();
        var pdf = Printing.CalibrationPdf.Create(76, 130);
        var job = Job(SupportedFormat.Pdf);
        job.FileUrl = "data:application/pdf;base64," + Convert.ToBase64String(pdf);
        job.PrinterName = "Office";
        job.Copies = 3;
        job.Paper = new EffectivePaper(76, 130);
        agent.Queue.AcceptJob("r1", job, null);

        var entries = await agent.ProcessNextAsync();

        Assert.Equal("queued,downloading,printing,submitted", Statuses(entries));
        var (options, printed) = Assert.Single(agent.Backend.PrintedPdfs);
        Assert.Equal(new Printing.PrintOptions("Office", 76, 130, 3), options);
        Assert.Equal(pdf, printed);

        var history = Assert.Single(agent.History.RecentJobs(10));
        Assert.Equal("submitted", history.CurrentStatus);
        Assert.Equal("Office", history.PrinterName);
        Assert.Equal("76 x 130 mm", history.PaperName);
        Assert.Equal(3, history.Copies);
        Assert.NotNull(history.FinishedAt);
        Assert.Equal(4, agent.History.EventsForJob("J1").Count);
    }

    [Fact]
    public async Task DownloadedPngIsConvertedToPdf()
    {
        using var agent = ConfiguredAgent(new() { ["https://files.example.com/label.png"] = TestImages.Png(4, 2) });
        var job = Job(SupportedFormat.Image);
        job.FileUrl = "https://files.example.com/label.png";
        agent.Queue.AcceptJob("r1", job, null);

        var entries = await agent.ProcessNextAsync();

        Assert.Equal("queued,downloading,printing,submitted", Statuses(entries));
        var (_, printed) = Assert.Single(agent.Backend.PrintedPdfs);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(printed, 0, 5));
    }

    [Fact]
    public async Task DeclaredFormatMustMatchTheFile()
    {
        using var agent = ConfiguredAgent(new() { ["https://files.example.com/label.png"] = TestImages.Png(1, 1) });
        var job = Job(SupportedFormat.Pdf);
        job.FileUrl = "https://files.example.com/label.png";
        agent.Queue.AcceptJob("r1", job, null);

        var failed = (await agent.ProcessNextAsync()).Last();

        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("任务声明为 pdf，实际文件是 png", failed.Message);
        Assert.Empty(agent.Backend.PrintedPdfs);
    }

    [Fact]
    public async Task DownloadErrorsFailTheJob()
    {
        using var agent = ConfiguredAgent();
        var job = Job(SupportedFormat.Pdf);
        job.FileUrl = "https://files.example.com/missing.pdf";
        agent.Queue.AcceptJob("r1", job, null);

        var failed = (await agent.ProcessNextAsync()).Last();

        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("404", failed.Message);
    }

    [Theory]
    [InlineData(SupportedFormat.Docx, PrintWorker.OfficeDisabledReason)]
    [InlineData(SupportedFormat.Html, PrintWorker.HtmlDisabledReason)]
    [InlineData(SupportedFormat.RawHtml, PrintWorker.HtmlDisabledReason)]
    public async Task DisabledFormatsFailWithReason(SupportedFormat format, string reason)
    {
        using var agent = ConfiguredAgent();
        var job = Job(format);
        job.FileUrl = format == SupportedFormat.RawHtml ? null : "https://files.example.com/a";
        job.Html = format == SupportedFormat.RawHtml ? "<p>hi</p>" : null;
        agent.Queue.AcceptJob("r1", job, null);

        var entries = await agent.ProcessNextAsync();

        Assert.Equal("queued,failed", Statuses(entries));
        Assert.Equal(reason, entries.Last().Message);
    }

    [Fact]
    public async Task MissingPrinterAndPaperAreExplained()
    {
        using var agent = new TestAgent();
        var job = Job(SupportedFormat.Pdf);
        job.FileUrl = "https://files.example.com/a.pdf";
        agent.Queue.AcceptJob("r1", job, null);

        var failed = (await agent.ProcessNextAsync()).Last();

        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.Contains("默认打印机", failed.Message);
    }

    [Fact]
    public async Task CopiesOutsideLimitFail()
    {
        using var agent = ConfiguredAgent();
        var job = Job(SupportedFormat.Pdf);
        job.FileUrl = "https://files.example.com/a.pdf";
        job.Copies = 0;
        agent.Queue.AcceptJob("r1", job, null);

        var failed = (await agent.ProcessNextAsync()).Last();

        Assert.Equal("份数必须在 1 到 100 之间", failed.Message);
    }

    [Fact]
    public void ClearRemovesLogsAndHistory()
    {
        using var agent = ConfiguredAgent();
        agent.Recorder.Record(new QueuedJob("r1", null, Job(SupportedFormat.Pdf), null), JobStatus.Queued, "queued");
        agent.Recorder.Clear();
        Assert.Empty(agent.Recorder.Recent());
        Assert.Empty(agent.History.RecentJobs(10));
    }
}
