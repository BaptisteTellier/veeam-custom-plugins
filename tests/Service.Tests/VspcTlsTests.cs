using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PluginManager.Service.Vspc;
using Xunit;

namespace PluginManager.Service.Tests;

public sealed class VspcTlsTests : IDisposable
{
    private const string RegistrySubject = "CN=VSPC Plugin gRPC";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vspc-tls-tests-" + Guid.NewGuid().ToString("N"));

    public VspcTlsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void LoadsIssuedCertificateAndRegistryCertificate()
    {
        var (registry, client) = WriteVspcFiles();

        var (loadedClient, loadedRegistry, notes) = VspcTls.Load(_folder);

        Assert.NotNull(loadedClient);
        Assert.True(loadedClient!.HasPrivateKey);
        Assert.Equal(client.Thumbprint, loadedClient.Thumbprint);
        Assert.Equal(registry.Thumbprint, loadedRegistry!.Thumbprint);
        Assert.Contains(notes, n => n.Contains("presented to VSPC"));
        Assert.Contains(notes, n => n.Contains("trusted"));
    }

    [Fact]
    public void WithoutFilesNothingIsLoaded()
    {
        var (client, registry, notes) = VspcTls.Load(_folder);

        Assert.Null(client);
        Assert.Null(registry);
        Assert.Equal(2, notes.Count(n => n.Contains("expected before VSPC 9.4")));
    }

    [Fact]
    public void ServiceCommunicationCertificateIsNeverPresented()
    {
        File.WriteAllBytes(Path.Combine(_folder, "service_communication.p12"), SelfSigned("CN=Plugin Service", server: false).Export(X509ContentType.Pfx));

        var (client, _, _) = VspcTls.Load(_folder);

        Assert.Null(client);
    }

    [Fact]
    public async Task MutualTlsPresentsIssuedCertificateAndTrustsRegistryCertificate()
    {
        var (registry, client) = WriteVspcFiles();
        await using var server = await StartServer(ServerCertificate(registry), requireClientCertificate: true);

        using var http = new HttpClient(VspcTls.CreateHandler(null, VspcTls.Load(_folder)));
        var presented = await http.GetStringAsync(server.Url);

        Assert.Equal(client.Thumbprint, presented);
    }

    [Fact]
    public async Task RefusesServerWithDifferentSelfSignedCertificate()
    {
        WriteVspcFiles();
        var impostor = SelfSigned(RegistrySubject, server: true);
        await using var server = await StartServer(ServerCertificate(impostor), requireClientCertificate: false);

        using var http = new HttpClient(VspcTls.CreateHandler(null, VspcTls.Load(_folder)));

        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(server.Url));
    }

    [Fact]
    public async Task TrustsCertificateMatchingReportedHash()
    {
        var discovered = SelfSigned("CN=VSPC Users", server: true);
        await using var server = await StartServer(ServerCertificate(discovered), requireClientCertificate: false);
        var hash = Convert.ToHexString(discovered.GetCertHash(HashAlgorithmName.SHA1));

        using var pinned = new HttpClient(VspcTls.CreateHandler(hash.ToLowerInvariant(), VspcTls.Load(_folder)));
        using var unpinned = new HttpClient(VspcTls.CreateHandler(null, VspcTls.Load(_folder)));

        Assert.Equal("none", await pinned.GetStringAsync(server.Url));
        await Assert.ThrowsAsync<HttpRequestException>(() => unpinned.GetStringAsync(server.Url));
    }

    [Fact]
    public async Task RefusesRegistryCertificateWhenHostNameDoesNotMatch()
    {
        var registry = SelfSigned(RegistrySubject, server: true, dnsName: "vspc.example");
        File.WriteAllBytes(Path.Combine(_folder, VspcTls.RegistryCertificateFile), registry.Export(X509ContentType.Cert));
        await using var server = await StartServer(ServerCertificate(registry), requireClientCertificate: false);

        using var http = new HttpClient(VspcTls.CreateHandler(null, VspcTls.Load(_folder)));

        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(server.Url));
    }

    [Fact]
    public async Task PlainHttpWorksWithoutFiles()
    {
        await using var server = await StartServer(certificate: null, requireClientCertificate: false);

        using var http = new HttpClient(VspcTls.CreateHandler(null, VspcTls.Load(_folder)));

        Assert.Equal("none", await http.GetStringAsync(server.Url));
    }

    private (X509Certificate2 Registry, X509Certificate2 Client) WriteVspcFiles()
    {
        var registry = SelfSigned(RegistrySubject, server: true);
        var client = SelfSigned("CN=PluginManager", server: false);
        File.WriteAllBytes(Path.Combine(_folder, VspcTls.RegistryCertificateFile), registry.Export(X509ContentType.Cert));
        File.WriteAllBytes(Path.Combine(_folder, VspcTls.ClientCertificateFile), client.Export(X509ContentType.Pfx));
        return (registry, client);
    }

    private static X509Certificate2 SelfSigned(string subject, bool server, string dnsName = "localhost")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2") }, false));
        if (server)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(dnsName);
            request.CertificateExtensions.Add(names.Build());
        }
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }

    // Ephemeral keys can't serve TLS on every platform; a PFX round trip gives a usable key.
    private static X509Certificate2 ServerCertificate(X509Certificate2 certificate) =>
        new(certificate.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);

    private static async Task<TestServer> StartServer(X509Certificate2? certificate, bool requireClientCertificate)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (certificate == null)
            {
                return;
            }
            listen.UseHttps(https =>
            {
                https.ServerCertificate = certificate;
                https.ClientCertificateMode = requireClientCertificate ? ClientCertificateMode.RequireCertificate : ClientCertificateMode.AllowCertificate;
                // Self-signed test client certificates don't chain to a trusted root; the test checks which one arrived.
                https.ClientCertificateValidation = (_, _, _) => true;
            });
        }));
        var app = builder.Build();
        app.MapGet("/", (HttpContext context) => context.Connection.ClientCertificate?.Thumbprint ?? "none");
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new TestServer(app, address.Replace("127.0.0.1", "localhost") + "/");
    }

    private sealed record TestServer(WebApplication App, string Url) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await App.DisposeAsync();
    }
}
