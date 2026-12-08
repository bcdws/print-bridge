using System.Buffers.Binary;

namespace TdPrint.Core.Documents;

/// <summary>
/// 从 TrueType 字体集（.ttc，如微软雅黑 msyh.ttc）里取出第一个字体，拼成独立的 .ttf 交给 PDFsharp。
/// 字体集里各字体的表偏移是相对整个文件的，取出时把用到的表依次拷贝并改写偏移；表内容不变，校验和沿用。
/// </summary>
internal static class TrueTypeCollection
{
    public static byte[] FirstFont(byte[] data)
    {
        if (data.Length < 16 || !data.AsSpan(0, 4).SequenceEqual("ttcf"u8))
        {
            return data;
        }
        var fontOffset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12)));
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(fontOffset + 4));
        var headerLength = 12 + (16 * tableCount);

        var tables = new (int Offset, int Length)[tableCount];
        var size = headerLength;
        for (var index = 0; index < tableCount; index++)
        {
            var record = data.AsSpan(fontOffset + 12 + (16 * index));
            tables[index] = (
                checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..])),
                checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])));
            size += Align4(tables[index].Length);
        }

        var font = new byte[size];
        data.AsSpan(fontOffset, headerLength).CopyTo(font);
        var position = headerLength;
        for (var index = 0; index < tableCount; index++)
        {
            var (offset, length) = tables[index];
            data.AsSpan(offset, length).CopyTo(font.AsSpan(position));
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(12 + (16 * index) + 8), (uint)position);
            position += Align4(length);
        }
        return font;
    }

    private static int Align4(int length) => (length + 3) & ~3;
}
