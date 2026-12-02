using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>
/// The pre-test check (IEC 61000-4-3:2020 8.1 and 8.3; roadmap S-15). Before the test, the program
/// does a check of the test system: it measures the field that the system makes at a point of the
/// uniform field area, at the first frequency of each band, CW at the test level — set exactly as
/// the test sets it. One record per check, bound to the setups that it covered; a run looks for a
/// record made on the same day.
/// </summary>
public sealed class PreCheckRecord
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>The file's name: the template and the time.</summary>
    public string Name { get; set; } = "";
    public string TemplateName { get; set; } = "";

    /// <summary>The check's own session record (Results), with its points and events.</summary>
    public string SessionId { get; set; } = "";
    public DateTimeOffset PerformedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Operator { get; set; } = "";
    public string SoftwareVersion { get; set; } = "";

    /// <summary>The window in which the measured field must be, dB re the target: −<see cref="WindowLowDb"/> .. +<see cref="WindowHighDb"/>.</summary>
    public double WindowLowDb { get; set; } = PreCheckWindow.DefaultLowDb;
    public double WindowHighDb { get; set; } = PreCheckWindow.DefaultHighDb;

    public List<PreCheckPoint> Points { get; set; } = new();

    [JsonIgnore] public bool Passed => Points.Count > 0 && Points.All(p => p.Passed);

    /// <summary>The check measured this setup, as it is now (same content hash).</summary>
    public bool Covers(HardwareSetup setup) => Points.Any(p => p.SetupId == setup.Id && p.SetupHash == setup.ContentHash());

    /// <summary>Every point measured on this setup passed.</summary>
    public bool PassedFor(HardwareSetup setup) =>
        Points.Where(p => p.SetupId == setup.Id).ToList() is { Count: > 0 } mine && mine.All(p => p.Passed);

    public string Describe(HardwareSetup? setup = null) => Invariant.Run(() =>
    {
        var pts = setup is null ? Points : Points.Where(p => p.SetupId == setup.Id).ToList();
        return string.Join("; ", pts.Select(p =>
            $"{p.FrequencyHz / 1e6:0.###} MHz: " + (p.FieldVm is { } f
                ? $"{f:0.##} V/m for {p.TargetVm:0.##} V/m ({p.DeviationDb:+0.0;-0.0} dB)" : "no field reading") +
            (p.Passed ? "" : " — FAILED" + (p.Why.Length > 0 ? $": {p.Why}" : ""))));
    });
}

/// <summary>One frequency of a pre-test check: the field that the probe read, compared with the target, at the forward power of the test.</summary>
public sealed record PreCheckPoint(
    double FrequencyHz, string Segment, string SetupId, string SetupName, string SetupHash,
    double TargetVm, double? FieldVm, double ForwardW, double? DeviationDb, bool Passed, string Why = "");

/// <summary>
/// The acceptance window of the pre-check, dB re the target field. By construction, the field at a
/// point of a uniform field area is in 0..+6 dB of the target (IEC 61000-4-3 6.3.1). The 3 dB below
/// it is an allowance for the probe and its placement. The check is for a system that does not
/// operate (an incorrect path, a dead amplifier, a disconnected antenna). It is not a second
/// calibration.
/// </summary>
public static class PreCheckWindow
{
    public const double DefaultLowDb = 3.0;
    public const double DefaultHighDb = 6.0;
}
