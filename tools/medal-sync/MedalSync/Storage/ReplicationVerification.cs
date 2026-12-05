using MedalSync.Config;
using MedalSync.Library;
using MedalSync.Util;

namespace MedalSync.Storage;

internal sealed record VerifiedMedia(string Path, long Bytes, DateTime ModifiedUtc);
internal sealed record DestinationVerification(int Format, string Binding, string SnapshotDigest,
    DateTimeOffset FullVerifiedAt, int PassesSinceFull, IReadOnlyList<VerifiedMedia> Files, string Integrity = "", bool IdleCheckpoint = false);

/// <summary>
/// Private per-destination evidence of the last completed pass. It is replaced atomically only when a pass
/// completes, so an interrupted or failed attempt leaves the previous evidence in place and the retry repeats
/// exactly the checks that did not finish: media that is new, changed or failed is byte-verified again (its identity
/// differs from the receipt), and a due full pass stays due. Attempts copy only that media, with <c>--immutable</c>
/// or into a history folder, so they never alter destination files the receipt vouches for.
/// A failure that shows the destination itself is wrong (for example a size check finding unchanged media missing)
/// discards the receipt instead: repeating only that size check would never copy the media back.
/// </summary>
internal sealed class ReplicationVerification(MedalSyncConfig config, LocalState state, string source, string destination,
    string snapshotDigest, IReadOnlyList<string> files, DateTimeOffset now)
{
    private string Binding => Hashing.Sha256Hex(Json.Serialize(new
    {
        config.LibraryId, source, destination, config,
        credentials = config.Replication?.RcloneConfigPath is { } path && !WindowsPath.TryParse(destination, out _, out _)
            ? CredentialFingerprint(Environment.ExpandEnvironmentVariables(path)) : null,
    }));

    private static string? CredentialFingerprint(string path)
    {
        // rclone can atomically rewrite the INI file when it refreshes OAuth. Bind to the remote
        // configuration, including the presence of a token, without binding to its rotating contents.
        var settings = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.Length == 0 || line[0] is '#' or ';') continue;
                if (line[0] == '[' && line[^1] == ']')
                {
                    settings.Add($"[{line[1..^1].Trim()}]");
                    continue;
                }
                int separator = line.AsSpan().IndexOfAny('=', ':');
                if (separator <= 0)
                {
                    settings.Add(line);
                    continue;
                }
                string key = line[..separator].TrimEnd();
                settings.Add(key is "token" or "\"token\"" or "`token`" or "\"\"\"token\"\"\""
                    ? "token=" : key + "=" + line[(separator + 1)..].TrimStart());
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        return Hashing.Sha256Hex(Json.Serialize(settings));
    }

    private string ReceiptPath => Path.Combine(state.Root, "replication", "destinations",
        Hashing.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(destination)) + ".json");

    /// <param name="discardsEvidence">
    /// True for a failure that shows the destination differs from the receipt, such as a real check difference or a
    /// conflict. Such a failure removes the receipt so the next pass is full. An interruption or outage keeps it.
    /// </param>
    public void Run(Action<IReadOnlyList<string>, bool> transfer, Action<IReadOnlyList<string>> listing,
        Action<int, long, bool> report, Action requireUnchanged, bool idleCheckpoint = false, Func<Exception, bool>? discardsEvidence = null)
    {
        try
        {
            Verify(transfer, listing, report, requireUnchanged, idleCheckpoint);
        }
        catch (Exception ex) when (discardsEvidence?.Invoke(ex) == true)
        {
            Invalidate();
            throw;
        }
    }

    private void Verify(Action<IReadOnlyList<string>, bool> transfer, Action<IReadOnlyList<string>> listing,
        Action<int, long, bool> report, Action requireUnchanged, bool idleCheckpoint)
    {
        string binding = Binding;
        var previous = Read(binding);
        Directory.CreateDirectory(Path.GetDirectoryName(ReceiptPath)!);
        var before = Identify();
        bool full = previous is null || !previous.IdleCheckpoint
            && previous.PassesSinceFull >= config.Replication!.FullVerifyEveryHandoffs - 1
            || now - previous.FullVerifiedAt >= TimeSpan.FromDays(config.Replication!.FullVerifyEveryDays);
        var old = previous?.Files.ToDictionary(f => f.Path, StringComparer.Ordinal) ?? [];
        var delta = before.Where(f => full || !old.TryGetValue(f.Path, out var prior) || prior != f).ToArray();
        var changed = delta.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var unchanged = before.Where(f => !changed.Contains(f.Path)).Select(f => f.Path).ToArray();
        // A failed copy, listing, byte check, cancellation or source recheck records nothing; the previous receipt stays.
        report(delta.Length, delta.Sum(f => f.Bytes), full);
        if (unchanged.Length > 0) listing(unchanged);
        transfer(delta.Select(f => f.Path).ToArray(), full);
        requireUnchanged();
        if (!before.SequenceEqual(Identify()) || binding != Binding)
            throw new IOException("Media or replication configuration changed during verification; retry with Medal quit.");
        var receipt = new DestinationVerification(1, binding, snapshotDigest,
            full ? now : previous!.FullVerifiedAt, full ? 0 : previous!.PassesSinceFull + (idleCheckpoint ? 0 : 1), before,
            IdleCheckpoint: idleCheckpoint);
        AtomicFile.Replace(ReceiptPath, Json.Serialize(receipt with { Integrity = Hashing.Sha256Hex(Json.Serialize(receipt)) }));
    }

    public void Invalidate()
    {
        // File.Delete throws when the folder is missing, which it is before the first receipt.
        if (File.Exists(ReceiptPath)) File.Delete(ReceiptPath);
    }

    private IReadOnlyList<VerifiedMedia> Identify() => files.Select(relative =>
    {
        var root = WindowsPath.Parse(source);
        var path = root.Append(relative.Split('/'));
        var found = new FileSystemProbe().Probe(path, root);
        if (!found.Exists || found.HasReparsePoint || found.IsDirectory)
            throw new IOException("Referenced source media is missing or unsafe; verification was refused.");
        return new VerifiedMedia(relative, found.Length, found.LastWriteUtc);
    }).ToArray();

    private DestinationVerification? Read(string binding)
    {
        try
        {
            var receipt = Json.ReadFile<DestinationVerification>(ReceiptPath, "destination verification");
            if (receipt.Integrity != Hashing.Sha256Hex(Json.Serialize(receipt with { Integrity = "" }))) return null;
            if (receipt.Format != 1 || receipt.Binding != binding || receipt.SnapshotDigest is not { Length: 64 }
                || receipt.FullVerifiedAt > now || receipt.FullVerifiedAt == default || receipt.PassesSinceFull < 0
                || receipt.Files is null || receipt.Files.Any(f => f is null || f.Path is null || f.Bytes < 0 || f.ModifiedUtc == default)
                || receipt.Files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != receipt.Files.Count) return null;
            return receipt;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}
