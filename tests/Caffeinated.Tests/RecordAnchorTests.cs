using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>The external anchor: the manifest hash of a record, kept off the PC and checked at verification.</summary>
public class RecordAnchorTests
{
    [Fact]
    public async Task A_record_verifies_against_its_anchor_and_a_rewritten_manifest_does_not()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "t" });
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));
        var share = Path.Combine(root, "share-anchors");   // a substitute for the network share
        try
        {
            var audit = new AuditLog(Path.Combine(root, AuditLog.FileName));
            var dir = SessionExport.Write(session, root, plan.Snapshot);
            var closed = audit.Record("session.closed", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName));
            RecordAnchors.Write(share, session.Id, "session.closed", closed.After);

            Assert.Equal(closed.After, RecordAnchors.LastHash(share, session.Id));
            var ok = SessionIntegrity.Verify(dir, audit, share);
            Assert.True(ok.Ok, ok.Describe());
            Assert.True(ok.AnchorMatches);
            Assert.Contains("matches the anchor", ok.Describe());

            // an amendment also anchors the new manifest
            SessionAmendments.AddNote(dir, "t", "checked the antenna height", audit, share);
            var amended = SessionIntegrity.Verify(dir, audit, share);
            Assert.True(amended.Ok, amended.Describe());
            Assert.True(amended.AnchorMatches);
            Assert.Equal(2, File.ReadLines(RecordAnchors.AnchorPath(share, session.Id)).Count());

            // Edit a file, write the manifest again AND forge a well-formed audit line (from the hash that the
            // last line left). The evidence on the PC itself is now consistent; only the anchor still disagrees.
            var lastLogged = audit.Read().Last(e => e.Subject == session.Id).After;
            File.AppendAllText(Path.Combine(dir, "points.csv"), "tampered\n");
            SessionIntegrity.WriteManifest(dir);
            audit.Record("session.amended", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName), lastLogged, "forged");
            Assert.True(SessionIntegrity.Verify(dir, audit).Ok);
            var anchored = SessionIntegrity.Verify(dir, audit, share);
            Assert.False(anchored.Ok);
            Assert.False(anchored.AnchorMatches);
            Assert.Contains("DIFFERS FROM THE ANCHOR", anchored.Describe());

            // a share that is not there: the result tells this, and does not pass silently
            var offline = SessionIntegrity.Verify(dir, audit, Path.Combine(root, "no-such-share"));
            Assert.Null(offline.AnchorMatches);
            Assert.Contains("not reachable", offline.Describe());

            // a record that the share never saw
            var other = SessionExport.Write(new TestSession { Id = "S-NEW", Operator = "t" }, root);
            var unanchored = SessionIntegrity.Verify(other, audit, share);
            Assert.Null(unanchored.AnchorMatches);
            Assert.Contains("no anchor", unanchored.Describe());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Record_settings_round_trip()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            Assert.Equal("", RecordSettings.Load(data).AnchorFolder);
            new RecordSettings { AnchorFolder = @"\\server\caffeinated-anchors" }.Save(data);
            Assert.Equal(@"\\server\caffeinated-anchors", RecordSettings.Load(data).AnchorFolder);
        }
        finally { Directory.Delete(root, true); }
    }
}
