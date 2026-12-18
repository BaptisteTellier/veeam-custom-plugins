using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace PluginManager.Service.Packages;

/// <summary>A process listening on a TCP port of this server.</summary>
public sealed record PortListener(int ProcessId, string? ProcessName, string? ExecutablePath);

/// <summary>
/// Finds out whether a plugin's serviceHttpPort is already taken on the VSPC server. VSPC starts every plugin on the
/// port its manifest names; when two plugins name the same port the second can't start and shows as Disconnected.
/// Plugin Manager runs on the VSPC server, so it can look before installing.
/// </summary>
public sealed class PortUsage
{
    private readonly Func<int, IReadOnlyList<PortListener>?> _listeners;
    private readonly int _ownProcessId;
    private readonly ILogger<PortUsage>? _logger;

    public PortUsage(ILogger<PortUsage> logger) : this(FindListeners, Environment.ProcessId, logger)
    {
    }

    internal PortUsage(Func<int, IReadOnlyList<PortListener>?> listeners, int ownProcessId, ILogger<PortUsage>? logger = null)
    {
        _listeners = listeners;
        _ownProcessId = ownProcessId;
        _logger = logger;
    }

    /// <summary>
    /// Why the package <paramref name="packageId"/> can't use <paramref name="port"/>, or null if it can: the port is free,
    /// or it is held by this same plugin (an update) or by Plugin Manager itself.
    /// </summary>
    public string? FindConflict(int port, string packageId)
    {
        IReadOnlyList<PortListener>? listeners;
        try
        {
            listeners = _listeners(port);
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or InvalidOperationException)
        {
            _logger?.LogWarning(ex, "Unable to check whether port {Port} is in use; installing without the check.", port);
            return null;
        }
        if (listeners == null)
        {
            _logger?.LogDebug("Port use can only be checked on Windows; port {Port} wasn't checked.", port);
            return null;
        }
        return DescribeConflict(port, packageId, listeners, _ownProcessId);
    }

    internal static string? DescribeConflict(int port, string packageId, IEnumerable<PortListener> listeners, int ownProcessId)
    {
        foreach (var listener in listeners)
        {
            if (listener.ProcessId == ownProcessId)
            {
                continue;
            }
            var folder = DeployFolder(listener.ExecutablePath);
            if (folder != null && string.Equals(folder.Value.Package, packageId, StringComparison.OrdinalIgnoreCase))
            {
                // This plugin's current version: VSPC stops it when it installs the new one.
                continue;
            }

            var process = $"{listener.ProcessName ?? "an unidentified program"}, process {listener.ProcessId}";
            var owner = folder != null
                ? $"the plugin package {folder.Value.Package} {folder.Value.Version} ({process})"
                : listener.ExecutablePath != null ? $"{listener.ExecutablePath} ({process})" : process;
            return $"port {port}, which it needs, is already used by {owner}. VSPC can't run two plugins on one port; "
                   + "the one that can't start shows as Disconnected.";
        }
        return null;
    }

    // VSPC runs plugins from ...\PluginLibrary\deploy\<package id, lowercase>\<version>\.
    internal static (string Package, string Version)? DeployFolder(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath))
        {
            return null;
        }
        var parts = executablePath.Split('\\', '/');
        for (var i = 0; i + 3 < parts.Length; i++)
        {
            if (string.Equals(parts[i], "deploy", StringComparison.OrdinalIgnoreCase)
                && (i == 0 || string.Equals(parts[i - 1], "PluginLibrary", StringComparison.OrdinalIgnoreCase)))
            {
                return (parts[i + 1], parts[i + 2]);
            }
        }
        return null;
    }

    /// <summary>Processes listening on the port (IPv4 or IPv6), or null where this can't be told (not Windows).</summary>
    private static IReadOnlyList<PortListener>? FindListeners(int port)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        return ListeningProcessIds(AfInet, port)
            .Concat(ListeningProcessIds(AfInet6, port))
            .Distinct()
            .Select(Describe)
            .ToList();
    }

    private static PortListener Describe(int processId)
    {
        string? name = null, path = null;
        try
        {
            using var process = Process.GetProcessById(processId);
            name = process.ProcessName;
            path = process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Exited, or not ours to inspect (System, other accounts): reported without a path.
        }
        return new PortListener(processId, name, path);
    }

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int addressFamily, int tableClass, uint reserved);

    private static IEnumerable<int> ListeningProcessIds(int addressFamily, int port)
    {
        // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, pid (6 DWORDs).
        // MIB_TCP6ROW_OWNER_PID: local address[16], scope, local port, remote address[16], scope, remote port, state, pid.
        var (rowSize, portOffset, pidOffset) = addressFamily == AfInet ? (24, 8, 20) : (56, 20, 52);
        var size = 0;
        var buffer = IntPtr.Zero;
        try
        {
            uint result;
            while ((result = GetExtendedTcpTable(buffer, ref size, false, addressFamily, TcpTableOwnerPidListener, 0)) == ErrorInsufficientBuffer)
            {
                Marshal.FreeHGlobal(buffer);
                buffer = Marshal.AllocHGlobal(size);
            }
            if (result != 0)
            {
                throw new Win32Exception((int)result);
            }

            var ids = new List<int>();
            var count = Marshal.ReadInt32(buffer);
            for (var i = 0; i < count; i++)
            {
                var row = buffer + 4 + i * rowSize;
                // The port is in network byte order in the low 16 bits.
                var raw = Marshal.ReadInt32(row + portOffset);
                var rowPort = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
                if (rowPort == port)
                {
                    ids.Add(Marshal.ReadInt32(row + pidOffset));
                }
            }
            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
