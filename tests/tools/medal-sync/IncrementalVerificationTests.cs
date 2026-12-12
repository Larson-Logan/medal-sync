using MedalSync.Config;
using MedalSync.Storage;
using MedalSync.Util;
using MedalSync.Tests.Fixtures;

namespace MedalSync.Tests;

public sealed class IncrementalVerificationTests : IDisposable
{
    private readonly MedalFixture _fixture = new();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private MedalSyncConfig Config => new(1, new string('a', 32), MedalFixture.AccountId, @"C:\Journal", @"C:\Media",
        @"M:\Clips", @"E:\Cache", "rclone.exe", new(5, 20, 20, 300, 30, 1000, 2, 53682), 4, [])
        { StorageMode = StorageMode.Local, Replication = new(null, null, []) { FullVerifyEveryHandoffs = 3, FullVerifyEveryDays = 7 } };
    private string Source => _fixture.PathFor("media");
    private LocalState State => new(_fixture.PathFor("state"));
    private void Media(string name, string bytes = "synthetic")
    {
        Directory.CreateDirectory(Source);
        File.WriteAllText(Path.Combine(Source, name), bytes);
    }
    private sealed class Difference(string message) : IOException(message);

    private (string[] Bytes, string[] Sizes, bool Full) Pass(MedalSyncConfig? config = null, string target = "cloud:folder",
        DateTimeOffset? now = null, Action? end = null, bool fail = false, string[]? files = null, bool idle = false,
        Exception? listingFails = null)
    {
        string[] bytes = [], sizes = [];
        bool full = false;
        new ReplicationVerification(config ?? Config, State, Source, target, new string('b', 64), files ?? ["one.mp4"], now ?? _now)
            .Run((delta, _) => { if (fail) throw new IOException("interrupted"); bytes = delta.ToArray(); },
                same => { if (listingFails is not null) throw listingFails; sizes = same.ToArray(); },
                (_, _, f) => full = f, end ?? (() => { }), idleCheckpoint: idle, discardsEvidence: ex => ex is Difference);
        return (bytes, sizes, full);
    }

    [Fact]
    public void ADifferenceInUnchangedMediaDiscardsTheEvidenceSoTheRetryCopiesEverything()
    {
        // Repeating only the size check would never copy a deleted destination file back.
        Media("one.mp4"); Pass(); Pass();
        Assert.Throws<Difference>(() => Pass(listingFails: new Difference("unchanged media is missing")));
        var retry = Pass();
        Assert.True(retry.Full);
        Assert.Equal(new[] { "one.mp4" }, retry.Bytes);
    }

    [Fact]
    public void AnOutageDuringTheSizeCheckKeepsTheEvidence()
    {
        Media("one.mp4"); Pass();
        Assert.Throws<IOException>(() => Pass(listingFails: new IOException("storage offline")));
        Assert.False(Pass().Full);
    }

    [Fact]
    public void UnchangedLibraryUsesListingAndEditedMediaIsByteVerified()
    {
        Media("one.mp4"); Media("two.mp4");
        Assert.Equal(2, Pass(files: ["one.mp4", "two.mp4"]).Bytes.Length);
        var same = Pass(files: ["one.mp4", "two.mp4"]);
        Assert.Empty(same.Bytes);
        Assert.Equal(2, same.Sizes.Length);
        Media("one.mp4", "edited synthetic media");
        var changed = Pass(files: ["one.mp4", "two.mp4"]);
        Assert.Equal(new[] { "one.mp4" }, changed.Bytes);
        Assert.Equal(new[] { "two.mp4" }, changed.Sizes);
    }

    [Fact]
    public void FullPassRunsAtHandoffAndAgeBounds()
    {
        Media("one.mp4");
        Assert.True(Pass().Full);
        Assert.False(Pass().Full);
        Assert.False(Pass().Full);
        Assert.True(Pass().Full);
        Assert.True(Pass(now: _now.AddDays(7)).Full);
    }

    [Fact]
    public void MissingCorruptForeignAndChangedConfigurationReceiptsNeverSkipBytes()
    {
        Media("one.mp4"); Pass();
        var differentLibrary = Config with { LibraryId = new string('c', 32) };
        Assert.True(Pass(differentLibrary).Full);
        Assert.True(Pass(target: "other:folder").Full);
        foreach (string file in Directory.GetFiles(Path.Combine(State.Root, "replication", "destinations"))) File.WriteAllText(file, "{broken");
        Assert.True(Pass().Full);
        Assert.True(Pass(Config with { Replication = Config.Replication! with { BandwidthLimitMiB = 2 } }).Full);
    }

    [Fact]
    public void InterruptedPassKeepsTheLastVerifiedEvidenceInsteadOfForcingAFullPass()
    {
        // A reboot, shutdown or reopened Medal used to discard the receipt, so the retry read back the whole library.
        Media("one.mp4"); Pass();
        Assert.Throws<IOException>(() => Pass(fail: true));
        var retry = Pass();
        Assert.False(retry.Full);
        Assert.Empty(retry.Bytes);
        Assert.Equal(new[] { "one.mp4" }, retry.Sizes);
    }

    [Fact]
    public void InterruptedAttemptsNeitherCountTowardNorPostponeTheNextFullPass()
    {
        Media("one.mp4");
        Assert.True(Pass().Full);
        Assert.False(Pass().Full);
        Assert.Throws<IOException>(() => Pass(fail: true));
        Assert.False(Pass().Full); // The interrupted attempt was not a pass.
        Assert.Throws<IOException>(() => Pass(fail: true));
        Assert.True(Pass().Full); // A due full pass stays due until one completes.
    }

    [Fact]
    public void MediaThatFailedOrChangedDuringAnAttemptIsByteVerifiedAgain()
    {
        Media("one.mp4"); Pass();
        Media("two.mp4");
        Assert.Throws<IOException>(() => Pass(fail: true, files: ["one.mp4", "two.mp4"]));
        Assert.Equal(new[] { "two.mp4" }, Pass(files: ["one.mp4", "two.mp4"]).Bytes);
        Assert.Throws<IOException>(() => Pass(end: () => Media("one.mp4", "changed while checking")));
        var retry = Pass();
        Assert.Equal(new[] { "one.mp4" }, retry.Bytes);
        Assert.Empty(retry.Sizes);
    }

    [Fact]
    public void StructurallyValidButAlteredReceiptForcesAFullPass()
    {
        Media("one.mp4"); Pass();
        string path = Assert.Single(Directory.GetFiles(Path.Combine(State.Root, "replication", "destinations")));
        var receipt = Json.ReadFile<DestinationVerification>(path, "synthetic receipt");
        AtomicFile.Replace(path, Json.Serialize(receipt with { SnapshotDigest = new string('c', 64) }));
        Assert.True(Pass().Full);
    }

    [Fact]
    public void DefaultChecksIncrementallyAndBoundsAreValidated()
    {
        Media("one.mp4");
        var config = Config with { Replication = new(null, null, []) };
        Assert.True(Pass(config).Full); // No receipt yet.
        Assert.False(Pass(config).Full);
        Assert.True(Pass(config, now: _now.AddDays(ReplicationConfig.DefaultFullVerifyEveryDays)).Full);
        var always = Config with { Replication = new(null, null, []) { FullVerifyEveryHandoffs = 1 } };
        Assert.True(Pass(always).Full);
        Assert.True(Pass(always).Full);
        foreach (int bad in new[] { 0, 101 })
            Assert.Throws<InvalidDataException>((Config with { Replication = Config.Replication! with { FullVerifyEveryHandoffs = bad } }).Validate);
        foreach (int bad in new[] { 0, 31 })
            Assert.Throws<InvalidDataException>((Config with { Replication = Config.Replication! with { FullVerifyEveryDays = bad } }).Validate);
    }

    [Fact]
    public void IdleEvidenceIsConsumedByFinishWithoutDeferringTheNextFullVerification()
    {
        Media("one.mp4");
        var config = Config with { Replication = new(null, null, []) { FullVerifyEveryHandoffs = 1, FullVerifyEveryDays = 7 } };
        Assert.True(Pass(config, idle: true).Full);
        Assert.Empty(Pass(config, idle: true).Bytes);
        Assert.Empty(Pass(config).Bytes); // Finish checks destination sizes instead of reading every byte again.
        Assert.True(Pass(config, idle: true).Full); // Next session still respects always-full policy.
        Assert.True(Pass(config, now: _now.AddDays(7), idle: true).Full);
    }

    [Fact]
    public void UnsetVerificationCadenceStaysUnsetWhenTheConfigurationIsSaved()
    {
        var replication = new ReplicationConfig(null, null, []);
        string saved = System.Text.Encoding.UTF8.GetString(Json.Serialize(replication));
        Assert.DoesNotContain("fullVerify", saved, StringComparison.Ordinal);
        var explicitOne = Json.Deserialize<ReplicationConfig>(Json.Serialize(replication with { FullVerifyEveryHandoffs = 1 }), "test");
        Assert.Equal(1, explicitOne.FullVerifyEveryHandoffs);
        Assert.Equal(ReplicationConfig.DefaultFullVerifyEveryDays, explicitOne.FullVerifyEveryDays);
        Assert.Contains("\"fullVerifyEveryHandoffs\": 1", System.Text.Encoding.UTF8.GetString(Json.Serialize(explicitOne)), StringComparison.Ordinal);
    }

    public void Dispose() => _fixture.Dispose();
}
