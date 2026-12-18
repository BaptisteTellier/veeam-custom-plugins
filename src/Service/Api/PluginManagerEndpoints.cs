using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using PluginManager.Service.Catalog;
using PluginManager.Service.Manifest;
using PluginManager.Service.Packages;
using PluginManager.Service.Settings;

namespace PluginManager.Service.Api;

public static class PluginManagerEndpoints
{
    public sealed record AboutResult(string PluginId, string PackageId, string Name, string Version);

    public sealed record SettingsResult(
        string CatalogUrl,
        string? CatalogUrlOverride,
        string DefaultCatalogUrl,
        bool IncludePrereleases,
        bool GitHubTokenSet);

    public sealed record SettingsInput(
        string? CatalogUrl,
        bool IncludePrereleases,
        string? GitHubToken,
        bool ClearGitHubToken);

    public sealed record PackageResult(string FileName, string PackageId, string Version, string PluginId, string Sha256, long Size, string Content);

    public sealed record AuditInput(string Action, string? PluginId, string? Name, string? Version, string? FromVersion, bool Succeeded, string? Message);

    public static IEndpointRouteBuilder MapPluginManagerApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").AddEndpointFilter<PortalAdministratorFilter>();

        api.MapGet("/about", (PluginManifestService manifest) => ApiResults.Data(new AboutResult(
            manifest.PluginId.ToString("N"), manifest.Current.PackageId, manifest.Current.Name, manifest.Current.Version)));

        api.MapGet("/catalog", async (CatalogService catalog, CancellationToken ct) =>
            ApiResults.Data(await catalog.GetAsync(refresh: false, ct)));

        api.MapPost("/catalog/refresh", async (CatalogService catalog, CancellationToken ct) =>
            ApiResults.Data(await catalog.GetAsync(refresh: true, ct)));

        // The UI uploads these bytes to VSPC itself (as the signed-in administrator), so the package travels as JSON.
        api.MapGet("/catalog/{pluginId}/releases/{version}/package", async (
            string pluginId, string version, HttpContext http, PackageDownloader downloader, ILogger<PackageDownloader> logger, CancellationToken ct) =>
        {
            try
            {
                var package = await downloader.DownloadAsync(pluginId, version, ct);
                logger.LogInformation("{User} downloaded {File} for installation.", UserName(http), package.FileName);
                return ApiResults.Data(new PackageResult(
                    package.FileName, package.PackageId, package.Version, package.PluginId, package.Sha256,
                    package.Content.LongLength, Convert.ToBase64String(package.Content)));
            }
            catch (PackageException ex)
            {
                return ApiResults.Error(ex.StatusCode, ex.Message);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException
                                           || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                logger.LogWarning(ex, "Download of {PluginId} {Version} failed.", pluginId, version);
                return ApiResults.Error(StatusCodes.Status502BadGateway, $"The package couldn't be downloaded from GitHub: {ex.Message}");
            }
        });

        api.MapGet("/settings", async (PluginSettingsStore store, CatalogService catalog, Microsoft.Extensions.Options.IOptions<PluginManagerOptions> options, CancellationToken ct) =>
            ApiResults.Data(ToResult(await store.GetAsync(ct), store, catalog, options.Value)));

        api.MapPut("/settings", async (
            SettingsInput input, HttpContext http, PluginSettingsStore store, CatalogService catalog,
            Microsoft.Extensions.Options.IOptions<PluginManagerOptions> options, ILogger<PluginSettingsStore> logger, CancellationToken ct) =>
        {
            var catalogUrl = string.IsNullOrWhiteSpace(input.CatalogUrl) ? null : input.CatalogUrl.Trim();
            if (catalogUrl != null && !IsValidCatalogLocation(catalogUrl))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "The catalog location must be an https URL or a full path to a file on one of the plugin host's own drives (not a network share).");
            }
            if (input.GitHubToken is { Length: > 255 })
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "The GitHub token is too long.");
            }

            var settings = await store.GetAsync(ct);
            settings.CatalogUrl = string.Equals(catalogUrl, options.Value.CatalogUrl, StringComparison.Ordinal) ? null : catalogUrl;
            settings.IncludePrereleases = input.IncludePrereleases;
            if (input.ClearGitHubToken)
            {
                settings.GitHubTokenProtected = null;
            }
            else if (!string.IsNullOrWhiteSpace(input.GitHubToken))
            {
                settings.GitHubTokenProtected = store.Protect(input.GitHubToken.Trim());
            }

            await store.SaveAsync(settings, ct);
            catalog.Invalidate();
            logger.LogInformation("{User} saved settings: catalog {Catalog}, pre-releases {Prereleases}, GitHub token {Token}.",
                UserName(http), catalog.ResolveCatalogUrl(settings), settings.IncludePrereleases,
                settings.GitHubTokenProtected != null ? "set" : "not set");
            return ApiResults.Data(ToResult(settings, store, catalog, options.Value));
        });

        // Install, update and removal happen in the browser against VSPC; the UI reports each one so the plugin log records who did what.
        api.MapPost("/audit", (AuditInput input, HttpContext http, ILogger<AuditInput> logger) =>
        {
            logger.LogInformation("{User}: {Action} {Name} ({PluginId}) {FromVersion}{Version}: {Result}{Message}",
                UserName(http),
                Clean(input.Action, 32),
                Clean(input.Name, 100),
                Clean(input.PluginId, 40),
                input.FromVersion != null ? Clean(input.FromVersion, 40) + " → " : string.Empty,
                Clean(input.Version, 40),
                input.Succeeded ? "succeeded" : "failed",
                input.Message != null ? " - " + Clean(input.Message, 1000) : string.Empty);
            return ApiResults.Data(new { logged = true });
        });

        return app;
    }

    private static SettingsResult ToResult(PluginSettings settings, PluginSettingsStore store, CatalogService catalog, PluginManagerOptions options) =>
        new(catalog.ResolveCatalogUrl(settings),
            settings.CatalogUrl,
            options.CatalogUrl,
            settings.IncludePrereleases,
            store.UnprotectToken(settings) != null);

    public static bool IsValidCatalogLocation(string value) => CatalogLocation.Classify(value) != CatalogLocation.Kind.Invalid;

    private static string UserName(HttpContext http) =>
        http.Items[PortalAdministratorFilter.UserNameItemKey] as string
        ?? http.Items[PortalAdministratorFilter.UserUidItemKey] as string
        ?? "Unknown user";

    // Values come from the browser; strip line breaks and cap their length before logging.
    private static string Clean(string? value, int max)
    {
        var cleaned = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        return cleaned.Length > max ? cleaned[..max] : cleaned;
    }
}
