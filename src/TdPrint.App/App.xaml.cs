using System.Windows;
using Microsoft.Extensions.Logging;
using TdPrint.Core;
using TdPrint.Core.Config;
using TdPrint.Core.Jobs;
using TdPrint.Core.Logging;
using TdPrint.Core.Printing;

namespace TdPrint.App;

/// <summary>
/// 启动流程：单实例 → 日志 → 读配置 → 启动本地服务 → 托盘 → 主窗口。
/// 带 --autostart 参数（开机自启）时只进托盘，不弹窗口。
/// </summary>
public partial class App : Application
{
    private SingleInstance? _singleInstance;
    private TrayIcon? _tray;
    private ILoggerFactory? _loggerFactory;

    public AgentRuntime Runtime { get; private set; } = null!;

    public ILogger Logger { get; private set; } = null!;

    public static new App Current => (App)Application.Current;

    private bool _exiting;

    public bool IsExiting => _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = SingleInstance.TryAcquire(ShowMainWindow);
        if (_singleInstance is null)
        {
            Shutdown();
            return;
        }

        var fileLogger = new FileLoggerProvider(FileLoggerProvider.DefaultPath());
        _loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddProvider(fileLogger);
        });
        Logger = _loggerFactory.CreateLogger("TdPrint");
        DispatcherUnhandledException += (_, args) =>
        {
            Logger.LogError(args.Exception, "Unhandled UI exception");
            args.Handled = true;
        };
        Logger.LogInformation("TdPrint {Version} starting", AppInfo.Version);

        ConfigStore config;
        try
        {
            config = new ConfigStore(ConfigStore.DefaultPath());
        }
        catch (Exception error)
        {
            Logger.LogError(error, "Failed to load config");
            MessageBox.Show($"读取配置失败：{error.Message}\n\n文件：{ConfigStore.DefaultPath()}", "TdPrint", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        TaskHistoryStore? history = null;
        try
        {
            history = TaskHistoryStore.OpenFile(TaskHistoryStore.DefaultPath(config.Path));
        }
        catch (Exception error)
        {
            // 打不开历史库不影响打印，状态检测里会提示。
            Logger.LogError(error, "Failed to open task history");
        }

        var sumatra = System.IO.Path.Combine(AppContext.BaseDirectory, "SumatraPDF.exe");
        Runtime = new AgentRuntime(config, new WindowsPrintBackend(sumatra), history, _loggerFactory);
        await Runtime.StartAsync();

        _tray = new TrayIcon(this);
        if (!e.Args.Contains("--autostart"))
        {
            ShowMainWindow();
        }
    }

    public void ShowMainWindow()
    {
        Dispatcher.Invoke(() =>
        {
            MainWindow ??= new MainWindow();
            MainWindow.Show();
            if (MainWindow.WindowState == WindowState.Minimized)
            {
                MainWindow.WindowState = WindowState.Normal;
            }
            MainWindow.Activate();
        });
    }

    /// <summary>真正退出（托盘「退出」或重启）；关闭窗口只是隐藏到托盘。</summary>
    public async void ExitApplication()
    {
        _exiting = true;
        _tray?.Dispose();
        if (Runtime is not null)
        {
            await Runtime.DisposeAsync();
        }
        _singleInstance?.Dispose();
        _loggerFactory?.Dispose();
        Shutdown();
    }

    /// <summary>重启：先释放单实例锁和端口，再拉起新进程。</summary>
    public async Task RelaunchAsync()
    {
        _exiting = true;
        _tray?.Dispose();
        await Runtime.DisposeAsync();
        _singleInstance?.Dispose();
        System.Diagnostics.Process.Start(Environment.ProcessPath!);
        Shutdown();
    }
}
