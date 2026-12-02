using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The files behind the cal tables of a run, added to its snapshot (roadmap R-9): the calibration
/// method that made each table (its rule: positions, criteria, saturation check, validity),
/// and — for a uniform-field table — the uniformity report from which the table was combined, with
/// the measurements of every position. The record then shows how its calibration was made, not only
/// the table that was the result.
/// </summary>
public static class SnapshotAttachments
{
    public const string UniformityPrefix = "uniformity-";

    public static void AddFor(SessionSnapshot snapshot, CaffeinatedDataLayout data)
    {
        List<CalibrationMethod>? methods = null;
        foreach (var cal in snapshot.CalTables)
        {
            var stem = CaffeinatedDataLayout.SafeFile(cal.Name);
            foreach (var ext in new[] { ".json", ".csv" })
            {
                var path = Path.Combine(data.Tables, stem + ".uniformity" + ext);
                if (File.Exists(path)) snapshot.Attachments[UniformityPrefix + stem + ext] = File.ReadAllText(path);
            }

            if (cal.Method.Trim().Length == 0) continue;
            methods ??= CalMethodLibrary.All(data);
            // the copy of a method that the lab made has priority over a shipped method with the same name (All lists the methods of the lab last)
            var method = methods.LastOrDefault(m => m.Name.Equals(cal.Method.Trim(), StringComparison.OrdinalIgnoreCase));
            if (method is not null && !snapshot.CalibrationMethods.Any(m => m.Id == method.Id))
                snapshot.CalibrationMethods.Add(method);
        }
    }
}
