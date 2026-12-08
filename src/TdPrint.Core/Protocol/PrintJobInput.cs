using System.Text.Json;
using System.Text.Json.Serialization;
using TdPrint.Core.Config;

namespace TdPrint.Core.Protocol;

/// <summary>浏览器提交的文件格式，传输名与旧版一致（小写，raw-html 带连字符）。</summary>
public enum SupportedFormat
{
    Pdf,
    Image,
    Png,
    Jpg,
    Jpeg,
    Docx,
    Xlsx,
    Pptx,
    Raw,
    Html,
    RawHtml,
}

public static class SupportedFormats
{
    public static bool TryParse(string? value, out SupportedFormat format)
    {
        SupportedFormat? parsed = value switch
        {
            "pdf" => SupportedFormat.Pdf,
            "image" => SupportedFormat.Image,
            "png" => SupportedFormat.Png,
            "jpg" => SupportedFormat.Jpg,
            "jpeg" => SupportedFormat.Jpeg,
            "docx" => SupportedFormat.Docx,
            "xlsx" => SupportedFormat.Xlsx,
            "pptx" => SupportedFormat.Pptx,
            "raw" => SupportedFormat.Raw,
            "html" => SupportedFormat.Html,
            "raw-html" => SupportedFormat.RawHtml,
            _ => null,
        };
        format = parsed ?? default;
        return parsed is not null;
    }

    public static string Name(this SupportedFormat format) => format switch
    {
        SupportedFormat.RawHtml => "raw-html",
        _ => format.ToString().ToLowerInvariant(),
    };

    public static bool IsOffice(this SupportedFormat format) =>
        format is SupportedFormat.Docx or SupportedFormat.Xlsx or SupportedFormat.Pptx;
}

internal sealed class SupportedFormatConverter : JsonConverter<SupportedFormat>
{
    public override SupportedFormat Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        return SupportedFormats.TryParse(value, out var format)
            ? format
            : throw new JsonException($"unknown variant `{value}` for field `format`");
    }

    public override void Write(Utf8JsonWriter writer, SupportedFormat value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Name());
}

/// <summary>
/// 单个打印任务，字段与旧版 <c>PrintJobInput</c> 一致。<c>print</c> 消息里这些字段和 type、request_id 平铺在同一层。
/// </summary>
public sealed class PrintJobInput
{
    public const ulong DefaultHtmlWaitMs = 1_000;
    public const ulong MaxHtmlWaitMs = 30_000;

    [JsonRequired]
    public string JobId { get; set; } = "";

    [JsonRequired]
    [JsonConverter(typeof(SupportedFormatConverter))]
    public SupportedFormat Format { get; set; }

    public string? PrinterName { get; set; }

    public string? FileUrl { get; set; }

    public string? DataBase64 { get; set; }

    public string? Html { get; set; }

    public ulong? WaitMs { get; set; }

    public ushort? Copies { get; set; }

    public EffectivePaper? Paper { get; set; }

    /// <summary>面单附加信息，只用于 PDF / 图片任务；旧版调用方不传。</summary>
    public LabelFooter? Footer { get; set; }

    /// <summary>入队前的字段组合校验，与旧版 validate_for_acceptance 一致。返回 null 表示通过。</summary>
    public JobValidationError? ValidateForAcceptance(long maxFileSizeMb) => (Format switch
    {
        SupportedFormat.Raw => ValidateRaw(maxFileSizeMb),
        SupportedFormat.Html => ValidateHtmlFileJob(),
        SupportedFormat.RawHtml => ValidateRawHtml(maxFileSizeMb),
        _ => ValidateFileJob(),
    }) ?? ValidateFooter();

    private JobValidationError? ValidateFooter()
    {
        if (Footer is null)
        {
            return null;
        }
        if (Format is SupportedFormat.Raw or SupportedFormat.Html or SupportedFormat.RawHtml || Format.IsOffice())
        {
            return JobValidationError.Invalid("footer is only supported for pdf and image jobs");
        }
        return Footer.Validate() is { } message ? JobValidationError.Invalid(message) : null;
    }

    private JobValidationError? ValidateRaw(long maxFileSizeMb)
    {
        if (FileUrl is not null)
        {
            return JobValidationError.Invalid("raw job does not accept file_url");
        }
        if (Paper is not null)
        {
            return JobValidationError.Invalid("raw job does not accept paper");
        }
        if (Copies is not null)
        {
            return JobValidationError.Invalid("raw job does not accept copies");
        }
        if (ValidateNonHtmlFields() is { } error)
        {
            return error;
        }
        if (string.IsNullOrEmpty(DataBase64))
        {
            return JobValidationError.Invalid("raw job requires data_base64");
        }
        if (!TryDecodeBase64(DataBase64, out var bytes))
        {
            return JobValidationError.Invalid("invalid raw data_base64");
        }
        return bytes.LongLength > MaxBytes(maxFileSizeMb) ? JobValidationError.TooLarge() : null;
    }

    private JobValidationError? ValidateFileJob()
    {
        if (string.IsNullOrEmpty(FileUrl))
        {
            return JobValidationError.Invalid("file job requires file_url");
        }
        if (DataBase64 is not null)
        {
            return JobValidationError.Invalid("file job does not accept data_base64");
        }
        return ValidateNonHtmlFields();
    }

    private JobValidationError? ValidateNonHtmlFields()
    {
        if (Html is not null)
        {
            return JobValidationError.Invalid("non-html job does not accept html");
        }
        return WaitMs is not null ? JobValidationError.Invalid("non-html job does not accept wait_ms") : null;
    }

    private JobValidationError? ValidateHtmlFileJob()
    {
        if (string.IsNullOrEmpty(FileUrl))
        {
            return JobValidationError.Invalid("html job requires file_url");
        }
        if (ProtocolUrls.ParseHtmlFileUrl(FileUrl) is null)
        {
            return JobValidationError.Invalid("html job file_url must be an absolute http or https url");
        }
        if (Html is not null)
        {
            return JobValidationError.Invalid("html job does not accept inline html");
        }
        if (DataBase64 is not null)
        {
            return JobValidationError.Invalid("html jobs do not accept data_base64");
        }
        return ValidateHtmlWait();
    }

    private JobValidationError? ValidateRawHtml(long maxFileSizeMb)
    {
        if (FileUrl is not null)
        {
            return JobValidationError.Invalid("raw-html job does not accept file_url");
        }
        if (DataBase64 is not null)
        {
            return JobValidationError.Invalid("html jobs do not accept data_base64");
        }
        if (string.IsNullOrWhiteSpace(Html))
        {
            return JobValidationError.Invalid("raw-html job requires html");
        }
        if (System.Text.Encoding.UTF8.GetByteCount(Html) > MaxBytes(maxFileSizeMb))
        {
            return JobValidationError.TooLarge();
        }
        return ValidateHtmlWait();
    }

    private JobValidationError? ValidateHtmlWait() =>
        WaitMs > MaxHtmlWaitMs ? JobValidationError.Invalid("html wait_ms must be between 0 and 30000") : null;

    internal static long MaxBytes(long maxFileSizeMb) =>
        maxFileSizeMb >= long.MaxValue / (1024 * 1024) ? long.MaxValue : Math.Max(0, maxFileSizeMb) * 1024 * 1024;

    /// <summary>标准 base64（带填充），与旧版 base64 STANDARD 引擎一致。</summary>
    internal static bool TryDecodeBase64(string value, out byte[] bytes)
    {
        bytes = [];
        if (value.Length % 4 != 0 || value.Any(char.IsWhiteSpace))
        {
            return false;
        }
        try
        {
            bytes = Convert.FromBase64String(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>任务字段不合法。FileTooLarge 对应 FILE_TOO_LARGE，其余都是 INVALID_MESSAGE。</summary>
public sealed record JobValidationError(string ErrorCode, string Message)
{
    public static JobValidationError Invalid(string message) => new(ErrorCodes.InvalidMessage, message);

    public static JobValidationError TooLarge() => new(ErrorCodes.FileTooLarge, "file too large");
}
