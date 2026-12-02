using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>
/// The small items that the engineer's-day write-ups left as found (2026-11-02): the verdict and the notes of a final
/// for the Finals tab. The program calculates them from the data that the record already holds — it writes nothing
/// new to a record.
/// </summary>
public sealed class LeftAsFoundTests
{
    private static EmissionsFinalResult Final(double level, double limit, string integrity = "", params string[] notes) =>
        new("30M-1G", "H", 100e6, EmissionsDetector.QuasiPeak, 1, level - 10, 10, level, "Class B 3 m", limit)
        {
            Integrity = integrity, Notes = notes.ToList()
        };

    [Fact]
    public void A_final_judges_itself_as_the_run_would()
    {
        Assert.Equal("PASS", Final(30, 40).Verdict);
        Assert.Equal("FAIL", Final(45, 40).Verdict);
        Assert.Equal("no limit", Final(45, LimitLine.NoLimitDb).Verdict);
        // An overloaded reading decides nothing, if it is more than the limit or not: the run is INCOMPLETE because of it.
        Assert.Equal("not judged", Final(45, 40, "input overload").Verdict);
        Assert.Equal("not judged", Final(30, 40, "input overload").Verdict);
    }

    [Fact]
    public void A_finals_notes_line_puts_the_receivers_report_first()
    {
        Assert.Equal("", Final(30, 40).NotesText);
        Assert.Equal("near the noise floor", Final(30, 40, "", "near the noise floor").NotesText);
        Assert.Equal("input overload · long dwell", Final(30, 40, "input overload", "long dwell").NotesText);
    }

    [Fact]
    public void The_verdict_and_notes_are_not_part_of_the_record()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Final(45, 40, "input overload", "a note"));
        Assert.DoesNotContain("\"Verdict\"", json);
        Assert.DoesNotContain("NotesText", json);
        Assert.Contains("\"Integrity\"", json);
    }
}
