using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace TdPrint.Core.Documents;

public enum DocumentFormat
{
    Pdf,
    Png,
    Jpeg,
}

/// <summary>图片无法转成 PDF（格式损坏、尺寸异常等）。</summary>
public sealed class DocumentException(string message) : Exception(message);

/// <summary>按文件头判断格式，与旧版 document.rs 的 detect_format 一致。</summary>
public static class DocumentFormats
{
    public static DocumentFormat? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith("%PDF-"u8))
        {
            return DocumentFormat.Pdf;
        }
        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return DocumentFormat.Png;
        }
        return header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? DocumentFormat.Jpeg : null;
    }

    public static DocumentFormat? Detect(string path)
    {
        Span<byte> header = stackalloc byte[8];
        using var stream = File.OpenRead(path);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return Detect(header[..read]);
    }
}

/// <summary>
/// 把 PNG / JPEG 转成一页 PDF：页面等于纸张尺寸，图片等比缩放、居中、完整放入（与旧版 image_to_pdf 一致）。
/// JPEG 原样嵌入（DCTDecode）；PNG 解码后把透明部分合成到白底。手写 PDF，不依赖第三方库。
/// </summary>
public static class ImagePdf
{
    private const double PointsPerMm = 72.0 / 25.4;

    /// <summary>解码后像素上限，防止小文件解压出超大图片占满内存。</summary>
    private const long MaxPixels = 80_000_000;

    public static byte[] Create(byte[] image, double widthMm, double heightMm)
    {
        if (!(widthMm > 0 && heightMm > 0 && double.IsFinite(widthMm) && double.IsFinite(heightMm)))
        {
            throw new DocumentException("纸张尺寸必须大于 0");
        }
        return Build(Decode(image), widthMm * PointsPerMm, heightMm * PointsPerMm);
    }

    /// <summary>
    /// 页面就是图片本身（1 像素 = 1 pt，超出 PDF 页面上限时等比缩小），给面单合成当源页面用，合成时再按纸张缩放。
    /// </summary>
    public static byte[] CreateNative(byte[] image)
    {
        var picture = Decode(image);
        var scale = Math.Min(1.0, MaxPagePoints / Math.Max(picture.Width, picture.Height));
        return Build(picture, picture.Width * scale, picture.Height * scale);
    }

    /// <summary>PDF 页面边长上限（200 英寸）。</summary>
    private const double MaxPagePoints = 14_400;

    private static Picture Decode(byte[] image) => DocumentFormats.Detect(image) switch
    {
        DocumentFormat.Jpeg => JpegImage(image),
        DocumentFormat.Png => PngImage(image),
        _ => throw new DocumentException("不是 PNG 或 JPEG 图片"),
    };

    private static byte[] Build(Picture picture, double pageWidth, double pageHeight)
    {
        var scale = Math.Min(pageWidth / picture.Width, pageHeight / picture.Height);
        var drawWidth = picture.Width * scale;
        var drawHeight = picture.Height * scale;
        var x = (pageWidth - drawWidth) / 2;
        var y = (pageHeight - drawHeight) / 2;
        var content = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"q {drawWidth:0.####} 0 0 {drawHeight:0.####} {x:0.####} {y:0.####} cm /Im1 Do Q\n"));

        var pdf = new PdfWriter();
        pdf.Add("<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Add("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pageWidth:0.####} {pageHeight:0.####}] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>"));
        pdf.AddStream("", content);
        pdf.AddStream(string.Create(CultureInfo.InvariantCulture,
            $"/Type /XObject /Subtype /Image /Width {picture.Width} /Height {picture.Height} /ColorSpace /{picture.ColorSpace} /BitsPerComponent 8 /Filter /{picture.Filter}{picture.Extra}"),
            picture.Data);
        return pdf.ToArray();
    }

    private sealed record Picture(int Width, int Height, string ColorSpace, string Filter, string Extra, byte[] Data);

    private static Picture JpegImage(byte[] data)
    {
        var position = 2;
        var adobe = false;
        while (position + 4 <= data.Length)
        {
            if (data[position] != 0xFF)
            {
                break;
            }
            var marker = data[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }
            if (marker is 0xD8 or (>= 0xD0 and <= 0xD7) or 0x01)
            {
                position += 2;
                continue;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2));
            if (length < 2 || position + 2 + length > data.Length)
            {
                break;
            }
            var segment = data.AsSpan(position + 4, length - 2);
            if (marker == 0xEE && segment.StartsWith("Adobe"u8))
            {
                adobe = true;
            }
            // SOF0..SOF15，除去 DHT(C4)、JPG(C8)、DAC(CC)。
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC && segment.Length >= 6)
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
                var components = segment[5];
                if (width == 0 || height == 0)
                {
                    throw new DocumentException("JPEG 图片尺寸无效");
                }
                var (colorSpace, extra) = components switch
                {
                    1 => ("DeviceGray", ""),
                    3 => ("DeviceRGB", ""),
                    // Adobe 写的 CMYK JPEG 通常是反相存储。
                    4 => ("DeviceCMYK", adobe ? " /Decode [1 0 1 0 1 0 1 0]" : ""),
                    _ => throw new DocumentException($"不支持 {components} 通道的 JPEG 图片"),
                };
                return new Picture(width, height, colorSpace, "DCTDecode", extra, data);
            }
            position += 2 + length;
        }
        throw new DocumentException("JPEG 图片已损坏：找不到图像尺寸");
    }

    private static Picture PngImage(byte[] data)
    {
        var png = PngDecoder.DecodeToRgb(data, MaxPixels);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(png.Rgb);
        }
        return new Picture(png.Width, png.Height, "DeviceRGB", "FlateDecode", "", compressed.ToArray());
    }

    private sealed class PdfWriter
    {
        private readonly MemoryStream _buffer = new();
        private readonly List<long> _offsets = [];

        public PdfWriter() => Write("%PDF-1.4\n%âãÏÓ\n");

        public void Add(string body)
        {
            _offsets.Add(_buffer.Position);
            Write(string.Create(CultureInfo.InvariantCulture, $"{_offsets.Count} 0 obj\n{body}\nendobj\n"));
        }

        public void AddStream(string dictionary, byte[] data)
        {
            _offsets.Add(_buffer.Position);
            Write(string.Create(CultureInfo.InvariantCulture, $"{_offsets.Count} 0 obj\n<< {dictionary} /Length {data.Length} >>\nstream\n"));
            _buffer.Write(data);
            Write("\nendstream\nendobj\n");
        }

        public byte[] ToArray()
        {
            var xref = _buffer.Position;
            Write(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f \n"));
            foreach (var offset in _offsets)
            {
                Write(string.Create(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n"));
            }
            Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
            return _buffer.ToArray();
        }

        private void Write(string text) => _buffer.Write(Encoding.Latin1.GetBytes(text));
    }
}

/// <summary>PNG 解码：所有颜色类型和位深、调色板、tRNS、Adam7 隔行；透明部分合成到白底，输出 RGB8。</summary>
internal static class PngDecoder
{
    public sealed record Result(int Width, int Height, byte[] Rgb);

    private static readonly (int X, int Y, int Dx, int Dy)[] Adam7 =
    [
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    ];

    public static Result DecodeToRgb(byte[] data, long maxPixels)
    {
        int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var idat = new MemoryStream();
        var position = 8;
        var sawHeader = false;
        while (position + 8 <= data.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(position));
            var type = Encoding.ASCII.GetString(data, position + 4, 4);
            if (length < 0 || position + 12L + length > data.Length)
            {
                throw new DocumentException("PNG 图片已损坏");
            }
            var chunk = data.AsSpan(position + 8, length);
            switch (type)
            {
                case "IHDR" when length >= 13:
                    width = BinaryPrimitives.ReadInt32BigEndian(chunk);
                    height = BinaryPrimitives.ReadInt32BigEndian(chunk[4..]);
                    bitDepth = chunk[8];
                    colorType = chunk[9];
                    interlace = chunk[12];
                    sawHeader = true;
                    break;
                case "PLTE":
                    palette = chunk.ToArray();
                    break;
                case "tRNS":
                    transparency = chunk.ToArray();
                    break;
                case "IDAT":
                    idat.Write(chunk);
                    break;
            }
            if (type == "IEND")
            {
                break;
            }
            position += 12 + length;
        }

        var channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new DocumentException("PNG 图片颜色类型无效"),
        };
        if (!sawHeader || width <= 0 || height <= 0)
        {
            throw new DocumentException("PNG 图片尺寸无效");
        }
        if ((long)width * height > maxPixels)
        {
            throw new DocumentException($"图片太大（{width} x {height} 像素），请缩小后再打印");
        }
        if (bitDepth is not (1 or 2 or 4 or 8 or 16) || (colorType == 3 && palette is null))
        {
            throw new DocumentException("PNG 图片格式无效");
        }

        byte[] raw;
        idat.Position = 0;
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress))
        using (var inflated = new MemoryStream())
        {
            zlib.CopyTo(inflated);
            raw = inflated.ToArray();
        }

        var rgb = new byte[(long)width * height * 3];
        var bitsPerPixel = channels * bitDepth;
        var filterStride = Math.Max(1, bitsPerPixel / 8);
        var offset = 0;
        var passes = interlace == 1 ? Adam7 : [(0, 0, 1, 1)];
        foreach (var (startX, startY, dx, dy) in passes)
        {
            var passWidth = (width - startX + dx - 1) / dx;
            var passHeight = (height - startY + dy - 1) / dy;
            if (passWidth <= 0 || passHeight <= 0)
            {
                continue;
            }
            var rowBytes = (int)(((long)passWidth * bitsPerPixel + 7) / 8);
            var previous = new byte[rowBytes];
            var current = new byte[rowBytes];
            for (var row = 0; row < passHeight; row++)
            {
                if (offset + 1 + rowBytes > raw.Length)
                {
                    throw new DocumentException("PNG 图片数据不完整");
                }
                Unfilter(raw[offset], raw.AsSpan(offset + 1, rowBytes), current, previous, filterStride);
                offset += 1 + rowBytes;
                var y = startY + row * dy;
                for (var column = 0; column < passWidth; column++)
                {
                    var x = startX + column * dx;
                    WritePixel(current, column, colorType, bitDepth, channels, palette, transparency, rgb.AsSpan((int)(((long)y * width + x) * 3), 3));
                }
                (previous, current) = (current, previous);
            }
        }
        return new Result(width, height, rgb);
    }

    private static void Unfilter(byte filter, ReadOnlySpan<byte> source, Span<byte> current, ReadOnlySpan<byte> previous, int stride)
    {
        for (var i = 0; i < source.Length; i++)
        {
            int left = i >= stride ? current[i - stride] : 0;
            int up = previous[i];
            int upLeft = i >= stride ? previous[i - stride] : 0;
            current[i] = filter switch
            {
                0 => source[i],
                1 => (byte)(source[i] + left),
                2 => (byte)(source[i] + up),
                3 => (byte)(source[i] + ((left + up) >> 1)),
                4 => (byte)(source[i] + Paeth(left, up, upLeft)),
                _ => throw new DocumentException("PNG 图片数据损坏"),
            };
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static int Sample(ReadOnlySpan<byte> row, int index, int bitDepth)
    {
        switch (bitDepth)
        {
            case 8:
                return row[index];
            case 16:
                return (row[index * 2] << 8) | row[index * 2 + 1];
            default:
                var bit = index * bitDepth;
                var shift = 8 - bitDepth - bit % 8;
                return (row[bit / 8] >> shift) & ((1 << bitDepth) - 1);
        }
    }

    private static void WritePixel(ReadOnlySpan<byte> row, int column, int colorType, int bitDepth, int channels,
        byte[]? palette, byte[]? transparency, Span<byte> output)
    {
        var maxValue = (1 << bitDepth) - 1;
        int To8(int value) => bitDepth == 8 ? value : (int)Math.Round(value * 255.0 / maxValue);
        var first = column * channels;
        int r, g, b, alpha = 255;
        switch (colorType)
        {
            case 0:
            {
                var raw = Sample(row, first, bitDepth);
                r = g = b = To8(raw);
                if (transparency is { Length: >= 2 } && raw == BinaryPrimitives.ReadUInt16BigEndian(transparency))
                {
                    alpha = 0;
                }
                break;
            }
            case 2:
            {
                var rr = Sample(row, first, bitDepth);
                var gg = Sample(row, first + 1, bitDepth);
                var bb = Sample(row, first + 2, bitDepth);
                (r, g, b) = (To8(rr), To8(gg), To8(bb));
                if (transparency is { Length: >= 6 }
                    && rr == BinaryPrimitives.ReadUInt16BigEndian(transparency)
                    && gg == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2))
                    && bb == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4)))
                {
                    alpha = 0;
                }
                break;
            }
            case 3:
            {
                var index = Sample(row, first, bitDepth);
                if (index * 3 + 2 >= palette!.Length)
                {
                    r = g = b = 0;
                }
                else
                {
                    (r, g, b) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
                }
                if (transparency is not null && index < transparency.Length)
                {
                    alpha = transparency[index];
                }
                break;
            }
            case 4:
                r = g = b = To8(Sample(row, first, bitDepth));
                alpha = To8(Sample(row, first + 1, bitDepth));
                break;
            default:
                r = To8(Sample(row, first, bitDepth));
                g = To8(Sample(row, first + 1, bitDepth));
                b = To8(Sample(row, first + 2, bitDepth));
                alpha = To8(Sample(row, first + 3, bitDepth));
                break;
        }
        output[0] = Blend(r, alpha);
        output[1] = Blend(g, alpha);
        output[2] = Blend(b, alpha);
    }

    private static byte Blend(int channel, int alpha) =>
        (byte)Math.Round(channel * (alpha / 255.0) + 255 * (1 - alpha / 255.0));
}
