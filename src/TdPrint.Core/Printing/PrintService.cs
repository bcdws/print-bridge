using TdPrint.Core.Config;

namespace TdPrint.Core.Printing;

/// <summary>打印入口：所有打印都串行执行（与旧版 print_lock 一致），避免多个 SumatraPDF 同时抢打印机。</summary>
public sealed class PrintService(IPrintBackend backend)
{
    private readonly SemaphoreSlim _printLock = new(1, 1);

    public IPrintBackend Backend => backend;

    /// <summary>按传入配置（不持久化）打印一张校准页。</summary>
    public async Task PrintCalibrationPageAsync(AgentConfig config, CancellationToken cancellationToken = default)
    {
        var printer = config.Printing.DefaultPrinter;
        if (string.IsNullOrWhiteSpace(printer))
        {
            throw new PrintException("还没有选择默认打印机");
        }
        var paper = config.Printing.DefaultPaper;
        if (paper is null || !paper.IsValid)
        {
            throw new PrintException("还没有设置默认纸张尺寸");
        }

        var path = Path.Combine(Path.GetTempPath(), $"tdprint-calibration-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(path, CalibrationPdf.Create(paper.WidthMm, paper.HeightMm), cancellationToken);
        try
        {
            await RunExclusiveAsync(() => backend.PrintPdf(path, new PrintOptions(printer, paper.WidthMm, paper.HeightMm, 1)), cancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }

    public async Task RunExclusiveAsync(Action action, CancellationToken cancellationToken = default)
    {
        await _printLock.WaitAsync(cancellationToken);
        try
        {
            await Task.Run(action, cancellationToken);
        }
        finally
        {
            _printLock.Release();
        }
    }
}
