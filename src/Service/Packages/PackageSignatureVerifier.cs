using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NuGet.Packaging;
using NuGet.Packaging.Signing;

namespace PluginManager.Service.Packages;

/// <summary>The certificate that signed a package, identified by the SHA-256 fingerprint of the certificate.</summary>
public sealed record PackageSigner(string CertificateSha256, string Subject);

/// <summary>
/// Checks a package's NuGet signature: that it is a valid signature, that it covers exactly this package's contents,
/// and which certificate made it. Whether that certificate is trusted is decided by the catalog (signingCertificates),
/// not by the certificate chain: VSPC accepts self-signed plugin certificates, so a valid chain would prove nothing.
/// </summary>
public static class PackageSignatureVerifier
{
    /// <exception cref="InvalidDataException">The package isn't signed, or its signature is invalid or doesn't match its contents.</exception>
    public static async Task<PackageSigner> VerifyAsync(byte[] package, CancellationToken ct)
    {
        using var reader = new PackageArchiveReader(new MemoryStream(package, writable: false), leaveStreamOpen: false);

        PrimarySignature? signature;
        try
        {
            signature = await reader.GetPrimarySignatureAsync(ct);
        }
        catch (Exception ex) when (ex is SignatureException or CryptographicException or InvalidDataException)
        {
            throw new InvalidDataException("its signature can't be read.", ex);
        }
        if (signature == null)
        {
            throw new InvalidDataException("it isn't signed, and VSPC only installs signed packages.");
        }

        try
        {
            // The signature itself, without judging the certificate chain (see the class summary).
            signature.SignedCms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException("its signature isn't valid.", ex);
        }

        try
        {
            // The signature covers a hash of the package; the package must still have that hash.
            await reader.ValidateIntegrityAsync(signature.SignatureContent, ct);
        }
        catch (Exception ex) when (ex is SignatureException or CryptographicException or InvalidDataException)
        {
            throw new InvalidDataException("its contents were changed after it was signed.", ex);
        }

        var certificate = signature.SignerInfo.Certificate
                          ?? throw new InvalidDataException("its signature doesn't include the signing certificate.");
        return new PackageSigner(Convert.ToHexString(SHA256.HashData(certificate.RawData)), certificate.Subject);
    }

    /// <summary>
    /// A SHA-256 certificate fingerprint as 64 uppercase hexadecimal digits, or null if the value isn't one.
    /// Colons and spaces (as tools print fingerprints) are ignored.
    /// </summary>
    public static string? NormalizeFingerprint(string? value)
    {
        if (value == null)
        {
            return null;
        }
        var hex = value.Replace(":", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
        return hex.Length == 64 && Uri.IsHexDigit(hex[0]) && hex.All(Uri.IsHexDigit) ? hex : null;
    }
}
