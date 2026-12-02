using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Every record is listed where the operator looks for records: radiated and radiated-emissions records
/// (which are one level down, in Results\Emissions) — and the Emissions folder itself is never shown as a record.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class RecordsListingTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-rec-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");

    public RecordsListingTests() => Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    [Fact]
    public void The_Explorer_lists_the_labs_emissions_templates_and_says_when_one_cannot_be_read()
    {
        var data = CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "app"), Path.Combine(_temp, "Local"), _ => true);
        JsonStore.Save(Path.Combine(data.Templates, "lab.emissions.json"),
            new EmissionsTemplate { Name = "Lab 3 m", Bands = { new EmissionsBand { Name = "30-1000" } } });
        File.WriteAllText(Path.Combine(data.Templates, "broken.emissions.json"), "{ not json");
        var vm = new MainViewModel(data, AppSettings.Load(data));

        var node = vm.Tree.Single(n => n.Name.StartsWith("Emissions Templates"));
        Assert.Equal("Emissions Templates (2)", node.Name);
        Assert.Contains(node.Children, c => c.Name == "Lab 3 m · 1 band(s)" && c.Kind == TreeNodeKind.EmissionsTemplate);
        Assert.Contains(node.Children, c => c.Name.StartsWith("broken.emissions.json (cannot be read"));
    }

    [Fact]
    public void A_station_named_from_any_window_is_kept_in_Settings_logged_and_shown_at_once()
    {
        var data = CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "app"), Path.Combine(_temp, "Local"), _ => true);
        var vm = new MainViewModel(data, AppSettings.Load(data));
        Assert.True(vm.StationUnnamed);
        Assert.Equal(MainViewModel.UnconfiguredStation, vm.StationId);

        Assert.False(vm.NameStation("  "));
        Assert.False(vm.NameStation("unconfigured"));
        Assert.True(vm.NameStation(" 3 m chamber "));
        Assert.Equal("3 m chamber", vm.StationId);
        Assert.False(vm.StationUnnamed);
        Assert.Equal("3 m chamber", AppSettings.Load(data).StationId);
        Assert.Contains(new AuditLog(data).Read(), e => e.Action == "settings.station" && e.Subject == "3 m chamber" && e.Detail == "first named");

        // a Settings edit shows without a reload
        vm.Settings.StationId = "Bench 2";
        vm.RefreshStation();
        Assert.Equal("Bench 2", vm.StationId);
    }

    [Fact]
    public void An_emissions_record_is_one_record_in_Review_and_the_Explorer_and_not_a_run_of_the_guide()
    {
        var data = CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "app"), Path.Combine(_temp, "Local"), _ => true);
        var run = new EmissionsRun
        {
            Template = new EmissionsTemplate { Name = "FCC 15 B" }, Operator = "kb", Simulated = true,
            Outcome = "complete", OutcomeDetail = "1 scan", EndedAt = DateTimeOffset.Now
        };
        var dir = EmissionsRecords.Save(data, run, new AuditLog(data));
        var vm = new MainViewModel(data, AppSettings.Load(data));

        vm.Review.Refresh();
        var row = Assert.Single(vm.Review.Records);
        Assert.True(row.IsEmissions);
        Assert.Equal(Path.GetFileName(dir), row.Id);
        Assert.Equal("emissions", row.Kind);
        Assert.Equal("FCC 15 B · rehearsal", row.Title);
        Assert.Equal("PRESCAN ONLY", row.Outcome);
        Assert.EndsWith("report.html", row.ReportPath);
        Assert.DoesNotContain(vm.Review.Records, r => r.Id == EmissionsRecords.FolderName);

        var results = vm.Tree.Single(n => n.Name.StartsWith("Results"));
        Assert.Equal("Results (1)", results.Name);
        Assert.Equal(Path.GetFileName(dir), Assert.Single(results.Children).Name);
    }
}
