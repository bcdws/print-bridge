using Microsoft.Extensions.Logging;
using TdPrint.Core.Config;
using TdPrint.Core.Documents;
using TdPrint.Core.Printing;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Jobs;

/// <summary>任务失败，消息写进任务状态，ERP 和「任务」页都能看到。</summary>
public sealed class JobFailedException(string message) : Exception(message);

/// <summary>
/// 后台打印线程：按先后顺序逐个处理队列任务，状态推送顺序与旧版 queue.rs 一致：
/// queued → downloading（文件任务）→ printing → submitted；失败时 failed 带原因。
/// Windows 上拿不到系统打印队列的结果，任务停在 submitted（旧版相同）。
/// Office 和 HTML 任务照常入队，处理时以失败结束并说明原因。
/// </summary>
public sealed class PrintWorker(
    ConfigStore config,
    PrintQueue queue,
    PrintService printing,
    FileDownloader downloader,
    TaskRecorder recorder,
    ILogger logger)
{
    public const string OfficeDisabledReason = "TdPrint 已禁用 Office 文档（docx/xlsx/pptx）打印，请转换为 PDF 后打印";

    /// <summary>HTML 打印暂不提供（目前没有使用场景）；协议照常接收和校验，任务以失败结束。</summary>
    public const string HtmlDisabledReason = "TdPrint 暂不支持 HTML 打印（html/raw-html），请转换为 PDF 后打印";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            QueuedJob job;
            try
            {
                job = await queue.DequeueAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await ProcessAsync(job, cancellationToken);
        }
    }

    public async Task ProcessAsync(QueuedJob job, CancellationToken cancellationToken)
    {
        recorder.Record(job, JobStatus.Queued, "queued");
        try
        {
            await ProcessInnerAsync(job, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            recorder.Record(job, JobStatus.Failed, "TdPrint 正在退出，任务没有打印，请重新提交");
        }
        catch (Exception error) when (error is JobFailedException or PrintException or DownloadException or DocumentException)
        {
            recorder.Record(job, JobStatus.Failed, error.Message);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Job {JobId} crashed", job.Job.JobId);
            recorder.Record(job, JobStatus.Failed, $"内部错误：{error.Message}。请导出诊断日志发给技术支持");
        }
    }

    private async Task ProcessInnerAsync(QueuedJob queued, CancellationToken cancellationToken)
    {
        var current = config.Current;
        var job = queued.Job;
        switch (job.Format)
        {
            case SupportedFormat.Raw:
                await PrintRawAsync(queued, current, cancellationToken);
                return;
            case SupportedFormat.Html or SupportedFormat.RawHtml:
                throw new JobFailedException(HtmlDisabledReason);
        }

        var options = ResolveOptions(job, current);
        if (job.Format.IsOffice())
        {
            throw new JobFailedException(OfficeDisabledReason);
        }
        recorder.Record(queued, JobStatus.Downloading, "downloading");
        var downloaded = await downloader.DownloadToTempAsync(job.FileUrl!, current.Limits, cancellationToken);
        string? pdf = null;
        try
        {
            pdf = PreparePdf(downloaded, job.Format, options, job.Footer);
            await SubmitPdfAsync(queued, options, pdf, cancellationToken);
        }
        finally
        {
            FileDownloader.TryDelete(downloaded);
            FileDownloader.TryDelete(pdf);
        }
    }

    private async Task PrintRawAsync(QueuedJob queued, AgentConfig current, CancellationToken cancellationToken)
    {
        var printer = ResolvePrinter(queued.Job, current);
        if (!PrintJobInput.TryDecodeBase64(queued.Job.DataBase64 ?? "", out var data))
        {
            throw new JobFailedException("data_base64 不是有效的 base64");
        }
        if (data.LongLength > PrintJobInput.MaxBytes(current.Limits.MaxFileSizeMb))
        {
            throw new JobFailedException($"打印数据超过 {current.Limits.MaxFileSizeMb} MB 上限");
        }
        var metadata = new TaskPrintMetadata(printer, null, null);
        recorder.Record(queued, JobStatus.Printing, "printing raw", metadata);
        await printing.RunExclusiveAsync(() => printing.Backend.PrintRaw(printer, data, $"TdPrint {queued.Job.JobId}"), cancellationToken);
        recorder.Record(queued, JobStatus.Submitted, "submitted to system print queue", metadata);
    }

    private async Task SubmitPdfAsync(QueuedJob queued, PrintOptions options, string pdfPath, CancellationToken cancellationToken)
    {
        recorder.Record(queued, JobStatus.Printing, "printing", Metadata(options));
        await printing.RunExclusiveAsync(() => printing.Backend.PrintPdf(pdfPath, options), cancellationToken);
        recorder.Record(queued, JobStatus.Submitted, "submitted to system print queue", Metadata(options));
    }

    /// <summary>
    /// 核对文件内容与声明的格式；图片转成纸张大小的 PDF；带附加信息时合成为「面单 + 下方文字」的纸张大小页面。
    /// 返回带 .pdf 扩展名的新文件。
    /// </summary>
    private static string PreparePdf(string downloaded, SupportedFormat expected, PrintOptions options, LabelFooter? footer)
    {
        var actual = DocumentFormats.Detect(downloaded)
            ?? throw new JobFailedException($"文件不是 PDF、PNG 或 JPEG（任务声明为 {expected.Name()}），请检查 file_url 指向的文件");
        var matches = (expected, actual) switch
        {
            (SupportedFormat.Pdf, DocumentFormat.Pdf) => true,
            (SupportedFormat.Image, DocumentFormat.Png or DocumentFormat.Jpeg) => true,
            (SupportedFormat.Png, DocumentFormat.Png) => true,
            (SupportedFormat.Jpg or SupportedFormat.Jpeg, DocumentFormat.Jpeg) => true,
            _ => false,
        };
        if (!matches)
        {
            throw new JobFailedException($"文件格式不一致：任务声明为 {expected.Name()}，实际文件是 {actual.ToString().ToLowerInvariant()}");
        }
        var pdf = Path.ChangeExtension(downloaded, ".pdf");
        if (footer is not null)
        {
            var source = actual == DocumentFormat.Pdf
                ? File.ReadAllBytes(downloaded)
                : ImagePdf.CreateNative(File.ReadAllBytes(downloaded));
            File.WriteAllBytes(pdf, LabelComposer.Compose(source, footer, options.WidthMm, options.HeightMm));
        }
        else if (actual == DocumentFormat.Pdf)
        {
            File.Copy(downloaded, pdf, overwrite: true);
        }
        else
        {
            File.WriteAllBytes(pdf, ImagePdf.Create(File.ReadAllBytes(downloaded), options.WidthMm, options.HeightMm));
        }
        return pdf;
    }

    private static PrintOptions ResolveOptions(PrintJobInput job, AgentConfig current)
    {
        var printer = ResolvePrinter(job, current);
        var paper = job.Paper ?? current.Printing.DefaultPaper
            ?? throw new JobFailedException("任务没有指定纸张，TdPrint 也没有设置默认纸张。请在设置页选择默认纸张，或在任务里传 paper");
        if (!paper.IsValid)
        {
            throw new JobFailedException("纸张宽高必须大于 0");
        }
        var copies = job.Copies ?? 1;
        if (copies == 0 || copies > current.Limits.MaxCopies)
        {
            throw new JobFailedException($"份数必须在 1 到 {current.Limits.MaxCopies} 之间");
        }
        return new PrintOptions(printer, paper.WidthMm, paper.HeightMm, copies);
    }

    private static string ResolvePrinter(PrintJobInput job, AgentConfig current) =>
        job.PrinterName ?? current.Printing.DefaultPrinter
        ?? throw new JobFailedException("任务没有指定打印机，TdPrint 也没有设置默认打印机。请在设置页选择默认打印机，或在任务里传 printer_name");

    private static TaskPrintMetadata Metadata(PrintOptions options) =>
        new(options.PrinterName, PaperMatcher.FormatSize(options.WidthMm, options.HeightMm), options.Copies);
}
