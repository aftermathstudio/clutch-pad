using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

// Release helper.
//   Pack <folder> <archive.tar.gz>   packs the folder, with the program and the installer executable
//   Pack keygen <key.pem>            makes the release key once, and prints its public half for Updater.cs
//   Pack sign <file> <key.pem>       writes <file>.sig, which the app checks before it installs an update
if (args is ["keygen", var newKey])
{
    if (File.Exists(newKey))
    {
        Console.Error.WriteLine("There is a key already: " + newKey);
        return 1;
    }

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(newKey))!);
    File.WriteAllText(newKey, key.ExportPkcs8PrivateKeyPem());
    Console.WriteLine("Public key: " + Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    return 0;
}

if (args is ["sign", var file, var keyFile])
{
    using var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(keyFile));
    byte[] signature = key.SignData(File.ReadAllBytes(file), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    File.WriteAllText(file + ".sig", Convert.ToBase64String(signature));
    Console.WriteLine("  signed " + Path.GetFileName(file));
    return 0;
}

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: Pack <folder> <archive.tar.gz> | Pack keygen <key.pem> | Pack sign <file> <key.pem>");
    return 1;
}

var folder = new DirectoryInfo(args[0]);
using var output = File.Create(args[1]);
using var gzip = new GZipStream(output, CompressionLevel.Optimal);
using var tar = new TarWriter(gzip, TarEntryFormat.Pax);

const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
const UnixFileMode Runnable = Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, folder.Name + "/") { Mode = Runnable, ModificationTime = DateTimeOffset.UtcNow });
foreach (var item in folder.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
{
    bool run = item.Extension is "" or ".sh";
    using var data = item.OpenRead();
    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{folder.Name}/{item.Name}")
    {
        Mode = run ? Runnable : Readable,
        ModificationTime = item.LastWriteTimeUtc,
        DataStream = data,
    });
    Console.WriteLine($"  {(run ? "755" : "644")} {folder.Name}/{item.Name}");
}

return 0;
