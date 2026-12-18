using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PluginManager.Service.GitHub;
using PluginManager.Service.Settings;

namespace PluginManager.Service.Catalog;

/// <summary>
/// Reads the plugin catalog (from GitHub, a URL or a local file) and each plugin's GitHub releases, and caches both.
/// If the catalog can't be read, the copy built into this version of Plugin Manager is used instead.
/// </summary>
public sealed class CatalogService
{
    public const string EmbeddedCatalogResource = "PluginManager.Service.builtin.json";
    private const string CatalogCacheKey = "catalog";
    private const int MaxCatalogBytes = 1024 * 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GitHubReleaseClient _gitHub;
    private readonly PluginSettingsStore _settingsStore;
    private readonly IMemoryCache _cache;
    private readonly PluginManagerOptions _options;
    private readonly ILogger<CatalogService> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public CatalogService(
        IHttpClientFactory httpClientFactory,
        GitHubReleaseClient gitHub,
        PluginSettingsStore settingsStore,
        IMemoryCache cache,
        IOptions<PluginManagerOptions> options,
        ILogger<CatalogService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _gitHub = gitHub;
        _settingsStore = settingsStore;
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    private TimeSpan CacheDuration => TimeSpan.FromMinutes(Math.Max(1, _options.CacheMinutes));

    public async Task<CatalogView> GetAsync(bool refresh, CancellationToken ct)
    {
        if (!refresh && _cache.TryGetValue(CatalogCacheKey, out CatalogView? cached) && cached != null)
        {
            return cached;
        }

        await _refreshLock.WaitAsync(ct);
        try
        {
            if (!refresh && _cache.TryGetValue(CatalogCacheKey, out cached) && cached != null)
            {
                return cached;
            }

            var view = await LoadAsync(ct);
            _cache.Set(CatalogCacheKey, view, CacheDuration);
            return view;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Forgets the cached catalog, for example after the settings that decide it changed.</summary>
    public void Invalidate() => _cache.Remove(CatalogCacheKey);

    /// <summary>The catalog plugin and the release with this version, read from the cached catalog when possible.</summary>
    public async Task<(CatalogPlugin Plugin, PluginRelease Release)?> FindReleaseAsync(string pluginId, string version, CancellationToken ct)
    {
        var id = CatalogParser.NormalizePluginId(pluginId);
        if (id == null)
        {
            return null;
        }

        foreach (var refresh in new[] { false, true })
        {
            var view = await GetAsync(refresh, ct);
            var plugin = view.Plugins.FirstOrDefault(p => p.PluginId == id);
            var release = plugin?.Releases.FirstOrDefault(r => PluginVersion.AreEqual(r.Version, version));
            if (plugin != null && release != null)
            {
                return (plugin, release);
            }
        }
        return null;
    }

    public string ResolveCatalogUrl(PluginSettings settings) =>
        string.IsNullOrWhiteSpace(settings.CatalogUrl) ? _options.CatalogUrl : settings.CatalogUrl.Trim();

    private async Task<CatalogView> LoadAsync(CancellationToken ct)
    {
        var settings = await _settingsStore.GetAsync(ct);
        var token = _settingsStore.UnprotectToken(settings);
        var source = ResolveCatalogUrl(settings);
        var warnings = new List<string>();
        var fromFallback = false;

        CatalogParser.Result parsed;
        try
        {
            parsed = CatalogParser.Parse(await ReadCatalogTextAsync(source, token, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Unable to read the plugin catalog from '{Source}'; using the built-in catalog.", source);
            warnings.Add(DescribeReadFailure(source, ex));
            parsed = CatalogParser.Parse(ReadEmbeddedCatalog());
            fromFallback = true;
        }
        warnings.AddRange(parsed.Warnings);
        foreach (var warning in parsed.Warnings)
        {
            _logger.LogWarning("{Warning}", warning);
        }

        // A few plugins at a time keeps well inside GitHub's secondary rate limits.
        using var throttle = new SemaphoreSlim(4);
        var plugins = await Task.WhenAll(parsed.Entries.Select(async entry =>
        {
            await throttle.WaitAsync(ct);
            try
            {
                return await LoadPluginAsync(entry, settings.IncludePrereleases, token, ct);
            }
            finally
            {
                throttle.Release();
            }
        }));

        return new CatalogView(source, fromFallback, DateTimeOffset.UtcNow, warnings, plugins.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    private async Task<CatalogPlugin> LoadPluginAsync(CatalogEntry entry, bool includePrereleases, string? token, CancellationToken ct)
    {
        IReadOnlyList<PluginRelease> releases = Array.Empty<PluginRelease>();
        string? error = null;
        try
        {
            releases = await _gitHub.GetReleasesAsync(entry, includePrereleases, token, ct);
            if (releases.Count == 0)
            {
                error = includePrereleases
                    ? "The repository has no release with a .nupkg package attached."
                    : "The repository has no release with a .nupkg package attached. Pre-releases are hidden; they can be shown on the Settings page.";
            }
        }
        catch (Exception ex) when (ex is GitHubException or HttpRequestException or System.Text.Json.JsonException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogWarning("Unable to read releases of {Repository}: {Message}", entry.Repository, ex.Message);
            error = ex is TaskCanceledException ? "GitHub didn't answer in time." : ex.Message;
        }

        return new CatalogPlugin(
            entry.PluginId,
            entry.PackageId,
            entry.Name,
            entry.Description,
            entry.Author,
            entry.Repository,
            $"https://github.com/{entry.Repository}",
            entry.Homepage,
            entry.MinVspcVersion,
            entry.ServiceHttpPort!.Value,
            entry.Tags,
            releases.FirstOrDefault()?.Version,
            releases,
            error,
            entry.SigningCertificates);
    }

    private async Task<string> ReadCatalogTextAsync(string source, string? token, CancellationToken ct)
    {
        // Checked here too, not only when the setting is saved: the location may also come from appsettings.json.
        var kind = CatalogLocation.Classify(source);
        if (kind == CatalogLocation.Kind.Invalid)
        {
            throw new InvalidOperationException("the catalog location must be an https URL or a full path to a file on one of this server's own drives");
        }
        if (kind == CatalogLocation.Kind.Https)
        {
            var uri = new Uri(source.Trim());
            var client = _httpClientFactory.CreateClient(GitHubReleaseClient.HttpClientName);
            using var request = CreateCatalogRequest(uri, token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                var hint = response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized
                           && IsGitHubRawHost(uri)
                    ? request.Headers.Authorization == null
                        ? "If the repository is private, save a GitHub token that can read it on the Settings page."
                        : "Check the URL, and that the GitHub token on the Settings page can read the repository."
                    : null;
                throw new CatalogReadException($"the server returned {(int)response.StatusCode} {response.ReasonPhrase}", hint);
            }
            if (response.Content.Headers.ContentLength > MaxCatalogBytes)
            {
                throw new InvalidOperationException("the catalog is larger than 1 MB");
            }
            return await response.Content.ReadAsStringAsync(ct);
        }

        // A file on this server, for servers without internet access to GitHub's raw content.
        var path = Uri.TryCreate(source.Trim(), UriKind.Absolute, out var fileUri) && fileUri.IsFile ? fileUri.LocalPath : source.Trim();
        if (new FileInfo(path).Length > MaxCatalogBytes)
        {
            throw new InvalidOperationException("the catalog is larger than 1 MB");
        }
        return await File.ReadAllTextAsync(path, ct);
    }

    /// <summary>
    /// The warning shown when the catalog can't be read: what failed, then on its own line what to check, if known.
    /// The page footer names the built-in catalog as the source, so the warning doesn't repeat it.
    /// </summary>
    internal static string DescribeReadFailure(string source, Exception ex)
    {
        var message = $"The catalog at {source} couldn't be read ({ex.Message.TrimEnd('.')}).";
        return ex is CatalogReadException { Hint: { } hint } ? $"{message}\n{hint}" : message;
    }

    /// <summary>A catalog read failure, with a hint for the administrator when one is known.</summary>
    internal sealed class CatalogReadException : InvalidOperationException
    {
        public string? Hint { get; }

        public CatalogReadException(string message, string? hint) : base(message)
        {
            Hint = hint;
        }
    }

    /// <summary>
    /// The request for a catalog URL. The GitHub token goes only to raw.githubusercontent.com, where it lets Plugin
    /// Manager read a catalog in a private repository; other hosts never see it. HttpClient drops it on redirects.
    /// </summary>
    internal static HttpRequestMessage CreateCatalogRequest(Uri uri, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(GitHubReleaseClient.UserAgent);
        if (!string.IsNullOrWhiteSpace(token) && IsGitHubRawHost(uri))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("token", token);
        }
        return request;
    }

    private static bool IsGitHubRawHost(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    public static string ReadEmbeddedCatalog()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedCatalogResource)
                           ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedCatalogResource}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
