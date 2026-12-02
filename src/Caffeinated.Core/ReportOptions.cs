namespace Caffeinated.Core;

/// <summary>
/// The contents that the reports of the lab have in all three windows. The global Settings (ui.settings.json) keep
/// them. They are the header and footer lines that each report written from a template gets, and the report
/// templates of the lab for each kind of test. A report template is a named variation of the sections that a
/// report holds. The report issued when a run closes is the page of the record itself and always holds everything.
/// At close, the program writes the report templates that a test template names adjacent to that page
/// (CaffeinatedData\Reports\&lt;record&gt;\&lt;report template&gt;\). Report… on a record writes any of them
/// at a later time, changed for that one report if that is wanted.
/// </summary>
public sealed class ReportSettings
{
    /// <summary>Lines on every report written from a template: the lab's name and a footer.</summary>
    public ReportHeader Header { get; set; } = new();
    /// <summary>The radiated immunity report templates.</summary>
    public List<ReportTemplate<RadiatedReportOptions>> Radiated { get; set; } = DefaultRadiated();
    /// <summary>The radiated emissions report templates.</summary>
    public List<ReportTemplate<EmissionsReportOptions>> Emissions { get; set; } = DefaultEmissions();
    /// <summary>The conducted emissions report templates.</summary>
    public List<ReportTemplate<ConductedReportOptions>> Conducted { get; set; } = DefaultConducted();

    /// <summary>The two that each lab has at the start: the full report, and the results for a reader.</summary>
    public const string FullName = "Full report";
    public const string ResultsName = "Results";

    public static List<ReportTemplate<RadiatedReportOptions>> DefaultRadiated() => new()
    {
        new() { Name = FullName, Options = RadiatedReportOptions.Everything }, new() { Name = ResultsName, Options = RadiatedReportOptions.Results },
    };
    public static List<ReportTemplate<EmissionsReportOptions>> DefaultEmissions() => new()
    {
        new() { Name = FullName, Options = EmissionsReportOptions.Everything }, new() { Name = ResultsName, Options = EmissionsReportOptions.Results },
    };
    public static List<ReportTemplate<ConductedReportOptions>> DefaultConducted() => new()
    {
        new() { Name = FullName, Options = ConductedReportOptions.Everything }, new() { Name = ResultsName, Options = ConductedReportOptions.Results },
    };

    /// <summary>A template by name (case-insensitive); null if the lab has no template of that name.</summary>
    public static ReportTemplate<T>? Find<T>(IEnumerable<ReportTemplate<T>> templates, string name) where T : class, new() =>
        templates.FirstOrDefault(t => t.Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public ReportSettings Copy() => new()
    {
        Header = Header.Copy(),
        Radiated = Radiated.Select(t => t.Copy()).ToList(),
        Emissions = Emissions.Select(t => t.Copy()).ToList(),
        Conducted = Conducted.Select(t => t.Copy()).ToList(),
    };
}

/// <summary>
/// A named variation of a report: the blocks that it holds, in order, each with its settings (<see cref="Blocks"/>). A test
/// template names the variations to write at close. <see cref="Options"/> is the form in which the program kept a template
/// before the layouts existed (the sections on or off). If the <see cref="Blocks"/> of a template are empty, the program
/// reads the template from that form, in the issued order.
/// </summary>
public sealed class ReportTemplate<T> where T : class, new()
{
    public string Name { get; set; } = "";
    /// <summary>What a reader of this report is told, for the lab's own list ("for the customer", "for the file").</summary>
    public string Description { get; set; } = "";
    /// <summary>The sections on or off, the form of a template from before the layouts; the editors do not write it now.</summary>
    public T Options { get; set; } = new();
    /// <summary>The blocks of the report in the order in which the report shows them; empty = derived from <see cref="Options"/>.</summary>
    public List<ReportBlock> Blocks { get; set; } = new();

    /// <summary>The blocks that this template represents: its own blocks, or the sections of the tick template in the issued order.</summary>
    public List<ReportBlock> EffectiveBlocks() => Blocks.Count > 0 ? Blocks.Select(b => b.Copy()).ToList() : ReportBlocks.From(Options);

    /// <summary>The kind of report that this template is for, from its options type.</summary>
    public ReportKind Kind => ReportBlocks.KindOf<T>();

    public ReportTemplate<T> Copy() => new()
    {
        Name = Name, Description = Description,
        Options = Options switch
        {
            RadiatedReportOptions r => (T)(object)r.Copy(),
            EmissionsReportOptions e => (T)(object)e.Copy(),
            _ => Options,
        },
        Blocks = Blocks.Select(b => b.Copy()).ToList(),
    };

    /// <summary>The name of the folder into which the program writes a report of this template: the name, made safe for a file system.</summary>
    public string FolderName => string.Concat(Name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) is { Length: > 0 } n ? n : "report";
}

/// <summary>The lines that the lab puts on a report that it gives to other persons: its name above the title, a footer line below the page, and its logo file.</summary>
public sealed class ReportHeader
{
    /// <summary>The name of the lab, above the title of the report (empty: none).</summary>
    public string LabName { get; set; } = "";
    /// <summary>A line above the title, below the name of the lab: for example an address or the accreditation certificate (empty: none).</summary>
    public string Subtitle { get; set; } = "";
    /// <summary>A line at the bottom of the page: for example a confidentiality statement or a document number (empty: none).</summary>
    public string Footer { get; set; } = "";
    /// <summary>An image file on this PC or on a share (PNG, JPEG, GIF, SVG). The program copies it adjacent to each report that has a "Lab logo" block (empty: none).</summary>
    public string LogoFile { get; set; } = "";

    public bool IsEmpty => LabName.Trim().Length == 0 && Subtitle.Trim().Length == 0 && Footer.Trim().Length == 0 && LogoFile.Trim().Length == 0;

    public ReportHeader Copy() => (ReportHeader)MemberwiseClone();
}

/// <summary>
/// The contents of a radiated immunity report, section by section. This is the form of a report template before the block
/// layouts (<see cref="ReportBlocks"/>). The program still reads it, and the builders still accept it, as the sections on or off
/// in the issued order.
/// </summary>
public sealed class RadiatedReportOptions
{
    /// <summary>Outcome, template, accreditation, job, EUT and serial, operating mode, supply, criterion, station, operator.</summary>
    public bool Identity { get; set; } = true;
    /// <summary>Started, ended, software, ambient.</summary>
    public bool Times { get; set; } = true;
    /// <summary>The test as run: level, dwell, level setting, modulation, positions, margins, threshold search, monitors.</summary>
    public bool TestAsRun { get; set; } = true;
    /// <summary>The deviations stated for the test and the deviations that Caffeinated EMC saw in the way that the test was set up.</summary>
    public bool Deviations { get; set; } = true;
    /// <summary>The band segments: frequencies, level, signal, setup, cal tables.</summary>
    public bool BandSegments { get; set; } = true;
    /// <summary>The calibration tables used: performed, validity, level, probe, method, forward power, binding.</summary>
    public bool CalTables { get; set; } = true;
    /// <summary>The hardware setups: signal path, generator, power meter, corrections, switch paths, harmonics.</summary>
    public bool HardwareSetups { get; set; } = true;
    /// <summary>The instruments and their limits as configured: model, serial, calibration due.</summary>
    public bool Instruments { get; set; } = true;
    /// <summary>The measurement uncertainty budget(s) with their arithmetic.</summary>
    public bool Uncertainty { get; set; } = true;
    /// <summary>The readiness issues that were open when the run started.</summary>
    public bool Readiness { get; set; } = true;
    /// <summary>Notes and reviews added after the run.</summary>
    public bool Notes { get; set; } = true;
    /// <summary>The setup photos.</summary>
    public bool Photos { get; set; } = true;
    /// <summary>The positions: antenna, distance, polarisation per band.</summary>
    public bool Positions { get; set; } = true;
    /// <summary>The EUT per position against the criterion.</summary>
    public bool EutResult { get; set; } = true;
    /// <summary>The verdict summary: points pass, degraded, fail, inconclusive.</summary>
    public bool Summary { get; set; } = true;
    /// <summary>The susceptibility thresholds found.</summary>
    public bool Thresholds { get; set; } = true;
    /// <summary>The chart of forward power against frequency.</summary>
    public bool Chart { get; set; } = true;
    /// <summary>The chart as a PNG image that the window draws (a file adjacent to the page), and not the vector drawing of the page. Only the window can render it.</summary>
    public bool ChartAsPng { get; set; }
    /// <summary>Every sweep point.</summary>
    public bool SweepPoints { get; set; } = true;
    /// <summary>The event log.</summary>
    public bool EventLog { get; set; } = true;
    /// <summary>The build banner (an unreleased or dirty-tree build says so).</summary>
    public bool Banners { get; set; } = true;
    /// <summary>Lines to sign: tested by, reviewed by, with dates.</summary>
    public bool Signatures { get; set; }

    /// <summary>Everything, the same as the report issued at close.</summary>
    public static RadiatedReportOptions Everything => new();

    /// <summary>The results for a reader: what was tested and how, the positions, the EUT result, the chart, the instruments — without the audit trail.</summary>
    public static RadiatedReportOptions Results => new()
    {
        HardwareSetups = false, Readiness = false, Notes = false, SweepPoints = false, EventLog = false,
    };

    public RadiatedReportOptions Copy() => (RadiatedReportOptions)MemberwiseClone();
}
