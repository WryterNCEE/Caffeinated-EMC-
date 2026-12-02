using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Roadmap A-2: if the program cannot write the install folder, it tells the operator one time where the data
/// goes as an alternative. It tells the operator at every start while the data of a lab beside caffeinated.exe
/// is not accessible.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class DataFallbackNoticeTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-a2-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");

    public DataFallbackNoticeTests() => Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

    public void Dispose()
    {
        Dialogs.Handler = null;
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private List<string> Answering()
    {
        var shown = new List<string>();
        Dialogs.Handler = (text, caption, _) => { shown.Add(text); return MessageBoxResult.OK; };
        return shown;
    }

    [Fact]
    public void A_read_only_install_folder_is_said_once_and_marked_in_the_status_bar()
    {
        var appBase = Path.Combine(_temp, "CaffeinatedEMC-1.0.0");
        var data = CaffeinatedDataLayout.Resolve(appBase, Path.Combine(_temp, "Local"), _ => false);
        var shown = Answering();

        var vm = new MainViewModel(data, AppSettings.Load(data));
        Assert.EndsWith("(fallback)", vm.DataRootText);
        Assert.Contains("CAFFEINATED_DATA", vm.DataRootTip);

        vm.ShowDataFallbackNotice();
        var text = Assert.Single(shown);
        Assert.Contains(data.Root, text);
        Assert.Contains("shows this message one time only", text);

        // at the next start, with the settings as saved, the program shows nothing more
        var again = new MainViewModel(data, AppSettings.Load(data));
        again.ShowDataFallbackNotice();
        Assert.Single(shown);
    }

    [Fact]
    public void Lab_data_out_of_reach_beside_the_exe_is_said_at_every_start()
    {
        var appBase = Path.Combine(_temp, "CaffeinatedEMC-1.0.0");
        var beside = new CaffeinatedDataLayout(Path.Combine(appBase, "CaffeinatedData"));
        File.WriteAllText(Path.Combine(beside.Templates, "t.template.json"), "{}");
        var data = CaffeinatedDataLayout.Resolve(appBase, Path.Combine(_temp, "Local"), f => !f.StartsWith(appBase));
        var shown = Answering();

        new MainViewModel(data, AppSettings.Load(data)).ShowDataFallbackNotice();
        new MainViewModel(data, AppSettings.Load(data)).ShowDataFallbackNotice();

        Assert.Equal(2, shown.Count);
        Assert.All(shown, t => Assert.Contains("NOT shown here", t));
    }

    [Fact]
    public void The_portable_default_says_nothing()
    {
        var data = CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "CaffeinatedEMC-portable"), Path.Combine(_temp, "Local"), _ => true);
        var shown = Answering();
        var vm = new MainViewModel(data, AppSettings.Load(data));
        vm.ShowDataFallbackNotice();
        Assert.Empty(shown);
        Assert.Equal(data.Root, vm.DataRootText);
    }
}
