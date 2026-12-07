namespace TdPrint.Core.Updates;

/// <summary>可以升级到的新版本（界面「关于」页显示）。</summary>
public sealed record AvailableUpdate(string Version, string CurrentVersion, string? Date, string? Body);

/// <summary>
/// 检查和下载更新。两种实现：
/// <list type="bullet">
/// <item>安装版：TdPrint.App 的 VelopackUpdater（Velopack 安装器装在 %LOCALAPPDATA%\TdPrintApp，支持增量更新）。</item>
/// <item>便携版（解压 zip 运行）：<see cref="GitHubUpdater"/>，整包下载后由脚本覆盖程序目录。</item>
/// </list>
/// 下载完成后由外壳在「重启」时应用。
/// </summary>
public interface IAppUpdater
{
    Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>下载 <paramref name="version"/>；进度回调参数为（已下载字节, 总字节）。</summary>
    Task DownloadAsync(string version, Action<long, long?> progress, CancellationToken cancellationToken);
}
