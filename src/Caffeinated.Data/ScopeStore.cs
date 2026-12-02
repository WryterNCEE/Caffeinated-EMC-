using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The location of the scope of accreditation of the lab: CaffeinatedData\scope.json. The lab writes this
/// file (copy scope\example.scope.json from the folder of caffeinated.exe and fill it in from the
/// certificate). There is one file for each CaffeinatedData, because the scope belongs to the laboratory,
/// not to a template or an operator.
/// </summary>
public static class ScopeStore
{
    public static string PathIn(CaffeinatedDataLayout data) => Path.Combine(data.Root, "scope.json");

    /// <summary>The scope, or null with the reason: a file that is not there is not an error, but the program reports a file that it cannot read.</summary>
    public static (AccreditationScope? Scope, string? Error) Load(CaffeinatedDataLayout data)
    {
        var path = PathIn(data);
        if (!File.Exists(path)) return (null, null);
        try { return (JsonStore.Load<AccreditationScope>(path), null); }
        catch (Exception ex) { return (null, $"{Path.GetFileName(path)} cannot be read: {ex.Message}"); }
    }

    /// <summary>The statement that a record has for this template on this date — never a claim that the file does not support.</summary>
    public static ScopeAssessment Assess(CaffeinatedDataLayout data, TestTemplate template, DateTimeOffset when)
    {
        var (scope, error) = Load(data);
        if (error is not null)
            return new ScopeAssessment(false, $"The scope of accreditation file {error}; this record makes no statement about accreditation.",
                new[] { error });
        return scope is null ? ScopeAssessment.NotConfigured : scope.Assess(template, when);
    }

}
