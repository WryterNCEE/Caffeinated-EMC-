using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// The lab's list of 2026-10-23, item 8: "right click on candidates box to delete unselected candidate". A right-click
/// on a chip (or Delete with the cursor on it) removes an unmarked candidate from the list. The marked candidates and the
/// measured candidates stay. The test rehearses this on the twins, the same as the window does it.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class EmissionsCandidateRemovalTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-cand-" + Guid.NewGuid().ToString("n"));
    private readonly CaffeinatedDataLayout _data;

    public EmissionsCandidateRemovalTests()
    {
        _data = new CaffeinatedDataLayout(_temp);
        EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new()
        {
            Name = name, Kind = kind, Points = { new CorrectionPoint(20e6, db), new CorrectionPoint(1.1e9, db) }
        };
        JsonStore.Save(Path.Combine(_data.Tables, "AF.factor.json"), Flat("AF", EmissionsFactorKind.AntennaFactor, 15));
        JsonStore.Save(Path.Combine(_data.Tables, "Cable.factor.json"), Flat("Cable", EmissionsFactorKind.CableLoss, 2));
        JsonStore.Save(Path.Combine(_data.Tables, "Preamp.factor.json"), Flat("Preamp", EmissionsFactorKind.PreampGain, 24));
        JsonStore.Save(Path.Combine(_data.Tables, "Class B.limit.json"), new LimitLine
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
        JsonStore.Save(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(t.Name) + ".emissions.json"), t);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private static async Task WaitChoosing(EmissionsViewModel vm)
    {
        for (var i = 0; i < 300 && !vm.IsChoosingPeaks && vm.IsRunning; i++) await Task.Delay(20);
        Assert.True(vm.IsChoosingPeaks, $"the run did not pause for the final points ({vm.RunText})");
    }

    [Fact]
    public async Task An_unmarked_candidate_can_be_removed_a_marked_one_stays_until_unmarked_and_the_rest_go_in_one_click()
    {
        var vm = new EmissionsViewModel(_data, new AppSettings(), new AuditLog(_data));
        vm.PromptInRehearsal = true;
        vm.PromptPosition = _ => true;
        vm.PeakSelection = EmissionsViewModel.SelectManual;
        Assert.False(vm.RemoveAtCursor());   // there is nothing to select yet: nothing occurs
        Assert.Equal(0, vm.RemoveUnmarked());

        var running = vm.RunAsync();
        await WaitChoosing(vm);
        var rows = vm.PeakChoices.ToList();
        Assert.True(rows.Count >= 2, $"{rows.Count} candidate(s) suggested");
        Assert.All(rows, r => Assert.True(r.CanRemove));   // nothing was marked before: the Remove of every chip is available
        Assert.True(vm.RemoveUnmarkedCommand.CanExecute(null));

        // a marked candidate stays, and the message tells the operator to unmark it first
        var kept = rows[0];
        kept.Ticked = true;
        Assert.False(kept.CanRemove);
        Assert.False(vm.RemoveCandidate(kept));
        Assert.Contains(kept, vm.PeakChoices);
        Assert.Contains("unmark it first", vm.ChoiceError);

        // Delete with the cursor on an unmarked candidate removes it from the list, and the cursor moves to the next chip
        var gone = rows[1];
        vm.SelectedChoice = gone;
        Assert.True(vm.RemoveAtCursor());
        Assert.DoesNotContain(gone, vm.PeakChoices);
        Assert.Equal("", vm.ChoiceError);
        Assert.NotNull(vm.SelectedChoice);
        Assert.NotSame(gone, vm.SelectedChoice);
        Assert.False(vm.RemoveCandidate(gone));   // already removed: nothing more occurs

        // every unmarked candidate in one operation: the marked chip is the list
        Assert.Equal(rows.Count - 2, vm.RemoveUnmarked());
        Assert.Equal(new[] { kept }, vm.PeakChoices);
        Assert.False(vm.RemoveUnmarkedCommand.CanExecute(null));
        Assert.Equal("Measure marked (1)", vm.MeasureMarkedText);

        // and the run measures only that one
        vm.MeasureChosenCommand.Execute(null);
        await running;
        Assert.Equal("complete", vm.LastRun!.Outcome);
        var final = Assert.Single(vm.LastRun.Finals);
        Assert.Equal(kept.Hz, final.ScanHz > 0 ? final.ScanHz : final.Hz, 0);

        // a measured candidate (offered again on a request for more) is never removable
        Assert.False(new PeakChoiceRow(new EmissionsPoint(100e6, 30, 40, 43.5), false, "measured").CanRemove);
    }
}
