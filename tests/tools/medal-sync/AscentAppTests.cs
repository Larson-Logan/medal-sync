using System.Runtime.Versioning;
using MedalSync.Ascent;
using MedalSync.Platform;
using MedalSync.Tests.Fixtures;
using Microsoft.Win32;

namespace MedalSync.Tests;

/// <summary>
/// Starting Ascent at sign-in where Ascent replaces Medal, against scratch AppData folders and a scratch HKCU key
/// standing in for HKCU\Software.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AscentAppTests : IDisposable
{
    private readonly MedalFixture _fixture = new();
    private readonly string _keyPath = @"Software\MedalSyncTests\" + Guid.NewGuid().ToString("N");
    private readonly string _roaming, _local;

    public AscentAppTests()
    {
        _roaming = _fixture.PathFor("Roaming");
        _local = _fixture.PathFor("Local");
        Directory.CreateDirectory(_roaming);
        Directory.CreateDirectory(_local);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        _fixture.Dispose();
    }

    private static string Install(string root)
    {
        string exe = Path.Combine(root, AscentApp.ExecutableName);
        Directory.CreateDirectory(root);
        File.WriteAllText(exe, "synthetic");
        return exe;
    }

    private void Record(string json)
    {
        Directory.CreateDirectory(Path.Combine(_roaming, "Ascent"));
        File.WriteAllText(Path.Combine(_roaming, "Ascent", "canonical_install.json"), json);
    }

    private static string Quoted(string path) => System.Text.Json.JsonSerializer.Serialize(path);

    [Fact]
    public void LocatesTheInstallAscentRecordsThenItsDefaultFolder()
    {
        Assert.Null(AscentApp.Locate(_roaming, _local));
        string fallback = Install(Path.Combine(_local, "Programs", "AscentApp"));
        Assert.Equal(fallback, AscentApp.Locate(_roaming, _local));

        string moved = Install(_fixture.PathFor("Elsewhere", "AscentApp"));
        Record($$"""{ "exe_path": {{Quoted(moved)}}, "version": "1.0.10" }""");
        Assert.Equal(moved, AscentApp.Locate(_roaming, _local));

        // A record that is unreadable, relative, names another program or a missing file falls back.
        foreach (string bad in new[] { "{ not json", "[]", """{ "exe_path": "Ascent.exe" }""",
            $$"""{ "exe_path": {{Quoted(Install(_fixture.PathFor("Other")).Replace("Ascent.exe", "other.exe"))}} }""",
            $$"""{ "exe_path": {{Quoted(_fixture.PathFor("gone", "Ascent.exe"))}} }""" })
        {
            Record(bad);
            Assert.Equal(fallback, AscentApp.Locate(_roaming, _local));
        }
    }

    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\Programs\AscentApp\Ascent.exe ", @"C:\Users\u\AppData\Local\Programs\AscentApp\Ascent.exe")]
    [InlineData(@"C:\Users\u\AppData\Local\Programs\AscentApp\Ascent.exe --hidden", @"C:\Users\u\AppData\Local\Programs\AscentApp\Ascent.exe")]
    [InlineData("\"C:\\Program Files\\Ascent\\Ascent.exe\" --hidden", @"C:\Program Files\Ascent\Ascent.exe")]
    [InlineData(@"C:\Tools\Ascent.exe.bak", null)]
    [InlineData("Ascent.exe", null)]
    [InlineData("\"unterminated", null)]
    [InlineData(null, null)]
    public void ReadsTheProgramARunValueStarts(string? command, string? expected) =>
        Assert.Equal(expected, AscentApp.CommandExecutable(command));

    [Fact]
    public void AscentStartsItselfOnlyWhileItsOwnEntryIsOn()
    {
        string exe = Install(Path.Combine(_local, "Programs", "AscentApp"));
        using var software = Registry.CurrentUser.CreateSubKey(_keyPath);
        Assert.False(AscentApp.StartsItself(software, exe));

        using (var run = software.CreateSubKey(StartupEntries.RunSubkey)) run.SetValue("Ascent", exe + " ");
        Assert.True(AscentApp.StartsItself(software, exe));

        // Settings > Apps > Startup turned it off: odd first byte.
        using (var approved = software.CreateSubKey(StartupEntries.StartupApprovedSubkey))
            approved.SetValue("Ascent", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.False(AscentApp.StartsItself(software, exe));

        using (var approved = software.CreateSubKey(StartupEntries.StartupApprovedSubkey))
            approved.SetValue("Ascent", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.True(AscentApp.StartsItself(software, exe));

        // An entry for a different copy of Ascent does not count.
        Assert.False(AscentApp.StartsItself(software, _fixture.PathFor("Other", AscentApp.ExecutableName)));
    }

    [Fact]
    public void SignInStartsAscentOnlyWhenNothingElseWill()
    {
        const string exe = @"C:\Users\u\AppData\Local\Programs\AscentApp\Ascent.exe";
        var started = new List<string>();
        AscentSignInStart At(string? executable, bool startsItself, bool running) =>
            AscentApp.AtSignIn(executable, _ => startsItself, () => running, started.Add);

        Assert.Equal(AscentSignInStart.NotInstalled, At(null, false, false));
        Assert.Equal(AscentSignInStart.AlreadyRunning, At(exe, false, true));
        Assert.Equal(AscentSignInStart.AlreadyRunning, At(exe, true, true));
        Assert.Equal(AscentSignInStart.StartsItself, At(exe, true, false));
        Assert.Empty(started);
        Assert.Equal(AscentSignInStart.Started, At(exe, false, false));
        Assert.Equal([exe], started);
    }

    [Fact]
    public void OnlyAscentInThisWindowsSessionCountsAsRunning()
    {
        Assert.False(AscentApp.RunningIn(2, []));
        // Another signed-in user's Ascent, or a process that exited before its session was read.
        Assert.False(AscentApp.RunningIn(2, [1, null, 3]));
        Assert.True(AscentApp.RunningIn(2, [1, 2]));
    }
}
