using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using PluginManager.Service.Catalog;

namespace PluginManager.Service.GitHub;

/// <summary>Reads a repository's releases from the GitHub REST API.</summary>
public sealed class GitHubReleaseClient
{
    public const string HttpClientName = "github";
    public const string UserAgent = "VSPC-Plugin-Manager";

    // GitHub truncates release notes at 125,000 characters; the UI only needs enough to read what changed.
    private const int MaxNotesLength = 20_000;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PluginManagerOptions _options;

    public GitHubReleaseClient(IHttpClientFactory httpClientFactory, IOptions<PluginManagerOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
    }

    private sealed class ReleaseDto
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("published_at")] public DateTimeOffset? PublishedAt { get; set; }
        [JsonPropertyName("assets")] public List<AssetDto>? Assets { get; set; }
    }

    private sealed class AssetDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
        [JsonPropertyName("url")] public string? ApiUrl { get; set; }
        [JsonPropertyName("digest")] public string? Digest { get; set; }
        [JsonPropertyName("state")] public string? State { get; set; }
    }

    /// <summary>Releases with an installable package, newest version first.</summary>
    public async Task<IReadOnlyList<PluginRelease>> GetReleasesAsync(
        CatalogEntry entry, bool includePrereleases, string? token, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        var url = $"{_options.GitHubApiUrl.TrimEnd('/')}/repos/{entry.Repository}/releases?per_page=50";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyHeaders(request, token);

        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubException(DescribeFailure(response, entry.Repository));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var releases = await JsonSerializer.DeserializeAsync<List<ReleaseDto>>(stream, cancellationToken: ct) ?? new List<ReleaseDto>();

        var result = new List<PluginRelease>();
        foreach (var release in releases)
        {
            if (release.Draft || (release.Prerelease && !includePrereleases) || string.IsNullOrWhiteSpace(release.TagName))
            {
                continue;
            }

            var assets = (release.Assets ?? new List<AssetDto>())
                .Where(a => a.Name != null && a.BrowserDownloadUrl != null && (a.State ?? "uploaded") == "uploaded")
                .Select(a => new ReleaseAssetSelector.Asset(a.Name!, a.Size, a.BrowserDownloadUrl!, a.Digest, a.ApiUrl))
                .ToList();
            var selection = ReleaseAssetSelector.Select(entry, release.TagName, assets);
            if (selection == null)
            {
                continue;
            }

            var notes = release.Body is { Length: > MaxNotesLength } body ? body[..MaxNotesLength] + "…" : release.Body;
            result.Add(new PluginRelease(
                selection.Version,
                release.TagName,
                release.Name,
                release.PublishedAt,
                release.Prerelease,
                release.HtmlUrl,
                notes,
                selection.Asset.Name,
                selection.Asset.Size,
                selection.Asset.DownloadUrl,
                ReleaseAssetSelector.Sha256FromDigest(selection.Asset.Digest),
                selection.Asset.ApiUrl));
        }

        // Two releases can carry the same package version; keep the newest one.
        return PluginVersion.Descending(result, r => r.Version)
            .GroupBy(r => r.Version, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.PublishedUtc).First())
            .Take(Math.Max(1, _options.MaxReleasesPerPlugin))
            .ToList();
    }

    public static void ApplyHeaders(HttpRequestMessage request, string? token)
    {
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private static string DescribeFailure(HttpResponseMessage response, string repository)
    {
        var remaining = response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) ? values.FirstOrDefault() : null;
        if ((response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) && remaining == "0")
        {
            var reset = response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues)
                        && long.TryParse(resetValues.FirstOrDefault(), out var epoch)
                ? $" It resets at {DateTimeOffset.FromUnixTimeSeconds(epoch):u}."
                : string.Empty;
            return $"GitHub's API rate limit was reached.{reset} Add a GitHub token on the Settings page to raise the limit.";
        }
        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => $"GitHub repository {repository} wasn't found, or it is private.",
            HttpStatusCode.Unauthorized => "GitHub refused the token on the Settings page. Replace or clear it.",
            _ => $"GitHub returned {(int)response.StatusCode} {response.ReasonPhrase} for {repository}.",
        };
    }
}

public sealed class GitHubException : Exception
{
    public GitHubException(string message) : base(message)
    {
    }
}
