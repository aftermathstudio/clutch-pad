using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ClutchPad.Game;

/// <summary>Decodes the two kinds of Source 2 textures (.vtex_c) that the top-down maps use.</summary>
internal static class Texture
{
    private const byte FormatDxt5 = 2;
    private const byte FormatBgra = 28;
    private const uint CompressedSizes = 4;

    /// <summary>The map photos are ordinary PNG files with a header in front.</summary>
    public static byte[]? EmbeddedPng(byte[] data)
    {
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G'];
        int start = data.AsSpan().IndexOf(signature);
        return start < 0 ? null : data[start..];
    }

    public static SKBitmap Decode(byte[] data)
    {
        int block = DataBlock(data);
        int width = UInt16(data, block + 20);
        int height = UInt16(data, block + 22);
        byte format = data[block + 26];
        int size = format switch
        {
            FormatBgra => width * height * 4,
            FormatDxt5 => (width + 3) / 4 * ((height + 3) / 4) * 16,
            _ => throw new NotSupportedException($"texture format {format}"),
        };

        byte[] pixels = Unpack(data, block, size);
        if (pixels.Length < size)
        {
            throw new InvalidDataException("the picture is cut short");
        }

        pixels = pixels[^size..]; // smaller copies come first, the full picture is last
        if (format == FormatDxt5)
        {
            pixels = DecodeDxt5(pixels, width, height);
        }

        var picture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(pixels, 0, picture.GetPixels(), pixels.Length);
        return picture;
    }

    private static int DataBlock(byte[] data)
    {
        int blocks = 8 + (int)UInt32(data, 8);
        for (int i = 0; i < UInt32(data, 12); i++)
        {
            int at = blocks + i * 12;
            if (data.AsSpan(at, 4).SequenceEqual("DATA"u8))
            {
                return at + 4 + (int)UInt32(data, at + 4);
            }
        }

        throw new InvalidDataException("no DATA block");
    }

    private static byte[] Unpack(byte[] data, int block, int size)
    {
        byte[] pixels = data[(int)UInt32(data, 0)..];
        int extras = block + 32 + (int)UInt32(data, block + 32);
        for (int i = 0; i < UInt32(data, block + 36); i++)
        {
            int at = extras + i * 12;
            if (UInt32(data, at) != CompressedSizes)
            {
                continue;
            }

            int info = at + 4 + (int)UInt32(data, at + 4);
            bool packed = UInt32(data, info) != 0;
            int largest = (int)UInt32(data, info + 12);
            if (packed && largest != size)
            {
                return Lz4.Decode(pixels.AsSpan(pixels.Length - largest), size);
            }
        }

        return pixels;
    }

    /// <summary>DXT5 (BC3): blocks of 4 by 4 pixels, 8 bytes of transparency and 8 bytes of colour.</summary>
    internal static byte[] DecodeDxt5(byte[] source, int width, int height)
    {
        var result = new byte[width * height * 4];
        Span<byte> alpha = stackalloc byte[8];
        Span<(int R, int G, int B)> colors = stackalloc (int, int, int)[4];
        int at = 0;
        for (int y = 0; y < height; y += 4)
        {
            for (int x = 0; x < width; x += 4, at += 16)
            {
                FillAlpha(alpha, source[at], source[at + 1]);
                ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(at)) >> 16;

                colors[0] = From565(UInt16(source, at + 8));
                colors[1] = From565(UInt16(source, at + 10));
                colors[2] = Mix(colors[0], colors[1]);
                colors[3] = Mix(colors[1], colors[0]);
                uint colorBits = UInt32(source, at + 12);

                for (int i = 0; i < 16; i++)
                {
                    int px = x + i % 4, py = y + i / 4;
                    if (px >= width || py >= height)
                    {
                        continue;
                    }

                    var color = colors[(int)(colorBits >> (i * 2)) & 3];
                    int to = (py * width + px) * 4;
                    result[to] = (byte)color.B;
                    result[to + 1] = (byte)color.G;
                    result[to + 2] = (byte)color.R;
                    result[to + 3] = alpha[(int)(alphaBits >> (i * 3)) & 7];
                }
            }
        }

        return result;
    }

    private static void FillAlpha(Span<byte> alpha, byte first, byte second)
    {
        alpha[0] = first;
        alpha[1] = second;
        int steps = first > second ? 7 : 5;
        for (int i = 1; i < steps; i++)
        {
            alpha[i + 1] = (byte)(((steps - i) * first + i * second) / steps);
        }

        if (first <= second)
        {
            alpha[6] = 0;
            alpha[7] = 255;
        }
    }

    private static (int R, int G, int B) From565(int value) =>
        ((value >> 11) * 255 / 31, ((value >> 5) & 63) * 255 / 63, (value & 31) * 255 / 31);

    private static (int R, int G, int B) Mix((int R, int G, int B) near, (int R, int G, int B) far) =>
        ((2 * near.R + far.R) / 3, (2 * near.G + far.G) / 3, (2 * near.B + far.B) / 3);

    private static uint UInt32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    private static ushort UInt16(byte[] data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
}

/// <summary>The LZ4 block format, only unpacking.</summary>
internal static class Lz4
{
    public static byte[] Decode(ReadOnlySpan<byte> source, int size)
    {
        var result = new byte[size];
        int from = 0, to = 0;
        while (from < source.Length)
        {
            int token = source[from++];
            int literals = Length(source, ref from, token >> 4);
            if (to + literals > size)
            {
                throw new InvalidDataException("damaged LZ4 data");
            }

            source.Slice(from, literals).CopyTo(result.AsSpan(to));
            from += literals;
            to += literals;
            if (from >= source.Length)
            {
                break;
            }

            int offset = source[from] | source[from + 1] << 8;
            from += 2;
            int match = Length(source, ref from, token & 15) + 4;
            if (offset == 0 || offset > to || to + match > size)
            {
                throw new InvalidDataException("damaged LZ4 data");
            }

            // One byte at a time, since the copied part may overlap with what is being written.
            for (int end = to + match; to < end; to++)
            {
                result[to] = result[to - offset];
            }
        }

        return to == size ? result : throw new InvalidDataException("LZ4 data is too short");
    }

    private static int Length(ReadOnlySpan<byte> source, ref int from, int length)
    {
        if (length < 15)
        {
            return length;
        }

        byte more;
        do
        {
            more = source[from++];
            length += more;
        }
        while (more == 255);
        return length;
    }
}
