namespace Caffeinated.Core;

/// <summary>
/// Everything from which a run was built, copied into the session folder as it was at that moment:
/// the template, the hardware setups, the cal tables, the device profiles (limits included),
/// the correction tables and the gain references that the plan resolved. Before, a session held ids
/// and hashes only. Thus, to do a test again in two years, the originals had to stay
/// unchanged. ISO/IEC 17025 7.5 wants the record itself to be sufficiently complete to repeat the
/// activity. The plan builder fills this from the items that it actually used. The exporter writes
/// it as one JSON file for each object under snapshot/.
/// </summary>
public sealed class SessionSnapshot
{
    public TestTemplate Template { get; set; } = new();
    public List<HardwareSetup> Setups { get; set; } = new();
    public List<CalTable> CalTables { get; set; } = new();
    public List<DeviceProfile> Profiles { get; set; } = new();
    public List<CorrectionTable> Corrections { get; set; } = new();
    public List<GainReference> GainReferences { get; set; } = new();
    public List<UncertaintyBudget> UncertaintyBudgets { get; set; } = new();

    /// <summary>The calibration methods with which the cal tables were made (roadmap R-9): the rule to which a table was built.</summary>
    public List<CalibrationMethod> CalibrationMethods { get; set; } = new();

    /// <summary>
    /// Other files that the record keeps as they were, by file name: the uniformity report of each
    /// uniform-field cal table (uniformity-&lt;table&gt;.json / .csv). That report is the evidence for
    /// each position from which the table was combined (R-9).
    /// </summary>
    public Dictionary<string, string> Attachments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
