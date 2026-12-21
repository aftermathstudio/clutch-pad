using System.Security.Cryptography;
using ClutchPad.Core;

namespace ClutchPad.Tests;

public class UpdaterTests
{
    [Fact]
    public void Finds_a_newer_version_in_the_latest_release_link()
    {
        const string Tag = "https://github.com/aftermathstudio/clutch-pad/releases/tag/v";
        Assert.Equal("1.6.0", Updater.NewerVersion(Tag + "1.6.0", "1.5.2"));
        Assert.Equal("1.10.0", Updater.NewerVersion(Tag + "1.10.0", "1.9.3")); // compared as numbers, not as text
        Assert.Null(Updater.NewerVersion(Tag + "1.5.2", "1.5.2"));
        Assert.Null(Updater.NewerVersion(Tag + "1.4.0", "1.5.2"));
        Assert.Null(Updater.NewerVersion("https://github.com/aftermathstudio/clutch-pad/releases", "1.5.2")); // no release yet
        Assert.Null(Updater.NewerVersion(null, "1.5.2"));
    }

    [Fact]
    public void Installs_only_what_the_release_key_signed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] program = [1, 2, 3, 4, 5];
        string signature = Convert.ToBase64String(
            key.SignData(program, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        Assert.True(Updater.Verify(program, signature, publicKey));
        Assert.False(Updater.Verify([1, 2, 3, 4, 6], signature, publicKey)); // a changed file
        Assert.False(Updater.Verify(program, signature, Updater.PublicKey)); // signed by another key
        Assert.False(Updater.Verify(program, "not a signature", publicKey));
    }

    [Fact]
    public void The_public_key_of_the_releases_can_be_read() =>
        Assert.False(Updater.Verify([0], Convert.ToBase64String(new byte[64]), Updater.PublicKey));
}
