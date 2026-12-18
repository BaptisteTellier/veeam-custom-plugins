using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace PluginManager.Service;

/// <summary>
/// Restricts Plugin Manager's folders (settings, the keys that encrypt the GitHub token, logs) to SYSTEM, the
/// Administrators group and the account the plugin runs as. ProgramData lets every local user read new folders by
/// default, and the token's keys are protected with machine-wide DPAPI, which any process on the server can undo; so
/// without this, any local user could read the keys and decrypt the token.
/// </summary>
public static class DataDirectorySecurity
{
    public static void Restrict(ILogger logger, params string[] directories)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        foreach (var directory in directories)
        {
            try
            {
                Directory.CreateDirectory(directory);
                RestrictOnWindows(directory);
                logger.LogInformation("Restricted access to {Directory} to SYSTEM, Administrators and {Account}.", directory, WindowsIdentity.GetCurrent().Name);
            }
            catch (Exception ex)
            {
                // Not fatal: the plugin still works, but local users may be able to read its data.
                logger.LogWarning(ex, "Unable to restrict access to {Directory}; local users may be able to read Plugin Manager's settings and logs.", directory);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictOnWindows(string directory)
    {
        var security = new DirectorySecurity();
        // Stop inheriting ProgramData's permissions (which let Users read), and drop the inherited entries.
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var owners = new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            WindowsIdentity.GetCurrent().User!,
        };
        foreach (var sid in owners)
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        // Applying the new list also updates the inherited entries of the files and folders already inside.
        new DirectoryInfo(directory).SetAccessControl(security);
    }
}
