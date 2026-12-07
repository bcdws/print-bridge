using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace TdPrint.Core.Updates;

/// <summary>GitHub 上的新版本。</summary>
public sealed record UpdateRelease(
    string Version,
    string CurrentVersion,
    string? Date,
    string? Body,
    string AssetName,
    string DownloadUrl,
    long Size,
    string? Sha256);

/// <summary>更新失败，Message 直接显示给仓库人员。</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 便携版的更新：从 GitHub Releases 检查更新。读 <see cref="Repository"/> 的 latest release，tag 形如 tdprint-v0.3.1，
/// 更新包是 release 附件 <c>TdPrint-{版本}-win-x64.zip</c>（scripts/publish.ps1 生成，解压后是 TdPrint 文件夹）。
/// 下载后校验大小和 GitHub 记录的 SHA-256，解压到暂存目录；程序退出后由外壳的更新脚本替换安装目录的文件。
/// </summary>
public sealed class GitHubUpdater : IAppUpdater
{
    public const string Repository = "bcdws/print-bridge";

    private readonly string _currentVersion;
    private readonly string _updatesDirectory;
    private readonly ILogger _logger;
    private readonly HttpClient _http;
    private UpdateRelease? _latest;

    public GitHubUpdater(string currentVersion, string updatesDirectory, ILogger logger, HttpMessageHandler? handler = null)
    {
        _currentVersion = currentVersion;
        _updatesDirectory = updatesDirectory;
        _logger = logger;
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"TdPrint/{currentVersion}");
    }

    /// <summary>已下载、解压好的新版本目录（里面有 TdPrint.exe），重启时用它替换安装目录。</summary>
    public string? StagedDirectory { get; private set; }

    public string? StagedVersion { get; private set; }

    public static string AssetName(string version) => $"TdPrint-{version}-win-x64.zip";

    /// <summary>有比当前新的版本时返回它，否则返回 null。</summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        var release = await CheckReleaseAsync(cancellationToken);
        return release is null ? null : new AvailableUpdate(release.Version, release.CurrentVersion, release.Date, release.Body);
    }

    Task IAppUpdater.DownloadAsync(string version, Action<long, long?> progress, CancellationToken cancellationToken) =>
        DownloadAsync(version, progress, cancellationToken);

    private async Task<UpdateRelease?> CheckReleaseAsync(CancellationToken cancellationToken)
    {
        JsonObject? release;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, timeout.Token);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new UpdateException($"连接 GitHub 失败（{error.Message}），检查网络后重试", error);
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    throw new UpdateException("GitHub 限制了访问次数（同一网络每小时 60 次），请过一小时再检查更新");
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new UpdateException($"GitHub 返回错误 HTTP {(int)response.StatusCode}，请稍后重试");
                }
                release = await response.Content.ReadFromJsonAsync<JsonObject>(timeout.Token);
            }
        }

        var version = VersionFromTag(release?["tag_name"]?.GetValue<string>() ?? "");
        if (!IsNewer(version, _currentVersion))
        {
            return null;
        }

        var expected = AssetName(version);
        var asset = (release?["assets"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(item => string.Equals(item["name"]?.GetValue<string>(), expected, StringComparison.OrdinalIgnoreCase))
            ?? throw new UpdateException($"新版本 v{version} 缺少更新包 {expected}，请联系技术支持");
        var digest = asset["digest"]?.GetValue<string>();
        _latest = new UpdateRelease(
            version,
            _currentVersion,
            release?["published_at"]?.GetValue<string>(),
            release?["body"]?.GetValue<string>(),
            expected,
            asset["browser_download_url"]?.GetValue<string>() ?? throw new UpdateException($"更新包 {expected} 没有下载地址，请联系技术支持"),
            asset["size"]?.GetValue<long>() ?? 0,
            digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null);
        _logger.LogInformation("Update available: {Version} ({Asset}, {Size} bytes)", version, expected, _latest.Size);
        return _latest;
    }

    /// <summary>下载、校验并解压 <paramref name="version"/>，返回暂存目录。进度回调参数为（已下载字节, 总字节）。</summary>
    public async Task<string> DownloadAsync(string version, Action<long, long?> progress, CancellationToken cancellationToken)
    {
        var release = _latest is not null && _latest.Version == version
            ? _latest
            : await CheckReleaseAsync(cancellationToken) ?? throw new UpdateException("没有可用的新版本，请重新检查更新");
        if (release.Version != version)
        {
            throw new UpdateException($"最新版本已变为 v{release.Version}，请重新检查更新");
        }

        CleanUp();
        Directory.CreateDirectory(_updatesDirectory);
        var zipPath = Path.Combine(_updatesDirectory, release.AssetName);
        await DownloadFileAsync(release, zipPath, progress, cancellationToken);

        var extractPath = Path.Combine(_updatesDirectory, release.Version);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, extractPath, overwriteFiles: true);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"解压更新包失败：{error.Message}。请重新检查更新", error);
        }
        finally
        {
            TryDelete(zipPath);
        }

        // 压缩包里可能直接是文件，也可能套了一层 TdPrint 文件夹。
        var staged = File.Exists(Path.Combine(extractPath, "TdPrint.exe"))
            ? extractPath
            : Directory.GetDirectories(extractPath).FirstOrDefault(dir => File.Exists(Path.Combine(dir, "TdPrint.exe")))
              ?? throw new UpdateException($"更新包 {release.AssetName} 里没有 TdPrint.exe，请联系技术支持");
        StagedDirectory = staged;
        StagedVersion = release.Version;
        _logger.LogInformation("Update {Version} staged at {Path}", release.Version, staged);
        return staged;
    }

    /// <summary>删除上次留下的更新包和解压目录（保留更新脚本日志）。</summary>
    public void CleanUp()
    {
        if (!Directory.Exists(_updatesDirectory))
        {
            return;
        }
        foreach (var directory in Directory.GetDirectories(_updatesDirectory))
        {
            if (StagedDirectory is null || !StagedDirectory.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(directory);
            }
        }
        foreach (var file in Directory.GetFiles(_updatesDirectory, "*.zip"))
        {
            TryDelete(file);
        }
    }

    /// <summary>tag 里的版本号：print-bridge 的 tag 形如 tdprint-v0.3.0，也兼容 v0.3.0、0.3.0。</summary>
    internal static string VersionFromTag(string tag)
    {
        var match = System.Text.RegularExpressions.Regex.Match(tag, @"\d+(\.\d+)+");
        return match.Success ? match.Value : tag;
    }

    /// <summary>比较 x.y.z 版本号（忽略 -预发布 后缀）。</summary>
    internal static bool IsNewer(string candidate, string current) =>
        TryParse(candidate, out var next) && TryParse(current, out var now) && next > now;

    private static bool TryParse(string value, out Version version)
    {
        var core = value.Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length is >= 2 and <= 4 && parts.All(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            version = new Version(string.Join('.', parts.Concat(Enumerable.Repeat("0", 3 - Math.Min(3, parts.Length)))));
            return true;
        }
        version = new Version();
        return false;
    }

    private async Task DownloadFileAsync(UpdateRelease release, string path, Action<long, long?> progress, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"下载更新包失败：HTTP {(int)response.StatusCode}，请稍后重试");
            }
            var total = response.Content.Headers.ContentLength ?? (release.Size > 0 ? release.Size : null);
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long downloaded = 0;
            var lastReport = Environment.TickCount64;
            progress(0, total);
            while (true)
            {
                // 单次读取 60 秒没有数据就算超时，避免网络断了一直卡住。
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stall.CancelAfter(TimeSpan.FromSeconds(60));
                var read = await source.ReadAsync(buffer, stall.Token);
                if (read == 0)
                {
                    break;
                }
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                sha.AppendData(buffer, 0, read);
                downloaded += read;
                if (Environment.TickCount64 - lastReport >= 200)
                {
                    lastReport = Environment.TickCount64;
                    progress(downloaded, total);
                }
            }
            progress(downloaded, total);

            if (release.Size > 0 && downloaded != release.Size)
            {
                throw new UpdateException($"更新包下载不完整（{downloaded}/{release.Size} 字节），请重新检查更新");
            }
            var actual = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (release.Sha256 is not null && actual != release.Sha256)
            {
                throw new UpdateException("更新包校验失败（SHA-256 不一致），可能下载出错或被篡改，请重新检查更新");
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            TryDelete(path);
            throw new UpdateException($"下载更新包失败（{error.Message}），检查网络后重试", error);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
