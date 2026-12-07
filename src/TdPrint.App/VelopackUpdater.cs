using Microsoft.Extensions.Logging;
using TdPrint.Core.Updates;
using Velopack;
using Velopack.Sources;

namespace TdPrint.App;

/// <summary>
/// 安装版的更新：Velopack 从 GitHub Releases（releases.win.json 和 nupkg）检查、下载，支持增量包。
/// 安装在 %LOCALAPPDATA%\TdPrintApp，普通用户就能写，更新不需要管理员权限。
/// </summary>
internal sealed class VelopackUpdater(UpdateManager manager, ILogger logger) : IAppUpdater
{
    public const string RepositoryUrl = "https://github.com/bcdws/print-bridge";

    private UpdateInfo? _available;

    /// <summary>已下载好的更新，重启时应用。</summary>
    public UpdateInfo? Downloaded { get; private set; }

    /// <summary>用安装器装的才返回实例；解压运行的便携版返回 null，继续用 GitHubUpdater。</summary>
    public static VelopackUpdater? TryCreate(ILogger logger)
    {
        var manager = new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
        return manager.IsInstalled ? new VelopackUpdater(manager, logger) : null;
    }

    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        UpdateInfo? info;
        try
        {
            info = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "Velopack update check failed");
            throw new UpdateException($"连接 GitHub 检查更新失败（{error.Message}），检查网络后重试", error);
        }
        _available = info;
        if (info is null)
        {
            return null;
        }
        var target = info.TargetFullRelease;
        logger.LogInformation("Update available: {Version}", target.Version);
        return new AvailableUpdate(target.Version.ToString(), manager.CurrentVersion?.ToString() ?? AppInfo.Version, null, target.NotesMarkdown);
    }

    public async Task DownloadAsync(string version, Action<long, long?> progress, CancellationToken cancellationToken)
    {
        if (_available is null || _available.TargetFullRelease.Version.ToString() != version)
        {
            throw new UpdateException("没有可用的新版本，请重新检查更新");
        }
        var total = _available.TargetFullRelease.Size;
        try
        {
            await manager.DownloadUpdatesAsync(_available, percent => progress(total * percent / 100, total), cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "Velopack download failed");
            throw new UpdateException($"下载更新失败（{error.Message}），检查网络后重试", error);
        }
        Downloaded = _available;
        logger.LogInformation("Update {Version} downloaded", version);
    }

    /// <summary>启动 Velopack 的更新程序：等本进程退出后替换文件并重新启动 TdPrint。</summary>
    public void ApplyAfterExit()
    {
        if (Downloaded is null)
        {
            return;
        }
        manager.WaitExitThenApplyUpdates(Downloaded.TargetFullRelease, silent: true, restart: true, []);
    }
}
