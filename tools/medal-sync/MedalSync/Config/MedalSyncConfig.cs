using MedalSync.Coordination;
using MedalSync.Storage;
using MedalSync.Util;

namespace MedalSync.Config;

internal sealed record MountConfig(
    int WriteBackSeconds,
    int CacheMaxGiB,
    int MinFreeGiB,
    int CacheMaxAgeSeconds,
    int CachePollSeconds,
    int DirCacheHours,
    int Transfers,
    int ControlPort)
{
    // Keep the clip drive separate from rclone's browser sign-in (53682) and RC default (5572).
    public const int DefaultControlPort = 53684;

    /// <summary>
    /// Optional early warning, in GiB free, while recording. It must be above <see cref="MinFreeGiB"/>, which is the
    /// level reported as critical. When absent, twice the reserve and at least 10 GiB above it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SpaceWarningGiB { get; init; }

    /// <summary>Upload limit, in MiB/s, for the clip drive while Medal runs. When absent, 2 MiB/s.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? BandwidthLimitMiB { get; init; }

    /// <summary>Optional upload limit, in MiB/s, once Medal has exited and uploads are finishing. Null is unlimited.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? FinishBandwidthLimitMiB { get; init; }

    /// <summary>
    /// Optional, in seconds: while recording, hold Medal's replay-buffer segments on this PC this long instead of
    /// uploading them after <see cref="WriteBackSeconds"/>. Medal deletes them long before, which drops them from the
    /// upload queue. Every other file is released after the normal delay. Only used when the drive serves primary
    /// storage directly (server mode without a persistent local copy).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? RecordingBufferHoldSeconds { get; init; }

    public const int MinimumBufferHoldSeconds = 60;
    public const int MaximumBufferHoldSeconds = 3600;

    /// <summary>The configured upload limit while recording, or while finishing uploads.</summary>
    public int? UploadLimitMiB(bool recording) => recording ? BandwidthLimitMiB ?? 2 : FinishBandwidthLimitMiB;
}

/// <summary>A Syncthing folder that overlaps the clip destination and must ignore it.</summary>
internal sealed record SyncExclusion(string FolderId, string Pattern);

internal enum StorageMode { Server, Local, Cloud }

/// <summary>
/// Per-PC settings in the resolved Medal Sync user state directory.
/// Holds no credentials: SMB access uses the PC's existing saved login.
/// </summary>
internal sealed record MedalSyncConfig(
    int Format,
    string LibraryId,
    string AccountId,
    string CoordinationRoot,
    string Remote,
    string CaptureFolder,
    string CacheRoot,
    string RclonePath,
    MountConfig Mount,
    double MaxSessionHours,
    IReadOnlyList<SyncExclusion> SyncExclusions)
{
    public const int CurrentFormat = 1;

    /// <summary>Ownership lives on this PC in local mode, on SMB in server mode, or in the provider journal in cloud mode.</summary>
    public StorageMode StorageMode { get; init; } = StorageMode.Server;

    /// <summary>The reserved cloud journal ID shared by every PC.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CloudJournalId { get; init; }

    /// <summary>Optional persistent local storage and required media replicas.</summary>
    public ReplicationConfig? Replication { get; init; }

    /// <summary>
    /// Opt in to beta releases from dev in update checks on this PC. Off by default, and left out of the file
    /// when off, so configurations that never opt in stay readable by versions without this field.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BetaUpdates { get; init; }

    /// <summary>Optional display text for this PC. Never part of its ownership identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceLabel { get; init; }

    /// <summary>
    /// Whether this PC asks Windows not to sleep on its idle timer while a finish, idle sync or cloud retry is
    /// transferring and verifying. Absent means on; left out of the file unless set, so older versions still load it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepAwakeWhileFinishing { get; init; }

    public string MountRemote => Replication?.LocalCopyRoot ?? Remote;

    /// <summary>
    /// The replay-buffer hold for a drive started for recording, or null: none configured, or the drive serves a
    /// persistent local folder, where buffer segments never reach primary storage anyway.
    /// </summary>
    public TimeSpan? BufferHold(bool forRecording) =>
        forRecording && Mount.RecordingBufferHoldSeconds is { } hold && PersistentMediaRoot is null ? TimeSpan.FromSeconds(hold) : null;

    /// <summary>The persistent clip collection on this PC: <c>localCopyRoot</c>, or local mode's storage folder. Null when recordings only pass through the cache.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PersistentMediaRoot => Replication?.LocalCopyRoot ?? (StorageMode == StorageMode.Local ? Remote : null);

    /// <summary>Primary media on a named rclone remote instead of an SMB share or local folder.</summary>
    public bool PrimaryIsRclone => StorageMode != StorageMode.Local && ReplicationConfig.ValidRemote(Remote);

    /// <summary>The capture folder on primary storage: a share path, or an rclone path such as onedrive:MedalSync/Clips.</summary>
    public string PrimaryCapture => PrimaryIsRclone
        ? Remote.TrimEnd('/') + "/" + string.Join('/', Capture.Segments) : ServerCapture.Display;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool RecordsDirectly => Replication?.RecordDirectly == true;

    public WindowsPath MountedCapture => RecordsDirectly
        ? WindowsPath.Parse(MountRemote) : Capture.Rebase(DriveRoot, WindowsPath.Parse(MountRemote));

    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsPath RecordingCapture => RecordsDirectly ? MountedCapture : Capture;

    public bool ClipDriveExists() => !RecordsDirectly && Directory.Exists(DriveRoot.Display);

    /// <summary>
    /// The clip-drive folder a session restore points Medal's clip folder setting back at, in every storage mode.
    /// Medal can be left recording elsewhere, for example into the local copy behind the drive after it was opened
    /// without Medal Sync. Null when Medal records directly, which relocates the library paths instead.
    /// A method, not a property, so the serialized configuration (bound into verification receipts) is unchanged.
    /// </summary>
    public string? RestoredCaptureFolder() => RecordsDirectly ? null : CaptureFolder;

    /// <summary>
    /// Written in the capture folder so a wrong or empty share is recognized. It
    /// sits inside the folder Syncthing must ignore, so it is never synchronized.
    /// </summary>
    public const string StorageMarker = ".medal-sync-library";

    public WindowsPath Capture => WindowsPath.Parse(CaptureFolder);

    public WindowsPath DriveRoot => WindowsPath.Parse(Capture.Root);

    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsPath RemoteRoot => PrimaryIsRclone
        ? throw new UnsafeOperationException("This command needs a folder primary; primary storage is the rclone remote " + Remote + ".")
        : WindowsPath.Parse(Remote);

    /// <summary>The capture folder as seen on the server, outside the mount.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowsPath ServerCapture => Capture.Rebase(DriveRoot, RemoteRoot);

    public string LibraryCoordinationDirectory => WindowsPath.Parse(CoordinationRoot).Append(LibraryId).Display;

    public string SessionCacheDirectory(string session) => WindowsPath.Parse(CacheRoot).Append(LibraryId, session).Display;

    public string ExpandedRclonePath => Environment.ExpandEnvironmentVariables(RclonePath);

    /// <summary>The clip drive's settings. A drive started only to finish uploads uses the finishing upload limit.</summary>
    public MountSettings MountSettings(string session, string logFile, bool forRecording = true) => new(
        MountRemote, Capture.Root[0], SessionCacheDirectory(session),
        BufferHold(forRecording) ?? TimeSpan.FromSeconds(Mount.WriteBackSeconds), (long)Mount.CacheMaxGiB << 30, (long)Mount.MinFreeGiB << 30,
        TimeSpan.FromSeconds(Mount.CacheMaxAgeSeconds), TimeSpan.FromSeconds(Mount.CachePollSeconds),
        TimeSpan.FromHours(Mount.DirCacheHours), Mount.Transfers, Mount.ControlPort, "Medal Clips", logFile)
    {
        BandwidthLimitMiB = Mount.UploadLimitMiB(forRecording),
    };

    public static MedalSyncConfig Load(string path)
    {
        if (!File.Exists(path)) throw new UnsafeOperationException($"medal-sync is not set up on this PC: '{path}' does not exist.");
        var config = Json.ReadFile<MedalSyncConfig>(path, "medal-sync configuration");
        config.Validate();
        return config;
    }

    public void Validate()
    {
        var problems = new List<string>();
        if (Format != CurrentFormat) problems.Add($"format {Format} is not supported");
        if (!CoordinationStore.IsValidId(LibraryId)) problems.Add("libraryId must be 32 lowercase hex characters");
        if (string.IsNullOrEmpty(AccountId) || !AccountId.All(char.IsAsciiDigit)) problems.Add("accountId must be the numeric Medal account ID");
        if (!Enum.IsDefined(StorageMode)) problems.Add("storageMode is not supported");
        if (StorageMode is StorageMode.Server or StorageMode.Cloud)
        {
            if (StorageMode == StorageMode.Server && !IsUnc(CoordinationRoot)) problems.Add("coordinationRoot must be a UNC path on the private share");
            if (StorageMode == StorageMode.Cloud)
            {
                if (!IsLocalFolder(CoordinationRoot)) problems.Add("cloud mode requires a dedicated local coordinationRoot for downloaded history");
                if (!PrimaryIsRclone) problems.Add("cloud mode requires a named rclone remote as primary storage");
                if (WindowsPath.TryParse(CaptureFolder, out var cloudCapture, out _) && string.Equals(cloudCapture.Segments.FirstOrDefault(), ".medal-sync", StringComparison.OrdinalIgnoreCase))
                    problems.Add("cloud capture must stay outside the reserved .medal-sync history folder");
                if (!ValidCloudJournalId(CloudJournalId)) problems.Add("cloud mode requires a cloudJournalId from 'storage cloud-id'; reuse it on every PC");
                if (WindowsPath.TryParse(CoordinationRoot, out var cloudCoordination, out _))
                    foreach (string other in new[] { CacheRoot, CaptureFolder })
                        if (WindowsPath.TryParse(other, out var path, out _) && (path.IsWithin(cloudCoordination) || cloudCoordination.IsWithin(path)))
                            problems.Add("cloud coordination must not overlap cache or capture paths");
            }
            if (PrimaryIsRclone)
            {
                // Recording never depends on the network: the drive serves a persistent local copy.
                if (Replication?.LocalCopyRoot is null) problems.Add("an rclone primary requires replication.localCopyRoot");
                if (Replication?.RcloneConfigPath is null) problems.Add("an rclone primary requires replication.rcloneConfigPath");
            }
            else if (!IsUnc(Remote)) problems.Add("remote must be a UNC path on the private share, or a named rclone remote and folder such as onedrive:MedalSync");
        }
        else
        {
            if (!IsLocalFolder(CoordinationRoot)) problems.Add("local mode requires a dedicated local coordinationRoot");
            if (!IsLocalFolder(Remote)) problems.Add("local mode requires a persistent local storage folder as remote");
            if (Replication?.LocalCopyRoot is not null) problems.Add("local mode already retains the remote folder; omit localCopyRoot");
            if (WindowsPath.TryParse(Remote, out var local, out _))
            {
                foreach (string other in new[] { CoordinationRoot, CacheRoot, CaptureFolder })
                    if (WindowsPath.TryParse(other, out var path, out _) && (path.IsWithin(local) || local.IsWithin(path)))
                        problems.Add("local storage must not overlap coordination, cache or capture paths");
            }
            if (WindowsPath.TryParse(CoordinationRoot, out var coordination, out _))
            {
                foreach (string other in new[] { CacheRoot, CaptureFolder })
                    if (WindowsPath.TryParse(other, out var path, out _) && (path.IsWithin(coordination) || coordination.IsWithin(path)))
                        problems.Add("local coordination must not overlap cache or capture paths");
            }
        }
        if (StorageMode != StorageMode.Cloud && CloudJournalId is not null) problems.Add("cloudJournalId is only used in cloud mode");
        if (!WindowsPath.TryParse(CaptureFolder, out var capture, out _) || capture.Root.StartsWith(@"\\", StringComparison.Ordinal) || capture.Segments.Count == 0)
        {
            problems.Add("captureFolder must be a folder on the virtual drive, such as M:\\Clips (Medal rejects drive roots)");
        }
        if (!WindowsPath.TryParse(CacheRoot, out var cache, out _) || cache.Root.StartsWith(@"\\", StringComparison.Ordinal)
            || (capture is not null && cache.Root == capture.Root))
        {
            problems.Add("cacheRoot must be a local SSD folder, not the share or the virtual drive");
        }
        if (DeviceLabel is not null && (string.IsNullOrWhiteSpace(DeviceLabel) || DeviceLabel.Length > 64
            || DeviceLabel.Any(c => char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)))
            problems.Add("deviceLabel must be 1-64 printable characters on one line");
        if (string.IsNullOrWhiteSpace(RclonePath)) problems.Add("rclonePath is required");
        if (Mount is null) problems.Add("mount settings are required");
        else if (Mount.DirCacheHours < 1 || Mount.DirCacheHours > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerHour)
            problems.Add("mount.dirCacheHours must be a positive duration within the supported range");
        if (Mount?.SpaceWarningGiB is { } warning && (warning <= Mount.MinFreeGiB || warning > 1_000_000))
            problems.Add("mount.spaceWarningGiB must be more than mount.minFreeGiB and at most 1000000");
        if (Mount?.BandwidthLimitMiB is < MountPlan.MinimumBandwidthMiB or > MountPlan.MaximumBandwidthMiB)
            problems.Add("mount.bandwidthLimitMiB must be 1 to 10000, or null for the 2 MiB/s default");
        if (Mount?.RecordingBufferHoldSeconds is { } bufferHold
            && (bufferHold is < MountConfig.MinimumBufferHoldSeconds or > MountConfig.MaximumBufferHoldSeconds || bufferHold <= Mount.WriteBackSeconds))
            problems.Add("mount.recordingBufferHoldSeconds must be 60 to 3600 and more than mount.writeBackSeconds, or null to upload buffer segments like other files");
        if (Mount?.FinishBandwidthLimitMiB is < MountPlan.MinimumBandwidthMiB or > MountPlan.MaximumBandwidthMiB)
            problems.Add("mount.finishBandwidthLimitMiB must be 1 to 10000, or null for unlimited");
        if (SyncExclusions is null) problems.Add("syncExclusions must be an array");
        else
            foreach (var exclusion in SyncExclusions)
            {
                if (exclusion is null) { problems.Add("syncExclusions cannot contain null"); continue; }
                if (string.IsNullOrWhiteSpace(exclusion.FolderId)) problems.Add("each sync exclusion requires a folderId");
                string? pattern = exclusion.Pattern;
                if (pattern is null || pattern.Length < 2 || pattern[0] != '/' || pattern.EndsWith('/') || pattern.Contains('\\')
                    || !WindowsPath.TryParse(@"X:\" + pattern[1..], out _, out _))
                    problems.Add("each sync exclusion requires one rooted folder pattern such as /Videos/Clips; no wildcards or relative segments");
            }
        if (Replication is not null) problems.AddRange(Replication.Problems(this));
        if (!double.IsFinite(MaxSessionHours) || MaxSessionHours is <= 0 or > 24) problems.Add("maxSessionHours must be between 0 and 24");
        if (problems.Count == 0)
        {
            try
            {
                // Both drives this configuration starts: the recording one (which may hold buffer segments) and the one
                // that only finishes or recovers uploads, which always uses the normal write-back delay.
                string log = WindowsPath.Parse(CacheRoot).Append("rclone.log").Display;
                MountPlan.Validate(MountSettings(new string('0', 32), log));
                MountPlan.Validate(MountSettings(new string('0', 32), log, forRecording: false));
            }
            catch (ArgumentException ex)
            {
                problems.Add(ex.Message);
            }
        }
        if (problems.Count > 0) throw new InvalidDataException("The medal-sync configuration is invalid: " + string.Join("; ", problems) + ".");
    }

    private static bool IsUnc(string value) =>
        WindowsPath.TryParse(value, out var path, out _) && path.Root.StartsWith(@"\\", StringComparison.Ordinal);

    private static bool IsLocalFolder(string value) =>
        WindowsPath.TryParse(value, out var path, out _) && !path.Root.StartsWith(@"\\", StringComparison.Ordinal) && path.Segments.Count > 0;

    internal static bool ValidCloudJournalId(string? value)
    {
        if (value is null) return false;
        int separator = value.IndexOf('.');
        if (separator < 0) return value.Length is >= 10 and <= 200 && value.All(IsJournalIdCharacter);
        return value.Length <= 1200 && value[..separator] is "onedrive" or "dropbox"
            && value.Length > separator + 10 && value[(separator + 1)..].All(IsJournalIdCharacter);
    }

    private static bool IsJournalIdCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
}
