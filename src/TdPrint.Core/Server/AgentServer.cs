using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using TdPrint.Core.Config;
using TdPrint.Core.Jobs;
using TdPrint.Core.Printing;
using TdPrint.Core.Protocol;
using TdPrint.Core.Security;

namespace TdPrint.Core.Server;

/// <summary>
/// 本地 WebSocket 服务（<c>ws://&lt;ip&gt;:17890/ws</c>），协议与旧版 server.rs 一致，ERP 和 PDA 不用改。
/// 监听 0.0.0.0，靠 IP 白名单、Origin 白名单和固定令牌控制访问（见 <see cref="AccessPolicyRules"/>）。
/// 每个连接只收到自己提交的任务的状态推送。
/// </summary>
public sealed class AgentServer(
    ConfigStore config,
    PrintService printing,
    PrintQueue queue,
    TaskRecorder recorder,
    ILogger logger,
    string appVersion = "") : IAsyncDisposable
{
    /// <summary>pong 里告诉调用方本版支持的可选功能；调用方据此决定是否发送新字段（旧版会忽略不认识的字段）。</summary>
    public static readonly string[] Features = ["footer"];

    private WebApplication? _app;

    public int? ListeningPort { get; private set; }

    /// <summary>启动失败的原因（如端口被占用），供状态检测显示。</summary>
    public string? StartError { get; private set; }

    public async Task StartAsync(int port, CancellationToken cancellationToken = default)
    {
        await StopAsync();
        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Any, port));
            var app = builder.Build();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
            app.Use(FilterClientIpAsync);
            app.Map("/ws", HandleWebSocketAsync);
            await app.StartAsync(cancellationToken);
            _app = app;
            ListeningPort = port;
            StartError = null;
            logger.LogInformation("WebSocket server listening on 0.0.0.0:{Port}", port);
        }
        catch (Exception error)
        {
            StartError = error is IOException
                ? $"端口 {port} 已被占用或无法监听，请在设置页换一个端口，或关闭占用端口的程序（{error.Message}）"
                : error.Message;
            logger.LogError(error, "WebSocket server failed to start on {Port}", port);
        }
    }

    public async Task StopAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
            ListeningPort = null;
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private static IEnumerable<string?> RequestTokens(HttpContext context)
    {
        foreach (var token in context.Request.Query[AccessPolicyRules.TokenQueryParam])
        {
            yield return token;
        }
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            yield return authorization["Bearer ".Length..];
        }
    }

    private async Task FilterClientIpAsync(HttpContext context, RequestDelegate next)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null
            || AccessPolicyRules.IsTokenValid(RequestTokens(context))
            || AccessPolicyRules.IsClientIpAllowed(remote, config.Current.Security.AllowedIps))
        {
            await next(context);
            return;
        }
        logger.LogWarning("Rejected client IP {Ip}", remote);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }

    private async Task HandleWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var origin = context.Request.Headers.Origin.ToString();
        var originOrNull = origin.Length == 0 ? null : origin;
        var allowed = AccessPolicyRules.IsOriginAllowed(originOrNull, config.Current)
            || (AccessPolicyRules.IsTokenValid(RequestTokens(context)) && AccessPolicyRules.IsLocalOrigin(originOrNull));
        if (!allowed)
        {
            logger.LogWarning("Rejected origin {Origin}", originOrNull ?? "(none)");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var connection = new ClientConnection(originOrNull);
        void OnStatus(TaskLogEntry entry) => connection.PostStatus(entry);
        recorder.StatusChanged += OnStatus;
        var sender = SendLoopAsync(socket, connection, stop.Token);
        try
        {
            var maxBytes = (int)Math.Min(int.MaxValue / 2, PrintJobInput.MaxBytes(config.Current.Limits.MaxFileSizeMb)) * 2;
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var text = await ReceiveTextAsync(socket, maxBytes, stop.Token);
                if (text is null)
                {
                    break;
                }
                if (text.Length == 0)
                {
                    continue;
                }
                var reply = await HandleMessageAsync(text, connection, stop.Token);
                if (reply is not null)
                {
                    connection.Post(reply);
                }
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
            logger.LogDebug("WebSocket closed: {Message}", error.Message);
        }
        catch (Exception error)
        {
            logger.LogError(error, "WebSocket connection from {Origin} failed", originOrNull ?? "(none)");
        }
        finally
        {
            recorder.StatusChanged -= OnStatus;
            connection.Complete();
            await stop.CancelAsync();
            await sender;
        }
    }

    private static async Task SendLoopAsync(WebSocket socket, ClientConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in connection.Outbox.ReadAllAsync(cancellationToken))
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, cancellationToken);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
        }
    }

    /// <summary>读一条完整消息；连接关闭返回 null，非文本消息返回空串（忽略）。</summary>
    private static async Task<string?> ReceiveTextAsync(WebSocket socket, int maxBytes, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken);
                    return null;
                }
                message.Write(buffer, 0, result.Count);
                if (message.Length > maxBytes)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "message too large", cancellationToken);
                    return null;
                }
                if (result.EndOfMessage)
                {
                    return result.MessageType == WebSocketMessageType.Text ? Encoding.UTF8.GetString(message.ToArray()) : "";
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>处理一条客户端消息。print / print_batch 的回复在内部发出（保证先于状态推送），返回 null。</summary>
    internal async Task<JsonObject?> HandleMessageAsync(string text, ClientConnection connection, CancellationToken cancellationToken)
    {
        JsonObject? message;
        try
        {
            message = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException error)
        {
            return Error(null, ErrorCodes.InvalidMessage, $"invalid message: {error.Message}");
        }
        if (message is null)
        {
            return Error(null, ErrorCodes.InvalidMessage, "invalid message: expected a JSON object");
        }

        try
        {
            var type = message["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var typeName) ? typeName : null;
            return type switch
            {
                "ping" => new JsonObject
                {
                    ["type"] = "pong",
                    ["time"] = RequiredInt64(message, "time"),
                    ["agent_status"] = "ready",
                    ["version"] = appVersion,
                    ["features"] = new JsonArray([.. Features.Select(feature => (JsonNode?)feature)]),
                },
                "get_printers_list" => await PrintersListAsync(RequiredString(message, "request_id"), cancellationToken),
                "get_printer_info" => await PrinterInfoAsync(RequiredString(message, "request_id"), RequiredString(message, "printer_name"), cancellationToken),
                "get_print_queue" => PrintQueueReply(RequiredString(message, "request_id")),
                "print" => AcceptPrint(message, connection),
                "print_batch" => AcceptBatch(message, connection),
                null => throw new JsonException("missing field `type`"),
                _ => throw new JsonException($"unknown variant `{type}`"),
            };
        }
        catch (JsonException error)
        {
            return Error(null, ErrorCodes.InvalidMessage, $"invalid message: {error.Message}");
        }
    }

    private async Task<JsonObject> PrintersListAsync(string requestId, CancellationToken cancellationToken)
    {
        IReadOnlyList<PrinterInfo> printers;
        try
        {
            printers = await Task.Run(printing.Backend.ListPrinters, cancellationToken);
        }
        catch (PrintException error)
        {
            return Error(requestId, error.ErrorCode, error.Message);
        }
        // 与旧版一致：配置了默认打印机时，is_default 表示 TdPrint 的默认打印机而不是 Windows 的。
        var defaultPrinter = config.Current.Printing.DefaultPrinter;
        if (defaultPrinter is not null)
        {
            printers = printers.Select(printer => printer with { IsDefault = printer.Name == defaultPrinter }).ToList();
        }
        return new JsonObject
        {
            ["type"] = "printers_list",
            ["request_id"] = requestId,
            ["printers"] = JsonSerializer.SerializeToNode(printers, TdJson.Options),
        };
    }

    private async Task<JsonObject> PrinterInfoAsync(string requestId, string printerName, CancellationToken cancellationToken)
    {
        try
        {
            var printers = await Task.Run(printing.Backend.ListPrinters, cancellationToken);
            var printer = printers.FirstOrDefault(item => item.Name == printerName)
                ?? throw new PrintException($"找不到打印机「{printerName}」", PrintErrorKind.PrinterNotFound);
            var papers = await Task.Run(() => printing.Backend.ListPapers(printer.Name), cancellationToken);
            return new JsonObject
            {
                ["type"] = "printer_info",
                ["request_id"] = requestId,
                ["printer"] = new JsonObject
                {
                    ["name"] = printer.Name,
                    ["is_default"] = printer.IsDefault,
                    ["dpi"] = printer.Dpi,
                    ["port"] = printer.Port,
                    ["is_local"] = printer.IsLocal,
                    ["is_network"] = printer.IsNetwork,
                    ["is_virtual"] = printer.IsVirtual,
                    ["papers"] = JsonSerializer.SerializeToNode(papers, TdJson.Options),
                    // 旧版 Windows 后端也不枚举纸盒和介质类型。
                    ["trays"] = new JsonArray(),
                    ["media_types"] = new JsonArray(),
                },
            };
        }
        catch (PrintException error)
        {
            return Error(requestId, error.ErrorCode, error.Message);
        }
    }

    private JsonObject PrintQueueReply(string requestId) => new()
    {
        ["type"] = "print_queue",
        ["request_id"] = requestId,
        ["jobs"] = new JsonArray(queue.Pending().Select(item => (JsonNode)new JsonObject
        {
            ["request_id"] = item.RequestId,
            ["batch_id"] = item.BatchId,
            ["job_id"] = item.Job.JobId,
            ["status"] = JobStatus.Queued.Name(),
            ["message"] = "queued",
        }).ToArray()),
    };

    private JsonObject? AcceptPrint(JsonObject message, ClientConnection connection)
    {
        var requestId = RequiredString(message, "request_id");
        var job = message.Deserialize<PrintJobInput>(TdJson.Options) ?? throw new JsonException("invalid job");
        var current = config.Current;
        if (job.ValidateForAcceptance(current.Limits.MaxFileSizeMb) is { } invalid)
        {
            return Error(requestId, invalid.ErrorCode, invalid.Message);
        }
        if (!TryHtmlLocalOrigin([job], connection.Origin, out var localOrigin, out var originError))
        {
            return Error(requestId, ErrorCodes.InvalidMessage, originError);
        }
        lock (connection.Gate)
        {
            if (queue.AcceptJob(requestId, job, localOrigin) is { } queueError)
            {
                return Error(requestId, PrintQueue.ErrorCode(queueError), PrintQueue.ErrorMessage(queueError));
            }
            connection.AcceptedJobIds.Add(job.JobId);
            connection.Post(JobStatusMessage(requestId, job.JobId, JobStatus.Queued, "queued"));
        }
        return null;
    }

    private JsonObject? AcceptBatch(JsonObject message, ClientConnection connection)
    {
        var requestId = RequiredString(message, "request_id");
        var batchId = RequiredString(message, "batch_id");
        var jobs = (message["jobs"] ?? throw new JsonException("missing field `jobs`"))
            .Deserialize<List<PrintJobInput>>(TdJson.Options) ?? throw new JsonException("invalid jobs");
        var current = config.Current;
        if (jobs.Count > current.Limits.MaxBatchJobs)
        {
            return Error(requestId, ErrorCodes.BatchTooLarge, "batch contains too many jobs");
        }
        foreach (var job in jobs)
        {
            if (job.ValidateForAcceptance(current.Limits.MaxFileSizeMb) is { } invalid)
            {
                return Error(requestId, invalid.ErrorCode, invalid.Message);
            }
        }
        if (!TryHtmlLocalOrigin(jobs, connection.Origin, out var localOrigin, out var originError))
        {
            return Error(requestId, ErrorCodes.InvalidMessage, originError);
        }
        lock (connection.Gate)
        {
            if (queue.AcceptBatch(requestId, batchId, jobs, localOrigin) is { } queueError)
            {
                return Error(requestId, PrintQueue.ErrorCode(queueError), PrintQueue.ErrorMessage(queueError));
            }
            connection.AcceptedJobIds.UnionWith(jobs.Select(job => job.JobId));
            connection.Post(JobStatusMessage(requestId, batchId, JobStatus.Queued, $"batch accepted: {jobs.Count} jobs queued"));
        }
        return null;
    }

    /// <summary>
    /// 本机 HTML 页面（127.0.0.1 / ::1）只有在 WebSocket 发起页与它完全同源时才允许渲染（旧版 html_local_origin）。
    /// </summary>
    internal static bool TryHtmlLocalOrigin(IEnumerable<PrintJobInput> jobs, string? origin, out string? localOrigin, out string error)
    {
        localOrigin = null;
        error = "";
        var loopbackUrls = jobs
            .Where(job => job.Format == SupportedFormat.Html)
            .Select(job => ProtocolUrls.ParseHtmlFileUrl(job.FileUrl))
            .OfType<Uri>()
            .Where(ProtocolUrls.IsExactLoopback)
            .ToList();
        if (loopbackUrls.Count == 0)
        {
            return true;
        }
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) || !ProtocolUrls.IsExactLoopback(originUri))
        {
            error = "loopback HTML URLs require a matching loopback WebSocket Origin";
            return false;
        }
        var expected = ProtocolUrls.Origin(originUri);
        if (loopbackUrls.Any(url => ProtocolUrls.Origin(url) != expected))
        {
            error = "loopback HTML URL must match the WebSocket Origin exactly";
            return false;
        }
        localOrigin = expected;
        return true;
    }

    internal static JsonObject JobStatusMessage(string? requestId, string jobId, JobStatus status, string? message) => new()
    {
        ["type"] = "job_status",
        ["request_id"] = requestId,
        ["job_id"] = jobId,
        ["status"] = status.Name(),
        ["message"] = message,
    };

    /// <summary>错误回复；每个错误都记一条日志，方便事后对照客户端报错。</summary>
    private JsonObject Error(string? requestId, string code, string message)
    {
        logger.LogWarning("Request {RequestId} rejected: {Code} {Message}", requestId ?? "-", code, message);
        return new JsonObject
        {
            ["type"] = "error",
            ["request_id"] = requestId,
            ["error_code"] = code,
            ["message"] = message,
        };
    }

    private static string RequiredString(JsonObject message, string name) =>
        message[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new JsonException($"missing or invalid field `{name}`");

    private static long RequiredInt64(JsonObject message, string name) =>
        message[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number)
            ? number
            : throw new JsonException($"missing or invalid field `{name}`");
}

/// <summary>一个 WebSocket 连接：发送队列（回复和状态推送按顺序发出）和它提交过的任务。</summary>
internal sealed class ClientConnection(string? origin)
{
    private readonly Channel<string> _outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    public string? Origin { get; } = origin;

    /// <summary>接收任务与推送状态互斥，保证「已接收」回复先于该任务的状态推送发出。</summary>
    public object Gate { get; } = new();

    public HashSet<string> AcceptedJobIds { get; } = new(StringComparer.Ordinal);

    public ChannelReader<string> Outbox => _outbox.Reader;

    public void Post(JsonObject message) => _outbox.Writer.TryWrite(message.ToJsonString(TdJson.Options));

    public void PostStatus(TaskLogEntry entry)
    {
        lock (Gate)
        {
            if (entry.JobId is not null && AcceptedJobIds.Contains(entry.JobId))
            {
                Post(AgentServer.JobStatusMessage(entry.RequestId, entry.JobId, entry.Status, entry.Message));
            }
        }
    }

    public void Complete() => _outbox.Writer.TryComplete();
}
