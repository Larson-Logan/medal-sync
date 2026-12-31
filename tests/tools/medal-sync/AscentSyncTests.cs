using MedalSync.Ascent;
using MedalSync.Cli;
using MedalSync.Config;
using MedalSync.Tests.Fixtures;
using MedalSync.Util;

namespace MedalSync.Tests;

public sealed class AscentSyncTests : IDisposable
{
    private const string Library = "0123456789abcdef0123456789abcdef";
    private readonly MedalFixture _fixture = new();
    private DateTime _now = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
    public void Dispose() => _fixture.Dispose();

    private string Server => _fixture.PathFor("server", "Ascent");
    private string LocalA => _fixture.PathFor("pc-a", "Ascent");
    private string LocalB => _fixture.PathFor("pc-b", "Ascent");

    private (AscentSyncConfig Config, LocalState State) Pc(string local, string name)
    {
        Directory.CreateDirectory(Server);
        if (AscentLibraryMarker.Read(Server) is null) AscentLibraryMarker.Write(Server, Library);
        if (!Directory.Exists(local) || AscentLibraryMarker.Read(local) is null) AscentLibraryMarker.Write(local, Library);
        var state = new LocalState(_fixture.PathFor(name + "-state"));
        Directory.CreateDirectory(state.Root);
        return (new AscentSyncConfig(AscentSyncConfig.CurrentFormat, Library, local, Server), state);
    }

    private AscentSync Sync((AscentSyncConfig Config, LocalState State) pc) => new(pc.Config, pc.State, () => _now);

    private string Clip(string root, string relative, string content, TimeSpan? age = null)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, _now - (age ?? TimeSpan.FromMinutes(10)));
        return path;
    }

    [Fact]
    public void PlannerSeparatesNewFilesFromRemovalsAndConflicts()
    {
        var t = DateTime.UnixEpoch;
        AscentFile F(string path, long size) => new(path, size, t);
        var plan = AscentPlanner.Plan(
            local: [F("new-here.mp4", 1), F("both.mp4", 2), F("gone-on-server.mp4", 3), F("CONFLICT.mp4", 4), F("writing.mp4", 5)],
            server: [F("new-there.mp4", 6), F("Both.mp4", 2), F("gone-here.mp4", 7), F("conflict.mp4", 9)],
            synced: new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["gone-on-server.mp4"] = 3, ["gone-here.mp4"] = 7, ["both.mp4"] = 2 },
            settled: f => f.Path != "writing.mp4");
        Assert.Equal(["new-here.mp4"], plan.Uploads.Select(f => f.Path));
        Assert.Equal(["new-there.mp4"], plan.Downloads.Select(f => f.Path));
        Assert.Equal(["writing.mp4"], plan.Unsettled.Select(f => f.Path));
        Assert.Equal(["CONFLICT.mp4"], plan.Conflicts);
        Assert.Equal(["gone-on-server.mp4"], plan.RemovedOnServer.Select(f => f.Path));
        Assert.Equal(["gone-here.mp4"], plan.RemovedLocally.Select(f => f.Path));
        Assert.Equal(["both.mp4"], plan.InSync.Select(f => f.Path));
    }

    [Fact]
    public void UploadsSettledClipsVerifiedAndSkipsStagingAndRecordingFiles()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\Valorant 2026-12-12.mp4", "finished clip");
        Clip(LocalA, @"Thumbnails\one.jpg", "thumb");
        Clip(LocalA, @"Clips\recording.mp4", "still being written", TimeSpan.FromSeconds(5));
        Clip(LocalA, @"Clips\.importing\x.copy", "ascent staging");
        Clip(LocalA, @"Clips\desktop.ini", "shell");

        var result = Sync(a).Run();

        Assert.Equal(2, result.Uploaded);
        Assert.Equal("finished clip", File.ReadAllText(Path.Combine(Server, @"Clips\Valorant 2026-12-12.mp4")));
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(LocalA, @"Clips\Valorant 2026-12-12.mp4")),
            File.GetLastWriteTimeUtc(Path.Combine(Server, @"Clips\Valorant 2026-12-12.mp4")));
        Assert.False(File.Exists(Path.Combine(Server, @"Clips\recording.mp4")));
        Assert.False(Directory.Exists(Path.Combine(Server, @"Clips\.importing")));
        Assert.False(File.Exists(Path.Combine(Server, @"Clips\desktop.ini")));
        Assert.Empty(Directory.GetFiles(Path.Combine(Server, AscentSync.StagingFolder)));
        Assert.Equal(["recording.mp4"], result.Plan.Unsettled.Select(f => Path.GetFileName(f.Path)));
        var manifest = Sync(a).ReadManifest();
        Assert.Equal(2, manifest.Files.Count);
        Assert.Equal(_now, manifest.LastSyncedAt!.Value.UtcDateTime);
    }

    [Fact]
    public void AFileOpenForWritingIsNotCopiedEvenWhenOld()
    {
        var a = Pc(LocalA, "a");
        string path = Clip(LocalA, @"Clips\open.mp4", "open");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var result = Sync(a).Run();
            Assert.Equal(0, result.Uploaded);
            Assert.Single(result.Plan.Unsettled);
        }
        Assert.Equal(1, Sync(a).Run().Uploaded);
    }

    [Fact]
    public void SecondPcDownloadsThenBothAreInSync()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\one.mp4", "one");
        Sync(a).Run();
        var b = Pc(LocalB, "b");
        Clip(LocalB, @"Clips\two.mp4", "two");

        var result = Sync(b).Run();

        Assert.Equal(1, result.Downloaded);
        Assert.Equal(1, result.Uploaded);
        Assert.Equal("one", File.ReadAllText(Path.Combine(LocalB, @"Clips\one.mp4")));
        Assert.Equal(1, Sync(a).Run().Downloaded);
        var final = Sync(a).Plan();
        Assert.Equal(2, final.InSync.Count);
        Assert.Empty(final.Uploads.Concat(final.Downloads));
    }

    [Fact]
    public void ALocalDeletionIsNeverDownloadedAgainAndNeedsAReview()
    {
        var a = Pc(LocalA, "a");
        string clip = Clip(LocalA, @"Clips\deleted.mp4", "bye");
        Sync(a).Run();
        File.Delete(clip);

        var result = Sync(a).Run();

        Assert.False(File.Exists(clip));
        Assert.Equal(0, result.Downloaded);
        Assert.Equal(["Clips\\deleted.mp4"], result.Plan.RemovedLocally.Select(e => e.Path));
        Assert.True(File.Exists(Path.Combine(Server, @"Clips\deleted.mp4")));

        var review = Sync(a).ReviewRemovals();
        var (files, _) = Sync(a).ApplyRemovals(review, restore: false);

        Assert.Equal(1, files);
        Assert.False(File.Exists(Path.Combine(Server, @"Clips\deleted.mp4")));
        Assert.Equal("bye", File.ReadAllText(Path.Combine(Server, AscentSync.TrashFolder, "20261212T120000Z", @"Clips\deleted.mp4")));
        Assert.Empty(Sync(a).ReadManifest().Files);
        Assert.False(Sync(a).Plan().HasRemovals);
    }

    [Fact]
    public void AServerRemovalPropagatesOnlyThroughReviewAndCanBeRestored()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\keep.mp4", "keep me");
        Sync(a).Run();
        File.Delete(Path.Combine(Server, @"Clips\keep.mp4"));

        var result = Sync(a).Run();
        Assert.Equal(0, result.Uploaded);
        Assert.Equal(["Clips\\keep.mp4"], result.Plan.RemovedOnServer.Select(e => e.Path));

        var (files, _) = Sync(a).ApplyRemovals(Sync(a).ReviewRemovals(), restore: true);

        Assert.Equal(1, files);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(Server, @"Clips\keep.mp4")));
        Assert.True(File.Exists(Path.Combine(LocalA, @"Clips\keep.mp4")));
        Assert.Single(Sync(a).Plan().InSync);
    }

    [Fact]
    public void AStaleReviewChangesNothing()
    {
        var a = Pc(LocalA, "a");
        string first = Clip(LocalA, @"Clips\a.mp4", "a");
        string second = Clip(LocalA, @"Clips\b.mp4", "b");
        Sync(a).Run();
        File.Delete(first);
        File.Delete(second);
        var review = Sync(a).ReviewRemovals();
        File.Delete(Path.Combine(Server, @"Clips\b.mp4"));

        Assert.Throws<UnsafeOperationException>(() => Sync(a).ApplyRemovals(review, restore: false));
        Assert.True(File.Exists(Path.Combine(Server, @"Clips\a.mp4")));
        Assert.Equal(2, Sync(a).ReadManifest().Files.Count);
    }

    [Fact]
    public void ConflictingFilesAreLeftAlone()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\same name.mp4", "this PC's clip");
        Clip(Server, @"Clips\same name.mp4", "another PC's longer clip");

        var result = Sync(a).Run();

        Assert.Equal(["Clips\\same name.mp4"], result.Plan.Conflicts);
        Assert.Equal("this PC's clip", File.ReadAllText(Path.Combine(LocalA, @"Clips\same name.mp4")));
        Assert.Equal("another PC's longer clip", File.ReadAllText(Path.Combine(Server, @"Clips\same name.mp4")));
    }

    [Fact]
    public void AnUnreachableOrUnmarkedServerIsNeverReadAsRemovals()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\one.mp4", "one");
        Sync(a).Run();

        var offline = a with { Config = a.Config with { Remote = _fixture.PathFor("missing-share", "Ascent") } };
        Assert.Throws<StorageOfflineException>(() => Sync(offline).Run());

        File.Delete(AscentLibraryMarker.PathIn(Server));
        Assert.Throws<UnsafeOperationException>(() => Sync(a).Run());
        AscentLibraryMarker.Write(Server, "fedcba9876543210fedcba9876543210");
        Assert.Throws<UnsafeOperationException>(() => Sync(a).Plan());
    }

    [Fact]
    public void QuietWaitsForAscentToStopWriting()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\old.mp4", "old");
        Assert.True(Sync(a).Quiet());
        Clip(LocalA, @"Clips\.importing\copy.tmp", "importing", TimeSpan.FromSeconds(30));
        Assert.False(Sync(a).Quiet());
        _now += TimeSpan.FromMinutes(5);
        Assert.True(Sync(a).Quiet());
    }

    [Theory]
    [InlineData(@"relative\Ascent", @"\\server\share\Ascent")]
    [InlineData(@"D:\Ascent", @"D:\Ascent\Server")]
    [InlineData(@"D:\", @"\\server\share\Ascent")]
    [InlineData(@"D:\Ascent", @"..\Ascent")]
    public void ConfigurationRefusesUnsafeFolders(string local, string remote) =>
        Assert.Throws<UnsafeOperationException>(() => new AscentSyncConfig(1, Library, local, remote).Validate());

    [Fact]
    public void InitCreatesALibraryAndASecondPcJoinsIt()
    {
        Directory.CreateDirectory(Server);
        var stateA = new LocalState(_fixture.PathFor("init-a"));
        Directory.CreateDirectory(stateA.Root);
        string[] Args(string local, params string[] extra) => ["ascent", "init", "--local-root", local, "--remote", Server, .. extra];
        Arguments Parse(string[] args) => Arguments.Parse(args, new HashSet<string> { "--apply", "--replaces-medal" }, new HashSet<string> { "--local-root", "--remote" });

        Assert.Equal(0, AscentCommands.Init(Parse(Args(LocalA)), TextWriter.Null, stateA));
        Assert.False(File.Exists(AscentSyncConfig.PathIn(stateA)));
        Assert.Null(AscentLibraryMarker.Read(Server));

        Assert.Equal(0, AscentCommands.Init(Parse(Args(LocalA, "--replaces-medal", "--apply")), TextWriter.Null, stateA));
        var configA = AscentSyncConfig.Load(AscentSyncConfig.PathIn(stateA));
        Assert.True(configA.ReplacesMedal);
        Assert.Equal(configA.LibraryId, AscentLibraryMarker.Read(Server));
        Assert.Equal(configA.LibraryId, AscentLibraryMarker.Read(LocalA));
        Assert.True(Launcher.AscentReplacesMedal(stateA));
        Assert.Throws<UnsafeOperationException>(() => AscentCommands.Init(Parse(Args(LocalA, "--apply")), TextWriter.Null, stateA));

        var stateB = new LocalState(_fixture.PathFor("init-b"));
        Directory.CreateDirectory(stateB.Root);
        Assert.Equal(0, AscentCommands.Init(Parse(Args(LocalB, "--apply")), TextWriter.Null, stateB));
        Assert.Equal(configA.LibraryId, AscentSyncConfig.Load(AscentSyncConfig.PathIn(stateB)).LibraryId);
        Assert.False(Launcher.AscentReplacesMedal(stateB));

        var stateC = new LocalState(_fixture.PathFor("init-c"));
        Directory.CreateDirectory(stateC.Root);
        string foreign = _fixture.PathFor("pc-c", "Ascent");
        AscentLibraryMarker.Write(foreign, "fedcba9876543210fedcba9876543210");
        Assert.Throws<UnsafeOperationException>(() => AscentCommands.Init(Parse(Args(foreign, "--apply")), TextWriter.Null, stateC));
        Assert.False(File.Exists(AscentSyncConfig.PathIn(stateC)));
    }

    [Fact]
    public void SavedConfigurationHoldsOnlyWhatWasSet()
    {
        var config = new AscentSyncConfig(AscentSyncConfig.CurrentFormat, Library, LocalA, Server) { ReplacesMedal = true };
        string json = System.Text.Encoding.UTF8.GetString(Json.Serialize(config));
        Assert.DoesNotContain("settle", json, StringComparison.OrdinalIgnoreCase);
        string path = _fixture.PathFor("ascent.json");
        File.WriteAllText(path, json);
        var loaded = AscentSyncConfig.Load(path);
        Assert.True(loaded.ReplacesMedal);
        Assert.Equal(TimeSpan.FromSeconds(AscentSyncConfig.DefaultSettleSeconds), loaded.Settle);
        File.WriteAllText(path, json.Replace("\"replacesMedal\"", "\"settleSeconds\": 300, \"replacesMedal\""));
        Assert.Equal(TimeSpan.FromMinutes(5), AscentSyncConfig.Load(path).Settle);
    }

    [Fact]
    public void AnUnreadableAscentConfigurationKeepsTheOldSignInBehavior()
    {
        var state = new LocalState(_fixture.PathFor("broken"));
        Directory.CreateDirectory(state.Root);
        Assert.False(Launcher.AscentReplacesMedal(state));
        File.WriteAllText(AscentSyncConfig.PathIn(state), "{ not json");
        Assert.False(Launcher.AscentReplacesMedal(state));
    }

    [Fact]
    public void MedalSyncsOwnStagingAndTrashAreNotAscentActivity()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, Path.Combine(AscentSync.StagingFolder, "x.tmp"), "download", TimeSpan.FromSeconds(1));
        Clip(LocalA, Path.Combine(AscentSync.TrashFolder, "20261212T000000Z", "y.mp4"), "trash", TimeSpan.FromSeconds(1));
        Assert.True(Sync(a).Quiet());
    }

    [Fact]
    public void AStoppedSyncKeepsEveryVerifiedCopyAndResumes()
    {
        var a = Pc(LocalA, "a");
        Clip(LocalA, @"Clips\first.mp4", "one");
        Clip(LocalA, @"Clips\second.mp4", "two");
        int calls = 0;
        // The guard runs once before the server is listed, then before each copy: let one copy through.
        var stopping = new AscentSync(a.Config, a.State, () => _now, () => { if (++calls > 2) throw new OperationCanceledException("Ascent started writing"); });
        Assert.Throws<OperationCanceledException>(() => stopping.Run());
        var manifest = Sync(a).ReadManifest();
        Assert.Single(manifest.Files);
        Assert.Null(manifest.LastSyncedAt);
        Assert.Single(Directory.GetFiles(Path.Combine(Server, "Clips")));
        var result = Sync(a).Run();
        Assert.Equal(1, result.Uploaded);
        Assert.Equal(2, Sync(a).ReadManifest().Files.Count);
    }

    [Fact]
    public void SignInStillFinishesAnInterruptedMedalSession()
    {
        var state = new LocalState(_fixture.PathFor("retained"));
        Directory.CreateDirectory(Path.Combine(state.Root, "sessions"));
        Assert.False(Launcher.LocalSessionRetained(state));
        File.WriteAllText(Path.Combine(state.Root, "sessions", "abc.json"), "{}");
        Assert.True(Launcher.LocalSessionRetained(state));
    }

    [Fact]
    public void ManifestForAnotherLibraryIsRefused()
    {
        var a = Pc(LocalA, "a");
        File.WriteAllBytes(Path.Combine(a.State.Root, AscentManifest.FileName), Json.Serialize(
            new AscentManifest(AscentManifest.CurrentFormat, "fedcba9876543210fedcba9876543210", null, new Dictionary<string, long>())));
        Assert.Throws<UnsafeOperationException>(() => Sync(a).Plan());
    }

    [Fact]
    public void ManifestWithoutAFileListIsInvalidData()
    {
        var a = Pc(LocalA, "a");
        File.WriteAllText(Path.Combine(a.State.Root, AscentManifest.FileName),
            $$"""{ "format": 1, "libraryId": "{{Library}}", "lastSyncedAt": null, "files": null }""");
        var error = Assert.Throws<InvalidDataException>(() => Sync(a).ReadManifest());
        Assert.Contains("no file list", error.Message, StringComparison.Ordinal);
    }
}
