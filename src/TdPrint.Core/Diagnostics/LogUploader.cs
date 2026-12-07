using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace TdPrint.Core.Diagnostics;

/// <summary>上传成功后日志在仓库里的位置。</summary>
public sealed record UploadedLog(string Path, string Url);

/// <summary>上传日志失败，Message 直接显示给仓库人员。</summary>
public sealed class LogUploadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 把诊断日志上传到私有仓库 <see cref="Repository"/>：每次上传一个文件 <c>logs/{计算机名}/{yyyyMMdd-HHmmss}.txt</c>，
/// 通过 GitHub Contents API 提交。只在仓库人员点「上传日志」时调用，从不自动上传。
/// 令牌由构建环境变量 TDPRINT_LOG_UPLOAD_TOKEN 注入，应是只对日志仓库有 Contents 读写权限的 fine-grained token。
/// </summary>
public sealed class LogUploader(string? token, HttpMessageHandler? handler = null)
{
    public const string Repository = "bcdws/tdprint-logs";

    /// <summary>构建时注入的上传令牌，未注入时为 null（此版本不能上传日志）。</summary>
    public static string? BuiltinToken { get; } = BuildSecrets.Read("TdPrintLogUploadToken");

    private readonly HttpClient _http = new(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(60) };

    public async Task<UploadedLog> UploadAsync(string report, string machineName, string appVersion, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw new LogUploadException("这个版本没有配置日志上传，请点「下载日志」把文件发给技术支持");
        }

        var folder = SafeName(machineName);
        var stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var content = Convert.ToBase64String(Encoding.UTF8.GetBytes(report));
        // 同一秒重复点击时文件名冲突（422），换个后缀再试。
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var path = attempt == 0 ? $"logs/{folder}/{stamp}.txt" : $"logs/{folder}/{stamp}-{attempt + 1}.txt";
            using var request = new HttpRequestMessage(HttpMethod.Put, $"https://api.github.com/repos/{Repository}/contents/{EscapePath(path)}")
            {
                Content = JsonContent.Create(new JsonObject
                {
                    ["message"] = $"logs: {machineName} TdPrint {appVersion}",
                    ["content"] = content,
                }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd($"TdPrint/{appVersion}");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, cancellationToken);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new LogUploadException($"连接 GitHub 失败（{error.Message}），检查网络后重试；也可以点「下载日志」把文件发给技术支持", error);
            }
            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
                    var url = body?["content"]?["html_url"]?.GetValue<string>() ?? $"https://github.com/{Repository}/blob/main/{path}";
                    return new UploadedLog(path, url);
                }
                if (response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict)
                {
                    continue;
                }
                throw new LogUploadException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound =>
                        $"日志上传令牌无效或已过期（HTTP {(int)response.StatusCode}），请联系技术支持更新 TdPrint；可以先点「下载日志」把文件发给技术支持",
                    _ => $"GitHub 返回错误 HTTP {(int)response.StatusCode}，请稍后重试；也可以点「下载日志」把文件发给技术支持",
                });
            }
        }
        throw new LogUploadException("日志文件名冲突，请稍后重试");
    }

    /// <summary>计算机名作为目录名：只保留字母、数字、- 和 _。</summary>
    internal static string SafeName(string name)
    {
        var safe = new string(name.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        return safe.Length == 0 ? "unknown" : safe;
    }

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
