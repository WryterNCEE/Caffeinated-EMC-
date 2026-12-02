using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>
/// Numbers typed into the boxes of the editors (2026-10-05 review). A box bound to a number that updates
/// while the operator types lost the decimal point before — "2.5" became 25, "0.5" became 5 — because WPF
/// wrote "2" back over "2." between the keystrokes. Also, "1,5" was read as 15. These tests operate a real
/// TextBox with the binding that the editors use, one character at a time.
/// </summary>
public class NumberEntryTests
{
    /// <summary>Runs on an STA thread, which is necessary for WPF controls.</summary>
    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static TextBox BoxFor(object model, string path)
    {
        var box = new TextBox();
        box.SetBinding(TextBox.TextProperty, new NumberBinding(path) { Source = model });   // what the XAML writes as {local:NumberBinding X}
        return box;
    }

    private static void Type(TextBox box, string text)
    {
        box.Text = "";
        foreach (var ch in text) box.Text += ch;                   // added to what the box SHOWS after each keystroke
    }

    [Fact]
    public void A_decimal_typed_into_a_number_box_arrives_as_typed()
    {
        OnSta(() =>
        {
            var template = new TestTemplate { TargetValue = 10, DwellSeconds = 3 };
            var target = BoxFor(template, nameof(TestTemplate.TargetValue));
            var dwell = BoxFor(template, nameof(TestTemplate.DwellSeconds));

            Type(target, "2.5");
            Assert.Equal(2.5, template.TargetValue);
            Assert.Equal("2.5", target.Text);

            Type(dwell, "0.5");
            Assert.Equal(0.5, template.DwellSeconds);

            Type(target, "18");
            Assert.Equal(18, template.TargetValue);
            Type(target, "1.80");
            Assert.Equal(1.8, template.TargetValue);
            Assert.Equal("1.80", target.Text);                     // what was typed stays as typed
        });
    }

    [Fact]
    public void A_decimal_comma_is_refused_not_read_as_a_larger_number()
    {
        OnSta(() =>
        {
            var template = new TestTemplate { TargetValue = 10 };
            var target = BoxFor(template, nameof(TestTemplate.TargetValue));

            Type(target, "1,5");

            Assert.NotEqual(15, template.TargetValue);             // never the thousands-separator reading
            Assert.True(Validation.GetHasError(target));           // and the box shows that it is not a number
            // the value behind the box is the "1" from before the comma. That is why Save is refused while
            // any box is in error (UiPolishTests), and that is what the check of the window finds:
            Assert.Equal(1, template.TargetValue);
            var form = new StackPanel();
            form.Children.Add(new TextBox());
            form.Children.Add(target);
            Assert.True(MainWindow.AnyEntryError(form));

            Type(target, "abc");
            Assert.True(Validation.GetHasError(target));
            Type(target, "3");
            Assert.False(Validation.GetHasError(target));
            Assert.Equal(3, template.TargetValue);
        });
    }

    [Fact]
    public void A_box_that_updates_when_focus_leaves_reads_a_number_the_same_strict_way()
    {
        OnSta(() =>
        {
            var band = new BandSegment { StartHz = 80e6 };
            var model = new Holder { StartMHz = 80, RateHz = 217.391304347826 };
            var start = new TextBox();
            start.SetBinding(TextBox.TextProperty, new NumberBinding(nameof(Holder.StartMHz)) { Source = model, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            var rate = new TextBox();
            rate.SetBinding(TextBox.TextProperty, new NumberBinding(nameof(Holder.RateHz)) { Source = model, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, Format = "G6" });
            Assert.Equal("217.391", rate.Text);                    // a computed value, shown with the digits asked for
            Assert.Equal("80", start.Text);

            start.Text = "80,5";                                   // this was read as 805 MHz
            start.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal(80, model.StartMHz);
            Assert.True(Validation.GetHasError(start));

            start.Text = "80.5";
            start.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal(80.5, model.StartMHz);
            Assert.False(Validation.GetHasError(start));
            Assert.NotNull(band);
        });
    }

    private sealed class Holder
    {
        public double StartMHz { get; set; }
        public double RateHz { get; set; }
    }

    private static T? FirstVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (FirstVisual<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    [Fact]
    public void A_box_in_a_row_made_from_an_item_template_is_found_and_another_forms_box_is_not()
    {
        OnSta(() =>
        {
            // the band rows: one text box for each item, made from a template — a visual child of its list and a
            // logical child of nothing
            var rowTemplate = new DataTemplate();
            var box = new FrameworkElementFactory(typeof(TextBox));
            box.SetBinding(TextBox.TextProperty, new NumberBinding(nameof(Holder.StartMHz)) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            rowTemplate.VisualTree = box;
            var rows = new ItemsControl { ItemsSource = new[] { new Holder { StartMHz = 80 } }, ItemTemplate = rowTemplate };
            var templatesForm = new StackPanel { DataContext = "templates tab" };
            templatesForm.Children.Add(rows);
            var devicesForm = new StackPanel { DataContext = "devices tab" };
            devicesForm.Children.Add(new TextBox());
            var window = new StackPanel();
            window.Children.Add(templatesForm);
            window.Children.Add(devicesForm);
            window.Measure(new Size(400, 400));
            window.Arrange(new Rect(0, 0, 400, 400));
            window.UpdateLayout();

            var start = FirstVisual<TextBox>(rows);
            Assert.NotNull(start);
            start!.Text = "80,5";
            start.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.True(Validation.GetHasError(start));

            Assert.True(MainWindow.AnyEntryError(templatesForm));  // found in the row
            Assert.False(MainWindow.AnyEntryError(devicesForm));   // and not counted against another form
            // the form that the Save of a tab looks at is the form that has that tab as its DataContext
            Assert.Same(templatesForm, MainWindow.ScopeOf(window, "templates tab"));
            Assert.Same(devicesForm, MainWindow.ScopeOf(window, "devices tab"));
            Assert.Null(MainWindow.ScopeOf(window, "another tab"));
        });
    }

    [Fact]
    public void A_value_is_shown_the_same_on_any_region_setting()
    {
        var converter = new NumberConverter();
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal("2.5", converter.Convert(2.5, typeof(string), null!, german));
        Assert.Equal(2.5, converter.ConvertBack("2.5", typeof(double), null!, german));
        Assert.Equal(DependencyProperty.UnsetValue, converter.ConvertBack("2,5", typeof(double), null!, german));
        Assert.Equal(DependencyProperty.UnsetValue, converter.ConvertBack("", typeof(double), null!, german));
        Assert.Equal(DependencyProperty.UnsetValue, converter.ConvertBack("NaN", typeof(double), null!, german));
        Assert.Equal(-3.0, converter.ConvertBack("-3", typeof(double), null!, german));
        // a nullable number (a band's own level): empty is "none"
        Assert.Null(converter.ConvertBack("", typeof(double?), null!, german));
        Assert.Equal("", converter.Convert(null!, typeof(string), null!, german));
    }
}
