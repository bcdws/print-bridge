using TdPrint.Core.Config;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Jobs;

/// <summary>下载失败，消息直接写进任务状态。</summary>
public sealed class DownloadException(string message, bool tooLarge = false) : Exception(message)
{
    public bool TooLarge { get; } = tooLarge;
}

/// <summary>
/// 下载打印文件到临时目录，与旧版 download.rs 一致：http(s) 地址或 base64 PDF data URL，
/// 先看 Content-Length，再边下边数字节，超过 max_file_size_mb 就停；整体超时 download_timeout_seconds。
/// </summary>
public sealed class FileDownloader(HttpMessageHandler? handler = null)
{
    private readonly HttpClient _client = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task<string> DownloadToTempAsync(string fileUrl, LimitsConfig limits, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tdprint-download-{Guid.NewGuid():N}.tmp");
        var maxBytes = PrintJobInput.MaxBytes(limits.MaxFileSizeMb);
        try
        {
            if (ProtocolUrls.IsPdfDataUrl(fileUrl))
            {
                var encoded = fileUrl[(fileUrl.IndexOf(',') + 1)..];
                if (!PrintJobInput.TryDecodeBase64(encoded, out var bytes))
                {
                    throw new DownloadException("PDF data URL 不是有效的 base64");
                }
                if (bytes.LongLength > maxBytes)
                {
                    throw TooLarge(limits);
                }
                await File.WriteAllBytesAsync(path, bytes, cancellationToken);
                return path;
            }
            if (!Uri.TryCreate(fileUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                throw new DownloadException("file_url 不是有效的 http(s) 地址");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, limits.DownloadTimeoutSeconds)));
            try
            {
                using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                {
                    throw new DownloadException($"文件服务器返回 {(int)response.StatusCode} {response.ReasonPhrase}，请确认文件地址可以访问");
                }
                if (response.Content.Headers.ContentLength > maxBytes)
                {
                    throw TooLarge(limits);
                }
                await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using var target = File.Create(path);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                    {
                        throw TooLarge(limits);
                    }
                    await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                }
                return path;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new DownloadException($"下载超时（{limits.DownloadTimeoutSeconds} 秒），请检查网络或文件服务器");
            }
            catch (HttpRequestException error)
            {
                throw new DownloadException($"无法连接文件服务器：{error.Message}");
            }
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    public static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static DownloadException TooLarge(LimitsConfig limits) =>
        new($"文件超过 {limits.MaxFileSizeMb} MB 上限", tooLarge: true);
}
