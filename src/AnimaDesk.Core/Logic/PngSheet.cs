using System.Buffers.Binary;

namespace AnimaDesk.Core.Logic;

/// <summary>只读取 PNG 签名、IHDR 与末尾 IEND。图像数据留给首次使用时的解码器。</summary>
internal static class PngSheet
{
    internal static bool Fits(Stream file, long requiredWidth, long requiredHeight)
    {
        // 签名 + IHDR + 至少一个 IDAT 块 + IEND。
        if (requiredWidth <= 0 || requiredHeight <= 0 || file.Length < 8 + 25 + 12 + 12) return false;
        Span<byte> header = stackalloc byte[33];
        file.ReadExactly(header);
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!header[..8].SequenceEqual(signature) || BinaryPrimitives.ReadInt32BigEndian(header[8..]) != 13 ||
            !header[12..16].SequenceEqual("IHDR"u8))
            return false;

        int width = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        // 网格乘积用 long，解码后的 32 位像素缓冲也不能超过 int 字节范围。
        if (width < requiredWidth || height < requiredHeight || (long)width * height > int.MaxValue / 4)
            return false;

        // 只对 IHDR 的 4 字节类型和 13 字节数据做 PNG CRC-32，避免误信损坏的尺寸。
        uint crc = uint.MaxValue;
        foreach (byte b in header[12..29])
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        if (~crc != BinaryPrimitives.ReadUInt32BigEndian(header[29..])) return false;

        Span<byte> trailer = stackalloc byte[12];
        file.Seek(-trailer.Length, SeekOrigin.End);
        file.ReadExactly(trailer);
        ReadOnlySpan<byte> end = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        return trailer.SequenceEqual(end);
    }
}
