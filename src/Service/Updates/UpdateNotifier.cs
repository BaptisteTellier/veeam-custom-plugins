using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PluginManager.Service.Catalog;
using PluginManager.Service.Vspc;

namespace PluginManager.Service.Updates;

/// <summary>An installed plugin with a newer catalog release.</summary>
public sealed record AvailableUpdate(string PluginId, string Name, string InstalledVersion, string LatestVersion)
{
    public string Key => $"{PluginId}@{LatestVersion}";
}

/// <summary>What the update check remembers between runs (update-notification.json in the data directory).</summary>
public sealed class UpdateNotificationState
{
    /// <summary>The VSPC notification this plugin raised, updated in place when new updates appear.</summary>
    public string? NotificationUid { get; set; }

    /// <summary>"pluginId@version" of every update already announced, so each new version is announced once.</summary>
    public List<string> Notified { get; set; } = new();

    public DateTimeOffset? LastCheckedUtc { get; set; }
}

/// <summary>
/// Compares the plugins VSPC has installed with the catalog every PluginManager:UpdateCheckIntervalHours and, when
/// a new version appears, shows a notification in the VSPC web UI to the provider's Portal Administrators.
/// </summary>
public sealed class UpdateNotifier : BackgroundService
{
    public const string FileName = "update-notification.json";
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly CatalogService _catalog;
    private readonly VspcRestClient _vspc;
    private readonly VspcNotifications _notifications;
    private readonly PluginManagerOptions _options;
    private readonly ILogger<UpdateNotifier> _logger;
    private readonly string _statePath;

    public UpdateNotifier(
        CatalogService catalog,
        VspcRestClient vspc,
        VspcNotifications notifications,
        IOptions<PluginManagerOptions> options,
        ILogger<UpdateNotifier> logger)
    {
        _catalog = catalog;
        _vspc = vspc;
        _notifications = notifications;
        _options = options.Value;
        _logger = logger;
        _statePath = Path.Combine(_options.ResolveDataDirectory(), FileName);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.UpdateCheckIntervalHours <= 0)
        {
            _logger.LogInformation("Update notifications are off (PluginManager:UpdateCheckIntervalHours is {Hours}).", _options.UpdateCheckIntervalHours);
            return;
        }

        try
        {
            await Task.Delay(FirstCheckDelay, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(_options.UpdateCheckIntervalHours));
            do
            {
                await CheckAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            var catalog = await _catalog.GetAsync(refresh: true, ct);
            var installed = await _vspc.GetInstalledPluginsAsync(ct);
            var updates = FindUpdates(catalog.Plugins, installed);

            var state = await ReadStateAsync(ct);
            var (next, notify) = Plan(state, updates);
            if (notify)
            {
                var (title, content) = Compose(updates);
                next.NotificationUid = await SaveNotificationAsync(state.NotificationUid, title, content, ct);
                _logger.LogInformation("Notified Portal Administrators in VSPC of {Count} available plugin updates: {Updates}.",
                    updates.Count, string.Join(", ", updates.Select(u => $"{u.Name} {u.LatestVersion}")));
            }
            next.LastCheckedUtc = DateTimeOffset.UtcNow;
            await WriteStateAsync(next, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A VSPC restart or a GitHub outage shouldn't stop later checks.
            _logger.LogWarning(ex, "The plugin update check failed; it runs again in {Hours} hours.", _options.UpdateCheckIntervalHours);
        }
    }

    private async Task<string> SaveNotificationAsync(string? notificationUid, string title, string content, CancellationToken ct)
    {
        try
        {
            return await _notifications.SaveForPortalAdministratorsAsync(notificationUid, title, content, ct);
        }
        catch (Grpc.Core.RpcException ex) when (notificationUid != null
                                                && ex.StatusCode is Grpc.Core.StatusCode.NotFound or Grpc.Core.StatusCode.InvalidArgument)
        {
            // The earlier notification is gone; raise a new one.
            return await _notifications.SaveForPortalAdministratorsAsync(null, title, content, ct);
        }
    }

    /// <summary>
    /// Decides whether to notify: only when an update appears that wasn't announced before. Versions that are no
    /// longer waiting are forgotten, so an update that comes back is announced again.
    /// </summary>
    internal static (UpdateNotificationState Next, bool Notify) Plan(UpdateNotificationState state, IReadOnlyList<AvailableUpdate> updates)
    {
        var keys = updates.Select(u => u.Key).ToList();
        var notify = keys.Any(k => !state.Notified.Contains(k, StringComparer.OrdinalIgnoreCase));
        var next = new UpdateNotificationState
        {
            NotificationUid = state.NotificationUid,
            Notified = notify ? keys : state.Notified.Where(k => keys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList(),
            LastCheckedUtc = state.LastCheckedUtc,
        };
        return (next, notify);
    }

    /// <summary>Installed plugins whose catalog entry has a newer release, as the Plugins page counts them (disabled plugins too).</summary>
    internal static IReadOnlyList<AvailableUpdate> FindUpdates(IEnumerable<CatalogPlugin> catalog, IEnumerable<InstalledPluginInfo> installed)
    {
        var byId = new Dictionary<string, InstalledPluginInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in installed)
        {
            if (CatalogParser.NormalizePluginId(plugin.PluginId) is { } id)
            {
                byId[id] = plugin;
            }
        }

        return catalog
            .Where(p => p.LatestVersion != null && byId.ContainsKey(p.PluginId))
            .Select(p => (Plugin: p, Installed: byId[p.PluginId]))
            .Where(x => PluginVersion.Compare(x.Installed.Version, x.Plugin.LatestVersion) < 0)
            .Select(x => new AvailableUpdate(x.Plugin.PluginId, x.Plugin.Name, x.Installed.Version, x.Plugin.LatestVersion!))
            .OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal static (string Title, string Content) Compose(IReadOnlyList<AvailableUpdate> updates)
    {
        if (updates.Count == 1)
        {
            var u = updates[0];
            return ("Plugin update available",
                $"Version {u.LatestVersion} of {u.Name} is available (installed: {u.InstalledVersion}). To install it, open Plugin Manager.");
        }
        return ("Plugin updates available",
            $"Updates are available for {updates.Count} plugins: "
            + string.Join(", ", updates.Select(u => $"{u.Name} {u.LatestVersion} (installed: {u.InstalledVersion})"))
            + ". To install them, open Plugin Manager.");
    }

    private async Task<UpdateNotificationState> ReadStateAsync(CancellationToken ct)
    {
        if (!File.Exists(_statePath))
        {
            return new UpdateNotificationState();
        }
        try
        {
            await using var stream = File.OpenRead(_statePath);
            var state = await JsonSerializer.DeserializeAsync<UpdateNotificationState>(stream, JsonOptions, ct) ?? new UpdateNotificationState();
            state.Notified ??= new List<string>();
            return state;
        }
        catch (JsonException)
        {
            return new UpdateNotificationState();
        }
    }

    private async Task WriteStateAsync(UpdateNotificationState state, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var tempPath = _statePath + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, state, JsonOptions, ct);
        }
        File.Move(tempPath, _statePath, overwrite: true);
    }

    /// <summary>Called when VSPC purges the plugin's local data.</summary>
    public static void Purge(PluginManagerOptions options)
    {
        var path = Path.Combine(options.ResolveDataDirectory(), FileName);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
