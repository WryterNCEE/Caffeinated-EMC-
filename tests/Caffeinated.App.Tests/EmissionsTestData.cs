using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// A CaffeinatedData folder with the emissions tables (flat antenna factor, cable loss, preamp gain, the Class B limit) and the
/// "Lab 3 m" template, the same as the window tests set up theirs, for emissions tests that are in their own files.
/// </summary>
internal static class EmissionsTestData
{
    public static CaffeinatedDataLayout Make(string prefix, out string temp)
    {
        temp = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("n"));
        var data = new CaffeinatedDataLayout(temp);
        EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new()
        {
            Name = name, Kind = kind, Points = { new CorrectionPoint(20e6, db), new CorrectionPoint(1.1e9, db) }
        };
        JsonStore.Save(Path.Combine(data.Tables, "AF.factor.json"), Flat("AF", EmissionsFactorKind.AntennaFactor, 15));
        JsonStore.Save(Path.Combine(data.Tables, "Cable.factor.json"), Flat("Cable", EmissionsFactorKind.CableLoss, 2));
        JsonStore.Save(Path.Combine(data.Tables, "Preamp.factor.json"), Flat("Preamp", EmissionsFactorKind.PreampGain, 24));
        JsonStore.Save(Path.Combine(data.Tables, "Class B.limit.json"), new LimitLine
        {
            Name = "Class B",
            Points = { new(30e6, 40), new(88e6, 40), new(88e6, 43.52), new(216e6, 43.52), new(216e6, 46.02), new(960e6, 46.02), new(960e6, 53.98), new(1e9, 53.98) }
        });
        var t = new EmissionsTemplate
        {
            Name = "Lab 3 m", Standard = "FCC 15 Class B",
            Bands =
            {
                new EmissionsBand
                {
                    Name = "30-1000", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3, DwellS = 0.001, AttenuationDb = 10,
                    AntennaFactor = "AF", Factors = { "Cable", "Preamp" }, ScanLimitName = "Class B",
                    Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } }
                }
            }
        };
        JsonStore.Save(Path.Combine(data.Templates, CaffeinatedDataLayout.SafeFile(t.Name) + ".emissions.json"), t);
        return data;
    }

    /// <summary>"Lab 3 m" with prescan positions — a run moves the mast and turntable itself — and, if given, a speed for each axis. Returns the path of the file.</summary>
    public static string TemplateWithPositions(CaffeinatedDataLayout data, string name, double[] heights, double[] angles, int? mastSpeed = null, int? turntableSpeed = null)
    {
        var path = Path.Combine(data.Templates, CaffeinatedDataLayout.SafeFile(name) + ".emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        (t.Id, t.Name) = (Guid.NewGuid().ToString("n"), name);
        t.Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359, MastSpeed = mastSpeed, TurntableSpeed = turntableSpeed };
        t.PrescanHeightsM = heights.ToList();
        t.PrescanAnglesDeg = angles.ToList();
        JsonStore.Save(path, t);
        return path;
    }
}
