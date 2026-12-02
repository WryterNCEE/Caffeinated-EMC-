using System.Text.Json;
using System.Text.Json.Serialization;
using Caffeinated.Core;
using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>An event that a person marked in recorded video: this region must read Fail or Degraded at some time in this window.</summary>
public sealed class ExpectedEvent
{
    public string Roi { get; set; } = "";
    public double FromSeconds { get; set; }
    public double ToSeconds { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>The ground truth adjacent to a clip (<c>&lt;clip&gt;.events.json</c>): what occurred in it, and when.</summary>
public sealed class ClipExpectations
{
    public int Schema { get; set; } = 1;
    public string Notes { get; set; } = "";
    public List<ExpectedEvent> Events { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static ClipExpectations Load(string path) => JsonSerializer.Deserialize<ClipExpectations>(File.ReadAllText(path), Options) ?? new();
    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
}

/// <summary>A sequence of consecutive non-Ok readings of one region in a clip.</summary>
public sealed record ClipEpisode(string Roi, double FromSeconds, double ToSeconds, EutVerdict Worst, double Margin, string FirstDetail)
{
    public double Seconds => ToSeconds - FromSeconds;
}

/// <summary>What the detectors did with a clip, compared with what a person said was in it.</summary>
public sealed class ClipScore
{
    public string Clip { get; init; } = "";
    public double Fps { get; init; }
    public int Frames { get; init; }
    public double LearnedAtSeconds { get; init; }
    public int Suppressed { get; init; }
    public List<RoiReadiness> Readiness { get; } = new();
    public List<ClipEpisode> Episodes { get; } = new();
    /// <summary>Each expected event with the episode that answered it (null = missed) and the latency from the start of the window.</summary>
    public List<(ExpectedEvent Event, ClipEpisode? Hit, double? LatencySeconds)> Expected { get; } = new();
    /// <summary>Episodes outside every expected window of their region, after learning: false alarms.</summary>
    public List<ClipEpisode> FalseAlarms { get; } = new();

    public int Hits => Expected.Count(e => e.Hit is not null);
    public int Misses => Expected.Count(e => e.Hit is null);
    public bool Scored => Expected.Count > 0;
    public bool Passed => Scored && Misses == 0 && FalseAlarms.Count == 0 && Readiness.All(r => r.Ok);

    /// <summary>The score as text, in the invariant culture (it goes into validation records, not onto a screen).</summary>
    public string Describe()
    {
        var prev = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { return DescribeCore(); }
        finally { System.Globalization.CultureInfo.CurrentCulture = prev; }
    }

    private string DescribeCore()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{Clip}: {Frames} frames at {Fps:0.#} fps · learned by {LearnedAtSeconds:0.0} s · {Suppressed} frame(s) skipped as exposure spikes");
        foreach (var r in Readiness) sb.AppendLine($"  {(r.Ok ? "ready " : "NOT READY")} {r.RoiName}: {r.Text}");
        foreach (var e in Episodes)
            sb.AppendLine($"  {e.FromSeconds,7:0.00}–{e.ToSeconds,6:0.00} s  {e.Roi}: {e.Worst}{(e.Margin < DetectionDefaults.WeakMargin ? " (weak)" : "")} — {e.FirstDetail}");
        if (!Scored) { sb.AppendLine("  no expectations given: nothing scored (write <clip>.events.json and pass --expect)"); return sb.ToString(); }
        foreach (var (ev, hit, latency) in Expected)
            sb.AppendLine(hit is null
                ? $"  MISS  {ev.Roi} {ev.FromSeconds:0.00}–{ev.ToSeconds:0.00} s {ev.Note}".TrimEnd()
                : $"  hit   {ev.Roi} {ev.FromSeconds:0.00}–{ev.ToSeconds:0.00} s: {hit.Worst} after {latency:0.00} s {ev.Note}".TrimEnd());
        foreach (var fa in FalseAlarms) sb.AppendLine($"  FALSE {fa.Roi} {fa.FromSeconds:0.00}–{fa.ToSeconds:0.00} s: {fa.Worst} — {fa.FirstDetail}");
        sb.AppendLine($"  {Hits} hit, {Misses} missed, {FalseAlarms.Count} false alarm(s) → {(Passed ? "PASS" : "FAIL")}");
        return sb.ToString();
    }
}

/// <summary>
/// The ground-truth harness for the camera detectors (the only honest method to tune them). It runs the detectors
/// on recorded video exactly as the live channel runs them and merges every non-Ok reading into episodes. It scores
/// the episodes against the events that a person marked in the clip: hits with their latency, misses, false alarms,
/// and if every region was fit to judge after learning. A change of a threshold is tested against this harness, not
/// against opinion.
/// </summary>
public static class ClipScorer
{
    /// <summary>Scores a clip on disk (any format that OpenCV decodes; this includes the lab's MJPG .avi clips).</summary>
    public static ClipScore Score(string clipPath, IReadOnlyList<RoiConfig> rois, ClipExpectations? expected = null, int learnFrames = DetectionDefaults.LearnFrames)
    {
        using var source = new VideoFileSource(clipPath);
        return Score(source, Path.GetFileName(clipPath), rois, expected, learnFrames);
    }

    /// <summary>Scores frames from any source (tests supply synthetic frames).</summary>
    public static ClipScore Score(IFrameSource source, string name, IReadOnlyList<RoiConfig> rois, ClipExpectations? expected = null, int learnFrames = DetectionDefaults.LearnFrames)
    {
        var detectors = rois.Select(r => new RoiDetector(r, learnFrames)).ToList();
        var fps = source.Fps > 0 ? source.Fps : 30;
        var frames = 0;
        var suppressed = 0;
        double learnedAt = -1;
        var open = new Dictionary<string, (double From, double To, EutVerdict Worst, double Margin, string First)>();
        var episodes = new List<ClipEpisode>();
        var readiness = new List<RoiReadiness>();
        try
        {
            using var frame = new Mat();
            using var gray = new Mat();
            while (source.TryRead(frame))
            {
                var t = frames / fps;
                frames++;
                if (frame.Channels() == 1) frame.CopyTo(gray); else Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                var skipped = false;
                foreach (var d in detectors)
                {
                    var r = d.Update(gray);
                    skipped |= r.Suppressed;
                    if (r.Verdict is EutVerdict.Fail or EutVerdict.Degraded)
                    {
                        if (open.TryGetValue(r.RoiName, out var e))
                            open[r.RoiName] = (e.From, t, Severity(r.Verdict) > Severity(e.Worst) ? r.Verdict : e.Worst, Math.Max(e.Margin, r.Margin), e.First);
                        else open[r.RoiName] = (t, t, r.Verdict, r.Margin, r.Detail);
                    }
                    else if (open.Remove(r.RoiName, out var done))
                        episodes.Add(new ClipEpisode(r.RoiName, done.From, done.To, done.Worst, done.Margin, done.First));
                }
                if (skipped) suppressed++;
                if (learnedAt < 0 && detectors.All(d => !d.Learning))
                {
                    learnedAt = t;
                    readiness.AddRange(detectors.Select(d => d.Readiness()!).Where(r => r is not null));
                }
            }
            foreach (var (roi, done) in open) episodes.Add(new ClipEpisode(roi, done.From, done.To, done.Worst, done.Margin, done.First));
        }
        finally
        {
            foreach (var d in detectors) d.Dispose();
        }

        var score = new ClipScore { Clip = name, Fps = fps, Frames = frames, LearnedAtSeconds = Math.Max(learnedAt, 0), Suppressed = suppressed };
        score.Readiness.AddRange(readiness);
        score.Episodes.AddRange(episodes.OrderBy(e => e.FromSeconds));
        if (expected is null || expected.Events.Count == 0) return score;

        var claimed = new HashSet<ClipEpisode>();
        foreach (var ev in expected.Events)
        {
            // the first episode of that region that overlaps the window answers the event; the latency is from the start of the window
            var hit = score.Episodes.Where(e => e.Roi.Equals(ev.Roi, StringComparison.OrdinalIgnoreCase) && e.ToSeconds >= ev.FromSeconds && e.FromSeconds <= ev.ToSeconds)
                                    .OrderBy(e => e.FromSeconds).FirstOrDefault();
            if (hit is not null) claimed.Add(hit);
            score.Expected.Add((ev, hit, hit is null ? null : Math.Max(0, hit.FromSeconds - ev.FromSeconds)));
        }
        // an episode after learning that no window of its region covers is a false alarm (an episode can span two windows)
        foreach (var e in score.Episodes)
        {
            if (claimed.Contains(e) || e.FromSeconds < score.LearnedAtSeconds) continue;
            var covered = expected.Events.Any(ev => ev.Roi.Equals(e.Roi, StringComparison.OrdinalIgnoreCase) && e.ToSeconds >= ev.FromSeconds && e.FromSeconds <= ev.ToSeconds);
            if (!covered) score.FalseAlarms.Add(e);
        }
        return score;
    }

    private static int Severity(EutVerdict v) => v switch { EutVerdict.Fail => 3, EutVerdict.Degraded => 2, EutVerdict.Inconclusive => 1, _ => 0 };
}
