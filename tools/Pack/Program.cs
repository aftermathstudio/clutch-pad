using System.Formats.Tar;
using System.IO.Compression;

// Usage: Pack <folder> <archive.tar.gz>
// Puts the folder into the archive under its own name. Files ending in .sh and files without an extension are
// executable (the program and the installer), the rest readable.
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: Pack <folder> <archive.tar.gz>");
    return 1;
}

var folder = new DirectoryInfo(args[0]);
using var output = File.Create(args[1]);
using var gzip = new GZipStream(output, CompressionLevel.Optimal);
using var tar = new TarWriter(gzip, TarEntryFormat.Pax);

const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
const UnixFileMode Runnable = Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, folder.Name + "/") { Mode = Runnable, ModificationTime = DateTimeOffset.UtcNow });
foreach (var file in folder.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
{
    bool run = file.Extension is "" or ".sh";
    using var data = file.OpenRead();
    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{folder.Name}/{file.Name}")
    {
        Mode = run ? Runnable : Readable,
        ModificationTime = file.LastWriteTimeUtc,
        DataStream = data,
    });
    Console.WriteLine($"  {(run ? "755" : "644")} {folder.Name}/{file.Name}");
}

return 0;
