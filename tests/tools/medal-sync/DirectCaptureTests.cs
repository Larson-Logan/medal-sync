using MedalSync.Config;
using MedalSync.Library;
using MedalSync.Platform;
using MedalSync.Session;
using MedalSync.Storage;
using MedalSync.Tests.Fixtures;
using MedalSync.Util;

namespace MedalSync.Tests;

public sealed class DirectCaptureTests : IDisposable
{
    private readonly MedalFixture fixture = new();
    private static readonly WindowsPath Shared = WindowsPath.Parse(@"M:\Clips");

    public void Dispose() => fixture.Dispose();

    private MedalSyncConfig Config() => new(1, new string('a', 32), MedalFixture.AccountId,
        @"\\server\share\Journal", @"\\server\share\Videos", Shared.Display, fixture.PathFor("cache"), @"C:\Tools\rclone.exe",
        new(5, 20, 20, 300, 30, 1000, 2, 53684), 4, [])
    {
        Replication = new(fixture.PathFor("recording"), null, []) { RecordDirectly = true },
    };

    [Fact]
    public void DirectCaptureRestoresLocalPathsAndPublishesSharedPaths()
    {
        string db = fixture.CreateLibrary("pc");
        MedalFixture.AddContent(db, "old", @"M:\Clips\Game\old.mp4", @"M:\Clips\Thumbs\old.jpg",
            """{"title":"Café 🎮","label":"\u00e9","keyboardOverlayFilePath":"M:\\Clips\\Temp\\old.json","remoteContent":{"path":"M:\\Clips\\Game\\old.mp4"}}""");
        var config = Config();
        var direct = config.RecordingCapture;
        var library = new SqliteLocalLibrary(db, MedalFixture.AccountId, fixture.PathFor("backups"), new SystemClock(),
            sharedCapture: Shared, directCapture: direct);
        var original = library.Read();

        Assert.True(library.Restore(original).Changed);
        Assert.Equal(direct.Display + "\\", library.CaptureFolder());
        Assert.Contains("pc-microphone", MedalFixture.Settings(db));
        Assert.Equal(original.Digest(), library.Read().Digest());
        var actual = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        Assert.All(AssetInventory.Collect(actual), path => Assert.True(WindowsPath.Parse(path.Path).IsWithin(direct)));
        var contents = actual.Table("contents");
        var metadata = Assert.IsType<JsonbCell>(Assert.Single(contents.Rows)[contents.ColumnIndex("metadata")]);
        Assert.Contains(@"M:\\Clips\\Game\\old.mp4", metadata.Json);

        MedalFixture.AddContent(db, "new", direct.Append("Game", "new.mp4").Display);
        var published = library.Read();
        Assert.Contains(AssetInventory.Collect(published), path => path.ContentId == "new" && path.Path == @"M:\Clips\Game\new.mp4");
    }

    [Fact]
    public void DirectModeChecksLocalFilesAndRefusesAnUnfinishedMountedSession()
    {
        var config = Config();
        config.Validate();
        Assert.Equal(config.Replication!.LocalCopyRoot, config.RecordingCapture.Display);
        Assert.Equal(@"\\server\share\Videos\Clips", config.ServerCapture.Display);
        Assert.Equal(@"M:\Clips", config.Capture.Display);
        Assert.Throws<InvalidDataException>((config with { Replication = config.Replication with { LocalCopyRoot = null } }).Validate);

        string db = fixture.CreateLibrary("pc");
        MedalFixture.AddContent(db, "clip", @"M:\Clips\clip.mp4");
        var state = new LocalState(fixture.PathFor("state"));
        var storage = new DirectClipStorage(config, state, 10);
        var snapshot = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        var checker = PrimaryStorage.Checker(config, state);
        Assert.Equal(DrainState.Unknown, storage.Drain().State);
        Assert.Single(checker.ThroughMount(snapshot).Blocking);

        StorageIdentity.Initialize(config.RecordingCapture.Display, config.LibraryId);
        File.WriteAllText(config.RecordingCapture.Append("clip.mp4").Display, "synthetic clip");
        Assert.Empty(checker.ThroughMount(snapshot).Blocking);
        string mounted = new('b', 32);
        state.SessionSecret(mounted, DateTimeOffset.UtcNow);
        Assert.Throws<UnsafeOperationException>(() => storage.Attach(mounted));
        storage.Start(new string('c', 32), forRecording: false);
        Assert.True(storage.IsRunning);
        Assert.Equal(DrainState.Drained, storage.Drain().State);
        Assert.True(storage.Stop());
    }

    [Fact]
    public void AStaleCaptureSettingRollsBackThePathRewrite()
    {
        string db = fixture.CreateLibrary("pc");
        MedalFixture.AddContent(db, "clip", @"M:\Clips\clip.mp4");
        var original = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        var direct = Config().RecordingCapture;
        var replacement = ReferenceRelocation.Apply(original, ReferenceRelocation.Plan(original, Shared, direct));
        var options = new RestoreOptions(MedalFixture.AccountId, fixture.PathFor("backups"),
            RecordingFolderChange: new CaptureChange(@"E:\Old", direct.Display));

        Assert.Throws<UnsafeOperationException>(() => LibraryRestorer.Restore(db, replacement, options, DateTimeOffset.UtcNow));
        Assert.Equal(original.Digest(), LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId).Digest());
        Assert.Equal(@"M:\Clips\", new SqliteLocalLibrary(db, MedalFixture.AccountId, fixture.Root, new SystemClock()).CaptureFolder());
    }

    [Fact]
    public void CloudMigrationCanKeepDirectRecordingOrSelectAnotherLocalFolder()
    {
        var source = Config();
        var target = source with
        {
            StorageMode = StorageMode.Cloud,
            Remote = "drive:Clips",
            CloudJournalId = "test-journal-id",
            CoordinationRoot = fixture.PathFor("cloud-history"),
            Replication = source.Replication! with { RcloneConfigPath = fixture.PathFor("rclone.conf") },
        };
        target.Validate();
        Assert.Equal(source.RecordingCapture, target.RecordingCapture);

        string db = fixture.CreateLibrary("pc");
        MedalFixture.AddContent(db, "clip", @"M:\Clips\clip.mp4");
        string backups = fixture.PathFor("backups");
        var clock = new SystemClock();
        var before = LibraryDatabase.ReadSnapshot(db, MedalFixture.AccountId);
        new SqliteLocalLibrary(db, MedalFixture.AccountId, backups, clock, sharedCapture: Shared, directCapture: source.RecordingCapture)
            .Restore(before);

        target = target with { Replication = target.Replication! with { LocalCopyRoot = fixture.PathFor("other-recording-folder") } };
        target.Validate();
        var library = new SqliteLocalLibrary(db, MedalFixture.AccountId, backups, clock, sharedCapture: Shared, directCapture: target.RecordingCapture);
        Assert.Equal(before.Digest(), library.Read().Digest());
        library.Restore(before);
        Assert.Equal(target.RecordingCapture.Display + "\\", library.CaptureFolder());
        Assert.Equal(before.Digest(), library.Read().Digest());

        var state = new LocalState(fixture.PathFor("state"));
        var checker = PrimaryStorage.Checker(target, state);
        Directory.CreateDirectory(target.RecordingCapture.Display);
        File.WriteAllText(target.RecordingCapture.Append("clip.mp4").Display, "synthetic clip");
        Assert.Empty(checker.ThroughMount(before).Blocking);
    }

    [Fact]
    public void LocalProjectionRecognizesACommittedSnapshotWithAlternatePathSpelling()
    {
        string db = fixture.CreateLibrary("pc");
        MedalFixture.AddContent(db, "clip", "m:/clips/Game/clip.mp4");
        var direct = Config().RecordingCapture;
        var library = new SqliteLocalLibrary(db, MedalFixture.AccountId, fixture.PathFor("backups"), new SystemClock(),
            sharedCapture: Shared, directCapture: direct);
        var committed = library.Read();

        library.Restore(committed);
        Assert.NotEqual(committed.Digest(), library.Read().Digest());
        Assert.True(library.MatchesLocalProjection(committed));

        MedalFixture.AddContent(db, "unshared", direct.Append("unsynced.mp4").Display);
        Assert.False(library.MatchesLocalProjection(committed));
    }
}
