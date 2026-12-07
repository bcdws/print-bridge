using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using TdPrint.Core.Documents;

namespace TdPrint.Core.Tests;

/// <summary>测试用的最小图片生成器。</summary>
internal static class TestImages
{
    /// <summary>RGBA 8 位 PNG：左上角像素全透明，其余为纯红。</summary>
    public static byte[] Png(int width, int height, int colorType = 6, int bitDepth = 8, Func<int, int, byte[]>? pixel = null)
    {
        pixel ??= (x, y) => x == 0 && y == 0 ? [0, 0, 0, 0] : [255, 0, 0, 255];
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                raw.Write(pixel(x, y));
            }
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw.ToArray());
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = (byte)bitDepth;
        header[9] = (byte)colorType;

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(length, Crc32([.. typeBytes, .. data]));
        stream.Write(length);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return ~crc;
    }

    /// <summary>只有 SOI、SOF0 和 EOI 的“JPEG”：足够测试尺寸解析和嵌入。</summary>
    public static byte[] Jpeg(int width, int height, byte components = 3) =>
    [
        0xFF, 0xD8,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, components, 0x01, 0x11, 0x00,
        0xFF, 0xD9,
    ];
}

public class DocumentTests
{
    [Theory]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, DocumentFormat.Pdf)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, DocumentFormat.Png)]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, DocumentFormat.Jpeg)]
    public void DetectsFormatsBySignature(byte[] header, DocumentFormat expected) =>
        Assert.Equal(expected, DocumentFormats.Detect(header));

    [Fact]
    public void UnknownSignatureIsNotDetected() => Assert.Null(DocumentFormats.Detect("PK\u0003\u0004"u8));

    [Fact]
    public void PngTransparencyIsFlattenedOntoWhite()
    {
        var result = PngDecoder.DecodeToRgb(TestImages.Png(2, 1), long.MaxValue);
        Assert.Equal(2, result.Width);
        Assert.Equal([255, 255, 255, 255, 0, 0], result.Rgb);
    }

    [Fact]
    public void DecodesGrayscalePng()
    {
        var png = TestImages.Png(2, 1, colorType: 0, pixel: (x, _) => [(byte)(x * 100)]);
        Assert.Equal([0, 0, 0, 100, 100, 100], PngDecoder.DecodeToRgb(png, long.MaxValue).Rgb);
    }

    [Fact]
    public void RejectsHugePng()
    {
        var error = Assert.Throws<DocumentException>(() => PngDecoder.DecodeToRgb(TestImages.Png(100, 100), 9_999));
        Assert.Contains("图片太大", error.Message);
    }

    [Fact]
    public void JpegIsEmbeddedAsIsAndCentered()
    {
        var pdf = Encoding.Latin1.GetString(ImagePdf.Create(TestImages.Jpeg(200, 100), 100, 100));
        Assert.Contains("/Width 200 /Height 100 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", pdf);
        // 100 mm 见方的页面放 2:1 的图：宽占满，高一半，垂直居中。
        Assert.Contains("q 283.4646 0 0 141.7323 0 70.8661 cm /Im1 Do Q", pdf);
    }

    [Fact]
    public void PngBecomesFlateImage()
    {
        var pdf = Encoding.Latin1.GetString(ImagePdf.Create(TestImages.Png(3, 3), 50, 30));
        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.Contains("/Width 3 /Height 3 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", pdf);
        Assert.EndsWith("%%EOF\n", pdf);
    }

    [Fact]
    public void RejectsNonImages() =>
        Assert.Throws<DocumentException>(() => ImagePdf.Create("%PDF-1.4"u8.ToArray(), 10, 10));
}
