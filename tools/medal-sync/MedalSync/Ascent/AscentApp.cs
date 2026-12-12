using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using MedalSync.Platform;
using Microsoft.Win32;

namespace MedalSync.Ascent;

/// <summary>What signing in to Windows did about the Ascent app where Ascent replaces Medal.</summary>
internal enum AscentSignInStart
{
    /// <summary>Medal Sync started Ascent.</summary>
    Started,
    /// <summary>Ascent was already running.</summary>
    AlreadyRunning,
    /// <summary>Ascent's own startup entry is on, so Windows starts it; starting it too would race that entry.</summary>
    StartsItself,
    /// <summary>No Ascent installation was found.</summary>
    NotInstalled,
}

/// <summary>
/// The Ascent desktop app on this PC. Where Ascent replaces Medal, signing in to Windows starts Ascent through Medal
/// Sync, as it started Medal before, unless Ascent's own startup entry already does. Ascent is started with no
/// arguments, so its own settings (such as opening minimized) apply. Nothing here changes Ascent's entries.
/// </summary>
internal static class AscentApp
{
    public const string ExecutableName = "Ascent.exe";
    private const string ProcessName = "Ascent";

    /// <summary>
    /// The installed Ascent.exe: the path Ascent records in <c>%APPDATA%\Ascent\canonical_install.json</c>, else its
    /// default per-user folder. Null when neither exists.
    /// </summary>
    public static string? Locate(string roamingAppData, string localAppData)
    {
        string record = Path.Combine(roamingAppData, "Ascent", "canonical_install.json");
        try
        {
            if (File.Exists(record))
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(record));
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("exe_path", out var exe) && exe.ValueKind == JsonValueKind.String
                    && exe.GetString() is { Length: > 0 } path && Path.IsPathFullyQualified(path)
                    && Path.GetFileName(path).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    return path;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        string fallback = Path.Combine(localAppData, "Programs", "AscentApp", ExecutableName);
        return File.Exists(fallback) ? fallback : null;
    }

    /// <summary>
    /// True when a per-user Run value starts <paramref name="executable"/> and Windows' Startup apps switch has not
    /// turned that value off (an odd first byte under StartupApproved).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool StartsItself(RegistryKey software, string executable)
    {
        using var run = software.OpenSubKey(StartupEntries.RunSubkey);
        if (run is null) return false;
        using var approved = software.OpenSubKey(StartupEntries.StartupApprovedSubkey);
        foreach (string name in run.GetValueNames())
        {
            if (CommandExecutable(run.GetValue(name) as string) is not { } target || !SamePath(target, executable)) continue;
            bool turnedOff = approved?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
            if (!turnedOff) return true;
        }
        return false;
    }

    /// <summary>
    /// The program a Run value starts: the quoted path, or an unquoted path up to <c>.exe</c> (Ascent writes its own
    /// value unquoted). Registry text is parsed, never executed. Null when it names no fully qualified program.
    /// </summary>
    internal static string? CommandExecutable(string? command)
    {
        if (command is null) return null;
        string text = command.Trim();
        string? path;
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            path = end > 1 ? text[1..end] : null;
        }
        else
        {
            int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            path = exe > 0 && (exe + 4 == text.Length || text[exe + 4] == ' ') ? text[..(exe + 4)] : null;
        }
        return path is not null && Path.IsPathFullyQualified(path) ? path : null;
    }

    /// <summary>Decides and, when needed, starts Ascent. <paramref name="start"/> receives the executable.</summary>
    internal static AscentSignInStart AtSignIn(string? executable, Func<string, bool> startsItself, Func<bool> running,
        Action<string> start)
    {
        if (executable is null) return AscentSignInStart.NotInstalled;
        if (running()) return AscentSignInStart.AlreadyRunning;
        if (startsItself(executable)) return AscentSignInStart.StartsItself;
        start(executable);
        return AscentSignInStart.Started;
    }

    [SupportedOSPlatform("windows")]
    public static AscentSignInStart AtSignInForCurrentUser()
    {
        string? executable = Locate(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        using var software = Registry.CurrentUser.OpenSubKey("Software");
        return AtSignIn(executable, exe => software is not null && StartsItself(software, exe), IsRunning, Start);
    }

    /// <summary>
    /// Ascent running in this Windows session. Another signed-in user's Ascent (Fast User Switching) records only that
    /// user's games, so it does not count.
    /// </summary>
    private static bool IsRunning()
    {
        int session;
        using (var self = Process.GetCurrentProcess()) session = self.SessionId;
        var processes = Process.GetProcessesByName(ProcessName);
        try { return RunningIn(session, processes.Select(SessionOf)); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    /// <summary>Whether any of the processes' sessions is <paramref name="session"/>; an unreadable one (null) does not count.</summary>
    internal static bool RunningIn(int session, IEnumerable<int?> processSessions) => processSessions.Any(id => id == session);

    private static int? SessionOf(Process process)
    {
        try { return process.SessionId; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static void Start(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        Process.Start(start)?.Dispose();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
