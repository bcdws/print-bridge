using Microsoft.Extensions.Logging;
using TdPrint.Core.Commands;
using TdPrint.Core.Config;
using TdPrint.Core.Diagnostics;
using TdPrint.Core.Jobs;
using TdPrint.Core.Printing;
using TdPrint.Core.Server;
using TdPrint.Core.Updates;

namespace TdPrint.Core;

/// <summary>组装配置、打印、任务队列、本地服务和界面命令。桌面壳（TdPrint.App）只负责窗口、托盘和 WebView2。</summary>
public sealed class AgentRuntime : IAsyncDisposable
{
    /// <summary>「任务」页最多显示的任务数（旧版相同）。</summary>
    public const int TaskHistoryLimit = 500;

    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _worker;

    /// <param name="history">任务历史；打不开数据库时传 null，打印不受影响，只是不记历史。</param>
    /// <param name="environment">桌面壳的运行环境（版本、安装目录、日志位置），诊断日志和更新用。</param>
    public AgentRuntime(ConfigStore config, IPrintBackend backend, TaskHistoryStore? history, ILoggerFactory loggerFactory, AgentEnvironment environment)
    {
        _logger = loggerFactory.CreateLogger<AgentRuntime>();
        Environment = environment;
        Config = config;
        Updater = new GitHubUpdater(environment.AppVersion, Path.Combine(environment.DataDirectory, "updates"), loggerFactory.CreateLogger<GitHubUpdater>());
        LogUploader = new LogUploader(LogUploader.BuiltinToken);
        Printing = new PrintService(backend);
        Queue = new PrintQueue();
        Tasks = new TaskRecorder(history, loggerFactory.CreateLogger<TaskRecorder>());
        Worker = new PrintWorker(config, Queue, Printing, new FileDownloader(), Tasks, loggerFactory.CreateLogger<PrintWorker>());
        Server = new AgentServer(config, Printing, Queue, Tasks, loggerFactory.CreateLogger<AgentServer>());
        Commands = new CommandRouter();
        RegisterCommands();
    }

    /// <summary>后端主动推送给界面的事件（名称, 数据），如下载更新的进度。</summary>
    public event Action<string, object>? Notification;

    public AgentEnvironment Environment { get; }

    public ConfigStore Config { get; }

    /// <summary>检查和下载更新。默认是便携版的 <see cref="GitHubUpdater"/>，安装版由外壳换成 Velopack 实现。</summary>
    public IAppUpdater Updater { get; set; }

    public LogUploader LogUploader { get; }

    public PrintService Printing { get; }

    public PrintQueue Queue { get; }

    public TaskRecorder Tasks { get; }

    public PrintWorker Worker { get; }

    public AgentServer Server { get; }

    public CommandRouter Commands { get; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _worker ??= Task.Run(() => Worker.RunAsync(_stopping.Token), CancellationToken.None);
        await Server.StartAsync(Config.Current.Service.Port, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await _stopping.CancelAsync();
        if (_worker is not null)
        {
            try
            {
                await _worker.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Print worker did not stop within 5 seconds");
            }
        }
        Tasks.History?.Dispose();
    }

    private void RegisterCommands()
    {
        Commands.Register("get_config", _ => Config.Current);
        Commands.Register("save_config", args => Config.Save(args.Get<AgentConfig>("config")));
        Commands.Register("list_printers", async (_, ct) => (object?)await Task.Run(Printing.Backend.ListPrinters, ct));
        Commands.Register("list_papers", async (args, ct) =>
        {
            var printer = args.GetString("printerName");
            return await Task.Run(() => Printing.Backend.ListPapers(printer), ct);
        });
        Commands.Register("print_test", async (args, ct) =>
        {
            await Printing.PrintCalibrationPageAsync(args.Get<AgentConfig>("config"), ct);
            return null;
        });
        Commands.Register("run_doctor", async (_, ct) => (object?)await Task.Run(RunDoctor, ct));

        Commands.Register("get_logs", _ => Tasks.Recent());
        Commands.Register("get_task_history", _ => Tasks.History?.RecentJobs(TaskHistoryLimit) ?? []);
        Commands.Register("get_task_history_events", args => Tasks.History?.EventsForJob(args.GetString("jobId")) ?? []);
        Commands.Register("clear_task_history", _ =>
        {
            Tasks.Clear();
            return null;
        });

        Commands.Register("tdprint_export_diagnostics", async (args, ct) =>
        {
            var path = args.GetString("path");
            var report = await Task.Run(() => DiagnosticsReport.Build(this, Environment, DateTimeOffset.Now), ct);
            var bytes = System.Text.Encoding.UTF8.GetBytes(report);
            try
            {
                await File.WriteAllBytesAsync(path, bytes, ct);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new CommandException(CommandErrorKind.Runtime, $"写入诊断日志失败：{error.Message}。换一个保存位置再试");
            }
            _logger.LogInformation("Diagnostics exported to {Path} ({Bytes} bytes)", path, bytes.Length);
            return bytes.LongLength;
        });
        Commands.Register("tdprint_upload_diagnostics", async (_, ct) =>
        {
            var now = DateTimeOffset.Now;
            var report = await Task.Run(() => DiagnosticsReport.Build(this, Environment, now), ct);
            try
            {
                var uploaded = await LogUploader.UploadAsync(report, System.Environment.MachineName, Environment.AppVersion, now, ct);
                _logger.LogInformation("Diagnostics uploaded to {Path}", uploaded.Path);
                return uploaded;
            }
            catch (LogUploadException error)
            {
                throw new CommandException(CommandErrorKind.Runtime, error.Message);
            }
        });
        Commands.Register("log_frontend_error", args =>
        {
            var source = args.Root.TryGetProperty("source", out var value) ? value.GetString() : null;
            _logger.LogError("Frontend error ({Source}): {Message}", source ?? "-", args.GetString("message"));
            return null;
        });

        Commands.Register("update_check", async (_, ct) =>
        {
            try
            {
                return await Updater.CheckAsync(ct);
            }
            catch (UpdateException error)
            {
                throw new CommandException(CommandErrorKind.Runtime, error.Message);
            }
        });
        Commands.Register("update_download", async (args, ct) =>
        {
            try
            {
                await Updater.DownloadAsync(args.GetString("version"), (downloaded, total) =>
                    Notification?.Invoke("update_progress", new UpdateProgress(downloaded, total)), ct);
                return null;
            }
            catch (UpdateException error)
            {
                throw new CommandException(CommandErrorKind.Runtime, error.Message);
            }
        });
    }

    /// <summary>
    /// 状态检测。与旧版相比新增 printing.default_paper：用和打印完全相同的匹配逻辑检查默认纸张，
    /// 「检测通过但测试打印报 paper not found」的情况在这里就能发现。
    /// </summary>
    internal DoctorReport RunDoctor()
    {
        var checks = new List<DoctorCheck>
        {
            new("config.valid", "PASS", $"配置文件 {Config.Path}"),
            Server.ListeningPort is { } port
                ? new("service.port", "PASS", $"正在监听端口 {port}")
                : new("service.port", "FAIL", Server.StartError ?? "本地服务未启动", "换一个端口后保存，或关闭占用端口的程序"),
            Tasks.History is not null
                ? new("data.directory", "PASS", "任务历史可以正常记录")
                : new("data.directory", "WARN", "任务历史数据库打不开，打印不受影响，但「任务」页不会记录", "重启 TdPrint；仍不行就导出诊断日志发给技术支持"),
        };

        IReadOnlyList<PrinterInfo> printers;
        try
        {
            printers = Printing.Backend.ListPrinters();
        }
        catch (Exception error)
        {
            checks.Add(new("printing.printers", "FAIL", error.Message));
            return DoctorReport.From(checks);
        }
        checks.Add(printers.Count > 0
            ? new("printing.printers", "PASS", $"找到 {printers.Count} 台打印机")
            : new("printing.printers", "WARN", "没有找到打印机", "先在 Windows 里安装打印机驱动"));

        var config = Config.Current;
        var printerName = config.Printing.DefaultPrinter;
        if (string.IsNullOrWhiteSpace(printerName))
        {
            checks.Add(new("printing.default_printer", "WARN", "还没有选择默认打印机"));
            return DoctorReport.From(checks);
        }
        if (!printers.Any(printer => string.Equals(printer.Name, printerName, StringComparison.OrdinalIgnoreCase)))
        {
            checks.Add(new("printing.default_printer", "FAIL", $"默认打印机「{printerName}」不存在", "重新选择默认打印机"));
            return DoctorReport.From(checks);
        }
        checks.Add(new("printing.default_printer", "PASS", $"默认打印机「{printerName}」"));

        var paper = config.Printing.DefaultPaper;
        if (paper is null)
        {
            checks.Add(new("printing.default_paper", "WARN", "还没有设置默认纸张"));
            return DoctorReport.From(checks);
        }
        try
        {
            var papers = Printing.Backend.ListPapers(printerName);
            var match = PaperMatcher.Find(papers, paper.WidthMm, paper.HeightMm);
            checks.Add(match is not null
                ? new("printing.default_paper", "PASS", $"驱动有 {PaperMatcher.FormatSize(paper.WidthMm, paper.HeightMm)} 的纸张「{match.Name}」(#{match.Id})")
                : new("printing.default_paper", "FAIL",
                    PaperMatcher.NotFoundMessage(printerName, paper.WidthMm, paper.HeightMm, papers),
                    "在打印机首选项里新建这个尺寸的标签后，回到设置页点刷新"));
        }
        catch (Exception error)
        {
            checks.Add(new("printing.default_paper", "FAIL", error.Message));
        }
        return DoctorReport.From(checks);
    }
}

/// <summary>下载更新的进度事件（update_progress）。</summary>
public sealed record UpdateProgress(long Downloaded, long? Total);
