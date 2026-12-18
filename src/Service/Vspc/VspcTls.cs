using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PluginManager.Service.Vspc;

/// <summary>
/// TLS for every gRPC connection to VSPC. VSPC 9.4 serves its plugin registry over mutual TLS: at install it writes
/// vspc_communication.p12 (the certificate it issued to this plugin, which the plugin presents) and
/// vspc_communication.cer (the registry's self-signed "CN=VSPC Plugin gRPC" certificate, which the plugin trusts
/// exactly) into the folder the service runs from. Earlier VSPC versions write neither and use plain HTTP; the
/// handler then presents nothing and changes nothing.
/// </summary>
public static class VspcTls
{
    public const string ClientCertificateFile = "vspc_communication.p12";
    public const string RegistryCertificateFile = "vspc_communication.cer";

    private static readonly Lazy<(X509Certificate2? Client, X509Certificate2? Registry, List<string> Notes)> Loaded =
        new(() => Load(AppContext.BaseDirectory));

    /// <summary>What was loaded, for the startup log (never key material).</summary>
    public static IReadOnlyList<string> Notes => Loaded.Value.Notes;

    /// <summary>
    /// Handler that presents vspc_communication.p12 and trusts a server certificate that passes normal validation,
    /// is exactly vspc_communication.cer, or matches <paramref name="trustedCertificateHash"/> (the SHA-1 hash a
    /// discoverService reply carries). The host name must always match.
    /// </summary>
    public static HttpMessageHandler CreateHandler(string? trustedCertificateHash = null) =>
        CreateHandler(trustedCertificateHash, Loaded.Value);

    internal static HttpMessageHandler CreateHandler(
        string? trustedCertificateHash,
        (X509Certificate2? Client, X509Certificate2? Registry, List<string> Notes) loaded)
    {
        var (client, registry, _) = loaded;
        var pinnedHash = string.IsNullOrWhiteSpace(trustedCertificateHash)
            ? null
            : new string(trustedCertificateHash.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

        var ssl = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                {
                    return true;
                }
                if (certificate == null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
                {
                    return false;
                }
                var presented = certificate as X509Certificate2 ?? new X509Certificate2(certificate);
                return (registry != null && presented.Thumbprint == registry.Thumbprint)
                    || (pinnedHash != null && Convert.ToHexString(presented.GetCertHash(HashAlgorithmName.SHA1)) == pinnedHash);
            },
        };
        if (client != null)
        {
            ssl.ClientCertificates = new X509CertificateCollection { client };
            ssl.LocalCertificateSelectionCallback = (_, _, _, _, _) => client;
        }
        return new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), SslOptions = ssl };
    }

    internal static (X509Certificate2? Client, X509Certificate2? Registry, List<string> Notes) Load(string directory)
    {
        var notes = new List<string>();
        X509Certificate2? client = null, registry = null;

        var clientPath = Path.Combine(directory, ClientCertificateFile);
        if (File.Exists(clientPath))
        {
            try
            {
                client = ImportPfx(File.ReadAllBytes(clientPath)).FirstOrDefault(c => c.HasPrivateKey);
                notes.Add(client == null
                    ? $"{ClientCertificateFile} has no certificate with a private key."
                    : $"{ClientCertificateFile}: {client.Subject} ({client.Thumbprint}), presented to VSPC.");
            }
            catch (Exception ex)
            {
                notes.Add($"{ClientCertificateFile} could not be read: {ex.GetType().Name}: {ex.Message}");
            }
        }
        else
        {
            notes.Add($"{ClientCertificateFile} is not in '{directory}' (expected before VSPC 9.4).");
        }

        var registryPath = Path.Combine(directory, RegistryCertificateFile);
        if (File.Exists(registryPath))
        {
            try
            {
                registry = new X509Certificate2(File.ReadAllBytes(registryPath));
                notes.Add($"{RegistryCertificateFile}: {registry.Subject} ({registry.Thumbprint}), trusted.");
            }
            catch (Exception ex)
            {
                notes.Add($"{RegistryCertificateFile} could not be read: {ex.GetType().Name}: {ex.Message}");
            }
        }
        else
        {
            notes.Add($"{RegistryCertificateFile} is not in '{directory}' (expected before VSPC 9.4).");
        }

        return (client, registry, notes);
    }

    // VSPC writes the .p12 without a password; an empty password is tried as well.
    private static List<X509Certificate2> ImportPfx(byte[] bytes)
    {
        foreach (var password in new[] { null, string.Empty })
        {
            try
            {
                var collection = new X509Certificate2Collection();
                collection.Import(bytes, password, X509KeyStorageFlags.DefaultKeySet);
                return collection.Cast<X509Certificate2>().ToList();
            }
            catch (CryptographicException) when (password == null)
            {
            }
        }
        return new List<X509Certificate2>();
    }
}
