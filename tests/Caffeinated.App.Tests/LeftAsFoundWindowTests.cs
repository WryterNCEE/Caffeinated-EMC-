using System.IO;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// The small items that the engineer's-day write-ups left as found (2026-11-02): type-to-filter on the long name
/// lists of the editor.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class LeftAsFoundWindowTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-laf-" + Guid.NewGuid().ToString("n"));
    private readonly string? _savedCaffeinatedData = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");

    public LeftAsFoundWindowTests() => Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAFFEINATED_DATA", _savedCaffeinatedData);
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private MainViewModel NewMain()
    {
        var data = CaffeinatedDataLayout.Resolve(Path.Combine(_temp, "app"), Path.Combine(_temp, "Local"), _ => true);
        return new MainViewModel(data, AppSettings.Load(data));
    }

    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    // ---- type-to-filter ----

    [Fact]
    public void Every_typed_word_must_appear_in_the_name_in_any_order_and_case()
    {
        Assert.True(FilterCombo.Matches("FCC Part 15 B Class A 3m QP", FilterCombo.Words("class a fcc")));
        Assert.True(FilterCombo.Matches("FCC Part 15 B Class A 3m QP", FilterCombo.Words("  3M ")));
        Assert.False(FilterCombo.Matches("FCC Part 15 B Class A 3m QP", FilterCombo.Words("class 10m")));
        Assert.Empty(FilterCombo.Words("   "));
    }

    [Fact]
    public void A_filtered_combo_narrows_its_own_view_and_leaves_the_shared_list_and_the_other_combo_alone()
    {
        OnSta(() =>
        {
            var names = new List<string> { "CISPR 32 Class A 10 m", "CISPR 32 Class B 10 m", "FCC Part 15 Class A 3 m", "FCC Part 15 Class B 3 m" };
            var one = new ComboBox { IsEditable = true, ItemsSource = names };
            var two = new ComboBox { IsEditable = true, ItemsSource = names, Text = "FCC Part 15 Class B 3 m" };
            FilterCombo.SetEnabled(one, true);
            FilterCombo.SetEnabled(two, true);
            FilterCombo.Hook(one);
            FilterCombo.Hook(two);

            Assert.IsType<ListCollectionView>(one.ItemsSource);
            Assert.NotSame(one.ItemsSource, two.ItemsSource);

            FilterCombo.Apply(one, "class b");
            Assert.Equal(2, one.Items.Count);
            Assert.Equal(4, two.Items.Count);                       // its own view, not changed
            Assert.Equal("FCC Part 15 Class B 3 m", two.Text);     // and its text with it
            Assert.Equal(4, names.Count);                            // the list itself never changes

            FilterCombo.Apply(one, "fcc class b");
            Assert.Equal("FCC Part 15 Class B 3 m", Assert.Single(one.Items.Cast<string>()));

            FilterCombo.Apply(one, "");
            Assert.Equal(4, one.Items.Count);
        });
    }

    [Fact]
    public void Typing_narrows_the_list_and_keeps_the_typed_text_and_a_set_from_code_does_not()
    {
        OnSta(() =>
        {
            var names = new List<string> { "CISPR 32 Class A 10 m", "CISPR 32 Class B 10 m", "FCC Part 15 Class A 3 m", "FCC Part 15 Class B 3 m" };
            var cb = new ComboBox { IsEditable = true, ItemsSource = names, Text = "CISPR 32 Class B 10 m" };
            FilterCombo.SetEnabled(cb, true);
            // a window, so the combo has its template and its editable text box (off screen, never activated)
            var w = new System.Windows.Window { Content = cb, Left = -9000, Top = -9000, Width = 300, Height = 80, ShowActivated = false, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None };
            w.Show();
            try
            {
                FilterCombo.Hook(cb);
                Assert.True(FilterCombo.IsHooked(cb), "the combo's template had no editable text box to wire");
                var tb = Assert.IsType<TextBox>(cb.Template.FindName("PART_EditableTextBox", cb));

                // a band loads its name: no filter, no drop-down
                tb.Text = "FCC Part 15 Class A 3 m";
                Assert.Equal(4, cb.Items.Count);
                Assert.False(cb.IsDropDownOpen);

                // the operator types "fcc b": the box has the keyboard, each keystroke is a text input, then the text changes
                var focused = Keyboard.Focus(tb);
                foreach (var (text, expected) in new[] { ("f", 2), ("fcc", 2), ("fcc b", 1), ("fcc b 3", 1), ("fcc b 3 m", 1), ("fcc b 3 mx", 0) })
                {
                    tb.RaiseEvent(new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice,
                        new TextComposition(InputManager.Current, tb, text[^1..])) { RoutedEvent = System.Windows.UIElement.PreviewTextInputEvent });
                    tb.Text = text;
                    Assert.True(expected == cb.Items.Count, $"typed '{text}': {cb.Items.Count} item(s), expected {expected}; filter {(cb.ItemsSource is ListCollectionView v && v.Filter is not null ? "on" : "off")}, focus within {tb.IsKeyboardFocusWithin} (Keyboard.Focus gave {focused?.GetType().Name ?? "null"})");
                    Assert.Equal(text, tb.Text); // when the filter removes the selected item, it must not remove the typed text with it
                }
                Assert.True(cb.IsDropDownOpen);

                // when the list closes, it shows every name again, and the text stays as typed
                cb.IsDropDownOpen = false;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); // the popup closes on the dispatcher
                Assert.Equal(4, cb.Items.Count);
                Assert.Equal("fcc b 3 mx", tb.Text);
            }
            finally { w.Close(); }
        });
    }

    [Fact]
    public void The_emissions_editor_has_the_filter_on_its_long_lists()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo(), "src", "Caffeinated.App", "EmissionsTemplateWindow.xaml"));
        foreach (var name in new[] { "Antenna factor", "Factor to add", "Scan limit", "Final limit", "Mast", "Turntable" })
        {
            var at = xaml.IndexOf($"AutomationProperties.Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(at > 0, name);
            var tag = xaml.LastIndexOf("<ComboBox", at, StringComparison.Ordinal);
            Assert.Contains("local:FilterCombo.Enabled=\"True\"", xaml.Substring(tag, at - tag));
        }
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Caffeinated.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Caffeinated.sln not found above the test source");
    }
}
