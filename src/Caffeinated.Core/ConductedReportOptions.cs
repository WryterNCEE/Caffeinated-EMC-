namespace Caffeinated.Core;

/// <summary>
/// The contents of a conducted-emissions report, section by section — the same idea as <see cref="EmissionsReportOptions"/>.
/// The report that is issued when a run closes holds everything; a report that is written afterwards takes the sections that are ticked here.
/// </summary>
public sealed class ConductedReportOptions
{
    /// <summary>Who and what: EUT, serial, job, operating mode, supply, operator, station.</summary>
    public bool Identity { get; set; } = true;
    /// <summary>When: started, ended, duration, and the time of each line's scan.</summary>
    public bool Times { get; set; } = true;
    /// <summary>How the numbers were made: the level formula, the LISN, the detectors, the uncertainty.</summary>
    public bool Methods { get; set; } = true;
    /// <summary>The equipment and its calibrations: LISN, limiter, cable, receiver.</summary>
    public bool Equipment { get; set; } = true;
    /// <summary>The template as scanned: lines, ranges, bandwidths, attenuation, limits, finals.</summary>
    public bool TemplateSettings { get; set; } = true;
    /// <summary>A chart for each line: peak and average traces, the two limits, the finals.</summary>
    public bool ChartPerLine { get; set; } = true;
    /// <summary>The charts as PNG images (the window's own drawing) and not the vector drawing of the page. Only the window can render them.</summary>
    public bool ChartsAsPng { get; set; }
    /// <summary>Every final measurement, with its reading, factors, level, limit and margin.</summary>
    public bool Finals { get; set; } = true;
    /// <summary>The six highest emissions relative to the limit for each detector.</summary>
    public bool SixHighest { get; set; } = true;
    /// <summary>Prescan emissions that are more than the limit and got no final (these make a run INCOMPLETE).</summary>
    public bool Uncovered { get; set; } = true;
    public bool Warnings { get; set; } = true;
    public bool Notes { get; set; } = true;
    /// <summary>Every table that was used, with its source file and hash.</summary>
    public bool TablesUsed { get; set; } = true;
    /// <summary>The receiver's settings as read back for each line.</summary>
    public bool ReceiverReadback { get; set; } = true;
    /// <summary>Lines to sign: tested by, reviewed by, with dates.</summary>
    public bool Signatures { get; set; }
    /// <summary>The preliminary and rehearsal banners.</summary>
    public bool Banners { get; set; } = true;

    public static ConductedReportOptions Everything => new();

    public static ConductedReportOptions Results => new()
    {
        TemplateSettings = false, TablesUsed = false, ReceiverReadback = false, Warnings = false, Notes = false, Methods = false,
    };

    public ConductedReportOptions Copy() => (ConductedReportOptions)MemberwiseClone();
}
