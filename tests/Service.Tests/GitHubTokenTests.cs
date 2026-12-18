using System;
using PluginManager.Service.Catalog;
using PluginManager.Service.Packages;
using Xunit;

namespace PluginManager.Service.Tests;

/// <summary>Which requests carry the GitHub token: only those to GitHub hosts that need it.</summary>
public class GitHubTokenTests
{
    private const string Api = "https://api.github.com";

    [Fact]
    public void CatalogOnGitHubRawGetsToken()
    {
        using var request = CatalogService.CreateCatalogRequest(
            new Uri("https://raw.githubusercontent.com/example-owner/example-catalog/refs/heads/main/catalog/plugins.json"), "secret");

        Assert.Equal("token", request.Headers.Authorization?.Scheme);
        Assert.Equal("secret", request.Headers.Authorization?.Parameter);
    }

    [Theory]
    [InlineData("https://example.com/catalog/plugins.json")]
    [InlineData("https://raw.githubusercontent.com.example.com/plugins.json")]
    [InlineData("http://raw.githubusercontent.com/o/r/main/plugins.json")]
    public void CatalogElsewhereNeverGetsToken(string url)
    {
        using var request = CatalogService.CreateCatalogRequest(new Uri(url), "secret");

        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public void CatalogWithoutTokenIsAnonymous()
    {
        using var request = CatalogService.CreateCatalogRequest(new Uri("https://raw.githubusercontent.com/o/r/main/plugins.json"), null);

        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public void CatalogFailureHintIsOnItsOwnLine()
    {
        const string Url = "https://raw.githubusercontent.com/VeeamHub/veeam-custom-plugins/refs/heads/main/catalog/plugins.json";
        var warning = CatalogService.DescribeReadFailure(Url, new CatalogService.CatalogReadException(
            "the server returned 404 Not Found", "Check the URL, and that the GitHub token on the Settings page can read the repository."));

        Assert.Equal(
            $"The catalog at {Url} couldn't be read (the server returned 404 Not Found).\n"
            + "Check the URL, and that the GitHub token on the Settings page can read the repository.",
            warning);
    }

    [Fact]
    public void CatalogFailureWithoutHintIsOneLine()
    {
        var warning = CatalogService.DescribeReadFailure("C:\\catalog.json", new InvalidOperationException("the catalog is larger than 1 MB"));

        Assert.Equal("The catalog at C:\\catalog.json couldn't be read (the catalog is larger than 1 MB).", warning);
    }

    [Fact]
    public void PackageFromGitHubApiGetsToken()
    {
        using var request = PackageDownloader.CreateDownloadRequest(
            new Uri("https://api.github.com/repos/o/r/releases/assets/123"), "secret", Api);

        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Contains(request.Headers.Accept, a => a.MediaType == "application/octet-stream");
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1?sig=x")]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/1?X-Amz-Signature=x")]
    [InlineData("https://github.com/o/r/releases/download/v1/p.nupkg")]
    public void RedirectTargetsNeverGetToken(string url)
    {
        using var request = PackageDownloader.CreateDownloadRequest(new Uri(url), "secret", Api);

        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public void GitHubApiHostIsAllowedForDownloads()
    {
        Assert.True(PackageDownloader.IsGitHubApi(new Uri("https://api.github.com/repos/o/r/releases/assets/1"), Api));
        Assert.False(PackageDownloader.IsGitHubApi(new Uri("https://api.github.com.example.com/x"), Api));
        Assert.False(PackageDownloader.IsGitHubApi(new Uri("http://api.github.com/x"), Api));
    }
}
