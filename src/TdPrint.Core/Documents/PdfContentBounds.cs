using System.Runtime.InteropServices;

namespace TdPrint.Core.Documents;

/// <summary>页面里有内容的区域，按页面宽高的比例表示（0~1），原点在左上角，与页面显示方向一致。</summary>
public readonly record struct ContentBox(double Left, double Top, double Right, double Bottom)
{
    public static readonly ContentBox Full = new(0, 0, 1, 1);

    public double Width => Right - Left;

    public double Height => Bottom - Top;
}

/// <summary>
/// 用 PDFium 把 PDF 第一页渲染成低分辨率位图，找出非白色像素的范围，即面单实际内容的边界。
/// 平台面单常在页面里留大片空白（如 TikTok 面单底部约 46 mm），合成附加信息前据此裁掉，附加信息才能紧跟面单内容。
/// 渲染失败、页面全白或页面带旋转时返回 null，调用方按整页处理。
/// </summary>
public static class PdfContentBounds
{
    /// <summary>渲染分辨率：只用来找边界，100 dpi 足够，A4 约 0.8 × 1.2 千像素。</summary>
    private const double RenderDpi = 100;

    /// <summary>任一通道低于此值算有内容，忽略扫描底色、抗锯齿留下的浅灰。</summary>
    private const byte InkThreshold = 235;

    /// <summary>边界向外留的余量（pt），免得裁到细线和字形边缘。</summary>
    private const double PaddingPt = 3;

    private const int FpdfAnnot = 0x01;
    private const int FpdfPrinting = 0x800;

    private static readonly Lock Gate = new();
    private static bool _initialized;

    public static ContentBox? Find(byte[] pdf)
    {
        try
        {
            // PDFium 不是线程安全的；TdPrint 串行打印，这里再加锁兜底。
            lock (Gate)
            {
                return FindCore(pdf);
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    private static unsafe ContentBox? FindCore(byte[] pdf)
    {
        if (!_initialized)
        {
            Native.FPDF_InitLibrary();
            _initialized = true;
        }
        fixed (byte* data = pdf)
        {
            var document = Native.FPDF_LoadMemDocument((IntPtr)data, pdf.Length, null);
            if (document == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var page = Native.FPDF_LoadPage(document, 0);
                if (page == IntPtr.Zero)
                {
                    return null;
                }
                try
                {
                    return Native.FPDFPage_GetRotation(page) == 0 ? Scan(page) : null;
                }
                finally
                {
                    Native.FPDF_ClosePage(page);
                }
            }
            finally
            {
                Native.FPDF_CloseDocument(document);
            }
        }
    }

    private static unsafe ContentBox? Scan(IntPtr page)
    {
        var widthPt = Native.FPDF_GetPageWidth(page);
        var heightPt = Native.FPDF_GetPageHeight(page);
        var width = (int)Math.Ceiling(widthPt * RenderDpi / 72);
        var height = (int)Math.Ceiling(heightPt * RenderDpi / 72);
        if (width <= 0 || height <= 0 || (long)width * height > 40_000_000)
        {
            return null;
        }

        var bitmap = Native.FPDFBitmap_Create(width, height, 0);
        if (bitmap == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, FpdfAnnot | FpdfPrinting);
            var buffer = (byte*)Native.FPDFBitmap_GetBuffer(bitmap);
            var stride = Native.FPDFBitmap_GetStride(bitmap);

            int left = width, top = height, right = -1, bottom = -1;
            for (var y = 0; y < height; y++)
            {
                var row = buffer + ((long)y * stride);
                for (var x = 0; x < width; x++)
                {
                    var pixel = row + (x * 4);
                    if (pixel[0] < InkThreshold || pixel[1] < InkThreshold || pixel[2] < InkThreshold)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
                }
            }
            if (right < 0)
            {
                return null;
            }

            var padX = PaddingPt / widthPt;
            var padY = PaddingPt / heightPt;
            return new ContentBox(
                Math.Max(0, ((double)left / width) - padX),
                Math.Max(0, ((double)top / height) - padY),
                Math.Min(1, ((double)(right + 1) / width) + padX),
                Math.Min(1, ((double)(bottom + 1) / height) + padY));
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>PDFium C API（fpdfview.h），pdfium.dll 来自 bblanchon.PDFium.Win32。</summary>
    private static class Native
    {
        private const string Library = "pdfium";

        [DllImport(Library)]
        public static extern void FPDF_InitLibrary();

        [DllImport(Library, CharSet = CharSet.Ansi, BestFitMapping = false)]
        public static extern IntPtr FPDF_LoadMemDocument(IntPtr dataBuffer, int size, string? password);

        [DllImport(Library)]
        public static extern void FPDF_CloseDocument(IntPtr document);

        [DllImport(Library)]
        public static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);

        [DllImport(Library)]
        public static extern void FPDF_ClosePage(IntPtr page);

        [DllImport(Library)]
        public static extern double FPDF_GetPageWidth(IntPtr page);

        [DllImport(Library)]
        public static extern double FPDF_GetPageHeight(IntPtr page);

        [DllImport(Library)]
        public static extern int FPDFPage_GetRotation(IntPtr page);

        [DllImport(Library)]
        public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

        [DllImport(Library)]
        public static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [DllImport(Library)]
        public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

        [DllImport(Library)]
        public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

        [DllImport(Library)]
        public static extern int FPDFBitmap_GetStride(IntPtr bitmap);

        [DllImport(Library)]
        public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    }
}
