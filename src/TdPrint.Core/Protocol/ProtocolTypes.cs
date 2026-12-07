using System.Net;

namespace TdPrint.Core.Protocol;

/// <summary>协议错误码，与旧版 ErrorCode（SCREAMING_SNAKE_CASE）一致。</summary>
public static class ErrorCodes
{
    public const string OriginNotAllowed = "ORIGIN_NOT_ALLOWED";
    public const string InvalidMessage = "INVALID_MESSAGE";
    public const string PrinterNotConfigured = "PRINTER_NOT_CONFIGURED";
    public const string PrinterNotFound = "PRINTER_NOT_FOUND";
    public const string PaperNotConfigured = "PAPER_NOT_CONFIGURED";
    public const string PaperNotFound = "PAPER_NOT_FOUND";
    public const string DownloadFailed = "DOWNLOAD_FAILED";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string UnsupportedFormat = "UNSUPPORTED_FORMAT";
    public const string FormatMismatch = "FORMAT_MISMATCH";
    public const string OfficeConvertFailed = "OFFICE_CONVERT_FAILED";
    public const string PrintFailed = "PRINT_FAILED";
    public const string JobDuplicated = "JOB_DUPLICATED";
    public const string BatchDuplicated = "BATCH_DUPLICATED";
    public const string BatchTooLarge = "BATCH_TOO_LARGE";
    public const string CopiesOutOfRange = "COPIES_OUT_OF_RANGE";
    public const string ServicePortInUse = "SERVICE_PORT_IN_USE";
    public const string InternalError = "INTERNAL_ERROR";
}

/// <summary>任务状态，与旧版 JobStatus 一致，序列化为 snake_case。</summary>
public enum JobStatus
{
    Queued,
    Downloading,
    Printing,
    Submitted,
    Completed,
    Failed,
    Unknown,
    Cancelled,
}

public static class JobStatuses
{
    public static string Name(this JobStatus status) => status.ToString().ToLowerInvariant();

    /// <summary>任务历史里视为已结束的状态（与旧版 is_terminal 一致）。</summary>
    public static bool IsTerminal(this JobStatus status) =>
        status is JobStatus.Submitted or JobStatus.Completed or JobStatus.Failed or JobStatus.Unknown or JobStatus.Cancelled;

    public static bool TryParse(string? value, out JobStatus status)
    {
        foreach (var candidate in Enum.GetValues<JobStatus>())
        {
            if (candidate.Name() == value)
            {
                status = candidate;
                return true;
            }
        }
        status = default;
        return false;
    }
}

/// <summary>file_url 校验，与旧版 validate_file_url / validate_html_file_url / is_pdf_data_url 一致。</summary>
public static class ProtocolUrls
{
    /// <summary>文件任务：http(s) 地址，或 base64 编码的 PDF data URL。</summary>
    public static bool IsValidFileUrl(string value) =>
        IsPdfDataUrl(value) || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

    /// <summary>HTML 任务：带主机名的绝对 http(s) 地址；不合法时返回 null。</summary>
    public static Uri? ParseHtmlFileUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri : null;

    public static bool IsPdfDataUrl(string value)
    {
        if (!value.StartsWith("data:", StringComparison.Ordinal))
        {
            return false;
        }
        var comma = value.IndexOf(',', 5);
        if (comma < 0 || comma == value.Length - 1)
        {
            return false;
        }
        var parts = value[5..comma].Split(';');
        return parts[0].Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
            && parts.Skip(1).Any(part => part.Equals("base64", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>scheme://host[:port]，默认端口省略（与 WHATWG URL origin 序列化一致）。</summary>
    public static string Origin(Uri uri)
    {
        var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.IdnHost.Trim('[', ']')}]" : uri.IdnHost;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
    }

    /// <summary>精确的回环地址 127.0.0.1 或 ::1（localhost 不算）。</summary>
    public static bool IsExactLoopback(Uri uri) =>
        IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address)
        && (address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback));
}
