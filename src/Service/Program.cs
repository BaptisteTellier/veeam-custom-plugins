// Copyright © Veeam Software Group GmbH.

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NReco.Logging.File;
using Veeam.AC.Service.PluginManager;
using PluginManager.Service;
using PluginManager.Service.Api;
using PluginManager.Service.Catalog;
using PluginManager.Service.GitHub;
using PluginManager.Service.Handlers;
using PluginManager.Service.Manifest;
using PluginManager.Service.Packages;
using PluginManager.Service.Registration;
using PluginManager.Service.Settings;
using PluginManager.Service.Updates;
using PluginManager.Service.Vspc;

var builder = WebApplication.CreateBuilder(args);
var registryAddress = builder.Configuration.GetValue("GRPC_PLUGIN_REGISTRY_ADDRESS", string.Empty); // like "http://localhost:5017/"
var registryPort = builder.Configuration.GetValue("GRPC_PLUGIN_REGISTRY_PORT", 5017);

if (string.IsNullOrEmpty(registryAddress))
{
    registryAddress = $"http://localhost:{registryPort}";
}

var contentRootPath = builder.Environment.ContentRootPath = AppContext.BaseDirectory;
if (builder.Environment.IsDevelopment())
{
    contentRootPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "../../../../.."));
}

// VSPC 9.4 serves the registry over mutual TLS: the plugin presents vspc_communication.p12 and trusts exactly
// vspc_communication.cer (see VspcTls). Earlier versions use plain HTTP, where the handler changes nothing.
builder.Services
    .AddGrpcClient<PluginRegistry.PluginRegistryClient>(options => options.Address = new Uri(registryAddress))
    .ConfigurePrimaryHttpMessageHandler(() => VspcTls.CreateHandler());

builder.Services
    .AddStartupRegistration(builder.Environment)
    .AddManifest(builder.Configuration, contentRootPath);

// The manifest is immutable for the process lifetime; share one instance with long-lived VSPC clients.
builder.Services.AddSingleton<PluginManifestService>();

builder.Services.Configure<PluginManagerOptions>(builder.Configuration.GetSection(PluginManagerOptions.SectionName));
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddMemoryCache();

builder.Services.AddSingleton<VspcUsersAccess>();
builder.Services.AddSingleton<IVspcSessionVerifier, VspcSessionVerifier>();
builder.Services.AddSingleton<PluginSettingsStore>();
builder.Services.AddSingleton<GitHubReleaseClient>();
builder.Services.AddSingleton<CatalogService>();
builder.Services.AddSingleton<PackageDownloader>();
builder.Services.AddSingleton<PortUsage>();
builder.Services.AddSingleton<VspcRestClient>();
builder.Services.AddSingleton<VspcNotifications>();
// Tells Portal Administrators in the VSPC web UI when installed plugins have updates.
builder.Services.AddHostedService<UpdateNotifier>();

builder.Services.AddHttpClient(GitHubReleaseClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
// Redirects are followed by PackageDownloader itself, so each hop is checked against PluginManager:AllowedDownloadHosts.
builder.Services.AddHttpClient(PackageDownloader.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Encrypts the GitHub token at rest. Keys live in the data directory; on Windows they are protected with machine DPAPI.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("VspcPluginManager")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(
        builder.Configuration.GetSection(PluginManagerOptions.SectionName).Get<PluginManagerOptions>()?.ResolveDataDirectory()
            ?? new PluginManagerOptions().ResolveDataDirectory(),
        PluginManagerOptions.KeysFolderName)));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
}
builder.Services.AddScoped<PortalAdministratorFilter>();

builder.Services.AddLogging(loggingBuilder =>
{
    // The file name is re-evaluated per log entry, so logs roll over daily; each file is also capped in size.
    loggingBuilder.AddFile(Path.Combine(DownloadLogsHandler.ApplicationLogDirectory, "app_{0:yyyy}-{0:MM}-{0:dd}.log"), fileLoggerOptions =>
    {
        fileLoggerOptions.FormatLogFileName = fileName => string.Format(fileName, DateTime.UtcNow);
        fileLoggerOptions.FileSizeLimitBytes = 20 * 1024 * 1024;
        fileLoggerOptions.MaxRollingFiles = 5;
    });
});

var app = builder.Build();

// Settings, the keys that encrypt the GitHub token, and logs: only SYSTEM, Administrators and this plugin's account.
var pluginOptions = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PluginManagerOptions>>().Value;
DataDirectorySecurity.Restrict(app.Logger, PluginManagerOptions.DefaultRootDirectory, pluginOptions.ResolveDataDirectory());

// What VSPC passed for connecting back to it, so a failed registration can be diagnosed from the log alone.
app.Logger.LogInformation("Plugin registry address: {Address}", registryAddress);
foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>()
             .Where(n => n.StartsWith("VSPC_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("GRPC_", StringComparison.OrdinalIgnoreCase))
             .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
{
    var sensitive = name.Contains("KEY", StringComparison.OrdinalIgnoreCase) || name.Contains("SECRET", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase) || name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase);
    app.Logger.LogInformation("Environment {Name} = {Value}", name, sensitive ? "(set, not logged)" : Environment.GetEnvironmentVariable(name));
}
foreach (var note in VspcTls.Notes)
{
    app.Logger.LogInformation("VSPC TLS: {Note}", note);
}

// Fail at startup, not on first request, if the built-in fallback catalog is unreadable.
CatalogParser.Parse(CatalogService.ReadEmbeddedCatalog());

// The service listens on all interfaces (as the VSPC template does), so API calls are only accepted from this host.
app.UseMiddleware<SameHostApiMiddleware>();

// Endpoints called by VSPC itself (not exposed through the UI proxy).
// The docs describe an empty body, but the VSPC template and working sample plugins return "OK"/"READY"; keep that.
app.MapGet("/api/v1/healthcheck", () => "OK");
app.MapGet("/api/v1/readiness", () => "READY");
app.MapGet("/api/v1/logs", DownloadLogsHandler.InvokeAsync);
app.MapDelete("/api/v1/localdata", PurgeLocalDataHandler.InvokeAsync);

// Plugin API used by the Plugin Manager UI (Portal Administrators only).
app.MapPluginManagerApi();

// Serve Plugin's files from "content" folder at root "/content/"; these files are declared in the manifest and requested by VSPC.
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = "/content",
    FileProvider = new PhysicalFileProvider(Path.Combine(contentRootPath, "content")),
    ContentTypeProvider = new StaticFileExtensionContentTypeProvider(),
});

var uiContentPath = Path.Combine(contentRootPath, "content", "any", "any", "ui-content");
Directory.CreateDirectory(uiContentPath);
var uiStaticFileOptions = new StaticFileOptions
{
    RequestPath = "",
    FileProvider = new PhysicalFileProvider(uiContentPath),
    ContentTypeProvider = new StaticFileExtensionContentTypeProvider(),
};
app.UseStaticFiles(uiStaticFileOptions);

// Redirect all unknown non-API requests to /index.html.
app.MapWhen(context => !context.Request.Path.StartsWithSegments("/api"), spaApp =>
    spaApp.UseSpa(spa =>
    {
        spa.Options.DefaultPage = "/index.html";
        spa.Options.DefaultPageStaticFileOptions = uiStaticFileOptions;
    }));

app.Run();
