using System.Buffers.Binary;
using System.Text;

namespace ClutchPad.Game;

/// <summary>
/// Reads Valve's binary KeyValues3 (version 5), as used in the compiled files of the maps. Objects become dictionaries,
/// arrays lists, and everything else plain values. Binary blobs are skipped.
/// <para>
/// Follows the reader of ValveResourceFormat (MIT License, Copyright (c) 2015 ValveResourceFormat Contributors),
/// https://github.com/ValveResourceFormat/ValveResourceFormat, cut down to what the maps need.
/// </para>
/// </summary>
internal static class KeyValues3
{
    private const uint Magic = 0x4B563305; // "\x053VK"

    /// <summary>The DATA block of a compiled Source 2 file, read as KeyValues3.</summary>
    public static object? ReadResource(byte[] file)
    {
        int blockList = 8 + (int)U32(file, 8);
        int blocks = (int)U32(file, 12);
        for (int i = 0; i < blocks; i++)
        {
            int at = blockList + i * 12;
            if (file.AsSpan(at, 4).SequenceEqual("DATA"u8))
            {
                return Read(file, at + 4 + (int)U32(file, at + 4));
            }
        }

        throw new InvalidDataException("no data block");
    }

    public static object? Read(byte[] data, int start)
    {
        if (U32(data, start) != Magic)
        {
            throw new InvalidDataException("not KeyValues3 version 5");
        }

        int p = start + 20; // the magic and the format's id
        int compression = (int)U32(data, p);
        p += 8; // compression, dictionary, frame size
        int count1 = I32(data, p), count4 = I32(data, p + 4), count8 = I32(data, p + 8), countTypes = I32(data, p + 12);
        p += 20; // ...and the counts of objects and arrays, the uncompressed total
        p += 16; // compressed total, blob count, blob bytes
        int count2 = I32(data, p);
        p += 8;
        int plain1 = I32(data, p), packed1 = I32(data, p + 4), plain2 = I32(data, p + 8), packed2 = I32(data, p + 12);
        int second1 = I32(data, p + 16), second2 = I32(data, p + 20), second4 = I32(data, p + 24), second8 = I32(data, p + 28);
        int objects = I32(data, p + 36);
        p += 48;

        byte[] buffer1 = Unpack(compression, data.AsSpan(p, packed1), plain1);
        byte[] buffer2 = Unpack(compression, data.AsSpan(p + packed1, packed2), plain2);

        var aux = Lanes.Of(buffer1, 0, count1, count2, count4, count8, out _);
        int stringCount = aux.Read4();
        var strings = new string[stringCount];
        for (int i = 0; i < stringCount; i++)
        {
            int end = Array.IndexOf(buffer1, (byte)0, aux.At1);
            strings[i] = Encoding.UTF8.GetString(buffer1, aux.At1, end - aux.At1);
            aux.At1 = end + 1;
        }

        var main = Lanes.Of(buffer2, objects * 4, second1, second2, second4, second8, out int typesAt);
        var reader = new Reader(strings, buffer2, main, aux, typesAt, typesAt + countTypes);
        var (type, _) = reader.Type();
        return reader.Value(type, main);
    }

    private static byte[] Unpack(int compression, ReadOnlySpan<byte> packed, int length) => compression switch
    {
        0 => packed.ToArray(),
        1 => Lz4(packed, length),
        2 => Zstd(packed),
        _ => throw new NotSupportedException("compression " + compression),
    };

    private static byte[] Zstd(ReadOnlySpan<byte> packed)
    {
        using var zstd = new ZstdSharp.Decompressor();
        return zstd.Unwrap(packed).ToArray();
    }

    /// <summary>One LZ4 block.</summary>
    internal static byte[] Lz4(ReadOnlySpan<byte> source, int length)
    {
        var output = new byte[length];
        int i = 0, o = 0;
        while (i < source.Length)
        {
            int token = source[i++];
            int literals = token >> 4;
            if (literals == 15)
            {
                byte more;
                do
                {
                    more = source[i++];
                    literals += more;
                }
                while (more == 255);
            }

            source.Slice(i, literals).CopyTo(output.AsSpan(o));
            i += literals;
            o += literals;
            if (i >= source.Length)
            {
                break;
            }

            int offset = source[i] | (source[i + 1] << 8);
            i += 2;
            int match = token & 15;
            if (match == 15)
            {
                byte more;
                do
                {
                    more = source[i++];
                    match += more;
                }
                while (more == 255);
            }

            match += 4;
            for (int k = 0; k < match; k++, o++)
            {
                output[o] = output[o - offset];
            }
        }

        return o == length ? output : throw new InvalidDataException("LZ4 data is cut off");
    }

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    private static int I32(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));

    /// <summary>Values of 1, 2, 4 and 8 bytes are kept in four separate runs, each read from the front.</summary>
    private sealed class Lanes(byte[] data)
    {
        public int At1;
        public int At2;
        public int At4;
        public int At8;

        public static Lanes Of(byte[] data, int at, int c1, int c2, int c4, int c8, out int end)
        {
            var lanes = new Lanes(data) { At1 = at };
            at += c1;
            at = c2 > 0 ? Align(at, 2) : at;
            lanes.At2 = at;
            at += c2 * 2;
            at = c4 > 0 ? Align(at, 4) : at;
            lanes.At4 = at;
            at += c4 * 4;
            at = c8 > 0 ? Align(at, 8) : at;
            lanes.At8 = at;
            end = at + c8 * 8;
            return lanes;
        }

        public byte Read1() => data[At1++];

        public short Read2()
        {
            short value = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(At2));
            At2 += 2;
            return value;
        }

        public int Read4()
        {
            int value = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(At4));
            At4 += 4;
            return value;
        }

        public long Read8()
        {
            long value = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(At8));
            At8 += 8;
            return value;
        }

        private static int Align(int at, int to) => (at + to - 1) / to * to;
    }

    private sealed class Reader(string[] strings, byte[] buffer, Lanes main, Lanes aux, int typesAt, int typesEnd)
    {
        private int _types = typesAt;
        private int _objects;

        public (int Type, int Flag) Type()
        {
            if (_types >= typesEnd)
            {
                throw new InvalidDataException("types ran out");
            }

            int type = buffer[_types++];
            int flag = 0;
            if ((type & 0x80) != 0)
            {
                flag = buffer[_types++];
            }

            if ((type & 0x40) != 0)
            {
                _types++;
            }

            return (type & 0x3F, flag);
        }

        public object? Value(int type, Lanes lane)
        {
            switch (type)
            {
                case 1:
                    return null;
                case 13:
                    return true;
                case 14:
                    return false;
                case 15 or 17 or 26:
                    return 0.0;
                case 16 or 18 or 27:
                    return 1.0;
                case 2:
                    return lane.Read1() != 0;
                case 22:
                    return (double)(sbyte)lane.Read1();
                case 23:
                    return (double)lane.Read1();
                case 20:
                    return (double)lane.Read2();
                case 21:
                    return (double)(ushort)lane.Read2();
                case 11:
                    return (double)lane.Read4();
                case 12:
                    return (double)(uint)lane.Read4();
                case 19:
                    return (double)BitConverter.Int32BitsToSingle(lane.Read4());
                case 3:
                    return (double)lane.Read8();
                case 4:
                    return (double)(ulong)lane.Read8();
                case 5:
                    return BitConverter.Int64BitsToDouble(lane.Read8());
                case 6:
                    return Text(main.Read4());
                case 7:
                    return null; // a binary blob: not needed
                case 8:
                {
                    int length = main.Read4();
                    var list = new List<object?>(length);
                    for (int i = 0; i < length; i++)
                    {
                        var (itemType, _) = Type();
                        list.Add(Value(itemType, main));
                    }

                    return list;
                }

                case 10 or 24 or 25:
                {
                    int length = type == 10 ? main.Read4() : main.Read1();
                    var (itemType, _) = Type();
                    var itemLane = type == 25 ? aux : main;
                    var list = new List<object?>(length);
                    for (int i = 0; i < length; i++)
                    {
                        list.Add(Value(itemType, itemLane));
                    }

                    return list;
                }

                case 9:
                {
                    int length = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(_objects));
                    _objects += 4;
                    var map = new Dictionary<string, object?>(length);
                    for (int i = 0; i < length; i++)
                    {
                        var (itemType, _) = Type();
                        string name = Text(main.Read4());
                        map[name] = Value(itemType, main);
                    }

                    return map;
                }

                default:
                    throw new InvalidDataException("unknown KeyValues3 type " + type);
            }
        }

        private string Text(int id) => (uint)id < (uint)strings.Length ? strings[id] : "";
    }
}
