using MedalSync.Config;
using MedalSync.Library;
using MedalSync.Util;

namespace MedalSync.Platform;

/// <summary>
/// Same-volume scratch space for launch and idle downloads. Only a random subfolder recorded
/// in this PC's private state belongs to us. The staging parent can contain unrelated files.
/// </summary>
internal sealed class MediaDownload : IDisposable
{
    private readonly WindowsPath _capture;
    private readonly string _libraryId;
    private readonly WindowsPath _parent;
    private readonly string _receipt;
    private readonly FileSystemProbe _probe = new();
    private WindowsPath? _attempt;

    public MediaDownload(MedalSyncConfig config, LocalState state, string? folder = null)
    {
        _capture = config.MountedCapture;
        _libraryId = config.LibraryId;
        var root = WindowsPath.Parse(config.Replication?.LocalCopyRoot
            ?? throw new UnsafeOperationException("Downloads need a persistent local copy (replication.localCopyRoot)."));
        // Launch must also support a virtual capture folder named like the default scratch folder.
        _parent = root.Append(folder ?? ".medal-sync-downloads");
        if (folder is null && _capture.IsWithin(_parent)) _parent = root.Append(".medal-sync-downloads-2");
        if (_capture.IsWithin(_parent))
            throw new UnsafeOperationException($"The capture folder overlaps the download staging folder '{_parent}'. Nothing was removed.");
        string binding = Hashing.Sha256Hex(Json.Serialize(new { config.LibraryId, _parent.Key }));
        _receipt = Path.Combine(state.Root, $"download-{binding}.txt");
    }

    public void RequireLocal()
    {
        var marker = _capture.Append(MedalSyncConfig.StorageMarker);
        var found = _probe.Probe(marker, WindowsPath.Parse(marker.Root));
        if (!found.Exists)
            throw new UnsafeOperationException("The persistent local copy has no marker. Launch Medal Sync to set it up first.");
        if (found.HasReparsePoint || found.IsDirectory || File.ReadAllText(marker.Display).Trim() != _libraryId)
            throw new UnsafeOperationException("The persistent local copy does not identify this library. Download refused.");
    }

    public void Recover()
    {
        if (!File.Exists(_receipt)) return;
        string name = File.ReadAllText(_receipt);
        if (!Guid.TryParseExact(name, "N", out _))
            throw new InvalidDataException($"The interrupted download record '{_receipt}' is invalid. Set it aside and retry. No staging files were removed.");
        Discard(_parent.Append(name));
    }

    public string Begin()
    {
        if (_attempt is null)
        {
            RequireOrdinary(_parent);
            string name = Guid.NewGuid().ToString("N");
            var attempt = _parent.Append(name);
            Directory.CreateDirectory(Path.GetDirectoryName(_receipt)!);
            AtomicFile.CreateNew(_receipt, System.Text.Encoding.ASCII.GetBytes(name));
            _attempt = attempt;
            Directory.CreateDirectory(attempt.Display);
        }
        RequireOrdinary(_attempt);
        return _attempt.Display;
    }

    public bool Present(string relative)
    {
        var target = _capture.Append(relative.Split('/'));
        // Direct recording uses the local root itself as the capture folder.
        if (target.IsWithin(_parent))
            throw new UnsafeOperationException("A clip points inside the download staging folder. Copying was refused.");
        var found = _probe.Probe(target, _capture);
        if (found.HasReparsePoint || found.IsDirectory)
            throw new IOException("Local media contains a link or directory in place of a clip. Copying was refused.");
        return found.Exists;
    }

    /// <summary>Called only after a successful byte check. Never replace files that appeared during transfer.</summary>
    public bool Place(string relative, long? expectedSize)
    {
        var attempt = _attempt ?? throw new InvalidOperationException("No download is in progress.");
        string[] segments = relative.Split('/');
        var staged = attempt.Append(segments);
        var found = _probe.Probe(staged, WindowsPath.Parse(staged.Root));
        if (!found.Exists || found.HasReparsePoint || found.IsDirectory || expectedSize is { } size && found.Length != size)
            throw new IOException("A downloaded clip is missing, unsafe or the wrong size. Nothing more was moved.");
        if (Present(relative)) return false;
        var target = _capture.Append(segments);
        Directory.CreateDirectory(Path.GetDirectoryName(target.Display)!);
        try { File.Move(staged.Display, target.Display, overwrite: false); }
        catch (IOException) when (File.Exists(target.Display)) { return false; }
        return true;
    }

    private static void RequireOrdinary(WindowsPath path)
    {
        var current = WindowsPath.Parse(path.Root);
        foreach (string segment in path.Segments)
        {
            current = current.Append(segment);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current.Display); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
                throw new IOException("Download staging requires ordinary folders without links or junctions.");
        }
    }

    private void Discard(WindowsPath attempt)
    {
        RequireOrdinary(attempt);
        if (Directory.Exists(attempt.Display)) Directory.Delete(attempt.Display, recursive: true);
        File.Delete(_receipt);
        if (Directory.Exists(_parent.Display) && !Directory.EnumerateFileSystemEntries(_parent.Display).Any())
            Directory.Delete(_parent.Display);
    }

    public void Dispose()
    {
        if (_attempt is null) return;
        try { Discard(_attempt); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stopped rclone process may still hold a file. Recover retries on the next run.
        }
        _attempt = null;
    }
}
