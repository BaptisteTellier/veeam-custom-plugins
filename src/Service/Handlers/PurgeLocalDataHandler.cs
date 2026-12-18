// Copyright © Veeam Software Group GmbH.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PluginManager.Service.Catalog;
using PluginManager.Service.Settings;
using PluginManager.Service.Updates;

namespace PluginManager.Service.Handlers;

/// <summary>
/// Called by VSPC before the plugin is uninstalled: removes settings (including the GitHub token), the keys that
/// encrypted the token, and logs.
/// </summary>
public class PurgeLocalDataHandler
{
    public static Task InvokeAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<PurgeLocalDataHandler>>();

        context.RequestServices.GetRequiredService<PluginSettingsStore>().Purge();
        UpdateNotifier.Purge(context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<PluginManagerOptions>>().Value);
        context.RequestServices.GetRequiredService<CatalogService>().Invalidate();

        var keysDirectory = Path.Combine(
            context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<PluginManagerOptions>>().Value.ResolveDataDirectory(),
            PluginManagerOptions.KeysFolderName);
        try
        {
            if (Directory.Exists(keysDirectory))
            {
                Directory.Delete(keysDirectory, recursive: true);
            }
        }
        catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(deleteError, "Failed to delete the encryption keys in {Directory} during local data purge.", keysDirectory);
        }

        if (Directory.Exists(DownloadLogsHandler.ApplicationLogDirectory))
        {
            foreach (var filePath in Directory.GetFiles(DownloadLogsHandler.ApplicationLogDirectory))
            {
                try
                {
                    File.Delete(filePath);
                }
                catch (Exception deleteError)
                {
                    logger.LogWarning(deleteError, "Failed to delete file {FileName} during local data purge.", filePath);
                }
            }
        }

        context.Response.StatusCode = 200;
        return Task.CompletedTask;
    }
}
