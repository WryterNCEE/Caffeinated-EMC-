using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

/// <summary>
/// Draws a layout from a real record for the layout editor: the record on which Report… was pressed, or the newest
/// of that kind. The previewer reads the record one time. Each render writes the page (and its chart images) to one
/// temporary folder of its own, so that the pane of the editor and "Open in browser" always show the latest page.
/// Dispose removes the folder.
/// </summary>
public sealed class ReportPreviewer : IDisposable
{
    private readonly CaffeinatedDataLayout _data;
    private readonly ReportSettings _settings;
    private readonly Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? _renderEmissions;
    private readonly Action<ConductedRun, string, string>? _renderConducted;
    private object? _record;      // TestSession + snapshot, EmissionsRun or ConductedRun, after the read
    private SessionSnapshot? _snapshot;
    private IReadOnlyList<SessionNote>? _notes;
    private string? _folder;

    /// <param name="recordDir">The record to draw from; null = the newest of the kind under Results.</param>
    public ReportPreviewer(CaffeinatedDataLayout data, ReportSettings settings, ReportKind kind, string? recordDir = null,
                           Action<EmissionsRun, IReadOnlyList<EmissionsBand>, EmissionsBand?, string>? renderEmissions = null,
                           Action<ConductedRun, string, string>? renderConducted = null)
    {
        _data = data;
        _settings = settings;
        _renderEmissions = renderEmissions;
        _renderConducted = renderConducted;
        Kind = kind;
        RecordDir = recordDir ?? ReportGeneration.NewestRecord(data, kind);
    }

    public ReportKind Kind { get; }
    /// <summary>The record that the preview draws from; null if the lab has none of this kind yet.</summary>
    public string? RecordDir { get; }
    public bool HasRecord => RecordDir is not null;
    public string RecordName => RecordDir is null ? "" : Path.GetFileName(RecordDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    /// <summary>The last rendered page; null before the first render.</summary>
    public string? Page { get; private set; }

    /// <summary>The folder that the pages go to (one for each previewer, below caffeinated-report-preview of the temp folder).</summary>
    public string Folder => _folder ??= ReportGeneration.NewPreviewFolder();

    /// <summary>
    /// Writes the layout from the record to the folder and returns the path of the page; null if there is no record.
    /// With <paramref name="anchors"/>, the page has the index of each block, a selection style and a click script,
    /// for the pane of the editor. Throws what the read or the write throws.
    /// </summary>
    public string? Render(IReadOnlyList<ReportBlock> layout, bool anchors)
    {
        if (RecordDir is null) return null;
        Load();
        var notes = _notes;
        Page = Kind switch
        {
            ReportKind.Emissions => ReportGeneration.EmissionsFrom((EmissionsRun)_record!, Folder, layout, _settings.Header, false, _renderEmissions, notes, anchors),
            ReportKind.Conducted => ReportGeneration.ConductedFrom((ConductedRun)_record!, Folder, layout, _settings.Header, false, _renderConducted, notes, anchors),
            _ => ReportGeneration.RadiatedFrom((TestSession)_record!, _snapshot, RecordDir, Folder, layout, _settings.Header, null, notes, anchors),
        };
        return Page;
    }

    private void Load()
    {
        if (_record is not null) return;
        switch (Kind)
        {
            case ReportKind.Emissions:
                _record = EmissionsRecords.Load(RecordDir!);
                break;
            case ReportKind.Conducted:
                _record = ConductedRecords.Load(RecordDir!);
                break;
            default:
                _record = JsonStore.Load<TestSession>(Path.Combine(RecordDir!, "session.json"));
                _snapshot = SessionSnapshotFiles.Load(Path.Combine(RecordDir!, "snapshot"));
                break;
        }
        _notes = ReportGeneration.NotesOf(RecordDir!);
    }

    /// <summary>Deletes the folder. A page that is still open in a browser stays visible there.</summary>
    public void Dispose()
    {
        if (_folder is null || !Directory.Exists(_folder)) return;
        try { Directory.Delete(_folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still open: the folder is deleted the next time */ }
    }
}
