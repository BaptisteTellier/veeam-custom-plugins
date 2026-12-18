using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using PluginManager.Service.Catalog;

namespace PluginManager.Service.Packages;

/// <summary>What a .nupkg says about itself.</summary>
public sealed record PackageInfo(string PackageId, string Version, string? PluginId, string? PluginName, bool IsSigned, int? ServiceHttpPort = null);

/// <summary>Reads a plugin package's .nuspec, plugin manifest and signature entry, without extracting anything to disk.</summary>
public static class PackageInspector
{
    public const string ManifestPath = "content/any/any/plugin.manifest.xml";
    public const string SignaturePath = ".signature.p7s";

    // The nuspec and manifest are a few KB; anything far larger isn't one.
    private const long MaxXmlBytes = 1024 * 1024;

    /// <exception cref="InvalidDataException">The bytes aren't a readable plugin package.</exception>
    public static PackageInfo Inspect(byte[] package)
    {
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The file isn't a NuGet package (it isn't a zip archive).", ex);
        }

        using (archive)
        {
            var nuspecEntry = archive.Entries.FirstOrDefault(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
                              ?? throw new InvalidDataException("The package has no .nuspec file.");
            var nuspec = LoadXml(nuspecEntry);
            var metadata = nuspec.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata")
                           ?? throw new InvalidDataException("The package's .nuspec has no <metadata>.");
            var packageId = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "id")?.Value.Trim();
            var version = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "version")?.Value.Trim();
            if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(version))
            {
                throw new InvalidDataException("The package's .nuspec has no <id> or <version>.");
            }

            string? pluginId = null;
            string? pluginName = null;
            int? servicePort = null;
            var manifestEntry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), ManifestPath, StringComparison.OrdinalIgnoreCase));
            if (manifestEntry != null)
            {
                var plugin = LoadXml(manifestEntry).Element("plugin");
                pluginId = CatalogParser.NormalizePluginId(plugin?.Element("pluginId")?.Value);
                pluginName = plugin?.Element("pluginName")?.Value.Trim();
                if (int.TryParse(plugin?.Element("serviceHttpPort")?.Value.Trim(), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
                {
                    servicePort = port;
                }
            }

            var signed = archive.Entries.Any(e => e.FullName == SignaturePath);
            return new PackageInfo(packageId, version, pluginId, pluginName, signed, servicePort);
        }
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxXmlBytes)
        {
            throw new InvalidDataException($"{entry.FullName} in the package is too large.");
        }
        try
        {
            using var stream = entry.Open();
            // No DTDs: the file comes from the internet.
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"{entry.FullName} in the package isn't valid XML.", ex);
        }
    }
}
