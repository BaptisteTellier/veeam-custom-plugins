using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PluginManager.Service.Api;
using PluginManager.Service.Vspc;
using Xunit;

namespace PluginManager.Service.Tests;

/// <summary>A forged X-User-Uid header must not be enough: the caller's VSPC sign-in has to belong to that user.</summary>
public class SessionVerificationTests
{
    private static readonly Guid Admin = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Someone = Guid.Parse("66666666-7777-8888-9999-000000000000");

    [Theory]
    [InlineData("Bearer abc", "abc")]
    [InlineData("bearer  abc ", "abc")]
    [InlineData("Basic abc", null)]
    [InlineData("Bearer ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ReadsBearerTokens(string? header, string? expected) =>
        Assert.Equal(expected, PortalAdministratorFilter.ReadBearerToken(header));

    [Fact]
    public async Task NoSignInToken_IsRefused()
    {
        var (status, verifier) = await Invoke(authorization: null, tokenOwner: Admin);
        Assert.Equal(401, status);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task TokenVspcRejects_IsRefused()
    {
        var (status, _) = await Invoke("Bearer stolen-or-expired", tokenOwner: null);
        Assert.Equal(401, status);
    }

    [Fact]
    public async Task TokenOfAnotherUser_IsRefused()
    {
        // For example a Portal Operator's own token, sent with an administrator's X-User-Uid.
        var (status, _) = await Invoke("Bearer someone-elses-token", tokenOwner: Someone);
        Assert.Equal(401, status);
    }

    [Fact]
    public async Task VspcUnreachable_IsServiceUnavailable()
    {
        var (status, _) = await Invoke("Bearer token", tokenOwner: Admin, verifierFails: true);
        Assert.Equal(503, status);
    }

    private static async Task<(int? Status, FakeVerifier Verifier)> Invoke(string? authorization, Guid? tokenOwner, bool verifierFails = false)
    {
        var verifier = new FakeVerifier(tokenOwner, verifierFails);
        var filter = new PortalAdministratorFilter(
            new VspcUsersAccess(null!, null!, new MemoryCache(new MemoryCacheOptions()), NullLogger<VspcUsersAccess>.Instance),
            verifier,
            new Environment(),
            Options.Create(new PluginManagerOptions()),
            NullLogger<PortalAdministratorFilter>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Headers[PortalAdministratorFilter.UserUidHeader] = Admin.ToString();
        if (authorization != null)
        {
            context.Request.Headers.Authorization = authorization;
        }

        var result = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(context),
            _ => throw new InvalidOperationException("The request should have been refused."));
        return ((result as IStatusCodeHttpResult)?.StatusCode, verifier);
    }

    private sealed class FakeVerifier : IVspcSessionVerifier
    {
        private readonly Guid? _owner;
        private readonly bool _fails;
        public int Calls { get; private set; }

        public FakeVerifier(Guid? owner, bool fails)
        {
            _owner = owner;
            _fails = fails;
        }

        public Task<Guid?> GetUserUidAsync(string bearerToken, CancellationToken ct)
        {
            Calls++;
            return _fails ? throw new System.Net.Http.HttpRequestException("VSPC is down") : Task.FromResult(_owner);
        }
    }

    private sealed class Environment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "tests";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
