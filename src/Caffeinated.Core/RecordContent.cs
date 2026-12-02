namespace Caffeinated.Core;

/// <summary>
/// What was tested, for whom and against what (roadmap R-9; ISO/IEC 17025 7.5.1 and 7.8.2;
/// IEC 61000-4-3 clause 10; ISO 11452-1 6.3 and 4.3). The operator enters it on the Test Run tab
/// before the run. The record contains it, and the journal also — thus a crash does not lose it.
/// </summary>
public sealed class RunDetails
{
    /// <summary>The test plan or job to which the run belongs (the lab's job number, a customer order).</summary>
    public string JobReference { get; set; } = "";

    /// <summary>The equipment under test: name and model.</summary>
    public string Eut { get; set; } = "";

    public string EutSerial { get; set; } = "";

    /// <summary>How the EUT was operated during the test (mode, software, load).</summary>
    public string OperatingMode { get; set; } = "";

    /// <summary>The EUT's supply during the test — ISO 11452-1 4.3 asks for the DUT supply voltage.</summary>
    public string Supply { get; set; } = "";

    /// <summary>The performance criterion with which the EUT is compared (that of the product standard or of the test plan).</summary>
    public string PerformanceCriterion { get; set; } = "";

    /// <summary>The chamber or test site.</summary>
    public string Chamber { get; set; } = "";

    // ── what IEC 61000-4-3 clause 10 and ISO 11452-1 6.1 / 6.5 also ask the report for (S-12) ──

    /// <summary>The associated equipment around the EUT, identified (brand, type, serial).</summary>
    public string AssociatedEquipment { get; set; } = "";

    /// <summary>How the EUT was monitored during the test (ISO 11452-1 6.1: DUT monitoring conditions).</summary>
    public string Monitoring { get; set; } = "";

    /// <summary>The EUT's position and orientation relative to the uniform field area, and its grounding.</summary>
    public string Placement { get; set; } = "";

    /// <summary>Conditions that are necessary to do the test or to comply: cable length and type, shielding, grounding, operating conditions.</summary>
    public string SpecialConditions { get; set; } = "";

    /// <summary>The performance level defined by the manufacturer, requestor or purchaser — in addition to the criterion of the standard.</summary>
    public string PerformanceLevel { get; set; } = "";

    /// <summary>Deviations from the standard, or changes from the standard test, as the lab states them.</summary>
    public string Deviations { get; set; } = "";

    /// <summary>
    /// Photos of the cabling and of the positions of the equipment. Before the run, these are paths
    /// on this PC. When the record closes, it copies them into its photos/ folder (and names them
    /// photos/…), where the manifest covers them.
    /// </summary>
    public List<string> SetupPhotos { get; set; } = new();

    public bool HasEut => Eut.Trim().Length > 0;

    public RunDetails Copy()
    {
        var copy = (RunDetails)MemberwiseClone();
        copy.SetupPhotos = SetupPhotos.ToList();
        return copy;
    }
}

/// <summary>
/// The antenna, its distance and its polarisation at one position in one band, as the run used
/// them (IEC 61000-4-3 clause 10 asks the report for the antenna and its positions). The antenna
/// is the antenna element of the setup. The distance is that of the setup. The program reads the
/// polarisation from the name of the position ("Face 1 / V").
/// </summary>
public sealed record PositionSetup(string Position, string Band, string Polarisation, string Antenna, double? DistanceM)
{
    /// <summary>
    /// "Horizontal" for a position that has H as its last '/'-part, or else "Vertical" — the plan's
    /// own rule (a position that names no polarisation runs the vertical bands). "Vertical (not named)"
    /// if the name does not say V, so that the record shows that this was assumed.
    /// </summary>
    public static string PolarisationOf(string position)
    {
        var last = (position ?? "").Split('/').Last().Trim();
        if (last.Equals("H", StringComparison.OrdinalIgnoreCase)) return "Horizontal";
        return last.Equals("V", StringComparison.OrdinalIgnoreCase) ? "Vertical" : "Vertical (not named in the position)";
    }
}

/// <summary>A harmonic verification of one signal path, as the lab made it (roadmap S-10).</summary>
public sealed class HarmonicVerification
{
    public DateOnly? Date { get; set; }

    /// <summary>How: the instrument and coupling, the level, the harmonics that were examined.</summary>
    public string Method { get; set; } = "";

    /// <summary>Shows if the path met the limit; null = recorded without a verdict.</summary>
    public bool? Passed { get; set; }

    /// <summary>What was found, for example "worst −18 dBc, 2nd harmonic at 160 MHz".</summary>
    public string Result { get; set; } = "";

    /// <summary>Where the evidence is: a file, a report number.</summary>
    public string Evidence { get; set; } = "";

    public string Describe()
    {
        var parts = new List<string> { Date is { } d ? $"verified {d:yyyy-MM-dd}" : "verification date not recorded" };
        parts.Add(Passed switch { true => "passed", false => "FAILED", _ => "no verdict" });
        if (Result.Trim().Length > 0) parts.Add(Result.Trim());
        if (Method.Trim().Length > 0) parts.Add($"method: {Method.Trim()}");
        if (Evidence.Trim().Length > 0) parts.Add($"evidence: {Evidence.Trim()}");
        return string.Join(", ", parts);
    }
}

/// <summary>The classes into which the behaviour of an EUT is sorted. The applicable letters depend on the scale.</summary>
public enum EutClass { NotAssessed, A, B, C, D, E }

/// <summary>
/// How the EUT performed at one position, as the operator compared it with the performance
/// criterion: the class on the scale of the test, if that class meets the criterion, and the reason.
/// </summary>
public sealed record EutPositionResult(string Position, EutClass Class, bool? MeetsCriterion, string Rationale);

/// <summary>
/// The classification scale for a test (paraphrased; the lab's copies of the standards contain the
/// wording). IEC 61000-4-3 clause 9 sorts results into a) to d). ISO 11452-1:2005 Annex A (FPSC)
/// sorts them into classes A to E. A product standard sets its own criterion and usually maps to
/// the IEC scale. Thus a template that names none of the two basic standards gets the IEC scale.
/// </summary>
public sealed record EutResultScale(string Name, IReadOnlyList<(EutClass Class, string Label, string Meaning)> Classes)
{
    public static readonly EutResultScale Iec = new("IEC 61000-4-3 clause 9", new[]
    {
        (EutClass.A, "a", "normal performance within the specified limits"),
        (EutClass.B, "b", "temporary loss or degradation that ended with the disturbance and recovered by itself"),
        (EutClass.C, "c", "temporary loss or degradation that needed the operator to recover it"),
        (EutClass.D, "d", "loss or degradation that cannot be recovered (damage, or lost data)")
    });

    public static readonly EutResultScale Iso = new("ISO 11452-1 Annex A (FPSC)", new[]
    {
        (EutClass.A, "A", "every function as designed during and after exposure"),
        (EutClass.B, "B", "every function worked during exposure, one or more beyond tolerance; all back within limits by themselves afterwards"),
        (EutClass.C, "C", "one or more functions not as designed during exposure; back to normal by themselves afterwards"),
        (EutClass.D, "D", "one or more functions not as designed during exposure; back to normal only after a simple reset by the operator or user"),
        (EutClass.E, "E", "one or more functions not as designed during or after exposure; needs repair or replacement")
    });

    public static EutResultScale For(string? standard) =>
        StandardRules.FamilyOf(standard) == StandardFamily.Iso11452 ? Iso : Iec;

    /// <summary>"b — temporary loss …", or "not assessed".</summary>
    public string Describe(EutClass c) =>
        Classes.FirstOrDefault(x => x.Class == c) is { Label.Length: > 0 } hit ? $"{hit.Label} — {hit.Meaning}" : "not assessed";

    public string LabelOf(EutClass c) => Classes.FirstOrDefault(x => x.Class == c).Label ?? "";
}
