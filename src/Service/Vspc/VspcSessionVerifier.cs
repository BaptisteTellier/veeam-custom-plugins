using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;

namespace PluginManager.Service.Vspc;

/// <summary>Finds out from VSPC which user a sign-in token belongs to.</summary>
public interface IVspcSessionVerifier
{
    /// <summary>The user the token belongs to, or null if VSPC doesn't accept it.</summary>
    Task<Guid?> GetUserUidAsync(string bearerToken, CancellationToken ct);
}

/// <summary>
/// Asks VSPC (GET /api/v3/users/me) who a sign-in token belongs to. Accepted tokens are remembered for a minute, keyed by
/// their SHA-256 hash, so a page load doesn't ask VSPC once per API call. Rejected tokens aren't remembered.
/// </summary>
public sealed class VspcSessionVerifier : IVspcSessionVerifier
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    private readonly VspcRestClient _rest;
    private readonly IMemoryCache _cache;

    public VspcSessionVerifier(VspcRestClient rest, IMemoryCache cache)
    {
        _rest = rest;
        _cache = cache;
    }

    public async Task<Guid?> GetUserUidAsync(string bearerToken, CancellationToken ct)
    {
        var key = "vspc-session:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bearerToken)));
        if (_cache.TryGetValue(key, out Guid cached))
        {
            return cached;
        }
        var uid = await _rest.GetUserUidForTokenAsync(bearerToken, ct);
        if (uid is { } accepted)
        {
            _cache.Set(key, accepted, CacheDuration);
        }
        return uid;
    }
}
