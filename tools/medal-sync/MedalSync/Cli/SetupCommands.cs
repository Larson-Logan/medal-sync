using System.Runtime.Versioning;
using MedalSync.Config;
using MedalSync.Platform;

namespace MedalSync.Cli;

internal static class SetupCommands
{
    [SupportedOSPlatform("windows")]
    internal static int Check(Arguments args, TextWriter output)
    {
        string? report = args.Value("--out");
        string? selectedRoot = args.Value("--state-root");
        bool uninstall = args.Flag("--uninstall");
        args.RequireAllUsed();
        string root = selectedRoot is null ? ManagedStateRoot() : Path.GetFullPath(selectedRoot);
        string message;
        int result;
        try
        {
            SetupMaintenance.RequireReady(root, SetupMaintenance.RunningApplication(), SessionCommands.AnotherInstanceRunning());
            if (uninstall)
            {
                using var startup = StartupIntegration.ForCurrentUser(root, Path.Combine(AppContext.BaseDirectory, StartupEntries.LauncherFile));
                startup.RequireDetachedForUninstall();
            }
            message = uninstall ? "Ready for program removal. Existing user settings and library data will be preserved."
                : "Ready for program installation. Existing user settings and library data will be preserved.";
            result = 0;
        }
        catch (Exception ex) when (ex is MedalSyncException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            message = ex.Message;
            result = 1;
        }
        output.WriteLine(message);
        if (report is not null && !TryWriteReport(report, message, output)) return 1;
        return result;
    }

    /// <summary>
    /// Saves the result for setup. A report that cannot be saved is a failed check, never a crash, so setup can
    /// tell its own folder problem apart from a pass.
    /// </summary>
    internal static bool TryWriteReport(string report, string message, TextWriter output)
    {
        try
        {
            using var stream = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream);
            writer.Write(message);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Could not save the readiness result for setup to {report}: {ex.Message}");
            return false;
        }
    }

    private static string ManagedStateRoot() => LocalState.ForCurrentUser().Root;
}
