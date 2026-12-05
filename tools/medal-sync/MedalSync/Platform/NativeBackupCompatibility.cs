using System.Runtime.Versioning;
using MedalSync.Config;
using MedalSync.Library;
using MedalSync.Util;
using Microsoft.Win32;

namespace MedalSync.Platform;

[SupportedOSPlatform("windows")]
internal static class NativeBackupCompatibility
{
    public static void Prepare(MedalSyncConfig config, MedalInstall install, LocalState state)
    {
        if (new MedalProcess(install).IsRunning()) throw new UnsafeOperationException("Quit Medal before preparing its native backup identity.");
        // Versions may change independently of the schema. Keep the exact schema,
        // stopped-process, sidecar, integrity and lineage checks for every build.
        new MedalCompatibilityGuard(install).RequireLaunch();
        string backup = config.MountedCapture.Append("Databases", $"medal-{config.AccountId}.db").Display;
        NativeBackupIdentity.Align(install.DatabasePath, backup, Path.Combine(state.BackupDirectory, "native-identity"), config.AccountId);
        // Medal consults this registry map before it reads ClipFolder from the
        // local DB. A stale old-folder map could first restore another backup.
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Medal\ClipFolders");
        object? original = key.GetValue(config.AccountId);
        if (original is string path && WindowsPath.TryParse(path, out var parsed, out _) && parsed.Equals(config.RecordingCapture)) return;
        string saved = Path.Combine(state.Root, "native-backup-originals.json");
        if (!File.Exists(saved)) AtomicFile.CreateNew(saved, Json.Serialize(new { format = 1, accountId = config.AccountId, original }));
        key.SetValue(config.AccountId, config.RecordingCapture.Display, RegistryValueKind.String);
        if (key.GetValue(config.AccountId) as string != config.RecordingCapture.Display)
            throw new UnsafeOperationException("Medal capture-folder registry readback failed.");
    }
}
