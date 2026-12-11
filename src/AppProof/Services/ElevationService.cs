using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace AppProof.Services;

public static class ElevationService
{
    public const string OpenHistoryArgument = "--open-history";
    public const string OpenBackupArgument = "--open-backup";

    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Launches a new elevated instance of the current application.
    /// Returns true if the elevated process started, or false if the user canceled UAC.
    /// </summary>
    public static bool TryRestartAsAdministrator(string? arguments = null)
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        try
        {
            var startInfo = BuildRestartStartInfo(processPath, arguments);
            using var _ = Process.Start(startInfo);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User canceled UAC prompt.
            return false;
        }
    }

    internal static ProcessStartInfo BuildRestartStartInfo(string processPath, string? arguments = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = processPath,
            UseShellExecute = true,
            Verb = "runas"
        };

        if (!string.IsNullOrWhiteSpace(arguments))
        {
            startInfo.Arguments = arguments;
        }

        return startInfo;
    }
}
