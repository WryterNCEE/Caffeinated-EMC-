using System.ComponentModel;
using System.IO;
using System.Windows.Controls;
using System.Windows.Data;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>The window-side items of the fifth pass (docs/fifth-pass-2026-11-02.md).</summary>
[Collection(RunSafetyCollection.Name)]
public sealed class FifthPassWindowTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-fifth-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");

    public FifthPassWindowTests() => Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    [Fact]
    public void A_log_is_never_saved_into_a_closed_record()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "Results", "S-1", "clips"));
        File.WriteAllText(Path.Combine(_temp, "Results", "S-1", "manifest.sha256"), "");
        Assert.True(LogListTools.IsRecordFolder(Path.Combine(_temp, "Results", "S-1")));
        Assert.True(LogListTools.IsRecordFolder(Path.Combine(_temp, "Results", "S-1", "clips")));
        Assert.False(LogListTools.IsRecordFolder(Path.Combine(_temp, "Results")));
    }

    private sealed class Holder : INotifyPropertyChanged
    {
        private string _value = "";
        public int Sets { get; private set; }
        public string Value { get => _value; set { _value = value; Sets++; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    [Fact]
    public void Hooking_the_filter_on_a_bound_combo_writes_nothing_back_to_the_view_model()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var names = new List<string> { "CISPR 32 Class A 10 m", "CISPR 32 Class B 10 m", "FCC Part 15 Class B 3 m" };
                var holder = new Holder { Value = "FCC Part 15 Class B 3 m" };
                var sets = holder.Sets;
                var cb = new ComboBox { IsEditable = true, ItemsSource = names };
                cb.SetBinding(ComboBox.TextProperty, new Binding(nameof(Holder.Value)) { Source = holder, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                FilterCombo.SetEnabled(cb, true);
                var w = new System.Windows.Window { Content = cb, Left = -9000, Top = -9000, Width = 300, Height = 80, ShowActivated = false, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None };
                w.Show();
                try
                {
                    FilterCombo.Hook(cb);
                    Assert.True(FilterCombo.IsHooked(cb));
                    Assert.Equal(sets, holder.Sets);                       // the swap of the item source sent nothing ("" included)
                    Assert.Equal("FCC Part 15 Class B 3 m", holder.Value);
                    Assert.Equal("FCC Part 15 Class B 3 m", cb.Text);
                    Assert.NotNull(BindingOperations.GetBindingExpression(cb, ComboBox.TextProperty)); // and the binding is still there
                    holder.Value = "CISPR 32 Class A 10 m";                 // the name that a band loads still gets to the box
                    Assert.Equal("CISPR 32 Class A 10 m", cb.Text);
                }
                finally { w.Close(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
