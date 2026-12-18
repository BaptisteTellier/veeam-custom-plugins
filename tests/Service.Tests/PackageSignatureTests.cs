using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PluginManager.Service.Catalog;
using PluginManager.Service.Packages;
using Xunit;

namespace PluginManager.Service.Tests;

public class PackageSignatureTests
{
    // SHA-256 fingerprints of the throwaway certificates that signed the fixtures.
    private const string FixtureSigner = "0E06BC3CC84F4088DA26654036EF98B4054C1DD828F4042F42FCFB31EF89E51B";
    private const string OtherSigner = "34A0CF76D6379DEAE8317B77F649BD29D1517FB6DC9966F7E752195DB4511D8B";

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task SignedPackage_ReportsItsSigner()
    {
        var signer = await PackageSignatureVerifier.VerifyAsync(Fixture("signed.nupkg"), CancellationToken.None);

        Assert.Equal(FixtureSigner, signer.CertificateSha256);
        Assert.Contains("Plugin Manager test signer", signer.Subject);
    }

    [Fact]
    public async Task UnsignedPackage_IsRefused()
    {
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => PackageSignatureVerifier.VerifyAsync(Fixture("unsigned.nupkg"), CancellationToken.None));
        Assert.Contains("isn't signed", ex.Message);
    }

    [Fact]
    public async Task PackageWithAByteChangedAfterSigning_IsRefused()
    {
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => PackageSignatureVerifier.VerifyAsync(Fixture("byte-changed.nupkg"), CancellationToken.None));
        Assert.Contains("changed after it was signed", ex.Message);
    }

    [Fact]
    public async Task PackageRepackedAfterSigning_IsRefused()
    {
        // A file was replaced and the zip rewritten around the old signature.
        await Assert.ThrowsAsync<InvalidDataException>(() => PackageSignatureVerifier.VerifyAsync(Fixture("tampered.nupkg"), CancellationToken.None));
    }

    [Fact]
    public void Signer_MustBeListedInTheCatalog()
    {
        var signer = new PackageSigner(OtherSigner, "CN=Someone else");

        Assert.Null(PackageDownloader.VerifySigner(Plugin(new[] { FixtureSigner, OtherSigner }), signer));
        Assert.Contains("certificate the catalog doesn't list", PackageDownloader.VerifySigner(Plugin(new[] { FixtureSigner }), signer));
        Assert.Contains("doesn't list the certificates", PackageDownloader.VerifySigner(Plugin(null), signer));
    }

    [Theory]
    [InlineData("0e:06:bc:3c:c8:4f:40:88:da:26:65:40:36:ef:98:b4:05:4c:1d:d8:28:f4:04:2f:42:fc:fb:31:ef:89:e5:1b", FixtureSigner)]
    [InlineData("0E06BC3CC84F4088DA26654036EF98B4054C1DD828F4042F42FCFB31EF89E51B", FixtureSigner)]
    [InlineData("0E06BC3C", null)]
    [InlineData("ZZ06BC3CC84F4088DA26654036EF98B4054C1DD828F4042F42FCFB31EF89E51B", null)]
    public void Fingerprints_AreNormalized(string value, string? expected) =>
        Assert.Equal(expected, PackageSignatureVerifier.NormalizeFingerprint(value));

    [Fact]
    public void Catalog_NormalizesAndValidatesSigningCertificates()
    {
        const string template = """
            { "schemaVersion": 1, "plugins": [ { "pluginId": "0123456789abcdef0123456789abcdef", "packageId": "FixturePlugin",
              "name": "Fixture", "description": "d", "author": "a", "repository": "owner/repo", "serviceHttpPort": 45678,
              "signingCertificates": CERTS } ] }
            """;

        var good = CatalogParser.Parse(template.Replace("CERTS", "[\"0e:06:bc:3c:c8:4f:40:88:da:26:65:40:36:ef:98:b4:05:4c:1d:d8:28:f4:04:2f:42:fc:fb:31:ef:89:e5:1b\"]"));
        Assert.Equal(new[] { FixtureSigner }, good.Entries[0].SigningCertificates);

        var bad = CatalogParser.Parse(template.Replace("CERTS", "[\"not-a-fingerprint\"]"));
        Assert.Empty(bad.Entries);
        Assert.Contains(bad.Warnings, w => w.Contains("signingCertificates"));

        var empty = CatalogParser.Parse(template.Replace("CERTS", "[]"));
        Assert.Empty(empty.Entries);
    }

    private static CatalogPlugin Plugin(IReadOnlyList<string>? certificates) => new(
        "0123456789abcdef0123456789abcdef", "FixturePlugin", "Fixture", "d", "a", "owner/repo", "https://github.com/owner/repo",
        null, null, 45678, Array.Empty<string>(), "1.0.0", Array.Empty<PluginRelease>(), null, certificates);
}
