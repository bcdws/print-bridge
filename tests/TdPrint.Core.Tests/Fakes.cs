using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using TdPrint.Core.Config;
using TdPrint.Core.Jobs;
using TdPrint.Core.Printing;
using TdPrint.Core.Server;

namespace TdPrint.Core.Tests;

internal sealed class FakeBackend : IPrintBackend
{
    public List<PrinterInfo> Printers { get; } = [new("LABEL", true, null, "USB001", true, false, false), new("Office", false, null, "IP_10.0.0.5", false, true, false)];

    public List<PaperInfo> Papers { get; } = [new("256", "100 x 150", 100, 150)];

    public List<(PrintOptions Options, byte[] Pdf)> PrintedPdfs { get; } = [];

    public List<(string Printer, byte[] Data)> PrintedRaw { get; } = [];

    public IReadOnlyList<PrinterInfo> ListPrinters() => Printers;

    public IReadOnlyList<PaperInfo> ListPapers(string printerName) =>
        Printers.Any(printer => printer.Name == printerName)
            ? Papers
            : throw new PrintException($"找不到打印机「{printerName}」", PrintErrorKind.PrinterNotFound);

    public void PrintPdf(string pdfPath, PrintOptions options) => PrintedPdfs.Add((options, File.ReadAllBytes(pdfPath)));

    public void PrintRaw(string printerName, byte[] data, string documentName) => PrintedRaw.Add((printerName, data));
}

/// <summary>按 URL 返回固定内容的 HTTP 处理器，测试下载不用真的联网。</summary>
internal sealed class StubHttpHandler(Dictionary<string, byte[]> files) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(files.TryGetValue(request.RequestUri!.AbsoluteUri, out var body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
}

/// <summary>组装一套不监听端口、不碰真实打印机的运行环境。</summary>
internal sealed class TestAgent : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tdprint-test-{Guid.NewGuid():N}");

    public TestAgent(Dictionary<string, byte[]>? files = null)
    {
        Config = new ConfigStore(Path.Combine(_directory, "config.json"));
        History = TaskHistoryStore.OpenInMemory();
        Recorder = new TaskRecorder(History, NullLogger.Instance);
        Printing = new PrintService(Backend);
        Server = new AgentServer(Config, Printing, Queue, Recorder, NullLogger.Instance);
        Worker = new PrintWorker(Config, Queue, Printing, new FileDownloader(new StubHttpHandler(files ?? [])), Recorder, NullLogger.Instance);
    }

    public FakeBackend Backend { get; } = new();

    public ConfigStore Config { get; }

    public TaskHistoryStore History { get; }

    public TaskRecorder Recorder { get; }

    public PrintService Printing { get; }

    public PrintQueue Queue { get; } = new();

    public AgentServer Server { get; }

    public PrintWorker Worker { get; }

    public void Configure(Action<AgentConfig> change)
    {
        var config = Config.Current;
        change(config);
        Config.Save(config);
    }

    /// <summary>取出队首任务并处理，返回该任务的全部状态（不含服务端的接收回复）。</summary>
    public async Task<List<TaskLogEntry>> ProcessNextAsync()
    {
        var job = await Queue.DequeueAsync(CancellationToken.None);
        var before = Recorder.Recent().Count;
        await Worker.ProcessAsync(job, CancellationToken.None);
        return Recorder.Recent().Skip(before).ToList();
    }

    public void Dispose()
    {
        History.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
