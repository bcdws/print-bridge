namespace TdPrint.Core.Printing;

/// <summary>打印机摘要，字段与前端 PrinterInfo 一致。</summary>
public sealed record PrinterInfo(
    string Name,
    bool IsDefault,
    int? Dpi,
    string? Port,
    bool? IsLocal,
    bool? IsNetwork,
    bool? IsVirtual);

/// <summary>驱动纸型。Id 是 Windows 纸型编号（DEVMODE.dmPaperSize），SumatraPDF 用 paperkind=Id 选纸。</summary>
public sealed record PaperInfo(string Id, string Name, double WidthMm, double HeightMm);

public sealed record PrintOptions(string PrinterName, double WidthMm, double HeightMm, int Copies);

public enum PrintErrorKind
{
    PrintFailed,
    PrinterNotFound,
    PaperNotFound,
}

/// <summary>打印失败，消息直接显示在界面上，尽量写清原因和处理办法。</summary>
public sealed class PrintException(string message, PrintErrorKind kind = PrintErrorKind.PrintFailed) : Exception(message)
{
    public PrintErrorKind Kind { get; } = kind;

    /// <summary>对应的协议错误码（旧版 print_error_response）。</summary>
    public string ErrorCode => Kind switch
    {
        PrintErrorKind.PrinterNotFound => Protocol.ErrorCodes.PrinterNotFound,
        PrintErrorKind.PaperNotFound => Protocol.ErrorCodes.PaperNotFound,
        _ => Protocol.ErrorCodes.PrintFailed,
    };
}

public interface IPrintBackend
{
    IReadOnlyList<PrinterInfo> ListPrinters();

    IReadOnlyList<PaperInfo> ListPapers(string printerName);

    void PrintPdf(string pdfPath, PrintOptions options);

    void PrintRaw(string printerName, byte[] data, string documentName);
}
