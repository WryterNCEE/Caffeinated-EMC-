using Caffeinated.Core;

namespace Caffeinated.Engine;

/// <summary>
/// The one place where a meter reading becomes power at the reference plane (the AmpFwdPath
/// concept of EMC32, decoded from the live lab config 2026-07-09):
///   actual W = reading × 10^((scalar dB + table dB(f)) / 10)
/// The scalar contains the coupler nominal (~60 dB, datasheet). The optional table
/// contains the ripple that changes with frequency (cal cert). No corrections configured = identity.
/// This is exactly correct for a bench that recorded its cal table at the meter plane.
/// </summary>
public sealed class PathCorrections
{
    public static readonly PathCorrections None = new(0, null, 0, null);

    private readonly double _fwdDb;
    private readonly CorrectionTable? _fwdTable;
    private readonly double _reflDb;
    private readonly CorrectionTable? _reflTable;

    private PathCorrections(double fwdDb, CorrectionTable? fwdTable, double reflDb, CorrectionTable? reflTable)
    {
        _fwdDb = fwdDb;
        _fwdTable = fwdTable;
        _reflDb = reflDb;
        _reflTable = reflTable;
    }

    /// <summary>
    /// Finds the named corrections of a setup in the loaded table store. A named
    /// table that does not exist throws. A run with a correction that is missing and not
    /// reported would key RF with numbers that are ~60 dB incorrect (refuse clearly, §8.3).
    /// </summary>
    public static PathCorrections Resolve(HardwareSetup setup, IReadOnlyDictionary<string, CorrectionTable>? tables)
    {
        CorrectionTable? Find(string name) =>
            name.Length == 0 ? null
            : tables is not null && tables.TryGetValue(name, out var t) ? t
            : throw new InvalidOperationException(
                $"Setup '{setup.Name}' names correction table '{name}' but it is not loaded");

        return new PathCorrections(
            setup.ForwardCorrectionDb, Find(setup.ForwardCorrectionName),
            setup.ReflectedCorrectionDb, Find(setup.ReflectedCorrectionName));
    }

    public double ForwardW(double readingW, double hz) =>
        readingW * Math.Pow(10.0, (_fwdDb + (_fwdTable?.DbAt(hz) ?? 0)) / 10.0);

    public double ReflectedW(double readingW, double hz) =>
        readingW * Math.Pow(10.0, (_reflDb + (_reflTable?.DbAt(hz) ?? 0)) / 10.0);
}
