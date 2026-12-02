using Caffeinated.Data;
using Caffeinated.Data.Updates;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-7: one writer for each CaffeinatedData folder, and writes that wait until a reader is done
/// and do not fail. (The close sequence itself moved into Caffeinated.Data with R-1: SessionClose, JournalTests.)
/// </summary>
public class SingleWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-lock-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void A_second_writer_is_refused_and_told_who_holds_the_folder()
    {
        var data = new CaffeinatedDataLayout(_root);
        using (var first = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC"))
        {
            Assert.Contains("Caffeinated EMC", first.Holder);
            Assert.Contains($"process {Environment.ProcessId}", first.Holder);

            var busy = Assert.Throws<CaffeinatedDataInUseException>(() => CaffeinatedDataLock.Acquire(data, "caffeinated-import"));
            Assert.Equal(data.Root, busy.Root);
            Assert.Equal(first.Holder, busy.Holder);
            Assert.Contains("in use by Caffeinated EMC", busy.Message);
        }

        // released: the next writer gets it, and the file is removed
        Assert.False(File.Exists(CaffeinatedDataLock.PathIn(data)));
        using var next = CaffeinatedDataLock.Acquire(data, "caffeinated-import");
        Assert.Contains("caffeinated-import", next.Holder);
    }

    [Fact]
    public void A_lock_file_left_by_a_crash_is_not_a_lock()
    {
        var data = new CaffeinatedDataLayout(_root);
        Directory.CreateDirectory(_root);
        File.WriteAllText(CaffeinatedDataLock.PathIn(data), "Caffeinated EMC — someone@BENCH, process 4242, since 2026-09-01 08:00:00Z\n");

        using var taken = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC");
        // (read in the way that another process can while the lock is held: with shared writing)
        Assert.Contains($"process {Environment.ProcessId}", CaffeinatedDataLock.ReadHolder(CaffeinatedDataLock.PathIn(data)));
        Assert.Equal(taken.Holder, CaffeinatedDataLock.ReadHolder(CaffeinatedDataLock.PathIn(data)));
    }

    [Fact]
    public async Task A_holder_that_is_closing_is_waited_for()
    {
        var data = new CaffeinatedDataLayout(_root);
        var old = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC (old version)");
        // the old version closes when its successor says it is waiting for the folder, not after a guessed delay: a late
        // test thread can then never outlast the successor's 5 s wait, however loaded the PC is
        var waits = 0;
        string? heldBy = null;
        void OldVersionCloses(string waitingFor)
        {
            if (!string.Equals(waitingFor, CaffeinatedDataLock.PathIn(data), StringComparison.OrdinalIgnoreCase)) return; // another test's folder
            if (Interlocked.Increment(ref waits) > 1) return;
            heldBy = CaffeinatedDataLock.HeldBy(data);   // who the successor is waiting for
            old.Dispose();
        }
        CaffeinatedDataLock.Waiting += OldVersionCloses;
        try
        {
            // waited, not refused: a successor that gave up throws CaffeinatedDataInUseException here
            using var successor = await Task.Run(() => CaffeinatedDataLock.Acquire(data, "Caffeinated EMC (new version)", TimeSpan.FromSeconds(5)));
            Assert.Contains("new version", successor.Holder);
        }
        finally
        {
            CaffeinatedDataLock.Waiting -= OldVersionCloses;
            old.Dispose();
        }

        Assert.True(waits >= 1, "the successor never waited — it took a folder the old version still held");
        Assert.NotNull(heldBy);
        Assert.Contains("old version", heldBy);
    }

    [Fact]
    public async Task An_append_waits_for_a_reader_that_does_not_share_writing()
    {
        var path = Path.Combine(_root, "audit.log");
        Directory.CreateDirectory(_root);
        File.WriteAllText(path, "first\n");

        // a viewer that opened the log and did not permit writers (File.ReadAllText, many editors)
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.True(await WaitedForViewer(path, reader, () => DurableFile.Append(path, "second\n")),
                    "the append never waited for the viewer — it went through one that does not share writing");
        Assert.Equal("first\nsecond\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task A_save_waits_for_a_reader_holding_the_old_file()
    {
        var path = Path.Combine(_root, "x.template.json");
        DurableFile.WriteAllText(path, "old");

        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.True(await WaitedForViewer(path, reader, () => DurableFile.WriteAllText(path, "new")),
                    "the save never waited for the viewer holding the old file");
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp")); // no temporary file stays
    }

    /// <summary>
    /// Runs <paramref name="write"/> on another thread while <paramref name="viewer"/> holds <paramref name="path"/>, and
    /// closes the viewer at the moment the write says it is waiting for it (<see cref="DurableFile.Waiting"/>), not after
    /// a guessed delay: a late test thread can then never outlast the write's ShareWait, however loaded the PC is.
    /// True when the write waited while the viewer still had the file open. A write that gave up throws here.
    /// </summary>
    private static async Task<bool> WaitedForViewer(string path, FileStream viewer, Action write)
    {
        var waits = 0;
        var heldWhileWaiting = false;
        void ViewerCloses(string waitingFor)
        {
            if (!string.Equals(waitingFor, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return; // another test's file
            if (Interlocked.Increment(ref waits) > 1) return;
            heldWhileWaiting = viewer.CanRead;     // the viewer still had it open: this is the wait for it
            viewer.Dispose();
        }
        DurableFile.Waiting += ViewerCloses;
        try
        {
            await Task.Run(write);
        }
        finally
        {
            DurableFile.Waiting -= ViewerCloses;
            viewer.Dispose();
        }
        return waits >= 1 && heldWhileWaiting;
    }

    [Fact]
    public void Readers_that_share_writing_never_block_an_append()
    {
        var data = new CaffeinatedDataLayout(_root);
        var audit = new AuditLog(data);
        audit.Record("x.saved", "one");

        using var verifier = new FileStream(audit.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        audit.Record("x.saved", "two");            // immediately, no wait
        Assert.Equal(2, audit.Read().Count);
    }

    [Fact]
    public void An_update_does_not_copy_the_running_versions_lock()
    {
        var data = new CaffeinatedDataLayout(Path.Combine(_root, "old", "CaffeinatedData"));
        Directory.CreateDirectory(data.Templates);
        File.WriteAllText(Path.Combine(data.Templates, "t.template.json"), "{}");
        using var held = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC");

        Assert.Equal(2, new FileInfo(Path.Combine(data.Templates, "t.template.json")).Length); // only the template counts
        Assert.Equal(2, SideBySideInstaller.DataSize(data.Root));
    }

    // caffeinated-selftest asks this before it touches the bus: it is possible that a Caffeinated EMC with the folder open is running a test
    [Fact]
    public void Who_holds_the_folder_can_be_asked_without_taking_it()
    {
        var data = new CaffeinatedDataLayout(_root);
        Assert.Null(CaffeinatedDataLock.HeldBy(data));                          // no file at all

        using (var held = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC"))
        {
            var holder = CaffeinatedDataLock.HeldBy(data);
            Assert.NotNull(holder);
            Assert.StartsWith("Caffeinated EMC", holder);
            Assert.NotNull(CaffeinatedDataLock.HeldBy(data));                   // to ask twice took nothing
        }
        Assert.Null(CaffeinatedDataLock.HeldBy(data));

        // a file that stayed with no open handle is not a lock
        File.WriteAllText(CaffeinatedDataLock.PathIn(data), "Caffeinated EMC — someone, long ago");
        Assert.Null(CaffeinatedDataLock.HeldBy(data));
        using var again = CaffeinatedDataLock.Acquire(data, "Caffeinated EMC");        // and the probe never prevented this
    }
}
