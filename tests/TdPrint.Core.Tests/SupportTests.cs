using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using TdPrint.Core.Config;
using TdPrint.Core.Diagnostics;
using TdPrint.Core.Jobs;
using TdPrint.Core.Protocol;
using TdPrint.Core.Updates;

namespace TdPrint.Core.Tests;

/// <summary>记录请求并按顺序返回预设响应的 HTTP 处理器。</summary>
internal sealed class RecordingHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return respond(request, body);
    }
}

public sealed class LogUploaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public async Task UploadsReportAsSingleFileUnderMachineFolder()
    {
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"content":{"html_url":"https://github.com/x/blob/main/a.txt"}}"""),
        });
        var uploader = new LogUploader("secret", handler);

        var uploaded = await uploader.UploadAsync("报告内容", "LABEL 01", "0.3.0", Now, CancellationToken.None);

        Assert.Equal("logs/LABEL_01/20261207-153000.txt", uploaded.Path);
        Assert.Equal("https://github.com/x/blob/main/a.txt", uploaded.Url);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal($"https://api.github.com/repos/{LogUploader.Repository}/contents/logs/LABEL_01/20261207-153000.txt", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer secret", request.Headers.Authorization!.ToString());
        var json = JsonNode.Parse(body!)!;
        Assert.Equal("报告内容", Encoding.UTF8.GetString(Convert.FromBase64String(json["content"]!.GetValue<string>())));
    }

    [Fact]
    public async Task RetriesWithSuffixWhenFileExists()
    {
        var handler = new RecordingHandler((request, _) => request.RequestUri!.AbsolutePath.EndsWith("-2.txt", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}") }
            : new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));

        var uploaded = await new LogUploader("secret", handler).UploadAsync("x", "PC", "0.3.0", Now, CancellationToken.None);

        Assert.Equal("logs/PC/20261207-153000-2.txt", uploaded.Path);
    }

    [Fact]
    public async Task ExplainsMissingOrInvalidToken()
    {
        var missing = await Assert.ThrowsAsync<LogUploadException>(() =>
            new LogUploader(null).UploadAsync("x", "PC", "0.3.0", Now, CancellationToken.None));
        Assert.Contains("下载日志", missing.Message);

        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var invalid = await Assert.ThrowsAsync<LogUploadException>(() =>
            new LogUploader("bad", handler).UploadAsync("x", "PC", "0.3.0", Now, CancellationToken.None));
        Assert.Contains("令牌无效", invalid.Message);
    }
}

public sealed class GitHubUpdaterTests : IDisposable
{
    private const string AssetUrl = "https://github.com/bcdws/print-bridge/releases/download/v0.4.0/TdPrint-0.4.0-win-x64.zip";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tdprint-update-{Guid.NewGuid():N}");

    [Theory]
    [InlineData("0.3.1", "0.3.0", true)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("1.0", "0.3.0", true)]
    [InlineData("0.3.0", "0.3.0", false)]
    [InlineData("0.2.11", "0.3.0", false)]
    [InlineData("garbage", "0.3.0", false)]
    public void ComparesVersions(string candidate, string current, bool newer) =>
        Assert.Equal(newer, GitHubUpdater.IsNewer(candidate, current));

    [Theory]
    [InlineData("tdprint-v0.3.1", "0.3.1")]
    [InlineData("v0.3.1", "0.3.1")]
    [InlineData("0.10.2", "0.10.2")]
    public void ReadsVersionFromTag(string tag, string version) =>
        Assert.Equal(version, GitHubUpdater.VersionFromTag(tag));

    [Fact]
    public async Task ReportsNoUpdateForOlderRelease()
    {
        var updater = Updater(Release("tdprint-v0.2.11", null), null);
        Assert.Null(await updater.CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RequiresZipAsset()
    {
        var updater = Updater(Release("v0.4.0", null, assetName: "TdPrint_x64-setup.exe"), null);
        var error = await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(CancellationToken.None));
        Assert.Contains("TdPrint-0.4.0-win-x64.zip", error.Message);
    }

    [Fact]
    public async Task DownloadsVerifiesAndStagesRelease()
    {
        var zip = MakeZip();
        var updater = Updater(Release("tdprint-v0.4.0", $"sha256:{Convert.ToHexStringLower(SHA256.HashData(zip))}", size: zip.Length), zip);

        var release = await updater.CheckAsync(CancellationToken.None);
        Assert.NotNull(release);
        Assert.Equal("0.4.0", release.Version);
        long last = 0;
        var staged = await updater.DownloadAsync("0.4.0", (downloaded, _) => last = downloaded, CancellationToken.None);

        Assert.Equal(zip.Length, last);
        Assert.True(File.Exists(Path.Combine(staged, "TdPrint.exe")));
        Assert.Equal(staged, updater.StagedDirectory);
        Assert.Empty(Directory.GetFiles(_directory, "*.zip"));
    }

    [Fact]
    public async Task RejectsTamperedDownload()
    {
        var zip = MakeZip();
        var updater = Updater(Release("v0.4.0", $"sha256:{new string('0', 64)}", size: zip.Length), zip);
        await updater.CheckAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync("0.4.0", (_, _) => { }, CancellationToken.None));

        Assert.Contains("校验失败", error.Message);
        Assert.Null(updater.StagedDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private GitHubUpdater Updater(string releaseJson, byte[]? zip) => new("0.3.0", _directory, NullLogger.Instance,
        new RecordingHandler((request, _) => request.RequestUri!.AbsoluteUri switch
        {
            var url when url.EndsWith("/releases/latest", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releaseJson) },
            AssetUrl when zip is not null => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));

    private static string Release(string tag, string? digest, string assetName = "TdPrint-0.4.0-win-x64.zip", long size = 0) => new JsonObject
    {
        ["tag_name"] = tag,
        ["body"] = "修复",
        ["published_at"] = "2026-12-07T08:00:00Z",
        ["assets"] = new JsonArray(new JsonObject
        {
            ["name"] = assetName,
            ["browser_download_url"] = AssetUrl,
            ["size"] = size,
            ["digest"] = digest,
        }),
    }.ToJsonString();

    /// <summary>与 scripts/publish.ps1 相同的结构：压缩包里套一层 TdPrint 文件夹。</summary>
    private static byte[] MakeZip()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("TdPrint/TdPrint.exe").Open());
            writer.Write("exe");
        }
        return stream.ToArray();
    }
}

public sealed class DiagnosticsReportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tdprint-diag-{Guid.NewGuid():N}");

    [Fact]
    public async Task ContainsSystemConfigTasksAndLogsWithoutSecrets()
    {
        Directory.CreateDirectory(_directory);
        var logPath = Path.Combine(_directory, "TdPrint.log");
        File.WriteAllText(logPath, "line-1\nline-2\n");
        var config = new ConfigStore(Path.Combine(_directory, "config.json"));
        var current = config.Current;
        current.Printing.DefaultPrinter = "LABEL";
        current.Remote.BearerToken = "remote-secret";
        config.Save(current);
        var history = TaskHistoryStore.OpenInMemory();
        history.RecordEvent(new NewTaskHistoryEvent("JOB-1", "REQ-1", null, "web_socket", JobStatus.Failed, "paper not found", "LABEL", "100 x 150", 1, "2026-12-07T07:30:00Z"));
        await using var runtime = new AgentRuntime(config, new FakeBackend(), history, NullLoggerFactory.Instance,
            new AgentEnvironment("0.3.0", @"C:\TdPrint", logPath, _directory, "143.0.0.0"));

        var report = DiagnosticsReport.Build(runtime, runtime.Environment, DateTimeOffset.Now);

        Assert.Contains("版本: 0.3.0", report);
        Assert.Contains($"计算机名: {Environment.MachineName}", report);
        Assert.Contains("WebView2: 143.0.0.0", report);
        Assert.Contains("默认打印机: LABEL", report);
        Assert.Contains("* LABEL", report);
        Assert.Contains("printing.default_printer", report);
        Assert.Contains("JOB-1", report);
        Assert.Contains("paper not found", report);
        Assert.Contains("line-2", report);
        Assert.DoesNotContain("remote-secret", report);
    }

    [Fact]
    public void ReadTailDropsPartialFirstLine()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "TdPrint.log");
        File.WriteAllText(path, "aaaa\nbbbb\ncccc\n");

        var (text, read) = DiagnosticsReport.ReadTail(path, 8);

        Assert.Equal(8, read);
        Assert.Equal("（前面内容已省略）\ncccc\n", text);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
