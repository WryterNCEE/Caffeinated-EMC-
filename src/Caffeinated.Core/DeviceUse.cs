namespace Caffeinated.Core;

/// <summary>
/// The things that depend on a device profile: the hardware setups that are bound to it, and through them the
/// calibration tables and gain references that are recorded on those setups (a table binds to a setup by content
/// hash, and the hash names the device). If the device is deleted, every one of them becomes unbound — the tables and
/// references stay on disk and continue to be records, but no run can use them. Thus a device in use is not deleted;
/// the setups are unbound first.
/// </summary>
public static class DeviceUse
{
    /// <summary>True if the setup binds this profile in any position: generator, meter, probe, switch unit, or a path element.</summary>
    public static bool Uses(HardwareSetup setup, string profileId) =>
        profileId.Length > 0 &&
        (setup.GeneratorProfileId == profileId || setup.PowerMeterProfileId == profileId ||
         setup.FieldProbeProfileId == profileId || setup.SwitchUnitProfileId == profileId ||
         setup.Elements.Any(e => e.DeviceProfileId == profileId));

    /// <summary>The setups that are bound to the device, in name order.</summary>
    public static List<HardwareSetup> SetupsUsing(string profileId, IEnumerable<HardwareSetup> setups) =>
        setups.Where(s => Uses(s, profileId)).OrderBy(s => s.Name, StringComparer.CurrentCulture).ToList();

    /// <summary>
    /// The reason why the device cannot be deleted now, or null if nothing depends on it. It names the setups, and counts
    /// the calibration tables and gain references that are recorded on them, so that the person sees what the deletion
    /// would leave unbound.
    /// </summary>
    public static string? WhyNotDeletable(DeviceProfile device, IEnumerable<HardwareSetup> setups,
                                          IEnumerable<CalTable> cals, IEnumerable<GainReference> gainReferences)
    {
        var bound = SetupsUsing(device.Id, setups);
        if (bound.Count == 0) return null;
        var hashes = bound.Select(s => s.ContentHash()).ToHashSet(StringComparer.Ordinal);
        var tables = cals.Count(c => hashes.Contains(c.SetupHash));
        var refs = gainReferences.Count(g => hashes.Contains(g.SetupHash));
        var sb = new System.Text.StringBuilder();
        sb.Append($"'{device.Name}' is bound in {bound.Count} hardware setup(s): {string.Join(", ", bound.Select(s => s.Name))}.");
        if (tables > 0 || refs > 0)
            sb.Append($" Those setups have {tables} calibration table(s) and {refs} gain reference(s). These would stay on the disk, but no run could use them.");
        sb.Append(" Unbind the device in each setup first (Hardware Setups), or delete the setup.");
        return sb.ToString();
    }

    /// <summary>
    /// The things that stay after the deletion of a setup: the calibration tables and gain references that are
    /// recorded on it (by its content hash). Null if nothing was recorded on it.
    /// </summary>
    public static string? SetupDeleteWarning(HardwareSetup setup, IEnumerable<CalTable> cals, IEnumerable<GainReference> gainReferences)
    {
        var hash = setup.ContentHash();
        var tables = cals.Where(c => c.SetupHash == hash).Select(c => c.Name).ToList();
        var refs = gainReferences.Count(g => g.SetupHash == hash);
        if (tables.Count == 0 && refs == 0) return null;
        return $"{tables.Count} calibration table(s) and {refs} gain reference(s) were recorded on this setup" +
               (tables.Count > 0 ? $" ({string.Join(", ", tables.Take(6))}{(tables.Count > 6 ? ", …" : "")})" : "") +
               ". They stay in Tables as records, but no run can use them after you delete the setup. A setup that you make again later gets a new content hash.";
    }
}
