using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace TdPrint.Core.Logging;

/// <summary>
/// 简单的滚动文件日志：单文件 1 MB，保留 3 个归档（与旧版 TdPrint.log 规则一致）。
/// 位置 <c>%LOCALAPPDATA%\com.td.printbridge\logs\TdPrint.log</c>。
/// </summary>
public sealed class FileLoggerProvider(string path, LogLevel minimumLevel = LogLevel.Information) : ILoggerProvider
{
    private const long MaxBytes = 1024 * 1024;
    private const int Archives = 3;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();

    public string Path { get; } = path;

    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Config.ConfigStore.AppDirName, "logs", "TdPrint.log");

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, name => new FileLogger(this, name));

    public void Dispose()
    {
    }

    internal bool IsEnabled(LogLevel level) => level >= minimumLevel && level != LogLevel.None;

    internal void Write(string category, LogLevel level, string message, Exception? exception)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {category}: {message}{(exception is null ? "" : Environment.NewLine + exception)}{Environment.NewLine}");
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                Rotate();
                File.AppendAllText(Path, line);
            }
            catch (IOException)
            {
                // 日志失败不能影响打印。
            }
        }
    }

    private void Rotate()
    {
        var info = new FileInfo(Path);
        if (!info.Exists || info.Length < MaxBytes)
        {
            return;
        }
        for (var index = Archives - 1; index >= 1; index--)
        {
            var source = $"{Path}.{index}";
            if (File.Exists(source))
            {
                File.Move(source, $"{Path}.{index + 1}", overwrite: true);
            }
        }
        File.Move(Path, $"{Path}.1", overwrite: true);
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                provider.Write(category, logLevel, formatter(state, exception), exception);
            }
        }
    }
}
