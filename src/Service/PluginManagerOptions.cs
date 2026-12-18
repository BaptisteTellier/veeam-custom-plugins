using System;
using System.IO;

namespace PluginManager.Service;

public sealed class PluginManagerOptions
{
    public const string SectionName = "PluginManager";

    /// <summary>The folder in the data directory that holds the keys encrypting the GitHub token.</summary>
    public const string KeysFolderName = "keys";

    /// <summary>The catalog published in this project's GitHub repository.</summary>
    public const string DefaultCatalogUrl = "https://raw.githubusercontent.com/VeeamHub/veeam-custom-plugins/refs/heads/main/catalog/plugins.json";

    // PLUGIN_MANAGER_ROOT allows running outside Windows/ProgramData (e.g. local development).
    public static readonly string DefaultRootDirectory =
        Environment.GetEnvironmentVariable("PLUGIN_MANAGER_ROOT") is { Length: > 0 } root
            ? root
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VspcPluginManager");

    public string? DataDirectory { get; set; }

    /// <summary>Where the plugin catalog is read from when the Settings page names none: an https URL or a local file path.</summary>
    public string CatalogUrl { get; set; } = DefaultCatalogUrl;

    /// <summary>Base address of the GitHub REST API (GitHub Enterprise Server: https://host/api/v3).</summary>
    public string GitHubApiUrl { get; set; } = "https://api.github.com";

    /// <summary>How long the catalog and each plugin's release list are kept before GitHub is asked again.</summary>
    public int CacheMinutes { get; set; } = 15;

    /// <summary>How many of a plugin's most recent releases are offered.</summary>
    public int MaxReleasesPerPlugin { get; set; } = 20;

    /// <summary>Packages larger than this are refused.</summary>
    public int MaxPackageMegabytes { get; set; } = 200;

    /// <summary>
    /// Hosts a package may be downloaded from, including redirects. A leading dot also allows every subdomain.
    /// GitHub serves release assets from github.com and redirects to *.githubusercontent.com.
    /// </summary>
    public string[] AllowedDownloadHosts { get; set; } = { "github.com", ".githubusercontent.com" };

    /// <summary>
    /// How often installed plugins are compared with the catalog; a new update raises a notification for Portal
    /// Administrators in the VSPC web UI. 0 turns the check off.
    /// </summary>
    public int UpdateCheckIntervalHours { get; set; } = 12;

    /// <summary>
    /// Check each API call's VSPC sign-in with VSPC itself (GET /api/v3/users/me with the caller's bearer token) and
    /// that it belongs to the user named in X-User-Uid. Without this, any program on this server can call the API as
    /// any Portal Administrator. Turn it off only if VSPC doesn't pass the sign-in on to plugins.
    /// </summary>
    public bool RequireVspcSession { get; set; } = true;

    // Only honored when ASPNETCORE_ENVIRONMENT=Development; allows UI testing without a VSPC server.
    public bool DisableAuthorizationInDevelopment { get; set; }

    /// <summary>Extra remote IP addresses allowed to call /api endpoints, besides this machine's own addresses.</summary>
    public string[] AllowedRemoteAddresses { get; set; } = Array.Empty<string>();

    public string ResolveDataDirectory() =>
        string.IsNullOrWhiteSpace(DataDirectory) ? Path.Combine(DefaultRootDirectory, "Data") : DataDirectory;
}
