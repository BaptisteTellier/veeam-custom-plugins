using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Veeam.AC.Service.OrganizationalStructure;
using Veeam.AC.Service.PermanentNotifications.Grpc;
using Veeam.AC.Service.PluginManager;
using Veeam.AC.Service.Users;
using PluginManager.Service.Manifest;

namespace PluginManager.Service.Vspc;

/// <summary>Shows notifications in the VSPC web UI (the bell icon) to the provider's Portal Administrators.</summary>
public sealed class VspcNotifications : IDisposable
{
    private readonly PluginRegistry.PluginRegistryClient _registryClient;
    private readonly PluginManifestService _manifestService;
    private readonly ILogger<VspcNotifications> _logger;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private GrpcChannel? _notificationsChannel;
    private GrpcChannel? _structureChannel;

    public VspcNotifications(PluginRegistry.PluginRegistryClient registryClient, PluginManifestService manifestService, ILogger<VspcNotifications> logger)
    {
        _registryClient = registryClient;
        _manifestService = manifestService;
        _logger = logger;
    }

    private string PluginId => _manifestService.PluginId.ToString();

    /// <summary>
    /// Creates the notification, or updates it when <paramref name="instanceUid"/> names one created earlier.
    /// Returns the notification's ID, to update it next time.
    /// </summary>
    public async Task<string> SaveForPortalAdministratorsAsync(string? instanceUid, string title, string content, CancellationToken ct)
    {
        try
        {
            var structure = new OrganizationalStructureService.OrganizationalStructureServiceClient(
                await ConnectAsync(VspcServiceName.OrganizationalStructure, ct));
            var provider = (await structure.getProviderAsync(new GetProviderRequest(), cancellationToken: ct)).Provider
                ?? throw new InvalidOperationException("VSPC didn't return the provider organization.");

            var notifications = new PermanentNotificationsService.PermanentNotificationsServiceClient(
                await ConnectAsync(VspcServiceName.PermanentNotifications, ct));
            var request = new SavePermanentNotificationForOrganizationRequest
            {
                PluginId = PluginId,
                OrganizationUid = provider.OrganizationUid,
                Notification = new PermanentNotification
                {
                    InstanceUid = instanceUid ?? string.Empty,
                    Title = title,
                    Content = content,
                    Severity = PermanentNotificationSeverity.Info,
                    Type = PermanentNotificationType.Unknown,
                },
            };
            request.RolesFilter.Add((int)UserRole.Administrator);

            var reply = await notifications.savePermanentNotificationForOrganizationAsync(request, cancellationToken: ct);
            return reply.Notification?.InstanceUid is { Length: > 0 } saved ? saved : instanceUid ?? string.Empty;
        }
        catch (Grpc.Core.RpcException)
        {
            Reset();
            throw;
        }
    }

    private async Task<GrpcChannel> ConnectAsync(VspcServiceName service, CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct);
        try
        {
            var existing = service == VspcServiceName.PermanentNotifications ? _notificationsChannel : _structureChannel;
            if (existing != null)
            {
                return existing;
            }

            var reply = await _registryClient.discoverServiceAsync(
                new PluginDiscoverServiceRequest { Service = service, PluginId = PluginId }, cancellationToken: ct);
            _logger.LogInformation("Connecting to VSPC {Service} service at '{Endpoint}'.", service, reply.ServiceEndpoint);
            var channel = GrpcChannel.ForAddress(reply.ServiceEndpoint, new GrpcChannelOptions
            {
                HttpHandler = VspcTls.CreateHandler(reply.TrustedTlsCertificateHash),
                DisposeHttpClient = true,
            });
            if (service == VspcServiceName.PermanentNotifications)
            {
                _notificationsChannel = channel;
            }
            else
            {
                _structureChannel = channel;
            }
            return channel;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void Reset()
    {
        Interlocked.Exchange(ref _notificationsChannel, null)?.Dispose();
        Interlocked.Exchange(ref _structureChannel, null)?.Dispose();
    }

    public void Dispose()
    {
        Reset();
        _connectLock.Dispose();
    }
}
