using Caffeinated.Core;

namespace Caffeinated.Engine;

public enum GuideStepId { AddDevices, BindSetup, HaveCal, RunnableTemplate, RunTest }

/// <summary>One checklist step: its content, if it is done, and if it is the
/// step to do now (all steps before it are done, and this step is not).</summary>
public sealed record GuideStep(GuideStepId Id, string Title, string Detail, bool Done, bool Actionable);

/// <summary>
/// The logic of the getting-started guide: it changes the current data state into an ordered
/// checklist in which each step depends on the steps before it. It is pure and deterministic (no
/// UI, no network, no estimates). Thus the assistant only tells the operator something that is true at that time.
/// </summary>
public static class GettingStarted
{
    public static IReadOnlyList<GuideStep> Analyze(
        IReadOnlyCollection<DeviceProfile> devices,
        IReadOnlyCollection<HardwareSetup> setups,
        IReadOnlyCollection<CalTable> cals,
        IReadOnlyCollection<TestTemplate> templates,
        IReadOnlyDictionary<string, CorrectionTable>? corrections = null,
        bool hasSessions = false)
    {
        var hasDevices = devices.Count > 0;
        var hasBoundSetup = setups.Any(s => s.IsBound(devices));
        var hasCal = cals.Count > 0;

        var setupLookup = new Dictionary<string, HardwareSetup>();
        foreach (var s in setups) { setupLookup[s.Id] = s; setupLookup[s.Name] = s; }
        var calLookup = cals
            .GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last());
        var profileLookup = devices
            .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Last());

        var hasRunnable = templates.Any(t =>
            !t.ReviewRequired &&
            SweepPlanBuilder.Build(t, setupLookup, calLookup, profileLookup, corrections).IsRunnable);

        var done = new[] { hasDevices, hasBoundSetup, hasCal, hasRunnable, hasSessions };

        // the first step that is not done is the actionable step; a later step opens only after the earlier steps
        var firstOpen = Array.IndexOf(done, false);

        GuideStep Step(GuideStepId id, int index, string title, string detail) =>
            new(id, title, detail, done[index], index == firstOpen);

        return new[]
        {
            Step(GuideStepId.AddDevices, 0, "Add your instruments",
                "Use Devices → Scan, or ＋ New in Device List. A device pack supplies the instrument-specific settings, and you set the safety limits. If you have no rack, use Help → Load the simulated bench."),
            Step(GuideStepId.BindSetup, 1, "Bind a hardware setup",
                "In Hardware Setups, bind the generator, power meter and field probe roles. Then set the coupler dB."),
            Step(GuideStepId.HaveCal, 2, "Get a calibration table",
                "Use the Calibrate tab, or File → Import EMC32 folder."),
            Step(GuideStepId.RunnableTemplate, 3, "Make a runnable template",
                "In Test Templates, bind each band segment to a setup and a cal table. Then clear the review flag."),
            Step(GuideStepId.RunTest, 4, "Run a test",
                "Select the template on the Test Run tab. Then click Run."),
        };
    }
}
