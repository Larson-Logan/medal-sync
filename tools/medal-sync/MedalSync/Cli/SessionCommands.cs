using System.Runtime.Versioning;
using System.Text.Json;
using MedalSync.Config;
using MedalSync.Coordination;
using MedalSync.Library;
using MedalSync.Platform;
using MedalSync.Session;
using MedalSync.Storage;
using MedalSync.Util;

namespace MedalSync.Cli;

/// <summary>Commands that need this PC's configuration. The mutating ones require <c>--apply</c>.</summary>
[SupportedOSPlatform("windows")]
internal static class SessionCommands
{
    // OS compatibility protocol: older installed supervisors and setup use this same name.
    internal const string InstanceMutex = @"Local\LarsonServer.MedalSync";

    private sealed record Context(LocalState State, MedalSyncConfig Config, MedalInstall Install, DeviceIdentity Device, RotatingLog Log);

    private static Context Load()
    {
        var (state, config, install) = LoadEnvironment();
        return new Context(state, config, install, state.Device(), new RotatingLog(state.LogDirectory));
    }

    private static (LocalState State, MedalSyncConfig Config, MedalInstall Install) LoadEnvironment()
    {
        var state = LocalState.ForCurrentUser();
        var config = MedalSyncConfig.Load(state.ConfigPath);
        var install = MedalEnvironment.Locate();
        if (install.AccountId != config.AccountId)
        {
            throw new IncompatibleLibraryException($"Medal is signed in as account {install.AccountId}, but medal-sync is set up for {config.AccountId}.");
        }
        return (state, config, install);
    }

    public static int Inspect(Arguments args, TextWriter output)
    {
        bool json = args.Flag("--json");
        args.RequireAllUsed();
        var state = LocalState.ForCurrentUser();
        MedalSyncConfig? config = File.Exists(state.ConfigPath) ? MedalSyncConfig.Load(state.ConfigPath) : null;
        var report = Inventory.Collect(config, state, DateTimeOffset.UtcNow);
        output.WriteLine(json ? JsonSerializer.Serialize(report, Json.Options) : InventoryText.Render(report));
        return 0;
    }

    /// <summary>
    /// <c>diagnostics [--out FILE]</c>: prints a privacy-safe summary for support. Only <c>--out</c> saves it, to a new
    /// file, with exactly the bytes shown. Nothing is uploaded and no library, ownership or credential state changes.
    /// </summary>
    public static int Diagnostics(Arguments args, TextWriter output)
    {
        string? path = args.Value("--out");
        args.RequireAllUsed();
        string report = DiagnosticSummary.Build(DiagnosticCollector.Collect(LocalState.ForCurrentUser(), DateTimeOffset.UtcNow, AnotherInstanceRunning));
        return DiagnosticSummary.Write(report, path, output);
    }

    public static int Compatibility(Arguments args, TextWriter output)
    {
        bool json = args.Flag("--json");
        args.RequireAllUsed();
        return WriteCompatibility(MedalEnvironment.Locate(), json, output);
    }

    internal static int WriteCompatibility(MedalInstall install, bool json, TextWriter output)
    {
        var report = MedalCompatibility.Check(install);
        output.WriteLine(json ? JsonSerializer.Serialize(report, Json.Options) : report.Summary
            + (report.Compatible ? "" : " Keep unfinished sessions and caches on this PC; check for a Medal Sync update."));
        return report.Compatible ? 0 : 1;
    }

    public static int Status(Arguments args, TextWriter output)
    {
        bool json = args.Flag("--json");
        args.RequireAllUsed();
        // Read-only, like the tray: no Medal lookup, log file or device identity is created.
        var state = LocalState.ForCurrentUser();
        var config = MedalSyncConfig.Load(state.ConfigPath);
        return WriteStatus(config, state, ExistingDeviceOrNull(state), json, output);
    }

    /// <summary>A PC that never started a session has no identity yet, and so owns nothing. A damaged or copied identity still refuses.</summary>
    private static DeviceIdentity? ExistingDeviceOrNull(LocalState state) =>
        File.Exists(Path.Combine(state.Root, "device.json")) ? state.ExistingDevice() : null;

    /// <summary>
    /// Exit 3 when the coordination root or journal cannot be reached, in both text and JSON (with a JSON body),
    /// so scripts can tell an outage from a refusal. A different library or a damaged journal stays exit 1.
    /// JSON is the versioned <see cref="StatusReport"/>; its phase follows the tray's rules.
    /// </summary>
    internal static int WriteStatus(MedalSyncConfig config, LocalState state, DeviceIdentity? device, bool json, TextWriter output,
        Func<bool>? supervisorRunning = null)
    {
        var now = DateTimeOffset.UtcNow;
        var pending = LibrarySetupPending.Read(state, config);
        if (pending?.AwaitsInitialization(state, config, supervisorRunning ?? AnotherInstanceRunning) == true)
            return WritePendingSetup(config, pending, now, json, output);
        var cloudChecks = ReplicaCheckStatus.Read(state, config.LibraryId, now, config.Replication?.Targets ?? []);
        CoordinationStore store;
        OwnershipRecord journal;
        try
        {
            if (config.StorageMode != StorageMode.Cloud && !Directory.Exists(config.CoordinationRoot)) throw new StorageOfflineException("The coordination root is missing.");
            store = CoordinationStore.Open(config);
            journal = store.ReadJournal();
        }
        catch (IOException ex) when (ex is not StorageActionRequiredException)
        {
            const string waiting = "Waiting for storage: the shared library's server cannot be reached right now. Clips and any session stay on this PC.";
            if (json)
                output.WriteLine((StatusReport.Offline(config.LibraryId, waiting, StorageReplication.Pending(state, config.LibraryId),
                    StatusReport.ReadLastVerifiedAt(state.Root, config.LibraryId), now) with { CloudCopies = cloudChecks }).ToJson());
            else
            {
                output.WriteLine(waiting);
                foreach (string message in cloudChecks.SelectMany(c => c.Messages())) output.WriteLine(message);
            }
            return 3;
        }
        if (pending is not null && journal.State == OwnershipState.Clean && !LibrarySetupPending.HasSession(state)
            && !(supervisorRunning ?? AnotherInstanceRunning)())
            return WritePendingSetup(config, pending, now, json, output);
        string? nameAdvice = null;
        try { nameAdvice = DeviceNameAdvice.Read(config, state, store); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { /* Advisory only. */ }
        if (json)
        {
            var desktop = DesktopStatus.Read(state, config.LibraryId, journal, device, (supervisorRunning ?? AnotherInstanceRunning)(), now, cloudChecks);
            if (nameAdvice is not null) desktop = desktop with { NextAction = desktop.NextAction + " " + nameAdvice };
            var report = StatusReport.Reached(config.LibraryId, journal, device, desktop, store.PendingRequests(now), store.StaleRequests(now),
                StorageReplication.Pending(state, config.LibraryId), StatusReport.ReadLastVerifiedAt(state.Root, config.LibraryId), now)
                with { ReplicaRetry = ReplicaRetryStatus.Read(state, config.LibraryId, now), CloudCopies = cloudChecks };
            output.WriteLine(report.ToJson());
            return 0;
        }
        if (config.RecordsDirectly && journal.State == OwnershipState.Active && journal.Owner?.DeviceId == device?.DeviceId)
        {
            var desktop = DesktopStatus.Read(state, config.LibraryId, journal, device, (supervisorRunning ?? AnotherInstanceRunning)(), now, cloudChecks);
            output.WriteLine($"{desktop.Title}: {desktop.NextAction}");
        }
        else output.WriteLine(StatusText.For(journal, device ?? DesktopStatus.NoDevice, config.ClipDriveExists()));
        if (nameAdvice is not null) output.WriteLine(nameAdvice);
        foreach (var request in store.PendingRequests(now)) output.WriteLine($"Waiting to switch: {request.Device.DisplayName} since {request.RequestedAt:yyyy-MM-dd HH:mm} UTC.");
        foreach (var request in store.StaleRequests(now))
            output.WriteLine($"Old switch request from {request.Device.DisplayName} ({request.RequestedAt:yyyy-MM-dd HH:mm} UTC) is ignored; the next session removes it.");
        foreach (var replica in StorageReplication.Pending(state, config.LibraryId))
            output.WriteLine($"Cloud copy '{replica.Name}' is pending since {replica.Since:yyyy-MM-dd HH:mm} UTC; retry while Ready with 'medal-sync replicate retry --apply', or on the next finish.");
        if (ReplicaRetryStatus.Read(state, config.LibraryId, now) is { } retry)
            output.WriteLine($"Cloud retry (generation {retry.Generation}): {retry.Message}");
        foreach (string message in cloudChecks.SelectMany(c => c.Messages())) output.WriteLine(message);
        foreach (var item in StorageCheckReport.Outstanding(state, config.LibraryId))
            output.WriteLine($"Storage needs attention: {item.Detail} Run 'medal-sync storage check' after fixing it.");
        return 0;
    }

    private static int WritePendingSetup(MedalSyncConfig config, LibrarySetupPending pending, DateTimeOffset now, bool json, TextWriter output)
    {
        var setup = DesktopStatus.SetupPending(pending, now);
        if (json)
            output.WriteLine((StatusReport.Offline(config.LibraryId, setup.NextAction, [], null, now) with
            { Phase = setup.Phase, Title = setup.Title, NextAction = setup.NextAction, Storage = "not_checked" }).ToJson());
        else output.WriteLine(setup.Title + ": " + setup.NextAction);
        return 1;
    }

    /// <summary>
    /// Read-only status client: never creates device identity, mount credentials or a handoff request. It keeps the
    /// open library between reads; see <see cref="DesktopStatusSource"/>.
    /// </summary>
    internal static DesktopStatus ReadDesktopStatus() => StatusView.Read();

    private static readonly DesktopStatusSource StatusView = new(LocalState.ForCurrentUser, AnotherInstanceRunning);

    public static int MountPlanCommand(Arguments args, TextWriter output)
    {
        args.RequireAllUsed();
        return WriteMountPlan(LocalState.ForCurrentUser(), output);
    }

    /// <summary>
    /// Plans with a valid sample session ID so the cache and log paths pass the
    /// normal validation, then shows a readable placeholder. Read-only: no
    /// device identity, session login, mount or share access.
    /// </summary>
    internal static int WriteMountPlan(LocalState state, TextWriter output)
    {
        const string placeholder = "<session>";
        var config = MedalSyncConfig.Load(state.ConfigPath);
        if (config.RecordsDirectly)
        {
            output.WriteLine($"Medal records directly to {config.RecordingCapture.Display}.");
            return 0;
        }
        string sample = new('0', 32);
        var settings = config.MountSettings(sample, Path.Combine(state.LogDirectory, $"rclone-{sample}.log"));
        var shown = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [settings.CacheDirectory] = settings.CacheDirectory[..^sample.Length] + placeholder,
            [settings.LogFile] = Path.Combine(state.LogDirectory, $"rclone-{placeholder}.log"),
        };
        output.WriteLine("Control login comes from RCLONE_RC_USER / RCLONE_RC_PASS, never the command line:");
        output.WriteLine(string.Join(' ', MountPlan.Arguments(settings).Select(a => shown.GetValueOrDefault(a, a)).Prepend(config.ExpandedRclonePath)
            .Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a)));
        return 0;
    }

    /// <summary>
    /// <c>storage init-primary [--apply]</c>: marks a new, empty primary (share folder or rclone remote) for this
    /// library so primaries can be switched. The next finish uploads and verifies every referenced clip there.
    /// </summary>
    public static int InitPrimary(Arguments args, TextWriter output)
    {
        bool apply = args.Flag("--apply");
        args.RequireAllUsed();
        var state = LocalState.ForCurrentUser();
        var config = MedalSyncConfig.Load(state.ConfigPath);
        using var instance = SingleInstance();
        if (Directory.Exists(config.LibraryCoordinationDirectory)
            && CoordinationStore.Open(config).ReadJournal().State != OwnershipState.Clean)
            throw new UnsafeOperationException("Finish the existing session before initializing another primary.");
        return WritePrimaryInitialization(config, state, apply, output);
    }

    internal static int WritePrimaryInitialization(MedalSyncConfig config, LocalState state, bool apply, TextWriter output)
    {
        if (config.StorageMode == StorageMode.Cloud) throw new UnsafeOperationException("Cloud mode binds its Drive folder to the journal. Use init on the first PC; changing primaries needs a reviewed migration.");
        if (config.StorageMode == StorageMode.Local) throw new UnsafeOperationException("Local mode keeps media in its own folder; there is no primary to initialize.");
        if (config.Replication?.LocalCopyRoot is null)
            throw new UnsafeOperationException("Switching primaries requires replication.localCopyRoot, so this PC holds every clip to upload.");
        output.WriteLine($"Primary storage: {config.PrimaryCapture}.");
        if (!apply)
        {
            output.WriteLine("Preview only. With --apply this writes the library marker to an empty folder, or verifies an existing marker. Nothing is deleted.");
            return 0;
        }
        if (PrimaryStorage.Checker(config, state) is RcloneAssetChecker remote) remote.Initialize(allowExistingMedia: false);
        else
        {
            string folder = config.ServerCapture.Display;
            if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, MedalSyncConfig.StorageMarker)) && Directory.EnumerateFileSystemEntries(folder).Any())
                throw new UnsafeOperationException($"{folder} already contains files but no marker; choose an empty dedicated folder.");
            StorageIdentity.Initialize(folder, config.LibraryId);
            PrimaryStorage.Checker(config, state).RequireServer();
        }
        output.WriteLine("Primary storage is ready. The next finish uploads and verifies every referenced clip from this PC's local copy.");
        return 0;
    }

    /// <summary><c>init --apply</c>: creates the shared library (generation 0) from this PC's stopped library.</summary>
    public static int Init(Arguments args, TextWriter output)
    {
        bool apply = args.Flag("--apply");
        args.RequireAllUsed();
        var (state, config, install) = LoadEnvironment();
        using var instance = SingleInstance();
        return InitLibrary(state, config, install, apply, output);
    }

    internal static int InitLibrary(LocalState state, MedalSyncConfig config, MedalInstall install, bool apply, TextWriter output)
    {
        if (!apply) _ = ExistingDeviceOrNull(state);
        if (new MedalProcess(install).IsRunning()) throw new UnsafeOperationException("Quit Medal from its tray icon first.");
        var snapshot = LibraryDatabase.ReadSnapshot(install.DatabasePath, install.AccountId);
        if (config.StorageMode == StorageMode.Cloud)
            return InitCloud(state, config, install, snapshot, apply, output);
        var checker = PrimaryStorage.Checker(config, state);
        var onServer = checker.OnServer(snapshot);
        var blocking = onServer.Blocking.ToList();
        output.WriteLine($"Library: {LibraryCommands.Counts(snapshot)}; {onServer.Items.Count} file references, {blocking.Count} not usable on the server.");
        if (blocking.Count > 0)
        {
            foreach (var item in blocking.Take(10)) output.WriteLine($"  {item.Reference.Path}: {item.Problem}");
            throw new UnsafeOperationException("Every library file must be on the server (Medal's own storage move) before the shared library is created.");
        }
        if (!apply)
        {
            output.WriteLine($"Preview only. With --apply this creates {config.LibraryCoordinationDirectory} and the storage marker.");
            return 0;
        }
        var device = state.Device();
        if (checker is RcloneAssetChecker remote) remote.Initialize(allowExistingMedia: true);
        else StorageIdentity.Initialize(config.ServerCapture.Display, config.LibraryId);
        CoordinationStore.Create(config, snapshot, AssetManifest.From(onServer),
            device, SessionCoordinator.NewId(), install.Versions, DateTimeOffset.UtcNow);
        new RotatingLog(state.LogDirectory).Write($"init: generation 0 created from {LibraryCommands.Counts(snapshot)}");
        output.WriteLine("Shared library created as generation 0.");
        LibrarySetupPending.Read(state, config)?.Complete(state, config);
        return 0;
    }

    internal static int CloudId(Arguments args, TextWriter output)
    {
        string remote = args.Required("--remote");
        string credentials = args.Required("--rclone-config");
        string rclone = args.Value("--rclone-path") ?? ConfigCommands.DefaultRclonePath();
        args.RequireAllUsed();
        output.WriteLine(CloudJournalProvider.Reserve(Environment.ExpandEnvironmentVariables(rclone), remote, credentials));
        return 0;
    }

    private static int InitCloud(LocalState state, MedalSyncConfig config, MedalInstall install, LibrarySnapshot snapshot, bool apply, TextWriter output)
    {
        var report = new ShareAssetChecker(config.Capture, config.MountedCapture, config.LibraryId, new FileSystemProbe()).OnServer(snapshot);
        if (report.Blocking.Any()) throw new UnsafeOperationException("Cloud initialization requires all referenced media in the persistent local copy. Preview 'relocate --from ORIGINAL_FOLDER' first.");
        output.WriteLine($"Cloud library {config.LibraryId}; journal {config.CloudJournalId}; {report.Items.Count} media references.");
        if (!apply) { output.WriteLine("Preview only. --apply uploads and verifies local media and generation 0, then creates the cloud ownership journal."); return 0; }
        if (CloudJournalProvider.For(config).Exists()) throw new UnsafeOperationException("The cloud journal already exists. Join or recover that library; it was not reinitialized.");
        var device = state.Device();
        var checker = new RcloneAssetChecker(config, state);
        checker.Initialize(allowExistingMedia: true);
        StorageIdentity.Initialize(config.MountedCapture.Display, config.LibraryId);
        new StorageReplication(config with { Replication = config.Replication! with { ConflictPolicy = ReplicaConflictPolicy.Stop } }, state, () =>
        {
            if (new MedalProcess(install).IsRunning()) throw new UnsafeOperationException("Quit Medal before initializing cloud storage.");
        }, primary: checker).Publish(snapshot);
        CoordinationStore.Create(config, snapshot, AssetManifest.From(report), device, SessionCoordinator.NewId(), install.Versions, DateTimeOffset.UtcNow);
        output.WriteLine("Cloud library created. Reuse this library ID and cloud journal ID on the other PC; keep its own device identity.");
        LibrarySetupPending.Read(state, config)?.Complete(state, config);
        return 0;
    }

    /// <summary>
    /// <c>launch</c>: starts Medal through medal-sync and supervises it until it exits.
    /// <paramref name="notify"/> also receives the supervisor's messages (the
    /// windowless launcher shows them).
    /// </summary>
    public static int Launch(Arguments args, TextWriter output, Action<string>? notify = null,
        Func<LibraryChangeReview, bool>? reviewLibraryChanges = null, SessionShutdown? shutdown = null,
        Func<HandoffWaitOffer, HandoffChoice>? offerHandoffWait = null, bool atSignIn = false)
    {
        bool replaceLocal = args.Flag("--replace-local-library");
        var wait = WaitSeconds(args.Value("--wait-for-server"));
        var handoff = HandoffWait.ParseSeconds(args.Value("--wait-for-handoff"));
        bool quiet = args.Flag("--no-switch-request");
        if (quiet && handoff is not null) throw new UsageException("--no-switch-request cannot be combined with --wait-for-handoff, which always asks the other PC to switch.");
        string? link = args.Value("--medal-link");
        if (link is not null) link = MedalLink.Require(link);
        args.RequireAllUsed();
        var context = Load();
        using var instance = SingleInstance();
        shutdown ??= new SessionShutdown(new SystemClock());
        using var retry = ReplicaRetryInterlock.Launch();
        using var status = new DesktopStatusPublisher(context.State, context.Config.LibraryId, context.Config.AccountId, context.Device.DeviceId);
        using var sessionEnd = new WindowsSessionEnd(shutdown, context.Log.Write);
        // At sign-in the network or WARP can still be starting; an unreachable
        // server after the wait is reported by the normal checks below.
        if (!Waiting.Until(() => shutdown.Ending || context.Config.StorageMode == StorageMode.Cloud || Directory.Exists(context.Config.CoordinationRoot), wait, TimeSpan.FromSeconds(5), new SystemClock()))
        {
            context.Log.Write($"launch: the server was still unreachable after {wait.TotalSeconds:0} s");
        }
        if (shutdown.Ending) return 3;
        if (context.Config.StorageMode != StorageMode.Cloud && !Directory.Exists(context.Config.CoordinationRoot))
            return ReportJournalFailure(context, output, status, "launch");
        GuardStartup(context);
        CoordinationStore store;
        OwnershipRecord journal;
        try
        {
            (store, journal) = ReadSessionJournal(context.Config, shutdown.RequireTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReportJournalFailure(context, output, status, "launch", ex);
        }
        var (coordinator, mount) = Coordinator(context, store, acceptChanges: false, replaceLocal, reviewLibraryChanges, shutdown, link, status.Report,
            StorageCheck.HasRemotes(context.Config) ? () => CheckStorageBeforeLaunch(context, shutdown) : null, askOwnerToSwitch: !quiet);
        if (journal.Owner?.DeviceId == context.Device.DeviceId) mount.Attach(journal.SessionId!);
        var outcome = LaunchOrWait(context, output, coordinator, handoff, shutdown, offerHandoffWait, atSignIn);
        Report(context, output, $"launch: {outcome.Status}: {outcome.Message}");
        // Recording can go ahead, but the user should learn now, not after the session, that the handoff will need them.
        if (outcome.Warning is { } warning && !shutdown.SuppressUi) Notify(notify, warning);
        if (outcome.Status == LaunchStatus.RecoveredPreviousSession) return 0;
        if (outcome.Status is not (LaunchStatus.Started or LaunchStatus.AlreadyRunning or LaunchStatus.FinishingPreviousSession))
            return outcome.Status == LaunchStatus.Waiting ? 3 : 1;
        // A recovered, already-running session must pass the coordinator's drive
        // and ownership checks before it receives a link.
        if (outcome.Status == LaunchStatus.AlreadyRunning && link is not null)
        {
            // This process just took over a running session that nobody supervises. Passing the link on is only a
            // convenience, so a failure to open it is reported and supervision still starts.
            try
            {
                if (!shutdown.TryLaunch(() => new MedalProcess(context.Install).Open(link))) return 3;
            }
            catch (MedalSyncException ex)
            {
                Report(context, output, "launch: the Medal link could not be opened: " + ex.Message);
                if (!shutdown.SuppressUi) Notify(notify, ex.Message);
            }
        }
        // A Medal update can restore its own startup entries while it runs.
        var finished = WithCtrlC(cancel =>
        {
            using (new Timer(_ => { if (!shutdown.Ending) GuardStartup(context); }, null, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1)))
            {
                return coordinator.Supervise(outcome.Session!, m =>
                {
                    Report(context, output, m);
                    if (!shutdown.SuppressUi) Notify(notify, m);
                }, cancel.Token, outcome.PendingFinish);
            }
        });
        if (!shutdown.Ending) GuardStartup(context);
        Report(context, output, $"finish: {finished.Status}: {finished.Message}");
        return finished.Status is FinishStatus.Published or FinishStatus.Unchanged ? 0 : finished.Status == FinishStatus.Pending ? 3 : 1;
    }

    /// <summary>How long the desktop launcher's "wait and open when ready" choice keeps checking.</summary>
    internal static readonly TimeSpan OfferedHandoffWait = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Waits for another PC only when asked: <c>--wait-for-handoff</c>, or the launcher's offer after a plain launch
    /// found the library owned elsewhere. Otherwise this is the unchanged immediate launch. Ctrl+C stops a wait.
    /// </summary>
    private static LaunchOutcome LaunchOrWait(Context context, TextWriter output, SessionCoordinator coordinator, TimeSpan? handoff,
        SessionShutdown shutdown, Func<HandoffWaitOffer, HandoffChoice>? offerHandoffWait, bool atSignIn)
    {
        if (handoff is { } timeout)
        {
            object? last = null;
            return WaitWithCtrlC(cancelled => coordinator.LaunchWhenReleased(new HandoffWait(timeout, cancelled, update =>
            {
                // One line per change, not per check.
                var key = (update.Owner, update.State, update.Fresh, update.QuietSince);
                if (key.Equals(last)) return;
                last = key;
                Report(context, output, "launch: waiting: " + update.Describe());
            })));
        }
        var outcome = coordinator.Launch(atSignIn);
        if (outcome.Wait != LaunchWait.OwnedElsewhere || offerHandoffWait is null || shutdown.SuppressUi) return outcome;
        var recovery = outcome.Journal is { } journal && SessionCoordinator.CanUseLastSync(journal) ? journal : null;
        var choice = offerHandoffWait(new HandoffWaitOffer(outcome.Message, OfferedHandoffWait, recovery));
        var view = choice.View;
        if (choice.UseLastSync && recovery is not null && !shutdown.SuppressUi)
        {
            view?.Dispose();
            return coordinator.UseLastSync(recovery);
        }
        if (view is null || shutdown.SuppressUi)
        {
            view?.Dispose();
            return outcome;
        }
        using (view)
        {
            context.Log.Write($"launch: waiting up to {HandoffWaitUpdate.Duration(OfferedHandoffWait)} for the other PC to hand off");
            return WaitWithCtrlC(cancelled => coordinator.LaunchWhenReleased(
                new HandoffWait(OfferedHandoffWait, () => view.Cancelled || cancelled(), view.Update)));
        }
    }

    private static LaunchOutcome WaitWithCtrlC(Func<Func<bool>, LaunchOutcome> wait) =>
        WithCtrlC(cancel => wait(() => cancel.IsCancellationRequested));

    /// <summary>
    /// Runs with Ctrl+C cancelling the given source, and removes the handler before the source is disposed, so a
    /// late Ctrl+C never touches a disposed source.
    /// </summary>
    private static T WithCtrlC<T>(Func<CancellationTokenSource, T> run)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        // The windowless launcher may have no console to register with; its waiting window has Cancel instead.
        bool registered;
        try
        {
            Console.CancelKeyPress += stop;
            registered = true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
        {
            registered = false;
        }
        try { return run(cancel); }
        finally { if (registered) Console.CancelKeyPress -= stop; }
    }

    private static TimeSpan WaitSeconds(string? value)
    {
        if (value is null) return TimeSpan.Zero;
        return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int seconds) && seconds <= 600
            ? TimeSpan.FromSeconds(seconds)
            : throw new UsageException("--wait-for-server takes a whole number of seconds up to 600.");
    }

    /// <summary>Keeps the Run value and medal:// handler on the launcher once startup is rewired; never fails a launch.</summary>
    private static void GuardStartup(Context context) => GuardStartup(
        () => StartupEntries.EnforceExisting(context.State.Root, AppContext.BaseDirectory),
        context.Log.Write);

    /// <summary>
    /// Never throws. It also runs on a timer thread, where an unhandled exception would end the supervisor
    /// while Medal is still running, so the layout check, the repair and the log write are all guarded.
    /// </summary>
    internal static void GuardStartup(Func<IEnumerable<string>> enforce, Action<string> log)
    {
        try
        {
            foreach (string change in enforce()) log("startup: " + change);
        }
        catch (Exception ex)
        {
            try { log("startup: check failed: " + ex.Message); }
            catch (Exception) { /* Logging is advisory. */ }
        }
    }

    /// <summary>A notice is advisory: a failed view or write never ends supervision.</summary>
    private static void Notify(Action<string>? notify, string message)
    {
        try { notify?.Invoke(message); }
        catch (Exception) { /* Dropped; the session continues. */ }
    }

    /// <summary>True while another medal-sync on this PC (for example a supervising launcher) holds the instance lock.</summary>
    internal static bool AnotherInstanceRunning() => AnotherInstanceRunning(InstanceMutex);

    internal static bool AnotherInstanceRunning(string mutexName)
    {
        // Probes must not observe each other's temporary ownership of the legacy lock.
        using var probe = InstanceProbeLock(mutexName);
        using var mutex = new Mutex(initiallyOwned: false, mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.Zero)) return true;
        }
        catch (AbandonedMutexException)
        {
            // A crashed instance left it; it is ours now and nobody else holds it.
        }
        mutex.ReleaseMutex();
        return false;
    }

    public static int Finish(Arguments args, TextWriter output)
    {
        bool accept = args.Flag("--accept-library-changes");
        args.RequireAllUsed();
        return FinishOwnSession(output, accept);
    }

    /// <summary>
    /// The finish of this PC's unfinished session, as <c>finish</c> runs it; also run right after a cloud-primary
    /// <c>enroll --apply</c> hands its session over. Exit 0 when Ready, 3 while pending, 1 when blocked.
    /// </summary>
    internal static int FinishOwnSession(TextWriter output, bool accept = false)
    {
        var context = Load();
        using var instance = SingleInstance();
        var shutdown = new SessionShutdown(new SystemClock());
        using var retry = ReplicaRetryInterlock.Launch();
        using var sessionEnd = new WindowsSessionEnd(shutdown, context.Log.Write);
        using var status = new DesktopStatusPublisher(context.State, context.Config.LibraryId, context.Config.AccountId, context.Device.DeviceId);
        CoordinationStore store;
        OwnershipRecord journal;
        try { (store, journal) = ReadSessionJournal(context.Config, shutdown.RequireTime); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReportJournalFailure(context, output, status, "finish", ex);
        }
        if (journal.State == OwnershipState.Migrated) throw new UnsafeOperationException(Ownership.MigratedMessage);
        if (journal.State == OwnershipState.Maintenance)
            throw new UnsafeOperationException($"The library is held for '{journal.Reason}' on {journal.Owner?.DisplayName}. Retry that command on its owner PC.");
        if (journal.State == OwnershipState.Migrating)
            throw new UnsafeOperationException("A migration holds the library. Apply the same migration review to continue.");
        if (journal.Owner?.DeviceId != context.Device.DeviceId)
        {
            output.WriteLine("This PC has no unfinished session.");
            return 0;
        }
        var (coordinator, mount) = Coordinator(context, store, accept, shutdown: shutdown, progress: status.Report);
        mount.Attach(journal.SessionId!);
        var finished = coordinator.Finish(journal.SessionId!);
        Report(context, output, $"finish: {finished.Status}: {finished.Message}");
        if (finished.Status is FinishStatus.Published or FinishStatus.Unchanged)
            LibrarySetupPending.Read(context.State, context.Config)?.Complete(context.State, context.Config);
        return finished.Status is FinishStatus.Published or FinishStatus.Unchanged ? 0 : finished.Status == FinishStatus.Pending ? 3 : 1;
    }

    public static int RecoverStart(Arguments args, TextWriter output)
    {
        string session = args.Required("--session");
        bool apply = args.Flag("--apply");
        args.RequireAllUsed();
        if (!CoordinationStore.IsValidId(session)) throw new UsageException("--session must be 32 lowercase hex characters.");
        using var instance = SingleInstance();
        var state = LocalState.ForCurrentUser();
        string fingerprint = Hashing.Sha256File(state.ConfigPath);
        var config = MedalSyncConfig.Load(state.ConfigPath);
        var device = state.ExistingDevice();
        var install = MedalEnvironment.Locate();
        if (install.AccountId != config.AccountId) throw new IncompatibleLibraryException("Medal's account differs from this configuration.");
        var store = CoordinationStore.Open(config);
        var recovery = new AbortedStartRecovery(config, state, store, () =>
        {
            if (Hashing.Sha256File(state.ConfigPath) != fingerprint || state.ExistingDevice().DeviceId != device.DeviceId)
                throw new UnsafeOperationException("Configuration or device identity changed; review recovery again.");
            if (new MedalProcess(install).IsRunning() || config.ClipDriveExists())
                throw new UnsafeOperationException("Quit Medal normally and stop its clip drive through session recovery before recovering an orphan login.");
        });
        output.WriteLine(recovery.Run(session, apply));
        return 0;
    }

    /// <summary><c>abandon --session ID --reason TEXT --apply</c>: explicit recovery when the owner PC is lost.</summary>
    public static int Abandon(Arguments args, TextWriter output)
    {
        string session = args.Required("--session");
        string reason = args.Required("--reason");
        bool apply = args.Flag("--apply");
        args.RequireAllUsed();
        var context = Load();
        using var instance = SingleInstance();
        var store = CoordinationStore.Open(context.Config);
        return WriteAbandon(store, context.Device, session, reason, apply, output, context.Log.Write);
    }

    /// <summary>
    /// The preview runs the same checks as apply, so it refuses exactly when apply would.
    /// Apply checks again under the writer lock.
    /// </summary>
    internal static int WriteAbandon(CoordinationStore store, DeviceIdentity device, string session, string reason, bool apply,
        TextWriter output, Action<string> log)
    {
        var journal = store.ReadJournal();
        output.WriteLine(StatusText.For(journal, device));
        _ = Ownership.Abandon(journal, device, session, reason, DateTimeOffset.UtcNow);
        output.WriteLine(journal.State == OwnershipState.Maintenance
            ? $"This clears '{journal.Reason}' on {journal.Owner?.DisplayName} at generation {journal.CommittedGeneration}. Confirm that the owning PC has stopped the command and cannot resume it before applying."
            : $"Abandoning returns the library to generation {journal.CommittedGeneration}. Clips and edits made in session {journal.SessionId} "
                + $"that were not published stay only on {journal.Owner?.DisplayName ?? "that PC"} and its cache, and must be reconciled by hand.");
        if (!apply)
        {
            output.WriteLine("Preview only; add --apply to abandon.");
            return 0;
        }
        var next = store.Update(r => r == journal ? Ownership.Abandon(r, device, session, reason, DateTimeOffset.UtcNow)
            : throw new OwnershipConflictException("Ownership changed during review. Run abandon again to review the current state."), TimeSpan.FromSeconds(10));
        log($"abandon: {next.Reason}");
        output.WriteLine($"Done: {next.Reason}");
        return 0;
    }

    /// <summary>
    /// <c>spike start|status|stop --config FILE</c>: the Gate B mount experiment with
    /// the production mount code, against a disposable remote only. It never
    /// touches the journal, the library database or Medal's settings.
    /// </summary>
    public static int Spike(string action, Arguments args, TextWriter output)
    {
        string configPath = args.Required("--config");
        args.RequireAllUsed();
        var config = MedalSyncConfig.Load(configPath);
        if (!config.RemoteRoot.Segments.LastOrDefault("").Contains("spike", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsafeOperationException("The spike only runs against a disposable remote whose folder name contains 'spike'.");
        }
        var state = LocalState.ForCurrentUser();
        string sessionFile = Path.Combine(state.Root, "spike-session.txt");
        var clock = new SystemClock();
        var mount = new RcloneClipMount(config, state, 15, clock);
        switch (action)
        {
            case "start":
                Directory.CreateDirectory(config.ServerCapture.Display);
                string marker = config.ServerCapture.Append(MedalSyncConfig.StorageMarker).Display;
                if (!File.Exists(marker)) AtomicFile.CreateNew(marker, System.Text.Encoding.UTF8.GetBytes(config.LibraryId + "\n"));
                string session = SessionCoordinator.NewId();
                Directory.CreateDirectory(state.Root);
                File.WriteAllText(sessionFile, session);
                mount.Start(session, forRecording: true);
                output.WriteLine($"Spike mounted: {mount.Health().Detail} Capture folder for the test: {config.Capture.Display}");
                return 0;
            case "status":
            case "stop":
                if (!File.Exists(sessionFile)) throw new UnsafeOperationException("No spike session is recorded on this PC.");
                mount.Attach(File.ReadAllText(sessionFile).Trim());
                if (action == "status")
                {
                    var health = mount.Health();
                    var drain = mount.Drain();
                    output.WriteLine($"Health: {(health.Healthy ? "ok" : "PROBLEM")} - {health.Detail}");
                    output.WriteLine($"Uploads: {drain.State} {string.Join(" ", drain.Reasons)}");
                    return health.Healthy ? 0 : 1;
                }
                var beforeStop = mount.Drain();
                if (beforeStop.State != DrainState.Drained)
                    throw new UnsafeOperationException($"Spike uploads are {beforeStop.State}; keep the mount and cache until status says Drained. {string.Join(" ", beforeStop.Reasons)}");
                bool stopped = mount.Stop();
                output.WriteLine(stopped ? "Spike drive stopped; its cache folder is kept for inspection." : "The spike drive is still running.");
                return stopped ? 0 : 1;
            default:
                throw new UsageException("spike takes start, status or stop.");
        }
    }

    /// <summary>Watches the SSD cache and any persistent clip folder while Medal records.</summary>
    private static SpacePressureMonitor SpaceMonitor(MedalSyncConfig config, double bitrate)
    {
        var (warning, critical) = SpacePressureMonitor.Thresholds(config.Mount.MinFreeGiB, config.Mount.SpaceWarningGiB);
        List<WatchedFolder> folders = config.RecordsDirectly ? [] : [new("SSD cache", config.CacheRoot)];
        if (config.PersistentMediaRoot is { } persistent) folders.Add(new("persistent clip folder", persistent));
        return new SpacePressureMonitor(folders, warning, critical, StorageVolume.Describe, bitrate);
    }

    private static (SessionCoordinator, IClipMount) Coordinator(Context context, CoordinationStore store, bool acceptChanges,
        bool replaceLocal = false, Func<LibraryChangeReview, bool>? reviewLibraryChanges = null, SessionShutdown? shutdown = null,
        string? launchLink = null, Action<SessionProgress>? progress = null, Func<LaunchPreflight>? preflight = null, bool askOwnerToSwitch = true)
    {
        var clock = new SystemClock();
        double bitrate;
        using (var connection = LibraryDatabase.OpenReadOnly(context.Install.DatabasePath))
        {
            bitrate = double.TryParse(LibraryDatabase.ReadSetting(connection, null, "Bitrate"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double b) && b > 0 ? b : throw new UnsafeOperationException("Medal's recording bitrate is not set.");
        }
        var config = context.Config;
        IClipMount mount = config.RecordsDirectly
            ? new DirectClipStorage(config, context.State, bitrate)
            : new RcloneClipMount(config, context.State, bitrate, clock);
        var library = new SqliteLocalLibrary(context.Install.DatabasePath, context.Install.AccountId, context.State.BackupDirectory, clock,
            config.RestoredCaptureFolder(),
            config.RecordsDirectly ? config.Capture : null, config.RecordsDirectly ? config.RecordingCapture : null);
        var checker = PrimaryStorage.Checker(context.Config, context.State, () => shutdown?.RequireTime());
        var idle = new WindowsIdle();
        var idleMedia = new IdleMediaSync(context.Config, context.State, clock);
        var options = new SessionOptions(context.Device, config.RecordingCapture, context.Install.Versions,
            TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5), acceptChanges, replaceLocal)
        {
            EnrollmentFolder = EnrollmentOwnership.PendingFolder(context.State.Root),
            AskOwnerToSwitch = askOwnerToSwitch,
        };
        return (new SessionCoordinator(store, library, mount, new MedalProcess(context.Install, launchLink, capture: config.RecordingCapture), checker, clock, options,
            () => NativeBackupCompatibility.Prepare(context.Config, context.Install, context.State),
            reviewLibraryChanges is null ? null : review =>
            {
                if (shutdown?.SuppressUi == true || !reviewLibraryChanges(review) || shutdown?.SuppressUi == true) return false;
                // Retain both sides and the exact approval before publishing. Failure to save blocks acceptance.
                SaveReviewedChanges(context.State.BackupDirectory, review);
                context.Log.Write($"review: accepted {review.Changes.Count} change(s) in session {review.SessionId}, digest {review.After.Digest()}");
                return true;
            }, shutdown, context.Config.Replication is null ? null : new StorageReplication(context.Config, context.State, () =>
            {
                shutdown?.RequireTime();
                if (new MedalProcess(context.Install).IsRunning())
                    throw new IOException("Medal reopened during replication. Quit normally, then retry finish on this PC.");
            }, progress: progress, primary: checker), new MedalCompatibilityGuard(context.Install), progress, SpaceMonitor(context.Config, bitrate), preflight,
            idle.IsIdle, idleMedia.Sync, guard => PrimaryStorage.Checker(context.Config, context.State, guard), KeepAwake(context)), mount);
    }

    /// <summary>
    /// The process-wide keep-awake request, or null when <c>keepAwakeWhileFinishing</c> is false. Its handle closes
    /// with the process; every hold is released as soon as its work ends.
    /// </summary>
    private static IKeepAwake? KeepAwake(Context context) => KeepAwake(context.Config, context.Log.Write);

    internal static IKeepAwake? KeepAwake(MedalSyncConfig config, Action<string> log)
    {
        if (config.KeepAwakeWhileFinishing == false) return null;
        lock (KeepAwakeGate) return _keepAwake ??= new WindowsKeepAwake(log);
    }

    private static readonly object KeepAwakeGate = new();
    private static WindowsKeepAwake? _keepAwake;

    /// <summary>
    /// Runs before ownership is taken. Never throws: a check that cannot run is logged and launch continues,
    /// because finish still verifies every required copy.
    /// </summary>
    private static LaunchPreflight CheckStorageBeforeLaunch(Context context, SessionShutdown shutdown)
    {
        try
        {
            var report = StorageCheck.Run(context.Config, DateTimeOffset.UtcNow, requireTime: shutdown.RequireTime);
            report.Save(context.State);
            foreach (var item in report.Remotes.Where(r => r.Result != StorageCheckResult.Ok))
                context.Log.Write($"storage check: {item.Label}: {item.Result}");
            return StorageCheck.Verdict(report, context.Config.Replication?.CredentialCheck ?? CredentialCheckPolicy.Warn);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or AggregateException)
        {
            context.Log.Write("storage check: skipped (" + ex.GetType().Name + ")");
            return LaunchPreflight.Proceed;
        }
    }

    /// <summary>
    /// <c>storage check [--json]</c>: read-only sign-in check of every rclone remote. Exit 0 when all answered,
    /// 1 when one needs the user, 3 when the only problem is an outage. Never changes ownership, media or configuration.
    /// </summary>
    public static int CheckStorage(Arguments args, TextWriter output)
    {
        bool json = args.Flag("--json");
        args.RequireAllUsed();
        var state = LocalState.ForCurrentUser();
        var config = MedalSyncConfig.Load(state.ConfigPath);
        var report = StorageCheck.Run(config, DateTimeOffset.UtcNow);
        if (report.Remotes.Count > 0) report.Save(state);
        output.WriteLine(json ? JsonSerializer.Serialize(report, Json.Options) : report.ToText());
        return report.ExitCode;
    }

    internal static string SaveReviewedChanges(string backupDirectory, LibraryChangeReview review)
    {
        string directory = Path.Combine(backupDirectory, "accepted-changes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        AtomicFile.CreateNew(Path.Combine(directory, "before.json"), review.Before.ToCanonicalJson());
        AtomicFile.CreateNew(Path.Combine(directory, "accepted.json"), review.After.ToCanonicalJson());
        AtomicFile.CreateNew(Path.Combine(directory, "review.json"), Json.Serialize(new
        {
            review.SessionId, review.Generation, BeforeDigest = review.Before.Digest(), AcceptedDigest = review.After.Digest(),
            review.Changes, AcceptedAt = DateTimeOffset.UtcNow,
        }));
        return directory;
    }

    internal static (CoordinationStore Store, OwnershipRecord Journal) ReadSessionJournal(MedalSyncConfig config, Action? requireTime = null)
    {
        if (config.StorageMode != StorageMode.Cloud && !Directory.Exists(config.CoordinationRoot))
            throw new StorageOfflineException("The shared library's server cannot be reached right now.");
        var store = CoordinationStore.Open(config, requireTime);
        return (store, store.ReadJournal());
    }

    private static int ReportJournalFailure(Context context, TextWriter output, DesktopStatusPublisher status, string command, Exception? cause = null)
    {
        var (phase, message, code) = DescribeJournalFailure(command, cause);
        status.Report(new SessionProgress(phase, message, IsOutcome: true));
        Report(context, output, $"{command}: {(code == 3 ? "Waiting" : "Blocked")}: {message}");
        return code;
    }

    internal static (SessionPhase Phase, string Message, int Code) DescribeJournalFailure(string command, Exception? cause)
    {
        if (cause is StorageActionRequiredException action)
            return (SessionPhase.RecoveryNeeded, $"Action needed before {command}: {action.Message}", 1);
        string retry = command == "finish" ? "Run finish again once storage is back." : "Open Medal again once storage is back.";
        string detail = cause is StaleCoordinationReadException stale ? stale.Message : "The shared library's server cannot be reached right now.";
        return (SessionPhase.WaitingForStorage, $"Waiting for storage: {detail} {retry}", 3);
    }

    private static void Report(Context context, TextWriter output, string message)
    {
        context.Log.Write(message);
        output.WriteLine(message);
    }

    internal static IDisposable SingleInstance(string mutexName = InstanceMutex)
    {
        using var probe = InstanceProbeLock(mutexName);
        var mutex = new Mutex(initiallyOwned: false, mutexName);
        try
        {
            if (mutex.WaitOne(TimeSpan.Zero)) return new InstanceLock(mutex);
        }
        catch (AbandonedMutexException)
        {
            // A previous instance crashed; the mutex is now ours.
            return new InstanceLock(mutex);
        }
        mutex.Dispose();
        throw new UnsafeOperationException("medal-sync is already running on this PC.");
    }

    private static IDisposable InstanceProbeLock(string mutexName)
    {
        var mutex = new Mutex(initiallyOwned: false, mutexName + ".Probe");
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* The interrupted probe's lock is now ours. */ }
        catch { mutex.Dispose(); throw; }
        return new InstanceLock(mutex);
    }

    /// <summary>Holds the per-user mutex so only one medal-sync instance acts at a time.</summary>
    private sealed class InstanceLock(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
