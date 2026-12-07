using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TdPrint.Core.Config;
using TdPrint.Core.Jobs;
using TdPrint.Core.Security;

namespace TdPrint.Core.Diagnostics;

/// <summary>
/// 诊断日志：系统信息、配置、打印机、状态检测、最近任务和应用日志写成一个 txt。
/// 「下载日志」保存到本地，「上传日志」传到日志仓库，内容相同。
/// 格式沿用旧版（旧仓库 apps/desktop/src-tauri/src/tdprint.rs），新增系统信息、打印机和状态检测。
/// 不包含任何凭据：远程任务 Token、内置令牌只写是否启用。
/// </summary>
public static class DiagnosticsReport
{
    /// <summary>最多附带的日志字节数（取最新部分）。</summary>
    public const long MaxLogBytes = 2 * 1024 * 1024;

    /// <summary>最多列出的任务数。</summary>
    public const int MaxJobs = 300;

    /// <summary>附带状态明细的最近任务数。</summary>
    public const int EventJobs = 100;

    public static string Build(AgentRuntime runtime, AgentEnvironment environment, DateTimeOffset now)
    {
        var report = new StringBuilder();
        WriteSystem(report, environment, now);
        WriteConfig(report, runtime);
        WritePrinters(report, runtime);
        WriteDoctor(report, runtime);
        WriteTasks(report, runtime.Tasks.History);
        WriteLogs(report, Path.GetDirectoryName(environment.LogFilePath) ?? "");
        return report.ToString();
    }

    private static void WriteSystem(StringBuilder report, AgentEnvironment environment, DateTimeOffset now)
    {
        report.AppendLine("TdPrint 诊断日志");
        report.AppendLine("==============================");
        Line(report, "导出时间", now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        Line(report, "版本", environment.AppVersion);
        Line(report, "程序位置", environment.InstallDirectory);
        Line(report, "计算机名", Environment.MachineName);
        Line(report, "Windows 用户", Environment.UserName);
        Line(report, "系统", WindowsVersion());
        Line(report, ".NET", RuntimeInformation.FrameworkDescription);
        Line(report, "WebView2", environment.WebViewVersion ?? "（未知）");
        Line(report, "处理器", $"{Environment.ProcessorCount} 核");
        Line(report, "内存", $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024d / 1024 / 1024:0.0} GB");
        Line(report, "系统已运行", Duration(TimeSpan.FromMilliseconds(Environment.TickCount64)));
        Line(report, "TdPrint 已运行", Duration(DateTime.Now - Process.GetCurrentProcess().StartTime));
        Line(report, "时区", TimeZoneInfo.Local.DisplayName);
        Line(report, "本机 IP", OrNone(string.Join(", ", LocalAddresses())));
        report.AppendLine();
    }

    private static void WriteConfig(StringBuilder report, AgentRuntime runtime)
    {
        var config = runtime.Config.Current;
        var paper = config.Printing.DefaultPaper;
        report.AppendLine("===== 配置 =====");
        Line(report, "配置文件", runtime.Config.Path);
        Line(report, "本地端口", runtime.Server.ListeningPort is { } port
            ? $"{config.Service.Port}（正在监听 {port}）"
            : $"{config.Service.Port}（未启动：{runtime.Server.StartError ?? "未知原因"}）");
        Line(report, "内置令牌", AccessPolicyRules.BuiltinToken is null ? "未启用" : "已启用");
        Line(report, "内置网站白名单", string.Join(", ", AccessPolicyRules.BuiltinOrigins));
        Line(report, "网站白名单", OrNone(string.Join(", ", config.Security.AllowedOrigins)));
        Line(report, "IP 白名单", OrNone(string.Join(", ", config.Security.AllowedIps)));
        Line(report, "默认打印机", config.Printing.DefaultPrinter ?? "（未设置）");
        Line(report, "默认纸张", paper is null ? "（未设置）" : $"{paper.WidthMm} x {paper.HeightMm} mm");
        Line(report, "默认份数", config.Printing.DefaultCopies.ToString(CultureInfo.InvariantCulture));
        Line(report, "限制", $"文件 {config.Limits.MaxFileSizeMb} MB，批量 {config.Limits.MaxBatchJobs} 个，下载超时 {config.Limits.DownloadTimeoutSeconds} 秒");
        Line(report, "开机自启", config.App.Autostart ? "开启" : "关闭");
        // 只写远程任务是否启用和地址，不写 Token。
        Line(report, "远程任务", (config.Remote.Enabled ? "启用" : "关闭")
            + (config.Remote.EndpointUrl is { } url ? $"（{url}）" : ""));
        report.AppendLine();
    }

    private static void WritePrinters(StringBuilder report, AgentRuntime runtime)
    {
        report.AppendLine("===== 打印机 =====");
        try
        {
            var printers = runtime.Printing.Backend.ListPrinters();
            if (printers.Count == 0)
            {
                report.AppendLine("（没有找到打印机）");
            }
            foreach (var printer in printers)
            {
                var kind = printer.IsVirtual == true ? "虚拟" : printer.IsNetwork == true ? "网络" : printer.IsLocal == true ? "本地" : "-";
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"{(printer.IsDefault ? "* " : "  ")}{printer.Name}  端口={printer.Port ?? "-"}  类型={kind}");
            }
        }
        catch (Exception error)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"（读取打印机失败：{error.Message}）");
        }
        report.AppendLine();
    }

    private static void WriteDoctor(StringBuilder report, AgentRuntime runtime)
    {
        report.AppendLine("===== 状态检测 =====");
        try
        {
            foreach (var check in runtime.RunDoctor().Checks)
            {
                report.AppendLine(CultureInfo.InvariantCulture, $"{check.Status,-4}  {check.Code}  {check.Message}");
                if (check.Suggestion is not null && check.Status != "PASS")
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"      处理办法：{check.Suggestion}");
                }
            }
        }
        catch (Exception error)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"（状态检测失败：{error.Message}）");
        }
        report.AppendLine();
    }

    private static void WriteTasks(StringBuilder report, TaskHistoryStore? history)
    {
        report.AppendLine(CultureInfo.InvariantCulture, $"===== 最近任务（最多 {MaxJobs} 条，最新在前，时间为 UTC）=====");
        if (history is null)
        {
            report.AppendLine("（任务历史不可用）").AppendLine();
            return;
        }
        IReadOnlyList<TaskHistoryJob> jobs;
        try
        {
            jobs = history.RecentJobs(MaxJobs);
        }
        catch (Exception error)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"（读取任务历史失败：{error.Message}）").AppendLine();
            return;
        }
        if (jobs.Count == 0)
        {
            report.AppendLine("（暂无任务）");
        }
        for (var index = 0; index < jobs.Count; index++)
        {
            var job = jobs[index];
            report.AppendLine(CultureInfo.InvariantCulture,
                $"{job.CreatedAt}  {job.CurrentStatus,-10} {job.Source,-10} {job.JobId}  打印机={job.PrinterName ?? "-"}  纸张={job.PaperName ?? "-"}  {job.CurrentMessage}");
            if (index >= EventJobs)
            {
                continue;
            }
            try
            {
                foreach (var item in history.EventsForJob(job.JobId))
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"    {item.OccurredAt}  {item.Status,-10} {item.Message}");
                }
            }
            catch (Exception error)
            {
                report.AppendLine(CultureInfo.InvariantCulture, $"    （读取状态明细失败：{error.Message}）");
            }
        }
        report.AppendLine();
    }

    private static void WriteLogs(StringBuilder report, string logDirectory)
    {
        report.AppendLine(CultureInfo.InvariantCulture, $"===== 应用日志（最新 {MaxLogBytes / 1024 / 1024} MB，时间为本机时间）=====");
        // TdPrint.log 和归档 TdPrint.log.1、.2、.3，按修改时间从新到旧。
        var files = Directory.Exists(logDirectory)
            ? new DirectoryInfo(logDirectory).GetFiles("*.log*").OrderByDescending(file => file.LastWriteTimeUtc).ToList()
            : [];
        if (files.Count == 0)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"（暂无日志：{logDirectory}）");
            return;
        }

        var budget = MaxLogBytes;
        var chunks = new List<(string Name, string Text)>();
        foreach (var file in files)
        {
            if (budget <= 0)
            {
                break;
            }
            try
            {
                var (text, read) = ReadTail(file.FullName, budget);
                budget -= read;
                chunks.Add((file.Name, text));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                chunks.Add((file.Name, $"（读取失败：{error.Message}）\n"));
            }
        }
        for (var index = chunks.Count - 1; index >= 0; index--)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"--- {chunks[index].Name} ---");
            report.Append(chunks[index].Text);
            if (!chunks[index].Text.EndsWith('\n'))
            {
                report.AppendLine();
            }
        }
    }

    /// <summary>读文件末尾最多 maxBytes 字节；日志正在写入，按共享读打开。</summary>
    internal static (string Text, long Read) ReadTail(string path, long maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, stream.Length - maxBytes);
        stream.Seek(start, SeekOrigin.Begin);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (start > 0)
        {
            // 截断处可能在一行中间，丢掉不完整的首行。
            var newline = text.IndexOf('\n');
            text = "（前面内容已省略）\n" + (newline >= 0 ? text[(newline + 1)..] : text);
        }
        return (text, buffer.Length);
    }

    private static string WindowsVersion()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key is not null)
                {
                    var product = key.GetValue("ProductName") as string ?? "Windows";
                    var build = key.GetValue("CurrentBuildNumber") as string ?? "";
                    // Windows 11 的 ProductName 仍写 Windows 10，按内部版本号区分。
                    if (int.TryParse(build, out var buildNumber) && buildNumber >= 22000)
                    {
                        product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
                    }
                    var display = key.GetValue("DisplayVersion") as string ?? key.GetValue("ReleaseId") as string;
                    var ubr = key.GetValue("UBR") is int revision ? $".{revision}" : "";
                    return $"{product} {display} (10.0.{build}{ubr}) {RuntimeInformation.OSArchitecture}".Replace("  ", " ", StringComparison.Ordinal);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }
        return $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}";
    }

    private static IEnumerable<string> LocalAddresses()
    {
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }
        foreach (var item in interfaces)
        {
            if (item.OperationalStatus != OperationalStatus.Up || item.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }
            foreach (var address in item.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    yield return $"{address.Address}（{item.Name}）";
                }
            }
        }
    }

    private static string Duration(TimeSpan span) => span.TotalDays >= 1
        ? $"{(int)span.TotalDays} 天 {span.Hours} 小时"
        : $"{span.Hours} 小时 {span.Minutes} 分钟";

    private static void Line(StringBuilder report, string name, string value) =>
        report.AppendLine(CultureInfo.InvariantCulture, $"{name}: {value}");

    private static string OrNone(string value) => value.Length == 0 ? "（无）" : value;
}
