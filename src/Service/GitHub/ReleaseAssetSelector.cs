using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PluginManager.Service.Catalog;

namespace PluginManager.Service.GitHub;

/// <summary>Picks the .nupkg a release installs and works out its version.</summary>
public static class ReleaseAssetSelector
{
    /// <param name="ApiUrl">The asset's GitHub API URL; with a token it downloads assets of private repositories.</param>
    public sealed record Asset(string Name, long Size, string DownloadUrl, string? Digest, string? ApiUrl = null);

    public sealed record Selection(Asset Asset, string Version);

    /// <summary>
    /// The asset is the one matching the catalog's assetPattern, else &lt;packageId&gt;.*.nupkg, else the only .nupkg.
    /// The version comes from the file name (&lt;packageId&gt;.&lt;version&gt;.nupkg, as dotnet pack names it), else from the tag.
    /// Returns null when the release has no asset to install or no usable version.
    /// </summary>
    public static Selection? Select(CatalogEntry entry, string tag, IReadOnlyList<Asset> assets)
    {
        var nupkgs = assets.Where(a => a.Name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)
                                       && !a.Name.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase)).ToList();
        Asset? asset;
        if (!string.IsNullOrWhiteSpace(entry.AssetPattern))
        {
            var pattern = WildcardToRegex(entry.AssetPattern);
            asset = nupkgs.FirstOrDefault(a => pattern.IsMatch(a.Name));
        }
        else
        {
            var prefix = entry.PackageId + ".";
            asset = nupkgs.FirstOrDefault(a => a.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                               && PluginVersion.TryParse(VersionFromFileName(entry.PackageId, a.Name), out _))
                    ?? (nupkgs.Count == 1 ? nupkgs[0] : null);
        }

        if (asset == null)
        {
            return null;
        }

        var version = VersionFromFileName(entry.PackageId, asset.Name);
        if (!PluginVersion.TryParse(version, out _))
        {
            version = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        }
        return PluginVersion.TryParse(version, out _) ? new Selection(asset, version!) : null;
    }

    /// <summary>"MyPlugin.1.2.3.nupkg" → "1.2.3"; null if the name doesn't start with the package ID.</summary>
    public static string? VersionFromFileName(string packageId, string fileName)
    {
        var prefix = packageId + ".";
        const string suffix = ".nupkg";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || fileName.Length <= prefix.Length + suffix.Length)
        {
            return null;
        }
        return fileName[prefix.Length..^suffix.Length];
    }

    /// <summary>GitHub reports asset digests as "sha256:&lt;hex&gt;"; returns the lowercase hex, or null for anything else.</summary>
    public static string? Sha256FromDigest(string? digest)
    {
        const string prefix = "sha256:";
        if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    private static Regex WildcardToRegex(string pattern) =>
        new("^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
