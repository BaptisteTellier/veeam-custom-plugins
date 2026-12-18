using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace PluginManager.Service.Settings;

/// <summary>Settings changed from the Settings page, as stored on disk.</summary>
public sealed class PluginSettings
{
    /// <summary>Catalog location chosen on the Settings page; null uses PluginManager:CatalogUrl.</summary>
    public string? CatalogUrl { get; set; }

    /// <summary>Offer GitHub releases marked as pre-releases.</summary>
    public bool IncludePrereleases { get; set; }

    /// <summary>GitHub token, encrypted with ASP.NET Core Data Protection.</summary>
    public string? GitHubTokenProtected { get; set; }
}

public sealed class PluginSettingsStore
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public PluginSettingsStore(IOptions<PluginManagerOptions> options, IDataProtectionProvider dataProtection)
    {
        _path = Path.Combine(options.Value.ResolveDataDirectory(), FileName);
        _protector = dataProtection.CreateProtector("PluginManager.GitHubToken");
    }

    public async Task<PluginSettings> GetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_path))
            {
                return new PluginSettings();
            }
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<PluginSettings>(stream, JsonOptions, ct) ?? new PluginSettings();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(PluginSettings settings, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tempPath = _path + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct);
            }
            File.Move(tempPath, _path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    public string Protect(string token) => _protector.Protect(token);

    /// <summary>The stored GitHub token, or null if none is stored or it can no longer be decrypted (for example after the keys were lost).</summary>
    public string? UnprotectToken(PluginSettings settings)
    {
        if (string.IsNullOrEmpty(settings.GitHubTokenProtected))
        {
            return null;
        }
        try
        {
            return _protector.Unprotect(settings.GitHubTokenProtected);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public void Purge()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
