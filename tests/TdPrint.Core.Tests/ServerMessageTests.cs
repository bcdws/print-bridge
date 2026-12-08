using System.Text.Json.Nodes;
using TdPrint.Core.Jobs;
using TdPrint.Core.Protocol;
using TdPrint.Core.Server;

namespace TdPrint.Core.Tests;

public class ServerMessageTests : IDisposable
{
    private readonly TestAgent _agent = new();

    public void Dispose() => _agent.Dispose();

    private async Task<JsonObject> SendAsync(string text, ClientConnection? connection = null)
    {
        connection ??= new ClientConnection("https://erp.example.com");
        var reply = await _agent.Server.HandleMessageAsync(text, connection, default);
        if (reply is not null)
        {
            return reply;
        }
        Assert.True(connection.Outbox.TryRead(out var posted));
        return JsonNode.Parse(posted)!.AsObject();
    }

    [Fact]
    public async Task PingReturnsPongWithTime()
    {
        var reply = await SendAsync("""{"type":"ping","time":123}""");
        Assert.Equal("""{"type":"pong","time":123,"agent_status":"ready","version":"","features":["footer"]}""", reply.ToJsonString());
    }

    [Fact]
    public async Task PrintersListUsesSnakeCase()
    {
        var reply = await SendAsync("""{"type":"get_printers_list","request_id":"r1"}""");
        Assert.Equal(
            """{"name":"LABEL","is_default":true,"dpi":null,"port":"USB001","is_local":true,"is_network":false,"is_virtual":false}""",
            reply["printers"]![0]!.ToJsonString());
    }

    [Fact]
    public async Task PrintersListMarksTdPrintDefaultPrinter()
    {
        _agent.Configure(config => config.Printing.DefaultPrinter = "Office");
        var reply = await SendAsync("""{"type":"get_printers_list","request_id":"r1"}""");
        Assert.False(reply["printers"]![0]!["is_default"]!.GetValue<bool>());
        Assert.True(reply["printers"]![1]!["is_default"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"type":"dance"}""")]
    [InlineData("""{"type":"ping"}""")]
    [InlineData("""{"type":"get_printers_list"}""")]
    [InlineData("""{"type":"print","request_id":"r1","job_id":"J1","format":"gif","file_url":"https://a/b"}""")]
    [InlineData("""{"type":"print","request_id":"r1","job_id":"J1","format":"pdf","file_url":"https://a/b","copies":-1}""")]
    public async Task MalformedMessagesReturnInvalidMessage(string text)
    {
        var reply = await SendAsync(text);
        Assert.Equal("error", reply["type"]!.GetValue<string>());
        Assert.Equal(ErrorCodes.InvalidMessage, reply["error_code"]!.GetValue<string>());
        Assert.Null(reply["request_id"]);
    }

    [Fact]
    public async Task PrinterInfoIncludesPapersAndEmptyTrays()
    {
        var reply = await SendAsync("""{"type":"get_printer_info","request_id":"r1","printer_name":"LABEL"}""");
        Assert.Equal("printer_info", reply["type"]!.GetValue<string>());
        Assert.Equal("""[{"id":"256","name":"100 x 150","width_mm":100,"height_mm":150}]""", reply["printer"]!["papers"]!.ToJsonString());
        Assert.Equal("[]", reply["printer"]!["trays"]!.ToJsonString());
        Assert.Equal("[]", reply["printer"]!["media_types"]!.ToJsonString());
    }

    [Fact]
    public async Task PrinterInfoForUnknownPrinterReturnsPrinterNotFound()
    {
        var reply = await SendAsync("""{"type":"get_printer_info","request_id":"r1","printer_name":"label"}""");
        Assert.Equal(ErrorCodes.PrinterNotFound, reply["error_code"]!.GetValue<string>());
        Assert.Equal("r1", reply["request_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task PrintIsQueuedAndAcknowledged()
    {
        var reply = await SendAsync("""{"type":"print","request_id":"r1","job_id":"J1","format":"pdf","file_url":"https://a/b.pdf","copies":2,"paper":{"width_mm":100,"height_mm":150}}""");
        Assert.Equal("""{"type":"job_status","request_id":"r1","job_id":"J1","status":"queued","message":"queued"}""", reply.ToJsonString());
        var queued = Assert.Single(_agent.Queue.Pending());
        Assert.Equal((ushort)2, queued.Job.Copies);
        Assert.Equal(100, queued.Job.Paper!.WidthMm);
    }

    [Fact]
    public async Task DuplicateJobIdIsRejected()
    {
        const string message = """{"type":"print","request_id":"r1","job_id":"J1","format":"raw","data_base64":"XlhB"}""";
        await SendAsync(message);
        var reply = await SendAsync(message);
        Assert.Equal(ErrorCodes.JobDuplicated, reply["error_code"]!.GetValue<string>());
        Assert.Single(_agent.Queue.Pending());
    }

    [Theory]
    [InlineData("""{"format":"raw","data_base64":"XlhB","file_url":"https://a/b"}""", "raw job does not accept file_url")]
    [InlineData("""{"format":"raw","data_base64":"XlhB","copies":1}""", "raw job does not accept copies")]
    [InlineData("""{"format":"raw","data_base64":"not base64!"}""", "invalid raw data_base64")]
    [InlineData("""{"format":"pdf"}""", "file job requires file_url")]
    [InlineData("""{"format":"pdf","file_url":"https://a/b","wait_ms":10}""", "non-html job does not accept wait_ms")]
    [InlineData("""{"format":"html","file_url":"/relative"}""", "html job file_url must be an absolute http or https url")]
    [InlineData("""{"format":"html","file_url":"https://a/b","wait_ms":30001}""", "html wait_ms must be between 0 and 30000")]
    [InlineData("""{"format":"raw-html","html":"  "}""", "raw-html job requires html")]
    [InlineData("""{"format":"raw","data_base64":"XlhB","footer":{"title":"A"}}""", "footer is only supported for pdf and image jobs")]
    [InlineData("""{"format":"pdf","file_url":"https://a/b","footer":{}}""", "footer requires title or rows")]
    [InlineData("""{"format":"pdf","file_url":"https://a/b","footer":{"rows":[["A"]],"font_size_pt":30}}""", "footer.font_size_pt must be between 6 and 24")]
    [InlineData("""{"format":"pdf","file_url":"https://a/b","footer":{"columns":["SKU","Location"],"rows":[["A"]]}}""", "footer.rows: each row must have as many cells as footer.columns")]
    [InlineData("""{"format":"image","file_url":"https://a/b","footer":{"rows":[["1","2","3","4","5"]]}}""", "footer.rows: each row must have 1 to 4 cells")]
    public async Task InvalidJobFieldsAreRejected(string fields, string message)
    {
        var job = JsonNode.Parse(fields)!.AsObject();
        job["type"] = "print";
        job["request_id"] = "r1";
        job["job_id"] = "J1";
        var reply = await SendAsync(job.ToJsonString());
        Assert.Equal(ErrorCodes.InvalidMessage, reply["error_code"]!.GetValue<string>());
        Assert.Equal(message, reply["message"]!.GetValue<string>());
        Assert.Equal("r1", reply["request_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task OversizedRawDataReturnsFileTooLarge()
    {
        _agent.Configure(config => config.Limits.MaxFileSizeMb = 0);
        var reply = await SendAsync("""{"type":"print","request_id":"r1","job_id":"J1","format":"raw","data_base64":"XlhB"}""");
        Assert.Equal(ErrorCodes.FileTooLarge, reply["error_code"]!.GetValue<string>());
    }

    [Fact]
    public async Task BatchIsAcceptedAsAWhole()
    {
        var reply = await SendAsync("""
            {"type":"print_batch","request_id":"r1","batch_id":"B1","jobs":[
              {"job_id":"J1","format":"raw","data_base64":"XlhB"},
              {"job_id":"J2","format":"pdf","file_url":"https://a/b.pdf"}]}
            """);
        Assert.Equal("""{"type":"job_status","request_id":"r1","job_id":"B1","status":"queued","message":"batch accepted: 2 jobs queued"}""", reply.ToJsonString());
        Assert.Equal(["J1", "J2"], _agent.Queue.Pending().Select(job => job.Job.JobId));
        Assert.All(_agent.Queue.Pending(), job => Assert.Equal("B1", job.BatchId));
    }

    [Fact]
    public async Task BatchWithDuplicateJobIdsIsRejectedEntirely()
    {
        var reply = await SendAsync("""
            {"type":"print_batch","request_id":"r1","batch_id":"B1","jobs":[
              {"job_id":"J1","format":"raw","data_base64":"XlhB"},
              {"job_id":"J1","format":"raw","data_base64":"XlhB"}]}
            """);
        Assert.Equal(ErrorCodes.JobDuplicated, reply["error_code"]!.GetValue<string>());
        Assert.Empty(_agent.Queue.Pending());

        await SendAsync("""{"type":"print_batch","request_id":"r2","batch_id":"B2","jobs":[]}""");
        var again = await SendAsync("""{"type":"print_batch","request_id":"r3","batch_id":"B2","jobs":[]}""");
        Assert.Equal(ErrorCodes.BatchDuplicated, again["error_code"]!.GetValue<string>());
    }

    [Fact]
    public async Task BatchOverLimitReturnsBatchTooLarge()
    {
        _agent.Configure(config => config.Limits.MaxBatchJobs = 1);
        var reply = await SendAsync("""
            {"type":"print_batch","request_id":"r1","batch_id":"B1","jobs":[
              {"job_id":"J1","format":"raw","data_base64":"XlhB"},
              {"job_id":"J2","format":"raw","data_base64":"XlhB"}]}
            """);
        Assert.Equal(ErrorCodes.BatchTooLarge, reply["error_code"]!.GetValue<string>());
    }

    [Fact]
    public async Task PrintQueueListsPendingJobs()
    {
        await SendAsync("""{"type":"print","request_id":"r1","job_id":"J1","format":"raw","data_base64":"XlhB"}""");
        var reply = await SendAsync("""{"type":"get_print_queue","request_id":"r2"}""");
        Assert.Equal(
            """{"type":"print_queue","request_id":"r2","jobs":[{"request_id":"r1","batch_id":null,"job_id":"J1","status":"queued","message":"queued"}]}""",
            reply.ToJsonString());
    }

    [Theory]
    [InlineData("https://erp.example.com", "loopback HTML URLs require a matching loopback WebSocket Origin")]
    [InlineData("http://127.0.0.1:9000", "loopback HTML URL must match the WebSocket Origin exactly")]
    public async Task LoopbackHtmlRequiresSameOrigin(string origin, string message)
    {
        var reply = await SendAsync(
            """{"type":"print","request_id":"r1","job_id":"J1","format":"html","file_url":"http://127.0.0.1:8080/label.html"}""",
            new ClientConnection(origin));
        Assert.Equal(ErrorCodes.InvalidMessage, reply["error_code"]!.GetValue<string>());
        Assert.Equal(message, reply["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task LoopbackHtmlFromSameOriginKeepsTheOrigin()
    {
        await SendAsync(
            """{"type":"print","request_id":"r1","job_id":"J1","format":"html","file_url":"http://127.0.0.1:8080/label.html"}""",
            new ClientConnection("http://127.0.0.1:8080"));
        Assert.Equal("http://127.0.0.1:8080", Assert.Single(_agent.Queue.Pending()).HtmlLocalOrigin);
    }

    [Fact]
    public async Task StatusUpdatesOnlyReachTheSubmittingConnection()
    {
        var submitter = new ClientConnection("https://erp.example.com");
        var other = new ClientConnection("https://erp.example.com");
        _agent.Recorder.StatusChanged += submitter.PostStatus;
        _agent.Recorder.StatusChanged += other.PostStatus;
        _agent.Configure(config => config.Printing.DefaultPrinter = "LABEL");

        await SendAsync("""{"type":"print","request_id":"r1","job_id":"J1","format":"raw","data_base64":"XlhB"}""", submitter);
        await _agent.ProcessNextAsync();

        var statuses = new List<string>();
        while (submitter.Outbox.TryRead(out var message))
        {
            statuses.Add(JsonNode.Parse(message)!["status"]!.GetValue<string>());
        }
        Assert.Equal(["queued", "printing", "submitted"], statuses);
        Assert.False(other.Outbox.TryRead(out _));
    }
}
