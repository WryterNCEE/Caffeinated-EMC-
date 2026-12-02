using Caffeinated.Data;
using Caffeinated.Video;

namespace Caffeinated.SelfTest;

/// <summary>
/// caffeinated-selftest --clip &lt;video&gt; --rois &lt;video.rois.json&gt; [--expect &lt;events.json&gt;]: the EUT camera detectors on
/// recorded video, run exactly as the live channel runs them. The program gives them a score against the events that a
/// person marked in the video. Reads files only. Exit 0 = score given and passed (every event seen, no false alarm,
/// every region fit to judge), 1 = score given and failed, 2 = nothing to do, or the program could not read a file.
/// With no --expect the program lists the episodes and gives no score (exit 0). That is the procedure to find the
/// times to put in the events file.
/// </summary>
public static class ClipCheckCommand
{
    public static int Run(string? clip, string? rois, string? expect, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        if (clip is null || rois is null || !File.Exists(clip) || !File.Exists(rois))
        {
            o.WriteLine("usage: caffeinated-selftest --clip <video file> --rois <video.rois.json> [--expect <clip.events.json>]");
            o.WriteLine("       the rois file is the layout that the Rehearse tab saved (CaffeinatedData\\video.rois.json);");
            o.WriteLine("       events.json: { \"Events\": [ { \"Roi\": \"power LED\", \"FromSeconds\": 4.0, \"ToSeconds\": 6.5, \"Note\": \"LED went out\" } ] }");
            if (clip is not null && !File.Exists(clip)) o.WriteLine($"not found: {clip}");
            if (rois is not null && !File.Exists(rois)) o.WriteLine($"not found: {rois}");
            return 2;
        }
        try
        {
            var layout = JsonStore.Load<VideoRoiFile>(rois);
            if (layout.Rois.Count == 0) { o.WriteLine($"{rois}: the file contains no regions"); return 2; }
            var expected = expect is null ? null : ClipExpectations.Load(expect);
            if (expect is not null && expected is { Events.Count: 0 }) o.WriteLine($"{expect}: the file contains no events — the program gives no score");
            var score = ClipScorer.Score(clip, layout.Rois, expected);
            o.Write(score.Describe());
            return !score.Scored ? 0 : score.Passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            o.WriteLine($"NOT READ: {ex.Message}");
            return 2;
        }
    }
}
