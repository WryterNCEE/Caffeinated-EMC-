using System.Text;

namespace Caffeinated.Data;

/// <summary>
/// Writes that stay safe through a crash or a power cut (roadmap R-11). A full file is written to a unique
/// temporary file beside it, flushed to the disk (not only to the cache of Windows), then moved over the
/// old file. Thus the file is the old version or the new version, never half of each, and two
/// writers never share a temporary name. An appended line is flushed to the disk before the call
/// returns: the audit log, the anchors and the notes are records, and "written" must be true.
/// If a different program has a file open for a moment (a viewer, an editor, a virus scanner, the
/// verifier), the write waits for a short time and does not fail the save (R-7).
/// </summary>
public static class DurableFile
{
    /// <summary>The time that a write waits for a different program to release the file.</summary>
    public static readonly TimeSpan ShareWait = TimeSpan.FromSeconds(3);

    public static void WriteAllText(string path, string text, Encoding encoding)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);
        // almost hidden, and unique: at worst, a crash leaves an unused .tmp that the pattern of no loader matches
        var tmp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():n}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                var preamble = encoding.GetPreamble();
                if (preamble.Length > 0) fs.Write(preamble);
                fs.Write(encoding.GetBytes(text));
                fs.Flush(flushToDisk: true);
            }
            WhenFree(() => File.Move(tmp, full, overwrite: true));
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* the original error is more important */ }
            throw;
        }
    }

    /// <summary>UTF-8 without a byte-order mark: the encoding that JSON and the manifests use.</summary>
    public static void WriteAllText(string path, string text) => WriteAllText(path, text, new UTF8Encoding(false));

    /// <summary>Appends text and returns only when the text is on the disk.</summary>
    public static void Append(string path, string text)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        WhenFree(() =>
        {
            // readers are permitted at the same time (FileShare.Read), and a reader that permits writers (the
            // verifier, AuditLog.ReadChecked) never blocks this write
            using var fs = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            fs.Write(new UTF8Encoding(false).GetBytes(text));
            fs.Flush(flushToDisk: true);
        });
    }

    /// <summary>
    /// Moves a folder. It waits for a program that opened an item in the folder a moment before (a virus
    /// scanner, the indexer), and does not fail the move on "access denied".
    /// </summary>
    public static void MoveDirectory(string from, string to) => WhenFree(() => Directory.Move(from, to), ShareWait + ShareWait);

    /// <summary>Moves a file (never over a different file). It waits until a reader, for example an antivirus scan, releases the file.</summary>
    public static void MoveFile(string from, string to) => WhenFree(() => File.Move(from, to));

    /// <summary>ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION: a different process has the file open.</summary>
    public static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>
    /// Runs <paramref name="op"/> and tries again for a maximum of <see cref="ShareWait"/> while a different
    /// process holds the file (a sharing violation, or the access-denied error that a replace gets on a file
    /// that is open without delete sharing). Any other failure, or a failure that continues after the wait, is thrown.
    /// </summary>
    private static void WhenFree(Action op, TimeSpan? wait = null)
    {
        var deadline = DateTime.UtcNow + (wait ?? ShareWait);
        while (true)
        {
            try
            {
                op();
                return;
            }
            // access denied can come as one or the other type (a folder move throws IOException with code 5)
            catch (Exception ex) when ((ex is IOException io && (IsSharingViolation(io) || (io.HResult & 0xFFFF) == 5) || ex is UnauthorizedAccessException) &&
                                       DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }
    }
}
