using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using PluginManager.Service.Catalog;
using PluginManager.Service.Packages;
using Xunit;

namespace PluginManager.Service.Tests;

public class PackageVerificationTests
{
    private const string PluginId = "a1022f7c296c4a2d8a17835022125846";

    private static readonly CatalogPlugin Plugin = new(
        PluginId, "ReportBuilder", "Report Builder", "d", "a", "o/r", "https://github.com/o/r", null, null, 33261,
        Array.Empty<string>(), "1.0.37", Array.Empty<PluginRelease>(), null);

    private static readonly PluginRelease Release = new(
        "1.0.37", "v1.0.37", null, null, false, null, null, "ReportBuilder.1.0.37.nupkg", 1, "https://github.com/o/r/x", null);

    private static byte[] Package(string id = "ReportBuilder", string version = "1.0.37", string? pluginId = PluginId, bool signed = true, string? port = "33261")
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, $"{id}.nuspec", $"""
                <?xml version="1.0"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata><id>{id}</id><version>{version}</version></metadata>
                </package>
                """);
            if (pluginId != null)
            {
                Write(zip, PackageInspector.ManifestPath, $"<plugin manifestVersion=\"1\"><pluginId>{pluginId}</pluginId><pluginName>Report Builder</pluginName>"
                    + (port != null ? $"<serviceHttpPort>{port}</serviceHttpPort>" : string.Empty) + "</plugin>");
            }
            if (signed)
            {
                Write(zip, PackageInspector.SignaturePath, "signature");
            }
        }
        return buffer.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }

    [Fact]
    public void Inspect_ReadsNuspecManifestAndSignature()
    {
        var info = PackageInspector.Inspect(Package(pluginId: "A1022F7C-296C-4A2D-8A17-835022125846"));

        Assert.Equal("ReportBuilder", info.PackageId);
        Assert.Equal("1.0.37", info.Version);
        Assert.Equal(PluginId, info.PluginId);
        Assert.Equal("Report Builder", info.PluginName);
        Assert.True(info.IsSigned);
        Assert.Equal(33261, info.ServiceHttpPort);
        Assert.Null(PackageDownloader.Verify(Plugin, Release, info));
    }

    [Theory]
    [InlineData("33271", "uses port 33271, but the catalog lists port 33261")]
    [InlineData(null, "has no valid serviceHttpPort")]
    [InlineData("not-a-port", "has no valid serviceHttpPort")]
    [InlineData("70000", "has no valid serviceHttpPort")]
    public void Verify_RefusesPackageWhosePortDiffersFromCatalog(string? port, string expected)
    {
        var problem = PackageDownloader.Verify(Plugin, Release, PackageInspector.Inspect(Package(port: port)));
        Assert.NotNull(problem);
        Assert.Contains(expected, problem);
    }

    [Theory]
    [InlineData("Other", "1.0.37", PluginId, true, "package ID is Other")]
    [InlineData("ReportBuilder", "1.0.38", PluginId, true, "version is 1.0.38")]
    [InlineData("ReportBuilder", "1.0.37", null, true, "isn't a VSPC plugin")]
    [InlineData("ReportBuilder", "1.0.37", "435de793e6f949a0874a8d8f11f3b3e1", true, "plugin ID is 435de793")]
    [InlineData("ReportBuilder", "1.0.37", PluginId, false, "isn't signed")]
    public void Verify_RefusesPackagesThatDontMatchTheCatalog(string id, string version, string? pluginId, bool signed, string expected)
    {
        var problem = PackageDownloader.Verify(Plugin, Release, PackageInspector.Inspect(Package(id, version, pluginId, signed)));
        Assert.NotNull(problem);
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void Inspect_RejectsNonZip()
    {
        Assert.Throws<InvalidDataException>(() => PackageInspector.Inspect(Encoding.UTF8.GetBytes("<html>not found</html>")));
    }

    [Theory]
    [InlineData("https://github.com/o/r/releases/download/v1/a.nupkg", true)]
    [InlineData("https://objects.githubusercontent.com/x", true)]
    [InlineData("https://release-assets.githubusercontent.com/x", true)]
    [InlineData("https://githubusercontent.com/x", false)]
    [InlineData("https://evilgithubusercontent.com/x", false)]
    [InlineData("https://github.com.evil.example/x", false)]
    [InlineData("http://github.com/o/r", false)]
    public void IsAllowedHost(string url, bool expected) =>
        Assert.Equal(expected, PackageDownloader.IsAllowedHost(new Uri(url), new[] { "github.com", ".githubusercontent.com" }));
}
