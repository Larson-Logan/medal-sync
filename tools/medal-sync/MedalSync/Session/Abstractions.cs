using MedalSync.Coordination;
using MedalSync.Library;
using MedalSync.Storage;
using MedalSync.Util;

namespace MedalSync.Session;

/// <summary>Medal's own processes on this PC.</summary>
internal interface IMedalProcess
{
    /// <summary>True while any Medal process (UI, tray, recorder, encoder) is alive.</summary>
    bool IsRunning();

    /// <summary>
    /// True while Medal is recording a game. Medal's recorder runs whenever Medal is open, so this is read from
    /// its replay buffer instead. Advisory: it changes status and pauses optional idle sync, never releases ownership.
    /// </summary>
    bool IsRecording() => false;

    /// <summary>Starts Medal normally, as the user, without elevation.</summary>
    void Launch();
}

/// <summary>Read-only update checks; never stop Medal or discard session data.</summary>
internal interface ISessionCompatibility
{
    void RequireLaunch();
    MedalVersions RequirePublish();
    string? CheckForUpdate();
}

/// <summary>This PC's own Medal library database.</summary>
internal interface ILocalLibrary
{
    string AccountId { get; }

    LibrarySnapshot Read();

    /// <summary>
    /// Columns of the shared library that the last restore had to drop because this PC's Medal
    /// used an older schema. Their values come from the shared generation when this PC publishes.
    /// </summary>
    IReadOnlyCollection<string> DroppedColumns() => [];

    /// <summary>Whether the local DB is an exact device-specific projection of the supplied shared snapshot.</summary>
    bool MatchesLocalProjection(LibrarySnapshot snapshot) => false;

    /// <summary>
    /// Empty replacement requires a checked committed history or explicit replacement review.
    /// <paramref name="keepBackup"/> keeps the backup out of the automatic prune; see <see cref="RestoreOptions.KeepBackup"/>.
    /// </summary>
    RestoreResult Restore(LibrarySnapshot snapshot, bool allowEmptyReplacement = false, bool keepBackup = false);

    /// <summary>Medal's configured capture root (<c>ClipFolder</c>), or null when unset.</summary>
    string? CaptureFolder();
}

internal sealed record MountHealth(bool Healthy, string Detail, bool Retryable = false);

/// <summary>The SSD-cached virtual drive for one session.</summary>
internal interface IClipMount
{
    bool IsRunning { get; }

    void Attach(string session) { }

    /// <summary>
    /// Starts the mount with this session's cache folder, reusing it if it already
    /// exists. Only a recording start must prove the SSD can hold a whole session;
    /// a start that only finishes uploads needs no new space.
    /// </summary>
    void Start(string session, bool forRecording);

    MountHealth Health();

    DrainVerdict Drain();

    /// <summary>
    /// True only when the drive is stopped and this session's cache holds nothing a restarted drive would upload:
    /// no files, or only clean copies of storage. Unknown cache state is false.
    /// </summary>
    bool StoppedCacheHoldsNoUploads(string session) => false;

    /// <summary>
    /// True when the drive is stopped and this session's cache may still hold a write a restarted drive would upload,
    /// such as a file written to the drive after uploads drained while the handoff was being verified. Only such a
    /// cache must not be removed. A mount with no cache of its own, such as direct storage, never holds one.
    /// </summary>
    bool StoppedCacheMayHoldUploads(string session) => false;

    /// <summary>
    /// Applies the configured upload limit for recording, or for finishing uploads after Medal exits.
    /// Null when it is in place; otherwise a notice. Never throws: a limit only changes speed.
    /// </summary>
    string? UseUploadLimit(bool recording) => null;

    /// <summary>
    /// Releases held uploads when the drive holds Medal's replay buffer: everything but buffer segments while
    /// recording, and everything once <paramref name="includeBuffer"/>. Null when nothing is held or the release
    /// worked; otherwise a notice. Never throws: a failed release only delays uploads until the hold ends.
    /// </summary>
    string? ReleaseUploads(bool includeBuffer) => null;

    /// <summary>Stops gracefully. False when it is still running afterwards.</summary>
    bool Stop();

    /// <summary>
    /// Removes a finished, fully uploaded session's cache folder and control login, after recording that
    /// <paramref name="generation"/> is committed so a failed delete leaves a recognizably safe leftover.
    /// </summary>
    void Forget(string session, long generation);

    /// <summary>Retries removal left by an earlier failed <see cref="Forget"/>. Returns what is still left; never blocks.</summary>
    IReadOnlyList<string> CleanupFinished() => [];

    /// <summary>Retains a verified stopped pre-launch session's login and cache as recovery evidence, without deleting bytes.</summary>
    void RetainAbortedStart(string session);
}

/// <summary>Checks a library's files through the mount and directly on the server.</summary>
internal interface IAssetChecker
{
    AssetReport ThroughMount(LibrarySnapshot snapshot);

    AssetReport OnServer(LibrarySnapshot snapshot);

    /// <summary>Whether a capture-root path (M:\Clips\...) exists on the server, bypassing the mount.</summary>
    bool ExistsOnServer(string capturePath);

    /// <summary>Bytes of a capture-root file on the server, or null when it is absent or its size is unknown. Only budgets downloads.</summary>
    long? SizeOnServer(string capturePath) => null;

    /// <summary>
    /// Proves the server's clip folder is reachable and is this library's, so
    /// "not on the server" means absent rather than unreachable. Throws
    /// <see cref="IOException"/> when it cannot be reached.
    /// </summary>
    void RequireServer();
}

/// <summary>
/// Keeps the PC from sleeping on its idle timer while it holds work that blocks a handoff. Advisory: a hold that
/// Windows refuses changes nothing about ownership or verification. Holds nest; dispose each one exactly once.
/// </summary>
internal interface IKeepAwake
{
    IDisposable Hold();
}

/// <summary>A hold that releases once, however often it is disposed.</summary>
internal sealed class KeepAwakeHold(Action release) : IDisposable
{
    public static readonly IDisposable None = new KeepAwakeHold(() => { });
    private int _released;

    /// <summary>A hold from <paramref name="keepAwake"/>, or none. Never throws: a failed request only lets the PC sleep as before.</summary>
    public static IDisposable Take(IKeepAwake? keepAwake)
    {
        try { return keepAwake?.Hold() ?? None; }
        catch (Exception) { return None; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) release();
    }
}

internal interface IClock
{
    DateTimeOffset Now { get; }

    void Sleep(TimeSpan duration);
}

/// <summary>Hydrates persistent local media and verifies primary storage and required replicas before handoff.</summary>
internal interface IStorageReplication
{
    /// <summary>Null when ready; otherwise a warning that recording can go ahead locally but the handoff cannot finish until the user fixes something.</summary>
    string? Prepare(LibrarySnapshot snapshot);

    /// <summary>Throws while primary storage or a required replica is unverified; names optional replicas left for a retry.</summary>
    ReplicationResult Publish(LibrarySnapshot snapshot);
}

internal sealed record ReplicationResult(IReadOnlyList<string> Deferred)
{
    public static readonly ReplicationResult None = new([]);
    public int ReadBackFiles { get; init; }
    public long ReadBackBytes { get; init; }
    public int VerifiedDestinations { get; init; }
    public string Summary => VerifiedDestinations == 0 ? "" : $" Verification read back {ReadBackFiles} file(s), {ReadBackBytes} bytes across {VerifiedDestinations} destination(s); unchanged files passed size checks.";
}

internal sealed record PendingReplica(string Name, DateTimeOffset Since, DateTimeOffset LastAttempt);

internal sealed record PendingReplicas(int Format, string LibraryId, IReadOnlyList<PendingReplica> Targets);

internal sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;

    public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
}

internal sealed record SessionOptions(
    DeviceIdentity Device,
    WindowsPath CaptureFolder,
    MedalVersions Medal,
    TimeSpan LockTimeout,
    TimeSpan DrainTimeout,
    TimeSpan PollInterval,
    bool AcceptLibraryChanges = false,
    bool ReplaceLocalLibrary = false)
{
    /// <summary>The review folder of this PC's interrupted <c>enroll --apply</c>, when one is recorded; named in its refusal.</summary>
    public string? EnrollmentFolder { get; init; }

    /// <summary>
    /// Whether a plain launch that finds the library owned elsewhere asks that PC to switch. False when Windows started
    /// Medal at sign-in: nobody here asked for Medal yet, so the owner is not interrupted. An explicit wait always asks.
    /// </summary>
    public bool AskOwnerToSwitch { get; init; } = true;
}
