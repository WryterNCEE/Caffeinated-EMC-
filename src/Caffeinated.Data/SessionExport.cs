using System.Globalization;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// Writes a completed session to its documented form on the disk (design-plan §3):
/// Results/&lt;session-id&gt;/ that contains session.json + points.csv + events.log.
///
/// The column contract of points.csv is FROZEN (design-plan §7.5) — downstream analysis
/// depends on these names and this sequence.
/// Additive changes only. Never change the name, the sequence or the purpose of a column.
/// </summary>
public static class SessionExport
{
    /// <summary>
    /// Frozen contract — read the class remarks before you change it. v1 stopped at `verdict`.
    /// `eut_verdict` was APPENDED (the one permitted kind of change) for P1.5 monitoring.
    /// `field_vm` was appended for the field-probe witness — always V/m, empty if there
    /// was no reading (never 0).
    /// </summary>
    public const string PointsCsvHeader =
        "frequency_hz,position,segment,set_level_dbm,expected_forward_w,measured_forward_w,reflected_w,verdict,eut_verdict,field_vm";

    /// <summary>Writes session.json, points.csv, events.log, report.html and manifest.sha256. Returns the path of the session folder.</summary>
    public static string Write(TestSession session, string resultsRoot) => Write(session, resultsRoot, null);

    /// <summary>
    /// The same, and also snapshot/ — the template, hardware setups, cal tables, device profiles,
    /// correction tables and gain references exactly as the run used them, one JSON file each —
    /// so that the record is sufficient to repeat the run without the live CaffeinatedData. The program
    /// writes the manifest last, and the manifest lists everything in the folder, also the evidence clips.
    /// </summary>
    public static string Write(TestSession session, string resultsRoot, SessionSnapshot? snapshot)
    {
        var dir = Path.Combine(resultsRoot, session.Id);
        // the program never writes over a closed record (two runs in one second each get their own id: SessionIds.Unique)
        if (File.Exists(Path.Combine(dir, SessionIntegrity.ManifestName)))
            throw new IOException($"{dir} already contains a closed record. The program does not replace it, and this run keeps its journal");
        Directory.CreateDirectory(dir);

        CopySetupPhotos(session, dir); // before session.json: the record names the copies, not the paths on this PC
        JsonStore.Save(Path.Combine(dir, "session.json"), session);
        DurableFile.WriteAllText(Path.Combine(dir, "points.csv"), PointsCsv(session), Encoding.UTF8);
        DurableFile.WriteAllText(Path.Combine(dir, "events.log"), EventsLog(session), Encoding.UTF8);
        if (snapshot is not null) WriteSnapshot(Path.Combine(dir, "snapshot"), snapshot);
        SessionReport.WriteInto(dir, session, snapshot);
        SessionIntegrity.WriteManifest(dir);
        return dir;
    }

    public const string PhotosFolder = "photos";

    /// <summary>
    /// The program copies the setup photos (S-12, IEC 61000-4-3 clause 10: pictures of the cabling and
    /// equipment position) into the record, and the session then names the copies
    /// ("photos/front.jpg"). If a photo is not there now, the program logs that and does not invent a photo.
    /// </summary>
    private static void CopySetupPhotos(TestSession session, string dir)
    {
        var photos = session.Details?.SetupPhotos;
        if (photos is not { Count: > 0 }) return;
        var kept = new List<string>();
        foreach (var source in photos)
        {
            if (source.StartsWith(PhotosFolder + "/", StringComparison.Ordinal) && File.Exists(Path.Combine(dir, source)))
            { kept.Add(source); continue; } // already in this record
            if (!File.Exists(source)) { session.Log("photo.missing", source); continue; }
            Directory.CreateDirectory(Path.Combine(dir, PhotosFolder));
            var name = CaffeinatedDataLayout.SafeFile(Path.GetFileName(source));
            var target = Path.Combine(dir, PhotosFolder, name);
            for (var i = 2; File.Exists(target); i++)
                target = Path.Combine(dir, PhotosFolder, $"{Path.GetFileNameWithoutExtension(name)}-{i}{Path.GetExtension(name)}");
            File.Copy(source, target);
            kept.Add($"{PhotosFolder}/{Path.GetFileName(target)}");
        }
        session.Details!.SetupPhotos = kept;
    }

    /// <summary>One file for each object, with a name that tells what it is. A second object with the same name gets a numbered file and does not overwrite the first file.</summary>
    public static void WriteSnapshot(string dir, SessionSnapshot s)
    {
        Directory.CreateDirectory(dir);
        JsonStore.Save(Path.Combine(dir, "template.json"), s.Template);
        foreach (var x in s.Setups) JsonStore.Save(Unique(dir, "setup", x.Name), x);
        foreach (var x in s.CalTables) JsonStore.Save(Unique(dir, "cal", x.Name), x);
        foreach (var x in s.Profiles) JsonStore.Save(Unique(dir, "device", x.Name), x);
        foreach (var x in s.Corrections) JsonStore.Save(Unique(dir, "correction", x.Name), x);
        foreach (var x in s.GainReferences) JsonStore.Save(Unique(dir, "gain", x.Name), x);
        foreach (var x in s.UncertaintyBudgets) JsonStore.Save(Unique(dir, "uncertainty", x.Name), x);
        foreach (var x in s.CalibrationMethods) JsonStore.Save(Unique(dir, "method", x.Name), x);
        foreach (var (name, text) in s.Attachments)
            DurableFile.WriteAllText(Path.Combine(dir, CaffeinatedDataLayout.SafeFile(name)), text);

        static string Unique(string dir, string kind, string name)
        {
            var stem = $"{kind}-{CaffeinatedDataLayout.SafeFile(name)}";
            var path = Path.Combine(dir, stem + ".json");
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stem}-{i}.json");
            return path;
        }
    }

    public static string PointsCsv(TestSession session)
    {
        var sb = new StringBuilder();
        sb.AppendLine(PointsCsvHeader);
        foreach (var p in session.Points)
        {
            sb.Append(p.FrequencyHz.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(CsvField(p.Position)).Append(',');
            sb.Append(CsvField(p.Segment)).Append(',');
            sb.Append(p.SetLevelDbm.ToString("F2", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(p.ExpectedForwardW.ToString("F3", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(p.MeasuredForwardW.ToString("F3", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(p.ReflectedW.ToString("F3", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(p.Verdict.ToString()).Append(',');
            sb.Append(p.Eut.ToString()).Append(',');
            // empty = no probe reading (never "0": an unknown field is not a field of zero)
            sb.AppendLine(p.FieldVm?.ToString("F3", CultureInfo.InvariantCulture) ?? "");
        }
        return sb.ToString();
    }

    public static string EventsLog(TestSession session)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Caffeinated EMC session {session.Id}  software={session.SoftwareVersion}  setupHash={session.SetupHash}");
        // one event, one line: the program makes one line of a detail that contains a line break or a tab
        // (the reply of an instrument, the text of a prompt), the same as the audit log and notes.log do
        // for their details
        foreach (var e in session.Events)
            sb.AppendLine($"{e.At:yyyy-MM-dd'T'HH:mm:ss.fffzzz}\t{OneLine(e.Type)}\t{OneLine(e.Detail)}");
        return sb.ToString();
    }

    private static string OneLine(string s) => s.Replace('\t', ' ').Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    private static string CsvField(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? s : $"\"{s.Replace("\"", "\"\"")}\"";
}
