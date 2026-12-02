namespace Caffeinated.Core;

/// <summary>
/// The contents of an emissions report, section by section. The report that is issued when a run closes holds
/// everything (it is the record's own page); a report that is written afterwards — for a test report, a customer,
/// a quick look — takes the sections that are ticked here. Kept on this PC (ui.settings.json) as the default,
/// and changed for each report.
/// </summary>
public sealed class EmissionsReportOptions
{
    /// <summary>Who and what: EUT, serial, job, operating mode, supply, chamber, operator, station.</summary>
    public bool Identity { get; set; } = true;
    /// <summary>When: started, ended, duration, and the time of each scan.</summary>
    public bool Times { get; set; } = true;
    /// <summary>How the numbers were made: the level formula, the distance, the uncertainty, how the finals were maximised.</summary>
    public bool Methods { get; set; } = true;
    /// <summary>The equipment and its calibrations: antenna, cables, preamplifier, receiver — model, serial, calibration dates, certificates.</summary>
    public bool Equipment { get; set; } = true;
    /// <summary>The bands of the template as scanned: range, bandwidth, step, scan type, attenuation, limits, finals.</summary>
    public bool TemplateSettings { get; set; } = true;
    /// <summary>One chart that shows every band of the template, as the window shows it.</summary>
    public bool ChartAllBands { get; set; } = true;
    /// <summary>A chart for each band.</summary>
    public bool ChartPerBand { get; set; } = true;
    /// <summary>The charts as PNG images (files adjacent to the page, the window's own drawing) and not the vector drawing of the page. Only the window can render them.</summary>
    public bool ChartsAsPng { get; set; }
    /// <summary>Every final measurement, with its reading, factors, level, limit, margin and position.</summary>
    public bool Finals { get; set; } = true;
    /// <summary>The six highest emissions relative to the limit for each detector (ANSI C63.4 10.2.8.4, CISPR 32 clause 9).</summary>
    public bool SixHighest { get; set; } = true;
    /// <summary>The positions of a moving prescan, each with its highest level.</summary>
    public bool PrescanPositions { get; set; } = true;
    /// <summary>Prescan emissions that are more than the limit and got no final (these make a run INCOMPLETE).</summary>
    public bool Uncovered { get; set; } = true;
    /// <summary>The warnings of the run.</summary>
    public bool Warnings { get; set; } = true;
    /// <summary>Notes and reviews that were added after the run.</summary>
    public bool Notes { get; set; } = true;
    /// <summary>Every table that was used, with its source file and hash.</summary>
    public bool TablesUsed { get; set; } = true;
    /// <summary>The receiver's settings as read back for each scan.</summary>
    public bool ReceiverReadback { get; set; } = true;
    /// <summary>Lines to sign: tested by, reviewed by, with dates.</summary>
    public bool Signatures { get; set; }
    /// <summary>The preliminary and rehearsal banners.</summary>
    public bool Banners { get; set; } = true;

    /// <summary>Everything, the same as the report that is issued at close.</summary>
    public static EmissionsReportOptions Everything => new();

    /// <summary>The results for a reader: identity, times, charts, the finals and the six highest, the equipment — without the audit trail.</summary>
    public static EmissionsReportOptions Results => new()
    {
        TemplateSettings = false, PrescanPositions = false, TablesUsed = false, ReceiverReadback = false, Warnings = false, Notes = false, Methods = false,
    };

    public EmissionsReportOptions Copy() => (EmissionsReportOptions)MemberwiseClone();
}
