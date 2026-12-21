using System.Buffers.Binary;
using System.Text;

namespace ClutchPad.Game;

/// <summary>
/// Reads files out of Valve's VPK packages. Read only. Only the list of files is kept in memory, so even the large
/// packages of the maps cost little.
/// </summary>
internal sealed class VpkReader
{
    private const uint Signature = 0x55AA1234;
    private const ushort InDirectoryFile = 0x7FFF;

    private readonly string _path;
    private readonly byte[] _tree;
    private readonly long _dataStart;
    private readonly Dictionary<string, Entry> _entries = [];

    public VpkReader(string directoryFile)
    {
        _path = directoryFile;
        using (var stream = Open(directoryFile))
        {
            var header = new byte[28];
            stream.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Signature)
            {
                throw new InvalidDataException("not a VPK file");
            }

            int headerLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) == 2 ? 28 : 12;
            int treeLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            _tree = new byte[treeLength];
            stream.Position = headerLength;
            stream.ReadExactly(_tree);
            _dataStart = headerLength + treeLength;
        }

        // The tree is grouped by extension, then folder, then name. An empty text ends each group.
        int position = 0;
        while (ReadText(ref position) is { Length: > 0 } extension)
        {
            while (ReadText(ref position) is { Length: > 0 } folder)
            {
                while (ReadText(ref position) is { Length: > 0 } name)
                {
                    var entry = new Entry(
                        Archive: ReadUInt16(position + 6),
                        Offset: ReadUInt32(position + 8),
                        Length: (int)ReadUInt32(position + 12),
                        PreloadStart: position + 18,
                        PreloadLength: ReadUInt16(position + 4));
                    position += 18 + entry.PreloadLength;
                    _entries[$"{folder}/{name}.{extension}"] = entry;
                }
            }
        }
    }

    public IEnumerable<string> Files => _entries.Keys;

    public bool Contains(string file) => _entries.ContainsKey(file);

    public byte[] Read(string file)
    {
        var entry = _entries[file];
        var result = new byte[entry.PreloadLength + entry.Length];
        _tree.AsSpan(entry.PreloadStart, entry.PreloadLength).CopyTo(result);
        if (entry.Length == 0)
        {
            return result;
        }

        bool inside = entry.Archive == InDirectoryFile;
        string archive = inside ? _path : _path.Replace("_dir.vpk", $"_{entry.Archive:D3}.vpk");
        using var stream = Open(archive);
        stream.Position = entry.Offset + (inside ? _dataStart : 0);
        stream.ReadExactly(result, entry.PreloadLength, entry.Length);
        return result;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private string ReadText(ref int position)
    {
        int length = _tree.AsSpan(position).IndexOf((byte)0);
        string text = Encoding.Latin1.GetString(_tree, position, length);
        position += length + 1;
        return text;
    }

    private uint ReadUInt32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(_tree.AsSpan(at));

    private ushort ReadUInt16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_tree.AsSpan(at));

    private sealed record Entry(ushort Archive, uint Offset, int Length, int PreloadStart, int PreloadLength);
}
