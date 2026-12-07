using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TdPrint.Core.Printing;

/// <summary>
/// Windows 打印后端：Win32 枚举打印机和驱动纸型，SumatraPDF 打印 PDF，打印后台（spooler）直发 RAW。
/// <para>
/// 纸型直接取驱动通过 DeviceCapabilities 报告的列表（与 .NET PrinterSettings.PaperSizes 同源），
/// 驱动里「新建标签」建的纸也在其中。旧版 Rust 从系统表单出发逐个校验，部分标签机驱动会被全部过滤。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPrintBackend(string sumatraPath) : IPrintBackend
{
    private static readonly TimeSpan SumatraTimeout = TimeSpan.FromMinutes(2);

    public IReadOnlyList<PrinterInfo> ListPrinters()
    {
        var defaultPrinter = Native.GetDefaultPrinter();
        return Native.EnumPrinters()
            .Select(printer => new PrinterInfo(
                printer.Name,
                string.Equals(printer.Name, defaultPrinter, StringComparison.OrdinalIgnoreCase),
                Dpi: null,
                printer.Port,
                IsLocal: (printer.Attributes & Native.PrinterAttributeLocal) != 0,
                IsNetwork: (printer.Attributes & Native.PrinterAttributeNetwork) != 0,
                IsVirtual: IsVirtualPrinter(printer.Name, printer.Port)))
            .OrderByDescending(printer => printer.IsDefault)
            .ThenBy(printer => printer.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<PaperInfo> ListPapers(string printerName)
    {
        var printer = Native.EnumPrinters()
            .FirstOrDefault(item => string.Equals(item.Name, printerName, StringComparison.OrdinalIgnoreCase))
            ?? throw PrinterNotFound(printerName);
        return Native.DriverPapers(printer.Name, printer.Port);
    }

    public void PrintPdf(string pdfPath, PrintOptions options)
    {
        if (!File.Exists(sumatraPath))
        {
            throw new PrintException($"缺少 SumatraPDF.exe：{sumatraPath}，请重新安装 TdPrint");
        }
        var papers = ListPapers(options.PrinterName);
        var paper = PaperMatcher.Find(papers, options.WidthMm, options.HeightMm)
            ?? throw new PrintException(PaperMatcher.NotFoundMessage(options.PrinterName, options.WidthMm, options.HeightMm, papers), PrintErrorKind.PaperNotFound);

        var start = new ProcessStartInfo(sumatraPath)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[]
        {
            "-silent", "-print-to", options.PrinterName,
            "-print-settings", PaperMatcher.SumatraSettings(paper, options),
            pdfPath,
        })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new PrintException("无法启动 SumatraPDF");
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(SumatraTimeout))
        {
            process.Kill(entireProcessTree: true);
            throw new PrintException("SumatraPDF 打印超时");
        }
        if (process.ExitCode != 0)
        {
            var detail = stderr.Result.Trim();
            throw new PrintException($"SumatraPDF 打印失败（退出码 {process.ExitCode}）{(detail.Length > 0 ? "：" + detail : "")}");
        }
    }

    public void PrintRaw(string printerName, byte[] data, string documentName)
    {
        if (!Native.EnumPrinters().Any(item => string.Equals(item.Name, printerName, StringComparison.OrdinalIgnoreCase)))
        {
            throw PrinterNotFound(printerName);
        }
        Native.WriteRaw(printerName, data, documentName);
    }

    private static PrintException PrinterNotFound(string printerName) =>
        new($"找不到打印机「{printerName}」，请确认打印机已在 Windows 中安装，名称与设置一致", PrintErrorKind.PrinterNotFound);

    private static bool IsVirtualPrinter(string name, string? port)
    {
        string[] virtualPorts = ["PORTPROMPT:", "FILE:", "NUL:", "XPSPORT:", "SHRFAX:"];
        if (port is not null && virtualPorts.Any(item => port.StartsWith(item, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        string[] virtualNames = ["PDF", "XPS", "OneNote", "Fax", "传真"];
        return virtualNames.Any(item => name.Contains(item, StringComparison.OrdinalIgnoreCase));
    }

    private static class Native
    {
        public const uint PrinterAttributeNetwork = 0x10;
        public const uint PrinterAttributeLocal = 0x40;

        private const uint PrinterEnumLocal = 0x2;
        private const uint PrinterEnumConnections = 0x4;
        private const ushort DcPapers = 2;
        private const ushort DcPaperSize = 3;
        private const ushort DcPaperNames = 16;
        private const int PaperNameLength = 64;
        private const int ErrorInsufficientBuffer = 122;

        public sealed record RawPrinter(string Name, string? Port, uint Attributes);

        public static IReadOnlyList<RawPrinter> EnumPrinters()
        {
            const uint flags = PrinterEnumLocal | PrinterEnumConnections;
            EnumPrintersW(flags, null, 5, IntPtr.Zero, 0, out var needed, out _);
            if (needed == 0)
            {
                return [];
            }
            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumPrintersW(flags, null, 5, buffer, needed, out _, out var count))
                {
                    throw new PrintException("读取打印机列表失败：" + new Win32Exception().Message);
                }
                var size = Marshal.SizeOf<PrinterInfo5>();
                var result = new List<RawPrinter>((int)count);
                for (var index = 0; index < count; index++)
                {
                    var info = Marshal.PtrToStructure<PrinterInfo5>(buffer + index * size);
                    var name = Marshal.PtrToStringUni(info.PrinterName);
                    if (!string.IsNullOrEmpty(name))
                    {
                        result.Add(new RawPrinter(name, Marshal.PtrToStringUni(info.PortName), info.Attributes));
                    }
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public static string? GetDefaultPrinter()
        {
            var size = 0;
            GetDefaultPrinterW(null, ref size);
            if (size == 0)
            {
                return null;
            }
            var buffer = new char[size];
            return GetDefaultPrinterW(buffer, ref size) ? new string(buffer, 0, Math.Max(0, size - 1)) : null;
        }

        /// <summary>DC_PAPERS / DC_PAPERNAMES / DC_PAPERSIZE（0.1 mm）合成纸型列表。</summary>
        public static IReadOnlyList<PaperInfo> DriverPapers(string printerName, string? port)
        {
            var count = DeviceCapabilitiesW(printerName, port, DcPapers, IntPtr.Zero, IntPtr.Zero);
            if (count < 0)
            {
                throw new PrintException($"读取打印机「{printerName}」的纸张失败：" + new Win32Exception().Message);
            }
            if (count == 0)
            {
                return [];
            }
            var ids = new ushort[count];
            var names = new char[count * PaperNameLength];
            var sizes = new int[count * 2];
            unsafe
            {
                fixed (ushort* idPtr = ids)
                fixed (char* namePtr = names)
                fixed (int* sizePtr = sizes)
                {
                    if (DeviceCapabilitiesW(printerName, port, DcPapers, (IntPtr)idPtr, IntPtr.Zero) != count
                        || DeviceCapabilitiesW(printerName, port, DcPaperNames, (IntPtr)namePtr, IntPtr.Zero) != count
                        || DeviceCapabilitiesW(printerName, port, DcPaperSize, (IntPtr)sizePtr, IntPtr.Zero) != count)
                    {
                        throw new PrintException($"读取打印机「{printerName}」的纸张失败：驱动返回的数量不一致");
                    }
                }
            }
            return PaperDecoder.Decode(ids, names, sizes);
        }

        public static void WriteRaw(string printerName, byte[] data, string documentName)
        {
            if (!OpenPrinterW(printerName, out var handle, IntPtr.Zero))
            {
                throw new PrintException($"打开打印机「{printerName}」失败：" + new Win32Exception().Message);
            }
            try
            {
                var doc = new DocInfo1 { DocName = documentName, DataType = "RAW" };
                if (StartDocPrinterW(handle, 1, ref doc) == 0)
                {
                    throw new PrintException("提交 RAW 打印任务失败：" + new Win32Exception().Message);
                }
                try
                {
                    if (!StartPagePrinter(handle)
                        || !WritePrinter(handle, data, data.Length, out var written)
                        || written != data.Length)
                    {
                        throw new PrintException("写入 RAW 打印数据失败：" + new Win32Exception().Message);
                    }
                    EndPagePrinter(handle);
                }
                finally
                {
                    EndDocPrinter(handle);
                }
            }
            finally
            {
                ClosePrinter(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PrinterInfo5
        {
            public IntPtr PrinterName;
            public IntPtr PortName;
            public uint Attributes;
            public uint DeviceNotSelectedTimeout;
            public uint TransmissionRetryTimeout;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DocInfo1
        {
            public string DocName;
            public string? OutputFile;
            public string DataType;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumPrintersW(uint flags, string? name, uint level, IntPtr buffer, uint bufferSize, out uint needed, out uint returned);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDefaultPrinterW(char[]? buffer, ref int size);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int DeviceCapabilitiesW(string device, string? port, ushort capability, IntPtr output, IntPtr devMode);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinterW(string printerName, out IntPtr handle, IntPtr defaults);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int StartDocPrinterW(IntPtr handle, int level, ref DocInfo1 docInfo);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool StartPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool WritePrinter(IntPtr handle, byte[] data, int count, out int written);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndDocPrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr handle);
    }
}

/// <summary>把 DeviceCapabilities 的三组原始结果合成纸型列表（纯逻辑，便于单测）。</summary>
public static class PaperDecoder
{
    private const int NameLength = 64;

    /// <param name="ids">DC_PAPERS：纸型编号。</param>
    /// <param name="names">DC_PAPERNAMES：每个名称固定 64 个字符。</param>
    /// <param name="sizes">DC_PAPERSIZE：按 (宽, 高) 交替排列，单位 0.1 mm。</param>
    public static IReadOnlyList<PaperInfo> Decode(ReadOnlySpan<ushort> ids, ReadOnlySpan<char> names, ReadOnlySpan<int> sizes)
    {
        var result = new List<PaperInfo>(ids.Length);
        var seen = new HashSet<ushort>();
        for (var index = 0; index < ids.Length && index * 2 + 1 < sizes.Length; index++)
        {
            var id = ids[index];
            var width = sizes[index * 2] / 10.0;
            var height = sizes[index * 2 + 1] / 10.0;
            if (id == 0 || width <= 0 || height <= 0 || !seen.Add(id))
            {
                continue;
            }
            var raw = (index + 1) * NameLength <= names.Length
                ? names.Slice(index * NameLength, NameLength)
                : [];
            var terminator = raw.IndexOf('\0');
            var name = (terminator >= 0 ? raw[..terminator] : raw).ToString().Trim();
            result.Add(new PaperInfo(
                id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                name.Length > 0 ? name : PaperMatcher.FormatSize(width, height),
                width,
                height));
        }
        return result;
    }
}
