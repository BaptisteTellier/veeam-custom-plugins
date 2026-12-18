using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PluginManager.Service.Catalog;
using PluginManager.Service.GitHub;
using PluginManager.Service.Settings;

namespace PluginManager.Service.Packages;

public sealed record DownloadedPackage(string FileName, string PackageId, string Version, string PluginId, string Sha256, byte[] Content);

/// <summary>
/// Downloads a catalog plugin's release package and checks it is the package the catalog describes, before the UI hands
/// it to VSPC. VSPC itself still verifies the package signature on install.
/// </summary>
public sealed class PackageDownloader
{
    public const string HttpClientName = "package-download";
    private const int MaxRedirects = 5;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CatalogService _catalog;
    private readonly PluginManagerOptions _options;
    private readonly ILogger<PackageDownloader> _logger;
    private readonly PortUsage _ports;
    private readonly PluginSettingsStore _settings;

    public PackageDownloader(
        IHttpClientFactory httpClientFactory,
        CatalogService catalog,
        IOptions<PluginManagerOptions> options,
        ILogger<PackageDownloader> logger,
        PortUsage ports,
        PluginSettingsStore settings)
    {
        _settings = settings;
        _httpClientFactory = httpClientFactory;
        _catalog = catalog;
        _options = options.Value;
        _logger = logger;
        _ports = ports;
    }

    /// <exception cref="PackageException">The release doesn't exist, can't be downloaded or isn't the package the catalog describes.</exception>
    public async Task<DownloadedPackage> DownloadAsync(string pluginId, string version, CancellationToken ct)
    {
        var found = await _catalog.FindReleaseAsync(pluginId, version, ct)
                    ?? throw new PackageException(StatusCodes.NotFound, $"Version {version} of this plugin isn't in the catalog.");
        var (plugin, release) = found;

        var maxBytes = (long)Math.Max(1, _options.MaxPackageMegabytes) * 1024 * 1024;
        if (release.AssetSize > maxBytes)
        {
            throw new PackageException(StatusCodes.BadRequest, $"{release.AssetName} is larger than {_options.MaxPackageMegabytes} MB.");
        }

        // With a token, the asset is fetched through the GitHub API, which also serves assets of private repositories;
        // the browser download URL doesn't accept tokens.
        var token = _settings.UnprotectToken(await _settings.GetAsync(ct));
        var url = !string.IsNullOrWhiteSpace(token) && release.ApiDownloadUrl != null ? release.ApiDownloadUrl : release.DownloadUrl;
        _logger.LogInformation("Downloading {Asset} ({Version}) of {Plugin} from {Url}.", release.AssetName, release.Version, plugin.Name, url);
        var bytes = await DownloadBytesAsync(new Uri(url), maxBytes, token, ct);

        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (release.Sha256 != null && !string.Equals(release.Sha256, sha256, StringComparison.Ordinal))
        {
            throw new PackageException(StatusCodes.BadGateway,
                $"{release.AssetName} doesn't match the SHA-256 checksum GitHub published for it. The download may be damaged; try again.");
        }

        PackageInfo info;
        try
        {
            info = PackageInspector.Inspect(bytes);
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException(StatusCodes.BadGateway, $"{release.AssetName} can't be installed: {ex.Message}");
        }

        var problem = Verify(plugin, release, info);
        if (problem != null)
        {
            _logger.LogWarning("Refused {Asset} of {Plugin}: {Problem}", release.AssetName, plugin.Name, problem);
            throw new PackageException(StatusCodes.BadGateway, $"{release.AssetName} can't be installed: {problem}");
        }

        // Only the certificates the catalog names for this plugin may have signed it. Without this check, anyone able
        // to publish a release in the plugin's repository could sign a package with any certificate, and VSPC would
        // install it.
        PackageSigner signer;
        try
        {
            signer = await PackageSignatureVerifier.VerifyAsync(bytes, ct);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning("Refused {Asset} of {Plugin}: {Problem}", release.AssetName, plugin.Name, ex.Message);
            throw new PackageException(StatusCodes.BadGateway, $"{release.AssetName} can't be installed: {ex.Message}");
        }
        var signerProblem = VerifySigner(plugin, signer);
        if (signerProblem != null)
        {
            _logger.LogWarning("Refused {Asset} of {Plugin}: {Problem} Signer: {Subject}, SHA-256 {Fingerprint}.",
                release.AssetName, plugin.Name, signerProblem, signer.Subject, signer.CertificateSha256);
            throw new PackageException(StatusCodes.BadGateway, $"{release.AssetName} can't be installed: {signerProblem}");
        }

        var conflict = _ports.FindConflict(info.ServiceHttpPort!.Value, info.PackageId);
        if (conflict != null)
        {
            _logger.LogWarning("Refused {Asset} of {Plugin}: {Problem}", release.AssetName, plugin.Name, conflict);
            throw new PackageException(StatusCodes.Conflict, $"{plugin.Name} can't be installed: {conflict}");
        }

        _logger.LogInformation("Verified {Asset}: {PackageId} {Version}, SHA-256 {Sha256}{Checked}, signed by {Subject} (certificate SHA-256 {Fingerprint}).",
            release.AssetName, info.PackageId, info.Version, sha256, release.Sha256 != null ? " (matches GitHub)" : string.Empty,
            signer.Subject, signer.CertificateSha256);
        return new DownloadedPackage(release.AssetName, info.PackageId, info.Version, plugin.PluginId, sha256, bytes);
    }

    /// <summary>Why the package isn't the one the catalog lists, or null if it is.</summary>
    public static string? Verify(CatalogPlugin plugin, PluginRelease release, PackageInfo info)
    {
        if (!string.Equals(info.PackageId, plugin.PackageId, StringComparison.OrdinalIgnoreCase))
        {
            return $"its package ID is {info.PackageId}, but the catalog lists {plugin.PackageId}.";
        }
        if (!PluginVersion.AreEqual(info.Version, release.Version))
        {
            return $"its version is {info.Version}, but the release offers {release.Version}.";
        }
        if (info.PluginId == null)
        {
            return $"it has no {PackageInspector.ManifestPath} with a plugin ID, so it isn't a VSPC plugin.";
        }
        if (info.PluginId != plugin.PluginId)
        {
            return $"its plugin ID is {info.PluginId}, but the catalog lists {plugin.PluginId}.";
        }
        if (info.ServiceHttpPort == null)
        {
            return $"its {PackageInspector.ManifestPath} has no valid serviceHttpPort.";
        }
        if (info.ServiceHttpPort != plugin.ServiceHttpPort)
        {
            return $"it uses port {info.ServiceHttpPort}, but the catalog lists port {plugin.ServiceHttpPort}.";
        }
        if (!info.IsSigned)
        {
            return "it isn't signed, and VSPC only installs signed packages.";
        }
        return null;
    }

    /// <summary>Why the signer isn't one the catalog allows for this plugin, or null if it is.</summary>
    public static string? VerifySigner(CatalogPlugin plugin, PackageSigner signer)
    {
        if (plugin.SigningCertificates is not { Count: > 0 } allowed)
        {
            return "the catalog doesn't list the certificates its packages are signed with (signingCertificates), so its signer can't be checked.";
        }
        if (!allowed.Contains(signer.CertificateSha256, StringComparer.OrdinalIgnoreCase))
        {
            return $"it is signed with a certificate the catalog doesn't list for this plugin (SHA-256 {signer.CertificateSha256}).";
        }
        return null;
    }

    public bool IsAllowedHost(Uri uri) => IsAllowedHost(uri, _options.AllowedDownloadHosts) || IsGitHubApi(uri, _options.GitHubApiUrl);

    internal static bool IsGitHubApi(Uri uri, string gitHubApiUrl) =>
        Uri.TryCreate(gitHubApiUrl, UriKind.Absolute, out var api)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, api.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == api.Port;

    /// <summary>
    /// One hop of a package download. The token is sent only to the GitHub API; the storage host it redirects to
    /// gets a signed URL and must not receive the token.
    /// </summary>
    internal static HttpRequestMessage CreateDownloadRequest(Uri uri, string? token, string gitHubApiUrl)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(GitHubReleaseClient.UserAgent);
        request.Headers.Accept.ParseAdd("application/octet-stream");
        if (!string.IsNullOrWhiteSpace(token) && IsGitHubApi(uri, gitHubApiUrl))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }
        return request;
    }

    public static bool IsAllowedHost(Uri uri, string[] allowedHosts) =>
        uri.Scheme == Uri.UriSchemeHttps
        && allowedHosts.Any(allowed => allowed.StartsWith('.')
            ? uri.Host.EndsWith(allowed, StringComparison.OrdinalIgnoreCase) && uri.Host.Length > allowed.Length
            : string.Equals(uri.Host, allowed, StringComparison.OrdinalIgnoreCase));

    // Redirects are followed here rather than by HttpClient, so every hop is checked against the allowed hosts.
    private async Task<byte[]> DownloadBytesAsync(Uri uri, long maxBytes, string? token, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedHost(uri))
            {
                throw new PackageException(StatusCodes.BadGateway,
                    $"The package download went to {uri.Host}, which isn't an allowed download host (PluginManager:AllowedDownloadHosts).");
            }

            using var request = CreateDownloadRequest(uri, token, _options.GitHubApiUrl);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location
                               ?? throw new PackageException(StatusCodes.BadGateway, "GitHub redirected the download without a location.");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var hint = request.Headers.Authorization != null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized
                    ? " Check that the GitHub token on the Settings page can read the plugin's repository."
                    : response.StatusCode == HttpStatusCode.NotFound && token == null
                        ? " If the plugin's repository is private, save a GitHub token that can read it on the Settings page."
                        : string.Empty;
                throw new PackageException(StatusCodes.BadGateway, $"The package download failed: {(int)response.StatusCode} {response.ReasonPhrase}.{hint}");
            }
            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new PackageException(StatusCodes.BadRequest, $"The package is larger than {_options.MaxPackageMegabytes} MB.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new PackageException(StatusCodes.BadRequest, $"The package is larger than {_options.MaxPackageMegabytes} MB.");
                }
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        throw new PackageException(StatusCodes.BadGateway, "The package download was redirected too many times.");
    }

    public static class StatusCodes
    {
        public const int BadRequest = 400;
        public const int NotFound = 404;
        public const int Conflict = 409;
        public const int BadGateway = 502;
    }
}

public sealed class PackageException : Exception
{
    public int StatusCode { get; }

    public PackageException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}
