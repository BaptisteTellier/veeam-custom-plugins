using System;
using System.IO;

namespace PluginManager.Service.Catalog;

/// <summary>
/// Where a catalog may be read from: an https URL, or a file on one of this server's own drives. Network locations
/// are refused: reading \\host\share\catalog.json makes Windows sign in to that host as this server, which hands the
/// host a hash of the server's credentials. Plain-http addresses, including localhost, are refused too, so the setting
/// can't be used to send requests to other services on this server.
/// </summary>
public static class CatalogLocation
{
    public enum Kind
    {
        Invalid,
        Https,
        LocalFile,
    }

    public static Kind Classify(string? value) => Classify(value, OperatingSystem.IsWindows(), IsNetworkDrive);

    /// <summary>The same check with the platform and drive lookup given, for tests.</summary>
    public static Kind Classify(string? value, bool windows, Func<string, bool> isNetworkDrive)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Kind.Invalid;
        }
        value = value.Trim();

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            return uri.Scheme == Uri.UriSchemeHttps ? Kind.Https : Kind.Invalid;
        }

        var path = uri is { IsFile: true } ? (uri.IsUnc || !string.IsNullOrEmpty(uri.Host) ? null : uri.LocalPath) : value;
        if (path == null)
        {
            return Kind.Invalid;
        }

        // \\host\share, //host/share, and the \\?\ and \\.\ device prefixes (which can also reach UNC paths).
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith(@"\/", StringComparison.Ordinal) || path.StartsWith(@"/\", StringComparison.Ordinal))
        {
            return Kind.Invalid;
        }

        if (windows)
        {
            // A drive letter, a colon and a separator: C:\catalog\plugins.json.
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
            {
                return Kind.Invalid;
            }
            return isNetworkDrive(path[..3]) ? Kind.Invalid : Kind.LocalFile;
        }

        return path.StartsWith('/') ? Kind.LocalFile : Kind.Invalid;
    }

    private static bool IsNetworkDrive(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
