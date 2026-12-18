using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using PluginManager.Service.Packages;

namespace PluginManager.Service.Catalog;

/// <summary>Reads catalog/plugins.json. Invalid entries are left out and described in the warnings, so one bad entry doesn't hide the rest.</summary>
public static class CatalogParser
{
    public const int SupportedSchemaVersion = 1;

    private static readonly Regex RepositoryPattern = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex PackageIdPattern = new("^[A-Za-z0-9_.-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^[0-9]+(\.[0-9]+){0,3}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class Document
    {
        public int SchemaVersion { get; set; }
        public List<CatalogEntry?>? Plugins { get; set; }
    }

    public sealed record Result(IReadOnlyList<CatalogEntry> Entries, IReadOnlyList<string> Warnings);

    /// <exception cref="FormatException">The text isn't a catalog this version can read.</exception>
    public static Result Parse(string json)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The catalog isn't valid JSON: {ex.Message}", ex);
        }

        if (document?.Plugins == null)
        {
            throw new FormatException("The catalog has no 'plugins' list.");
        }
        if (document.SchemaVersion != SupportedSchemaVersion)
        {
            throw new FormatException(
                $"The catalog uses schema version {document.SchemaVersion}; this Plugin Manager reads version {SupportedSchemaVersion}. Update Plugin Manager.");
        }

        var warnings = new List<string>();
        var entries = new List<CatalogEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var portOwners = new Dictionary<int, string>();

        for (var i = 0; i < document.Plugins.Count; i++)
        {
            var entry = document.Plugins[i];
            var label = entry?.Name is { Length: > 0 } name ? $"'{name}'" : $"#{i + 1}";
            var problem = entry == null ? "it is empty" : Validate(entry);
            if (problem == null)
            {
                entry!.PluginId = NormalizePluginId(entry.PluginId)!;
                if (!seenIds.Add(entry.PluginId))
                {
                    problem = $"plugin ID {entry.PluginId} is listed more than once";
                }
                else if (!seenPackages.Add(entry.PackageId))
                {
                    problem = $"package ID {entry.PackageId} is listed more than once";
                }
            }

            if (problem != null)
            {
                warnings.Add($"Catalog entry {label} was skipped: {problem}.");
                continue;
            }

            // Both entries stay listed; installing the second while the first runs is refused at download time.
            if (portOwners.TryGetValue(entry!.ServiceHttpPort!.Value, out var portOwner))
            {
                warnings.Add($"Catalog entry {label} uses port {entry.ServiceHttpPort}, as '{portOwner}' does. VSPC can't run both; install only one of them.");
            }
            else
            {
                portOwners[entry.ServiceHttpPort.Value] = entry.Name;
            }

            entry.Tags = entry.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct().ToList() ?? new List<string>();
            entries.Add(entry);
        }

        return new Result(entries, warnings);
    }

    private static string? Validate(CatalogEntry entry)
    {
        if (NormalizePluginId(entry.PluginId) == null)
        {
            return "pluginId must be 32 hexadecimal digits";
        }
        if (string.IsNullOrWhiteSpace(entry.PackageId) || !PackageIdPattern.IsMatch(entry.PackageId))
        {
            return "packageId is missing or has characters a NuGet package ID can't have";
        }
        // VSPC only accepts packages whose ID starts with "Veeam" if Veeam signed them.
        if (entry.PackageId.StartsWith("Veeam", StringComparison.OrdinalIgnoreCase))
        {
            return "packageId must not start with 'Veeam'";
        }
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            return "name is missing";
        }
        if (string.IsNullOrWhiteSpace(entry.Repository) || !RepositoryPattern.IsMatch(entry.Repository))
        {
            return "repository must be a GitHub repository as owner/name";
        }
        if (entry.ServiceHttpPort is not (>= 1 and <= 65535))
        {
            return "serviceHttpPort must be the plugin's port from plugin.manifest.xml (1-65535)";
        }
        if (entry.Homepage != null
            && (!Uri.TryCreate(entry.Homepage, UriKind.Absolute, out var homepage) || homepage.Scheme != Uri.UriSchemeHttps))
        {
            return "homepage must be an https URL";
        }
        if (entry.MinVspcVersion != null && !VersionPattern.IsMatch(entry.MinVspcVersion))
        {
            return "minVspcVersion must look like 9.1";
        }
        if (entry.SigningCertificates != null)
        {
            var fingerprints = entry.SigningCertificates.Select(PackageSignatureVerifier.NormalizeFingerprint).ToList();
            if (fingerprints.Count is 0 or > 5 || fingerprints.Any(f => f == null))
            {
                return "signingCertificates must list 1 to 5 SHA-256 certificate fingerprints (64 hexadecimal digits each)";
            }
            entry.SigningCertificates = fingerprints.Distinct().ToList()!;
        }
        return null;
    }

    /// <summary>
    /// The manifest writes plugin IDs as 32 hex digits and the VSPC REST API as a dashed UUID; both are reduced to
    /// lowercase digits without dashes. Returns null if the value isn't a plugin ID.
    /// </summary>
    public static string? NormalizePluginId(string? value) =>
        Guid.TryParse(value?.Trim(), out var id) ? id.ToString("N") : null;
}
