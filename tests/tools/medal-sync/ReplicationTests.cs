using System.Text.Json;
using MedalSync.Config;
using MedalSync.Coordination;
using MedalSync.Library;
using MedalSync.Platform;
using MedalSync.Session;
using MedalSync.Storage;
using MedalSync.Tests.Fixtures;
using MedalSync.Util;

namespace MedalSync.Tests;

public sealed class ReplicationTests : IDisposable
{
    private readonly MedalFixture _fixture = new();
    public void Dispose() => _fixture.Dispose();
    private static MedalSyncConfig Config() => new(1, "0123456789abcdef0123456789abcdef", "12345",
        @"\\server\Data\Coordination", @"\\server\Data\Videos", @"M:\Clips", @"E:\Cache", @"C:\Tools\rclone.exe",
        new MountConfig(5, 20, 20, 300, 30, 1000, 2, 53682), 4, []);

    [Fact]
    public void FreshLocalStorageIsCreatedAndExistingLibraryIdentityIsNeverReplaced()
    {
        string folder = _fixture.PathFor("fresh-storage", "Clips");
        StorageIdentity.Initialize(folder, Config().LibraryId);
        string marker = Path.Combine(folder, MedalSyncConfig.StorageMarker);
        byte[] original = File.ReadAllBytes(marker);
        StorageIdentity.Initialize(folder, Config().LibraryId);
        Assert.Equal(original, File.ReadAllBytes(marker));
        Assert.Throws<UnsafeOperationException>(() => StorageIdentity.Initialize(folder, new string('a', 32)));
        Assert.Equal(original, File.ReadAllBytes(marker));
    }

    [Theory]
    [InlineData("onedrive:MedalSync", true)]
    [InlineData("dropbox:MedalSync/Media", true)]
    [InlineData("gdrive:Medal Sync", true)]
    [InlineData(":local:C:/secret", false)]
    [InlineData("C:/secret", false)]
    [InlineData("remote:", false)]
    [InlineData("remote:../secret", false)]
    [InlineData("remote:/", false)]
    [InlineData("remote:folder\nsecret", false)]
    [InlineData("remote:folder\\secret", false)]
    public void CloudDestinationsRequireAnExplicitNamedRemoteAndFolder(string remote, bool valid) =>
        Assert.Equal(valid, ReplicationConfig.ValidRemote(remote));

    [Fact]
    public void LocalFirstMountUsesPersistentStorageAndKeepsSessionCacheSeparate()
    {
        var config = Config() with { Replication = new(@"E:\MedalLibrary", null, []) };
        config.Validate();
        Assert.Equal(@"E:\MedalLibrary", config.MountSettings(new string('1', 32), @"C:\logs\mount.log").Remote);
        Assert.Equal(@"E:\MedalLibrary\Clips", config.MountedCapture.Display);
        Assert.Equal(@"\\server\Data\Videos\Clips", config.ServerCapture.Display);
    }

    [Theory]
    [InlineData(@"E:\Cache")]
    [InlineData(@"E:\Cache\persistent")]
    [InlineData(@"E:\")]
    [InlineData(@"M:\Persistent")]
    [InlineData(@"\\server\Data\Persistent")]
    public void LocalStorageCannotOverlapCacheOrUseTheMountOrShare(string local)
    {
        var config = Config() with { Replication = new(local, null, []) };
        Assert.Throws<InvalidDataException>(config.Validate);
    }

    [Theory]
    [InlineData(@"E:\Cache", @"C:\State")]
    [InlineData(@"E:\Library", @"E:\Library\Journal")]
    [InlineData(@"M:\Local", @"C:\State")]
    [InlineData(@"\\server\Data\Library", @"C:\State")]
    public void LocalModeRequiresSeparateLocalStorageAndJournal(string remote, string journal)
    {
        var config = Config() with { StorageMode = StorageMode.Local, Remote = remote, CoordinationRoot = journal };
        Assert.Throws<InvalidDataException>(config.Validate);
    }

    [Fact]
    public void BandwidthLimitIsOptionalAndBounded()
    {
        var plan = ReplicationPlan.Arguments("copy", "source", "dest", "list", "config", 5);
        Assert.Equal("5Mi", plan[plan.ToList().IndexOf("--bwlimit") + 1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => ReplicationPlan.Arguments("copy", "source", "dest", "list", "config", 0));
    }

    [Fact]
    public void VersionedConflictPolicyKeepsBackupsAndByteVerification()
    {
        var copy = ReplicationPlan.Arguments("copy", "source", "dest", "list", "config", versionDirectory: "dest/.medal-sync-history/attempt");
        Assert.Contains("--backup-dir", copy);
        Assert.DoesNotContain("--immutable", copy);
        Assert.Contains("--checksum", copy); // A same-size conflict is versioned and replaced, not left for check to refuse.
        Assert.DoesNotContain("--size-only", copy);
        var check = ReplicationPlan.Arguments("check", "source", "dest", "list", "config", versionDirectory: "dest/.medal-sync-history/attempt");
        Assert.Contains("--download", check);
        Assert.DoesNotContain("--backup-dir", check);
    }

    [Fact]
    public void CloudCredentialsMustBeExplicitAndReplicaFoldersCannotOverlap()
    {
        var targets = new[] { new ReplicaTarget("one", "onedrive:MedalSync"), new ReplicaTarget("two", "onedrive:MedalSync/child") };
        Assert.Throws<InvalidDataException>((Config() with { Replication = new(null, null, [targets[0]]) }).Validate);
        Assert.Throws<InvalidDataException>((Config() with { Replication = new(null, @"C:\Private\rclone.conf", targets) }).Validate);
        var valid = Config() with { Replication = new(null, @"C:\Private\rclone.conf", [targets[0]]) };
        valid.Validate();
        Assert.EndsWith("/" + valid.LibraryId, ReplicationPlan.Destination(targets[0], valid.LibraryId));
    }

    [Theory]
    [InlineData(@"E:\Cache\rclone.conf")]
    [InlineData(@"E:\Persistent\rclone.conf")]
    public void CredentialsCannotBeStoredInsideMediaOrDisposableCache(string credentials)
    {
        var config = Config() with { Replication = new(@"E:\Persistent", credentials, [new ReplicaTarget("cloud", "onedrive:MedalSync")]) };
        Assert.Throws<InvalidDataException>(config.Validate);
    }

    [Fact]
    public void CommandsAreAdditiveImmutableAndVerifyBytes()
    {
        var copy = ReplicationPlan.Arguments("copy", @"E:\Clips", "onedrive:MedalSync/id", "list", "credentials");
        Assert.Contains("--files-from-raw", copy);
        Assert.Contains("--immutable", copy);
        // Copy matches existing files by size instead of hashing every file on both sides; the following
        // check --download reads the bytes, and a same-size difference fails there.
        Assert.Contains("--size-only", copy);
        Assert.DoesNotContain("--checksum", copy);
        Assert.DoesNotContain("sync", copy);
        var check = ReplicationPlan.Arguments("check", @"E:\Clips", "onedrive:MedalSync/id", "list", "credentials");
        Assert.Contains("--download", check);
        Assert.Contains("--one-way", check);
        Assert.All(new[] { copy, check }, arguments => Assert.Contains("--use-mmap", arguments));
        Assert.Throws<ArgumentException>(() => ReplicationPlan.Arguments("sync", "source", "target", "list", "config"));
    }

    [Fact]
    public void LocalFirstAdmissionBudgetsBothCopiesOnASharedVolume()
    {
        var inputs = new CapacityInputs(200_000_000, 10_000_000, 8, TimeSpan.FromSeconds(100), 0);
        Assert.True(CapacityAdmission.Evaluate(inputs).Admitted);
        var combined = Assert.Single(CapacityAdmission.WithPersistentCopy(inputs, 200_000_000, sameVolume: true));
        Assert.False(combined.Admitted);
        Assert.Equal(210_000_000, combined.RequiredBytes);
        Assert.Equal(10_000_000, combined.DeficitBytes);
    }

    [Fact]
    public void LocalFirstAdmissionChecksPersistentVolumeEvenWithEnoughCacheSpace()
    {
        var inputs = new CapacityInputs(1_000_000_000, 10_000_000, 8, TimeSpan.FromSeconds(100), 0);
        var verdicts = CapacityAdmission.WithPersistentCopy(inputs, 50_000_000, sameVolume: false);
        Assert.True(verdicts[0].Admitted);
        Assert.False(verdicts[1].Admitted);
    }

    private sealed class FakeProbe(bool exists = true, bool reparse = false) : IFileProbe
    {
        public FileProbeResult Probe(WindowsPath path, WindowsPath root) => new(exists, false, 10, DateTime.UnixEpoch, reparse);
    }

    [Fact]
    public void FileListContainsOnlyReferencedMediaIncludingLiteralHashNames()
    {
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\#clip.mp4", metadata: """{"unknown":"C:\\private\\secret.txt"}""");
        MedalFixture.AddContent(db, "b", video: @"M:\Clips\#clip.mp4");
        var files = ReplicationPlan.Files(LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId), WindowsPath.Parse(@"M:\Clips"), WindowsPath.Parse(@"E:\Media"), new FakeProbe());
        Assert.Equal(new[] { "#clip.mp4" }, files);
    }

    [Fact]
    public void KnownKeyboardOverlayJsonIsCopiedWhenPresentAndSkippedWhenMissing()
    {
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", metadata: """{"keyboardOverlayFilePath":"M:\\Clips\\Temp\\InputActions\\a.json"}""");
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        var capture = WindowsPath.Parse(@"M:\Clips");
        var source = WindowsPath.Parse(@"E:\Media");
        Assert.Equal(new[] { "Temp/InputActions/a.json" }, ReplicationPlan.Files(snapshot, capture, source, new FakeProbe()));
        Assert.Empty(ReplicationPlan.Files(snapshot, capture, source, new FakeProbe(exists: false)));
    }

    [Fact]
    public void EncryptedInputLogOverlayIsCopied()
    {
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4",
            metadata: """{"keyboardOverlayFilePath":"M:\\Clips\\Temp\\InputActions\\0b1c.kbm.jsonl.zst.enc"}""");
        var files = ReplicationPlan.Files(LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId),
            WindowsPath.Parse(@"M:\Clips"), WindowsPath.Parse(@"E:\Media"), new FakeProbe());
        Assert.Equal(new[] { "Temp/InputActions/0b1c.kbm.jsonl.zst.enc", "clip.mp4" }, files);
    }

    [Theory]
    [InlineData(@"D:\Clips\Temp\InputActions\old.kbm.jsonl.zst.enc")] // stale path from an earlier capture folder
    [InlineData(@"M:\Clips\Temp\InputActions\unknown.bin")]
    [InlineData(@"M:\Clips\Databases\backup.json")]
    public void UncopyableOptionalOverlayIsLeftOutWithoutRefusingTheLibrary(string overlay)
    {
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4",
            metadata: JsonSerializer.Serialize(new { keyboardOverlayFilePath = overlay }));
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        Assert.Equal(new[] { ("clip.mp4", true) }, ReplicationPlan.Media(snapshot, WindowsPath.Parse(@"M:\Clips")));
    }

    [Theory]
    [InlineData(@"C:\Private\secret.mp4", true, false)]
    [InlineData(@"M:\Clips\Temp\InputActions\a.kbm.jsonl.zst.enc", true, false)]
    [InlineData(@"M:\Clips\Databases\backup.db", true, false)]
    [InlineData(@"M:\Clips\secret.conf", true, false)]
    [InlineData(@"M:\Clips\clip.mp4", false, false)]
    [InlineData(@"M:\Clips\clip.mp4", true, true)]
    public void UnsafeOrMissingMediaCannotBeReplicated(string path, bool exists, bool reparse)
    {
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: path);
        Assert.ThrowsAny<Exception>(() => ReplicationPlan.Files(LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId),
            WindowsPath.Parse(@"M:\Clips"), WindowsPath.Parse(@"E:\Media"), new FakeProbe(exists, reparse)));
    }

    private MedalSyncConfig SyntheticStorage()
    {
        string remote = _fixture.PathFor("server");
        string serverClips = Path.Combine(remote, "Clips");
        Directory.CreateDirectory(serverClips);
        File.WriteAllText(Path.Combine(serverClips, MedalSyncConfig.StorageMarker), Config().LibraryId);
        File.WriteAllText(Path.Combine(serverClips, "clip.mp4"), "synthetic media bytes");
        // Both trees are disposable local directories. No real share or provider is used.
        return Config() with { Remote = remote, Replication = new(_fixture.PathFor("persistent"), null, []) };
    }

    [Fact]
    public void PersistentLocalPreparationUsesExactFileListAndPublishingWritesReceiptOnlyAfterCheck()
    {
        var config = SyntheticStorage();
        var state = new LocalState(_fixture.PathFor("state"));
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4");
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        List<string> commands = [];
        List<SessionProgress> progress = [];
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            commands.Add(arguments[0]);
            int listOption = arguments.ToList().IndexOf("--files-from-raw");
            Assert.Equal(new[] { "clip.mp4" }, File.ReadAllLines(arguments[listOption + 1]));
            Assert.False(File.Exists(Path.Combine(state.Root, "replication", "last-verified.json")));
            if (arguments[0] == "copy" && arguments[1] == config.ServerCapture.Display)
                File.Copy(Path.Combine(arguments[1], "clip.mp4"), Path.Combine(arguments[2], "clip.mp4"));
        }, progress.Add,
            // The test machine's real free space is not under test here; StorageCompatibilityTests covers the download budget.
            volumes: _ => new VolumeInfo(@"C:\", "NTFS:00000001", VolumeKind.Fixed, "NTFS", 1L << 40, 1L << 41));
        replication.Prepare(snapshot);
        Assert.Equal(config.LibraryId, File.ReadAllText(config.MountedCapture.Append(MedalSyncConfig.StorageMarker).Display).Trim());
        replication.Publish(snapshot);
        Assert.Equal(new[] { "copy", "check", "copy", "check" }, commands);
        Assert.True(File.Exists(Path.Combine(state.Root, "replication", "last-verified.json")));
        Assert.True(File.Exists(Path.Combine(config.MountedCapture.Display, "clip.mp4")));
        Assert.Empty(Directory.GetFiles(state.Root, "replication-*.txt"));
        Assert.Contains(progress, p => p.NextAction.Contains("reading back 1 file(s)"));
        var transfers = progress.Where(p => !p.NextAction.StartsWith("Full verification: reading back", StringComparison.Ordinal));
        Assert.Equal(new[] { SessionPhase.Uploading, SessionPhase.Verifying, SessionPhase.Uploading, SessionPhase.Verifying }, transfers.Select(p => p.Phase));
        Assert.Equal(new[] { "Persistent local media", "Persistent local media", "Primary storage", "Primary storage" }, transfers.Select(p => p.Replica));
    }

    [Fact]
    public void FailedCopyKeepsLocalMediaAndDoesNotWriteVerificationReceipt()
    {
        var config = SyntheticStorage();
        Directory.CreateDirectory(config.MountedCapture.Display);
        File.Copy(config.ServerCapture.Append(MedalSyncConfig.StorageMarker).Display, config.MountedCapture.Append(MedalSyncConfig.StorageMarker).Display);
        File.WriteAllText(config.MountedCapture.Append("clip.mp4").Display, "synthetic media");
        var state = new LocalState(_fixture.PathFor("state"));
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4");
        var replication = new StorageReplication(config, state, () => { }, _ => throw new IOException("provider unavailable"));
        Assert.Throws<IOException>(() => replication.Publish(LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId)));
        Assert.True(File.Exists(config.MountedCapture.Append("clip.mp4").Display));
        Assert.False(File.Exists(Path.Combine(state.Root, "replication", "last-verified.json")));
        Assert.Empty(Directory.GetFiles(state.Root, "replication-*.txt"));
    }

    [Fact]
    public void OnlyARealDestinationDifferenceMakesTheNextFinishReadBackEverything()
    {
        var config = SyntheticStorage();
        config = config with { Replication = config.Replication! with { FullVerifyEveryHandoffs = 10 } };
        Directory.CreateDirectory(config.MountedCapture.Display);
        File.Copy(config.ServerCapture.Append(MedalSyncConfig.StorageMarker).Display, config.MountedCapture.Append(MedalSyncConfig.StorageMarker).Display);
        File.WriteAllText(config.MountedCapture.Append("clip.mp4").Display, "synthetic media bytes");
        var state = new LocalState(_fixture.PathFor("state"));
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4");
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        Exception? sizeCheck = null;
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            if (sizeCheck is not null && arguments.Contains("--size-only") && arguments[0] == "check") throw sizeCheck;
        });
        Assert.Equal(1, replication.Publish(snapshot).ReadBackFiles); // First pass is full.
        Assert.Equal(0, replication.Publish(snapshot).ReadBackFiles);
        sizeCheck = new RcloneFailedException("Synthetic offline primary", 1, hints: RcloneHints.Network, command: "check");
        Assert.Throws<StorageOfflineException>(() => replication.Publish(snapshot));
        sizeCheck = null;
        Assert.Equal(0, replication.Publish(snapshot).ReadBackFiles); // An outage keeps the evidence.
        sizeCheck = new RcloneFailedException("Synthetic missing destination file", 1, command: "check");
        Assert.Throws<StorageActionRequiredException>(() => replication.Publish(snapshot));
        sizeCheck = null;
        Assert.Equal(1, replication.Publish(snapshot).ReadBackFiles); // A real difference copies and reads back everything.
    }

    [Fact]
    public void PreparationRefusesAnUnrelatedExistingLocalCollection()
    {
        var config = SyntheticStorage();
        Directory.CreateDirectory(config.MountedCapture.Display);
        File.WriteAllText(config.MountedCapture.Append("unrelated.txt").Display, "keep me");
        string db = _fixture.CreateLibrary("source");
        var replication = new StorageReplication(config, new LocalState(_fixture.PathFor("state")), () => { }, _ => Assert.Fail("Must not copy"));
        Assert.ThrowsAny<IOException>(() => replication.Prepare(LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId)));
        Assert.Equal("keep me", File.ReadAllText(config.MountedCapture.Append("unrelated.txt").Display));
    }

    [Fact]
    public void RclonePrimaryRequiresPersistentLocalCopyAndExplicitCredentials()
    {
        var cloud = Config() with { Remote = "onedrive:MedalSync" };
        Assert.True(cloud.PrimaryIsRclone);
        Assert.Throws<InvalidDataException>(cloud.Validate);
        Assert.Throws<InvalidDataException>((cloud with { Replication = new(@"E:\MedalLibrary", null, []) }).Validate);
        Assert.Throws<InvalidDataException>((cloud with { Replication = new(null, @"C:\Private\rclone.conf", []) }).Validate);
        var valid = cloud with { Replication = new(@"E:\MedalLibrary", @"C:\Private\rclone.conf", []) };
        valid.Validate();
        Assert.Equal("onedrive:MedalSync/Clips", valid.PrimaryCapture);
        Assert.Equal(@"E:\MedalLibrary", valid.MountRemote);
        Assert.Throws<UnsafeOperationException>(() => valid.ServerCapture);
        Assert.Equal(@"\\server\Data\Videos\Clips", Config().PrimaryCapture);
    }

    [Fact]
    public void RclonePrimaryKeepsServerJournalAndCannotOverlapReplicas()
    {
        var replication = new ReplicationConfig(@"E:\MedalLibrary", @"C:\Private\rclone.conf", [new ReplicaTarget("same", "sftp-home:Media/Videos")]);
        var config = Config() with { Remote = "sftp-home:Media", Replication = replication };
        Assert.Throws<InvalidDataException>(config.Validate);
        Assert.Throws<InvalidDataException>((config with { CoordinationRoot = @"C:\Journal", Replication = replication with { Targets = [] } }).Validate);
        (config with { Replication = replication with { Targets = [new ReplicaTarget("other", "gdrive:MedalSync")] } }).Validate();
        Assert.False((config with { StorageMode = StorageMode.Local }).PrimaryIsRclone);
    }

    private (MedalSyncConfig Config, LocalState State, LibrarySnapshot Snapshot) WithReplica(bool required)
    {
        string credentials = _fixture.PathFor("private", "rclone.conf");
        Directory.CreateDirectory(Path.GetDirectoryName(credentials)!);
        File.WriteAllText(credentials, "[synthetic]\n");
        var storage = SyntheticStorage();
        var config = storage with { Replication = storage.Replication! with { RcloneConfigPath = credentials,
            Targets = [new ReplicaTarget("cloud", "onedrive:MedalSync") { Required = required }] } };
        Directory.CreateDirectory(config.MountedCapture.Display);
        File.Copy(config.ServerCapture.Append(MedalSyncConfig.StorageMarker).Display, config.MountedCapture.Append(MedalSyncConfig.StorageMarker).Display);
        File.WriteAllText(config.MountedCapture.Append("clip.mp4").Display, "synthetic media bytes");
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\clip.mp4");
        return (config, new LocalState(_fixture.PathFor("state")), LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId));
    }

    [Fact]
    public void OfflineOptionalReplicaIsDeferredRecordedAndClearedAfterALaterSuccess()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        bool offline = true;
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            if (offline && arguments[2].StartsWith("onedrive:", StringComparison.Ordinal)) throw new RcloneFailedException("provider unreachable", 1);
        });
        Assert.Equal(new[] { "cloud" }, replication.Publish(snapshot).Deferred);
        Assert.Equal("cloud", Assert.Single(StorageReplication.Pending(state, config.LibraryId)).Name);
        Assert.True(File.Exists(Path.Combine(state.Root, "replication", "last-verified.json")));
        offline = false;
        Assert.Empty(replication.Publish(snapshot).Deferred);
        Assert.Empty(StorageReplication.Pending(state, config.LibraryId));
    }

    [Fact]
    public void OAuthTokenRefreshDuringCopyKeepsIncrementalReplicaEvidence()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        var replicationConfig = config.Replication! with { FullVerifyEveryHandoffs = 3 };
        config = config with { Replication = replicationConfig };
        string credentials = replicationConfig.RcloneConfigPath!;
        File.WriteAllText(credentials, "[onedrive]\ntype=onedrive\ndrive_id=drive-a\ntoken={\"access_token\":\"old\"}\n");
        var commands = new List<IReadOnlyList<string>>();
        string drive = "drive-a";
        var replication = new StorageReplication(config, state, () => { }, args =>
        {
            if (!args[2].StartsWith("onedrive:", StringComparison.Ordinal)) return;
            commands.Add(args);
            if (args[0] == "copy")
            {
                AtomicFile.Replace(credentials, System.Text.Encoding.UTF8.GetBytes(
                    $"[onedrive]\r\ntype = onedrive\r\ndrive_id = {drive}\r\ntoken = {{\"access_token\":\"new\",\"refresh_token\":\"rotated\"}}\r\n"));
            }
        });
        Assert.Empty(replication.Publish(snapshot).Deferred);
        Assert.Collection(commands, copy => Assert.Equal("copy", copy[0]), check => Assert.Contains("--download", check));
        commands.Clear();
        Assert.Empty(replication.Publish(snapshot).Deferred);
        Assert.Contains("--size-only", Assert.Single(commands));

        // An actual remote change forces a new full pass and is rejected if it happens during that pass.
        File.WriteAllText(credentials, "[onedrive]\ntype=onedrive\ndrive_id=drive-b\ntoken={}\n");
        commands.Clear();
        drive = "drive-c";
        Assert.Throws<IOException>(() => replication.Publish(snapshot));
        Assert.Collection(commands, copy => Assert.Equal("copy", copy[0]), check => Assert.Contains("--download", check));
        commands.Clear();
        Assert.Empty(replication.Publish(snapshot).Deferred);
        Assert.Collection(commands, copy => Assert.Equal("copy", copy[0]), check => Assert.Contains("--download", check));
    }

    [Fact]
    public void RequiredReplicaFailureStillBlocksWithoutAReceipt()
    {
        var (config, state, snapshot) = WithReplica(required: true);
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            if (arguments[2].StartsWith("onedrive:", StringComparison.Ordinal)) throw new RcloneFailedException("quota", 7);
        });
        Assert.Throws<StorageActionRequiredException>(() => replication.Publish(snapshot));
        Assert.False(File.Exists(Path.Combine(state.Root, "replication", "last-verified.json")));
    }

    [Fact]
    public void MedalReopeningDuringAnOptionalReplicaIsNeverMistakenForAnOutage()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            if (arguments[2].StartsWith("onedrive:", StringComparison.Ordinal)) throw new IOException("Medal reopened during replication.");
        });
        Assert.Throws<IOException>(() => replication.Publish(snapshot));
        Assert.Empty(StorageReplication.Pending(state, config.LibraryId));
    }

    private CoordinationStore ReadyStore(MedalSyncConfig config, LibrarySnapshot snapshot) => CoordinationStore.Create(
        _fixture.PathFor("ready-journal"), config.LibraryId, snapshot, new AssetManifest(1, [], []),
        new DeviceIdentity(new string('d', 32), "Synthetic PC"), new string('e', 32), new("2643.583.1", "2643.3040.1"), DateTimeOffset.UtcNow);

    private static void Defer(MedalSyncConfig config, LocalState state)
    {
        Directory.CreateDirectory(Path.Combine(state.Root, "replication"));
        var then = DateTimeOffset.UtcNow.AddHours(-1);
        AtomicFile.Replace(Path.Combine(state.Root, "replication", "pending.json"),
            Json.Serialize(new PendingReplicas(1, config.LibraryId, [new("cloud", then, then)])));
    }

    [Fact]
    public void ReadyRetryPreviewsWithoutWritingAndRetriesOnlyPendingOptionalTargets()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        var journal = store.ReadJournal();
        var original = File.ReadAllBytes(Path.Combine(state.Root, "replication", "pending.json"));
        List<IReadOnlyList<string>> commands = [];
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, commands.Add);
        var plan = retry.Plan();
        Assert.Equal(new[] { "cloud" }, plan.Targets);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(state.Root, "replication", "pending.json")));
        Assert.Empty(commands);
        Assert.Empty(retry.Apply(plan).Deferred);
        Assert.All(commands, c => Assert.StartsWith("onedrive:", c[2]));
        Assert.Equal(new[] { "copy", "check" }, commands.Select(c => c[0]));
        Assert.Empty(StorageReplication.Pending(state, config.LibraryId));
        Assert.Equal(journal, store.ReadJournal());
        Assert.Throws<UnsafeOperationException>(() => retry.Plan("missing"));
    }

    [Fact]
    public void ReadyRetryOnlyAppliesThePlannedTargetsEvenIfMoreBecomePending()
    {
        var (original, state, snapshot) = WithReplica(required: false);
        var config = original with { Replication = original.Replication! with {
            Targets = [new("cloud", "onedrive:MedalSync"), new("second", "other:MedalSync")] } };
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        List<IReadOnlyList<string>> commands = [];
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, commands.Add);
        var plan = retry.Plan("CLOUD");
        StorageReplication.MarkPending(state, config.LibraryId, "second", DateTimeOffset.UtcNow);
        var later = StorageReplication.Pending(state, config.LibraryId).Single(p => p.Name == "second");

        Assert.Empty(retry.Apply(plan).Deferred);
        Assert.Equal(["copy", "check"], commands.Select(c => c[0]));
        Assert.All(commands, c => Assert.StartsWith("onedrive:", c[2]));
        Assert.Equal(later, Assert.Single(StorageReplication.Pending(state, config.LibraryId)));
    }

    [Fact]
    public void InterruptedFinishPreservesUnattemptedReplicaEvidenceAcrossCasingChanges()
    {
        var (original, state, snapshot) = WithReplica(required: false);
        Defer(original, state);
        var pending = Assert.Single(StorageReplication.Pending(state, original.LibraryId));
        var config = original with { Replication = original.Replication! with {
            Targets = [new("first", "other:MedalSync"), new("Cloud", "onedrive:MedalSync")] } };
        var replication = new StorageReplication(config, state, () => { }, args =>
        {
            if (args[2].StartsWith("onedrive:", StringComparison.Ordinal))
                throw new OperationCanceledException();
        });

        Assert.Throws<OperationCanceledException>(() => replication.Publish(snapshot));
        Assert.Equal(pending, Assert.Single(StorageReplication.Pending(state, config.LibraryId)));
    }

    [Fact]
    public void ReadyRetryLeavesOfflineTargetPendingAndLaterClearsIt()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        Defer(config, state);
        var first = Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        var store = ReadyStore(config, snapshot);
        bool offline = true;
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, _ => { if (offline) throw new RcloneFailedException("offline"); });
        Assert.Equal(new[] { "cloud" }, retry.Apply(retry.Plan()).Deferred);
        var pending = Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Equal(first.Since, pending.Since);
        Assert.True(pending.LastAttempt > first.LastAttempt);
        offline = false;
        Assert.Empty(retry.Apply(retry.Plan()).Deferred);
        Assert.Empty(StorageReplication.Pending(state, config.LibraryId));
    }

    [Fact]
    public void ClockSetBackAfterADeferralKeepsTheCloudCopyPending()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        // Deferred while this PC's clock ran an hour fast, then corrected; an earlier version also recorded the attempt as earlier.
        string path = Path.Combine(state.Root, "replication", "pending.json");
        var ahead = DateTimeOffset.UtcNow.AddHours(1);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Replace(path, Json.Serialize(new PendingReplicas(1, config.LibraryId, [new("cloud", ahead, ahead.AddMinutes(-5))])));
        var first = Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Equal("cloud", first.Name);
        Assert.Equal(first.Since, first.LastAttempt);

        var store = ReadyStore(config, snapshot);
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, _ => throw new RcloneFailedException("offline"));
        Assert.Equal(new[] { "cloud" }, retry.Apply(retry.Plan()).Deferred);
        var pending = Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Equal(first.Since, pending.Since);
        var written = Assert.Single(Json.ReadFile<PendingReplicas>(path, "pending replicas").Targets);
        Assert.True(written.LastAttempt >= written.Since);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadyRetryStopsForLocalLaunchOrAnotherPcAndNeverClearsPending(bool otherPc)
    {
        var (config, state, snapshot) = WithReplica(required: false);
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        bool canceled = false;
        var retry = new ReadyReplicaRetry(config, state, store, () => { if (canceled) throw new OperationCanceledException("launch"); }, arguments =>
        {
            if (otherPc)
                store.Update(j => Ownership.Acquire(j, new(new string('f', 32), "Other synthetic PC"), new string('1', 32), DateTimeOffset.UtcNow), TimeSpan.Zero);
            else canceled = true;
        });
        Assert.Throws<OperationCanceledException>(() => retry.Apply(retry.Plan()));
        Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Empty(Directory.GetFiles(Path.Combine(state.Root, "replication", "destinations"), "*.json"));
        Assert.Equal(otherPc ? OwnershipState.Starting : OwnershipState.Clean, store.ReadJournal().State);
    }

    [Fact]
    public void ReadyRetryStopsWhenCommittedGenerationChangesDuringVerification()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, arguments =>
        {
            if (arguments[0] != "check") return;
            var device = new DeviceIdentity(new string('f', 32), "Other synthetic PC");
            store.Generations.Publish(1, 0, new string('1', 32), device, snapshot, new(1, [], []), new("2643.583.1", "2643.3040.1"), DateTimeOffset.UtcNow);
            store.Update(j => j with { CommittedGeneration = 1, Revision = j.Revision + 1 }, TimeSpan.Zero);
        });
        Assert.Throws<OperationCanceledException>(() => retry.Apply(retry.Plan()));
        Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Equal(1, store.ReadJournal().CommittedGeneration);
    }

    [Fact]
    public void ReadyRetryDoesNotTouchRequiredTargetsAndCanUsePrimaryWhenThereIsNoLocalCopy()
    {
        var (original, state, snapshot) = WithReplica(required: false);
        var config = original with { Replication = original.Replication! with { LocalCopyRoot = null,
            Targets = [new("cloud", "onedrive:MedalSync"), new("required", "other:MedalSync") { Required = true }] } };
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        List<IReadOnlyList<string>> commands = [];
        var retry = new ReadyReplicaRetry(config, state, store, () => { }, commands.Add);
        Assert.Empty(retry.Apply(retry.Plan()).Deferred);
        Assert.All(commands, c => { Assert.Equal(config.ServerCapture.Display, c[1]); Assert.StartsWith("onedrive:", c[2]); });
    }

    [Fact]
    public void CancellationAtTheFinalGenerationCheckRestoresPendingAndInvalidatesReceipts()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        Defer(config, state);
        var store = ReadyStore(config, snapshot);
        bool checkedBytes = false;
        var retry = new ReadyReplicaRetry(config, state, store, () =>
        {
            if (checkedBytes && StorageReplication.Pending(state, config.LibraryId).Count == 0)
                throw new OperationCanceledException("generation changed at completion");
        }, arguments => { if (arguments[0] == "check") checkedBytes = true; });
        Assert.Throws<OperationCanceledException>(() => retry.Apply(retry.Plan()));
        Assert.Single(StorageReplication.Pending(state, config.LibraryId));
        Assert.Empty(Directory.GetFiles(Path.Combine(state.Root, "replication", "destinations"), "*.json"));
    }

    private sealed class OfflinePrimary : IAssetChecker
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Offline { get; set; } = true;
        public void RequireServer() { if (Offline) throw new StorageOfflineException("synthetic outage"); }
        public bool ExistsOnServer(string capturePath) => Files.Contains(capturePath);
        public AssetReport ThroughMount(LibrarySnapshot snapshot) => throw new NotSupportedException();
        public AssetReport OnServer(LibrarySnapshot snapshot) => throw new NotSupportedException();
    }

    [Fact]
    public void OfflinePrimaryStillStartsWhenEveryClipIsLocalButWaitsWhenDownloadsAreNeeded()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        var primary = new OfflinePrimary();
        var replication = new StorageReplication(config, state, () => { }, _ => Assert.Fail("No transfer while offline"), primary: primary);
        replication.Prepare(snapshot);
        File.Delete(config.MountedCapture.Append("clip.mp4").Display);
        Assert.Throws<StorageOfflineException>(() => replication.Prepare(snapshot));
        Assert.Throws<StorageOfflineException>(() => replication.Publish(snapshot));
    }

    [Fact]
    public void SwitchedPrimaryHydratesOnlyWhatItHoldsAndRefusesClipsMissingEverywhere()
    {
        var (config, state, snapshot) = WithReplica(required: false);
        var primary = new OfflinePrimary { Offline = false };
        List<string> commands = [];
        var replication = new StorageReplication(config, state, () => { }, arguments =>
        {
            commands.Add(arguments[0]);
            if (arguments[0] == "copy")
                File.Copy(Path.Combine(arguments[1], "clip.mp4"), Path.Combine(arguments[2], "clip.mp4"));
        }, primary: primary);
        replication.Prepare(snapshot); // The new primary is empty; the only copy is local and uploads at finish.
        Assert.Empty(commands);
        File.Delete(config.MountedCapture.Append("clip.mp4").Display);
        Assert.Throws<IOException>(() => replication.Prepare(snapshot));
        primary.Files.Add(@"M:\Clips\clip.mp4");
        replication.Prepare(snapshot);
        Assert.Equal(new[] { "copy", "check" }, commands);
    }

    [Fact]
    public void RcloneCheckerDistinguishesOfflineMissingMarkerAndListedMedia()
    {
        var config = Config() with { Remote = "onedrive:MedalSync", Replication = new(@"E:\MedalLibrary", @"C:\Private\rclone.conf", []) };
        var state = new LocalState(_fixture.PathFor("state"));
        string db = _fixture.CreateLibrary("source");
        MedalFixture.AddContent(db, "a", video: @"M:\Clips\one.mp4");
        MedalFixture.AddContent(db, "b", video: @"M:\Clips\two.mp4");
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        int? failure = null;
        List<string> paths = [];
        var checker = new RcloneAssetChecker(config, state, arguments =>
        {
            paths.Add(arguments[1]);
            if (failure is { } code) throw new RcloneFailedException("synthetic", code);
            return arguments[0] == "cat" ? config.LibraryId + "\n" : """[{"Path":"one.mp4","Size":5,"IsDir":false},{"Path":"sub","IsDir":true}]""";
        });
        checker.RequireServer();
        Assert.Contains("onedrive:MedalSync/Clips/" + MedalSyncConfig.StorageMarker, paths);
        Assert.True(checker.ExistsOnServer(@"M:\Clips\one.mp4"));
        Assert.False(checker.ExistsOnServer(@"M:\Clips\two.mp4"));
        Assert.Equal(@"M:\Clips\two.mp4", Assert.Single(checker.OnServer(snapshot).Blocking).Reference.Path);
        failure = 1;
        Assert.Throws<StorageOfflineException>(checker.RequireServer);
        failure = 3;
        Assert.Throws<UnsafeOperationException>(checker.RequireServer);
    }

    [Fact]
    public void ShutdownBudgetStopsPrimaryChecksInsteadOfLookingLikeAnOutage()
    {
        var config = Config() with { Remote = "onedrive:MedalSync", Replication = new(@"E:\MedalLibrary", @"C:\Private\rclone.conf", []) };
        var checker = new RcloneAssetChecker(config, new LocalState(_fixture.PathFor("state")),
            _ => throw new InvalidOperationException("rclone must not run after the shutdown budget expires"),
            requireTime: () => throw new OperationCanceledException("Windows shutdown budget expired."));
        Assert.Throws<OperationCanceledException>(checker.RequireServer);
        Assert.Throws<OperationCanceledException>(() => checker.ExistsOnServer(@"M:\Clips\one.mp4"));
    }
}
