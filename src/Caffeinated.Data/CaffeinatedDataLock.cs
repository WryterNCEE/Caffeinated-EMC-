using System.Text;

namespace Caffeinated.Data;

/// <summary>
/// One writer per CaffeinatedData folder (roadmap R-7). Two Caffeinated EMC windows on one folder overwrite the
/// saves of each other from stale copies. Also, the startup of the second window would "recover" the run in
/// progress of the first window from its live journal. The lock is an open handle on <c>CaffeinatedData\caffeinated.lock</c>,
/// held while the process is running. Windows releases it when the process ends, in whatever way the process
/// ends, so a crash never leaves the folder locked. The file itself only tells who holds it: a
/// file that remains with no open handle is not a lock.
/// Only writers take it (the app, caffeinated-import). caffeinated-selftest reads, and runs beside the app. But it
/// contacts no instrument while the app holds the folder (<see cref="HeldBy"/>): one bus owner.
/// </summary>
public sealed class CaffeinatedDataLock : IDisposable
{
    public const string FileName = "caffeinated.lock";

    private FileStream? _stream;

    /// <summary>The lock file.</summary>
    public string FilePath { get; }

    /// <summary>The holder, as it is written into the file: what, user@machine, process, since when (UTC).</summary>
    public string Holder { get; }

    private CaffeinatedDataLock(string path, FileStream stream, string holder)
    {
        FilePath = path;
        _stream = stream;
        Holder = holder;
    }

    public static string PathIn(CaffeinatedDataLayout data) => Path.Combine(data.Root, FileName);

    /// <summary>
    /// Raised, with the lock file's path, each time <see cref="Acquire"/> finds the folder held and waits to try again
    /// (within its wait; past it, it throws instead). It says a wait began, nothing more: who gets the folder, and
    /// when, is the same with or without a handler, and a handler that throws is ignored. The tests use it to close
    /// the old holder at the moment its successor waits for it, not after a guessed delay
    /// (as <see cref="DurableFile.Waiting"/> does for a write).
    /// </summary>
    public static event Action<string>? Waiting;

    /// <summary>
    /// Takes the folder, or throws <see cref="CaffeinatedDataInUseException"/> naming who has it. Waits up to
    /// <paramref name="wait"/> for a holder that is closing (a version that just launched its successor).
    /// </summary>
    public static CaffeinatedDataLock Acquire(CaffeinatedDataLayout data, string purpose, TimeSpan wait = default)
    {
        Directory.CreateDirectory(data.Root);
        var path = PathIn(data);
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                // others can read the holder line; no other process is permitted to open the file for a write
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                var holder = $"{purpose} — {Environment.UserName}@{Environment.MachineName}, process {Environment.ProcessId}, " +
                             $"since {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z";
                stream.SetLength(0);
                stream.Write(new UTF8Encoding(false).GetBytes(holder + Environment.NewLine));
                stream.Flush(flushToDisk: true);
                return new CaffeinatedDataLock(path, stream, holder);
            }
            catch (IOException ex) when (DurableFile.IsSharingViolation(ex))
            {
                if (DateTime.UtcNow >= deadline) throw new CaffeinatedDataInUseException(data.Root, ReadHolder(path));
                try { Waiting?.Invoke(path); } catch { /* a listener never changes who gets the folder */ }
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>
    /// Tells who holds the folder now, and does not take it: null if nobody holds it. The holder keeps the file
    /// open for a write and shares it only for a read. Thus, if a write open fails on sharing, the folder
    /// is held. The handle of the probe itself exists for a moment and takes nothing from any process.
    /// </summary>
    public static string? HeldBy(CaffeinatedDataLayout data)
    {
        var path = PathIn(data);
        if (!File.Exists(path)) return null;
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            return null;   // a file that remains with no open handle is not a lock
        }
        catch (IOException ex) when (DurableFile.IsSharingViolation(ex))
        {
            return ReadHolder(path) ?? "another program";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;   // it is not possible to know: the checks of the caller itself still apply
        }
    }

    /// <summary>The holder line of a lock file, or null if it cannot be read.</summary>
    public static string? ReadHolder(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            var line = reader.ReadLine()?.Trim();
            return string.IsNullOrEmpty(line) ? null : line;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        if (_stream is null) return;
        _stream.Dispose();
        _stream = null;
        // for tidiness, not necessary: a file with no open handle is not a lock, and a file that a different
        // process opened a moment before cannot be deleted (it is not shared for delete)
        try { File.Delete(FilePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A different Caffeinated EMC (or caffeinated-import) writes to this data folder.</summary>
public sealed class CaffeinatedDataInUseException(string root, string? holder)
    : IOException($"The data folder {root} is in use" + (holder is null ? "" : $" by {holder}") + ".")
{
    public string Root { get; } = root;

    /// <summary>What the lock file says about its holder; null if it could not be read.</summary>
    public string? Holder { get; } = holder;
}
