using System;
using System.Linq;
using PluginManager.Service.Catalog;
using Xunit;

namespace PluginManager.Service.Tests;

public class CatalogParserTests
{
    private const string ValidEntry = """
        { "pluginId": "435DE793-E6F9-49A0-874A-8D8F11F3B3E1", "packageId": "PluginManager", "name": "Plugin Manager",
          "description": "d", "author": "a", "repository": "VeeamHub/veeam-custom-plugins", "serviceHttpPort": 34051,
          "tags": ["admin", "admin", " "] }
        """;

    [Fact]
    public void Parse_NormalizesPluginIdAndTags()
    {
        var result = CatalogParser.Parse($$"""{ "schemaVersion": 1, "plugins": [ {{ValidEntry}} ] }""");

        var entry = Assert.Single(result.Entries);
        Assert.Equal("435de793e6f949a0874a8d8f11f3b3e1", entry.PluginId);
        Assert.Equal(new[] { "admin" }, entry.Tags);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("\"pluginId\": \"not-an-id\"", "pluginId")]
    [InlineData("\"packageId\": \"VeeamSomething\"", "must not start with 'Veeam'")]
    [InlineData("\"repository\": \"https://github.com/a/b\"", "owner/name")]
    [InlineData("\"homepage\": \"http://example.com\"", "https")]
    [InlineData("\"minVspcVersion\": \"nine\"", "minVspcVersion")]
    [InlineData("\"serviceHttpPort\": null", "serviceHttpPort")]
    [InlineData("\"serviceHttpPort\": 0", "serviceHttpPort")]
    [InlineData("\"serviceHttpPort\": 65536", "serviceHttpPort")]
    public void Parse_SkipsInvalidEntriesWithWarning(string overrideProperty, string expectedWarning)
    {
        var bad = $$"""
            { "pluginId": "a1022f7c296c4a2d8a17835022125846", "packageId": "ReportBuilder", "name": "Bad",
              "description": "d", "author": "a", "repository": "o/r", "serviceHttpPort": 33261, {{overrideProperty}} }
            """;
        // Later duplicate keys win in System.Text.Json, so the override replaces the valid value.
        var result = CatalogParser.Parse($$"""{ "schemaVersion": 1, "plugins": [ {{ValidEntry}}, {{bad}} ] }""");

        Assert.Single(result.Entries);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("'Bad'", warning);
        Assert.Contains(expectedWarning, warning);
    }

    [Fact]
    public void Parse_SkipsDuplicatePluginIds()
    {
        var result = CatalogParser.Parse($$"""{ "schemaVersion": 1, "plugins": [ {{ValidEntry}}, {{ValidEntry.Replace("PluginManager\"", "Other\"")}} ] }""");

        Assert.Single(result.Entries);
        Assert.Contains("more than once", Assert.Single(result.Warnings));
    }

    [Fact]
    public void Parse_WarnsAboutPluginsSharingAPort()
    {
        var other = """
            { "pluginId": "a1022f7c296c4a2d8a17835022125846", "packageId": "ReportBuilder", "name": "Report Builder",
              "description": "d", "author": "a", "repository": "o/r", "serviceHttpPort": 34051 }
            """;
        var result = CatalogParser.Parse($$"""{ "schemaVersion": 1, "plugins": [ {{ValidEntry}}, {{other}} ] }""");

        Assert.Equal(2, result.Entries.Count);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("'Report Builder' uses port 34051, as 'Plugin Manager' does", warning);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 2, "plugins": [] }""", "schema version 2")]
    [InlineData("""{ "schemaVersion": 1 }""", "no 'plugins'")]
    [InlineData("""not json""", "valid JSON")]
    public void Parse_RejectsUnreadableCatalogs(string json, string expected)
    {
        var ex = Assert.Throws<FormatException>(() => CatalogParser.Parse(json));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void PublishedCatalog_IsValid()
    {
        var result = CatalogParser.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "catalog", "plugins.json")));

        Assert.Empty(result.Warnings);
        Assert.Contains(result.Entries, e => e.PackageId == "PluginManager");
        Assert.All(result.Entries, e => Assert.Equal(e.PluginId, CatalogParser.NormalizePluginId(e.PluginId)));
    }

    [Fact]
    public void BuiltInCatalog_ListsOnlyPluginManager()
    {
        // Embedded in the service as the fallback when the published catalog can't be read.
        var result = CatalogParser.Parse(CatalogService.ReadEmbeddedCatalog());

        Assert.Empty(result.Warnings);
        Assert.Equal("PluginManager", Assert.Single(result.Entries).PackageId);
    }

    [Fact]
    public void BothCatalogs_ListThisPluginWithItsManifestId()
    {
        var manifest = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(RepositoryRoot(), "content", "any", "any", "plugin.manifest.xml"));
        var manifestId = CatalogParser.NormalizePluginId(manifest.Root!.Element("pluginId")!.Value);

        var builtIn = CatalogParser.Parse(CatalogService.ReadEmbeddedCatalog()).Entries.Single(e => e.PackageId == "PluginManager");
        var published = CatalogParser.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "catalog", "plugins.json")))
            .Entries.Single(e => e.PackageId == "PluginManager");
        Assert.Equal(manifestId, builtIn.PluginId);
        Assert.Equal(int.Parse(manifest.Root!.Element("serviceHttpPort")!.Value), builtIn.ServiceHttpPort);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(published), System.Text.Json.JsonSerializer.Serialize(builtIn));
    }

    private static string RepositoryRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "PluginManager.nuspec")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
