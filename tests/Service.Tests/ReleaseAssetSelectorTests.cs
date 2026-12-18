using System.Collections.Generic;
using PluginManager.Service.Catalog;
using PluginManager.Service.GitHub;
using Xunit;

namespace PluginManager.Service.Tests;

public class ReleaseAssetSelectorTests
{
    private static readonly CatalogEntry Entry = new() { PackageId = "ReportBuilder" };

    private static ReleaseAssetSelector.Asset Asset(string name) => new(name, 100, $"https://github.com/o/r/releases/download/v1/{name}", null);

    [Fact]
    public void Select_PrefersPackageNamedAsset_AndTakesVersionFromFileName()
    {
        var selection = ReleaseAssetSelector.Select(Entry, "v9.9.9", new List<ReleaseAssetSelector.Asset>
        {
            Asset("Other.2.0.0.nupkg"),
            Asset("ReportBuilder.1.0.37.nupkg"),
            Asset("ReportBuilder.1.0.37.snupkg"),
        });

        Assert.NotNull(selection);
        Assert.Equal("ReportBuilder.1.0.37.nupkg", selection!.Asset.Name);
        Assert.Equal("1.0.37", selection.Version);
    }

    [Fact]
    public void Select_FallsBackToOnlyNupkg_AndTagVersion()
    {
        var selection = ReleaseAssetSelector.Select(Entry, "v2.1.0", new List<ReleaseAssetSelector.Asset> { Asset("plugin.nupkg"), Asset("source.zip") });

        Assert.Equal("plugin.nupkg", selection!.Asset.Name);
        Assert.Equal("2.1.0", selection.Version);
    }

    [Fact]
    public void Select_ReturnsNull_WhenAmbiguousOrMissing()
    {
        Assert.Null(ReleaseAssetSelector.Select(Entry, "v1", new List<ReleaseAssetSelector.Asset> { Asset("a.nupkg"), Asset("b.nupkg") }));
        Assert.Null(ReleaseAssetSelector.Select(Entry, "v1", new List<ReleaseAssetSelector.Asset> { Asset("source.zip") }));
        Assert.Null(ReleaseAssetSelector.Select(Entry, "nightly", new List<ReleaseAssetSelector.Asset> { Asset("plugin.nupkg") }));
    }

    [Fact]
    public void Select_UsesAssetPattern()
    {
        var entry = new CatalogEntry { PackageId = "ReportBuilder", AssetPattern = "*-signed.nupkg" };
        var selection = ReleaseAssetSelector.Select(entry, "v1.2.0", new List<ReleaseAssetSelector.Asset>
        {
            Asset("ReportBuilder.1.2.0.nupkg"),
            Asset("ReportBuilder-signed.nupkg"),
        });

        Assert.Equal("ReportBuilder-signed.nupkg", selection!.Asset.Name);
        Assert.Equal("1.2.0", selection.Version);
    }

    [Theory]
    [InlineData("sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("sha1:abc", null)]
    [InlineData("sha256:xyz", null)]
    [InlineData(null, null)]
    public void Sha256FromDigest(string? digest, string? expected) => Assert.Equal(expected, ReleaseAssetSelector.Sha256FromDigest(digest));
}
