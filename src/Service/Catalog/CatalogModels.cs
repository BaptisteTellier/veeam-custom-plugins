using System;
using System.Collections.Generic;

namespace PluginManager.Service.Catalog;

/// <summary>One plugin listed in catalog/plugins.json.</summary>
public sealed class CatalogEntry
{
    /// <summary>The manifest's pluginId: 32 lowercase hexadecimal digits, no dashes.</summary>
    public string PluginId { get; set; } = string.Empty;

    /// <summary>The NuGet package id from the plugin's .nuspec.</summary>
    public string PackageId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    /// <summary>GitHub repository as owner/name.</summary>
    public string Repository { get; set; } = string.Empty;

    /// <summary>The manifest's serviceHttpPort. Two plugins on one port can't both run in VSPC.</summary>
    public int? ServiceHttpPort { get; set; }

    public string? AssetPattern { get; set; }

    public string? Homepage { get; set; }

    public string? MinVspcVersion { get; set; }

    /// <summary>
    /// SHA-256 fingerprints of the certificates the plugin's packages may be signed with. A package signed with any
    /// other certificate isn't installed. Normalized to 64 uppercase hexadecimal digits.
    /// </summary>
    public List<string>? SigningCertificates { get; set; }

    public List<string> Tags { get; set; } = new();
}

/// <summary>A GitHub release of a catalog plugin that has an installable .nupkg asset.</summary>
public sealed record PluginRelease(
    string Version,
    string Tag,
    string? Name,
    DateTimeOffset? PublishedUtc,
    bool Prerelease,
    string? HtmlUrl,
    string? Notes,
    string AssetName,
    long AssetSize,
    string DownloadUrl,
    string? Sha256,
    string? ApiDownloadUrl = null);

/// <summary>A catalog plugin with its releases, as the UI shows it.</summary>
public sealed record CatalogPlugin(
    string PluginId,
    string PackageId,
    string Name,
    string Description,
    string Author,
    string Repository,
    string RepositoryUrl,
    string? Homepage,
    string? MinVspcVersion,
    int ServiceHttpPort,
    IReadOnlyList<string> Tags,
    string? LatestVersion,
    IReadOnlyList<PluginRelease> Releases,
    string? ReleasesError,
    IReadOnlyList<string>? SigningCertificates = null);

public sealed record CatalogView(
    string Source,
    bool FromFallback,
    DateTimeOffset FetchedUtc,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<CatalogPlugin> Plugins);
