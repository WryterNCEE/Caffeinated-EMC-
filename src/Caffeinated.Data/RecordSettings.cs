using System.Text.Json.Serialization;

namespace Caffeinated.Data;

/// <summary>
/// The settings for the lab's records, not for the screen of the operator: CaffeinatedData/records.settings.json.
/// The app and caffeinated-selftest both read it. The fields are additive, so an older file always loads.
/// </summary>
public sealed class RecordSettings
{
    public int Schema { get; set; } = 1;

    /// <summary>
    /// A folder OUTSIDE this PC: a network share that the lab controls, ideally write-once or
    /// append-only for the bench account. It receives the manifest hash of each record when the
    /// session closes or is amended (<see cref="RecordAnchors"/>). Verification compares the
    /// record with it. Empty = no anchor.
    /// </summary>
    public string AnchorFolder { get; set; } = "";

    /// <summary>
    /// The source of the equipment register (signal paths, their calibrations and equipment). "" = the
    /// local file alone, <c>CaffeinatedData\Equipment\signal-paths.json</c>, written by hand or by an import. Any other
    /// value is a <c>signal-paths.json</c> in a different location, or the folder that contains one: a share where the
    /// lab keeps it, or the folder that receives the export of the equipment database. It is read at each load and
    /// copied to the local file, so the station works from the copy when the share is not available (and says so).
    /// A database is not necessary for any of this.
    /// </summary>
    public string EquipmentRegisterSource { get; set; } = "";

    /// <summary>
    /// The reason why the file could not be read, if it is there and could not be read. The settings are then
    /// the defaults (no anchor folder), and the code that loaded them must SAY so: records that close during
    /// that time are not anchored, and verification cannot compare with an anchor that it does not know.
    /// </summary>
    [JsonIgnore] public string? LoadError { get; private set; }

    public static string PathIn(CaffeinatedDataLayout data) => Path.Combine(data.Root, "records.settings.json");

    public static RecordSettings Load(CaffeinatedDataLayout data)
    {
        var path = PathIn(data);
        if (!File.Exists(path)) return new RecordSettings();
        try { return JsonStore.Load<RecordSettings>(path); }
        // a corrupt settings file must not stop the app — and it also must not look the same as an empty file
        catch (Exception ex) { return new RecordSettings { LoadError = ex.Message }; }
    }

    public void Save(CaffeinatedDataLayout data)
    {
        var path = PathIn(data);
        // the file that could not be read is kept beside the new file: it is possible that it still names the anchor folder
        if (LoadError is not null && File.Exists(path))
            File.Copy(path, Path.Combine(data.Root, $"records.settings.unreadable-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json"), overwrite: true);
        JsonStore.Save(path, this);
        LoadError = null;
    }
}
