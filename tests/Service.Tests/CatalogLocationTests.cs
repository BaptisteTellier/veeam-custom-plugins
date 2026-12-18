using PluginManager.Service.Catalog;
using Xunit;
using Kind = PluginManager.Service.Catalog.CatalogLocation.Kind;

namespace PluginManager.Service.Tests;

public class CatalogLocationTests
{
    [Theory]
    [InlineData("https://raw.githubusercontent.com/owner/repo/main/catalog/plugins.json", Kind.Https)]
    [InlineData(@"C:\Catalog\plugins.json", Kind.LocalFile)]
    [InlineData("C:/Catalog/plugins.json", Kind.LocalFile)]
    [InlineData("file:///C:/Catalog/plugins.json", Kind.LocalFile)]
    [InlineData(@"Z:\plugins.json", Kind.Invalid)]                      // a mapped network drive
    [InlineData(@"\\attacker\share\plugins.json", Kind.Invalid)]        // UNC: Windows would sign in to the host
    [InlineData("//attacker/share/plugins.json", Kind.Invalid)]
    [InlineData(@"\\?\UNC\attacker\share\plugins.json", Kind.Invalid)]
    [InlineData(@"\\.\C:\plugins.json", Kind.Invalid)]
    [InlineData("file://attacker/share/plugins.json", Kind.Invalid)]
    [InlineData("http://localhost:8080/plugins.json", Kind.Invalid)]     // plain http, even to this server
    [InlineData("http://127.0.0.1/plugins.json", Kind.Invalid)]
    [InlineData("ftp://example.com/plugins.json", Kind.Invalid)]
    [InlineData(@"Catalog\plugins.json", Kind.Invalid)]                 // relative
    [InlineData("", Kind.Invalid)]
    public void OnWindows(string location, Kind expected) =>
        Assert.Equal(expected, CatalogLocation.Classify(location, windows: true, isNetworkDrive: root => root.StartsWith('Z')));

    [Theory]
    [InlineData("/srv/catalog/plugins.json", Kind.LocalFile)]
    [InlineData("file:///srv/catalog/plugins.json", Kind.LocalFile)]
    [InlineData("//attacker/share/plugins.json", Kind.Invalid)]
    [InlineData("catalog/plugins.json", Kind.Invalid)]
    [InlineData("https://example.com/plugins.json", Kind.Https)]
    public void Elsewhere(string location, Kind expected) =>
        Assert.Equal(expected, CatalogLocation.Classify(location, windows: false, isNetworkDrive: _ => false));
}
