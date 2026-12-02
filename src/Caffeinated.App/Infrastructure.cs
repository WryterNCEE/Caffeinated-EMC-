using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;

namespace Caffeinated.App;

/// <summary>
/// A number in a text box. The converter shows and reads it with a decimal POINT, independently of the region
/// settings of this PC. It is strict: "1,5" is not a number here. (The culture of the binding itself read
/// "1,5" as 15, with the comma as a thousands separator.) Text that is not a number marks the box and does
/// not change the value. There is one converter for each box (see <see cref="NumberBinding"/>): the
/// converter keeps the typed text.
/// </summary>
public sealed class NumberConverter : IValueConverter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The format of a value that the operator did not type a moment ago (default: all the decimals that it has).</summary>
    public string Format { get; set; } = "0.############";

    // the text in the box while the operator types in it, and the number that this text represents
    private string? _typed;
    private double _typedValue;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // WPF asks for the text again after every keystroke that it changed into a value. The answer "2"
        // for the typed "2." put "2" back in the box, and the next key made it "25". A 2.5 V/m target
        // became a 25 V/m target, and the box showed no error. While the value is the value that the
        // typed text represents, the typed text is the answer.
        if (_typed is not null && value is IConvertible c && System.Convert.ToDouble(c, Inv).Equals(_typedValue)) return _typed;
        _typed = null;
        return value switch
        {
            null => "",
            double d => d.ToString(Format, Inv),
            IFormattable f => f.ToString(null, Inv),
            _ => value.ToString() ?? ""
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = value as string ?? "";
        var trimmed = text.Trim();
        var nullable = Nullable.GetUnderlyingType(targetType);
        _typed = null;
        if (trimmed.Length == 0) return nullable is not null ? null : System.Windows.DependencyProperty.UnsetValue;
        if ((nullable ?? targetType) == typeof(int))
        {
            if (!int.TryParse(trimmed, NumberStyles.Integer, Inv, out var whole)) return System.Windows.DependencyProperty.UnsetValue;
            (_typed, _typedValue) = (text, whole);
            return whole;
        }
        if (!double.TryParse(trimmed, NumberStyles.Float, Inv, out var number) || !double.IsFinite(number))
            return System.Windows.DependencyProperty.UnsetValue;
        (_typed, _typedValue) = (text, number);
        return number;
    }
}

/// <summary>
/// The binding of the editors for a number box — <c>Text="{local:NumberBinding TargetValue}"</c>. The value
/// follows every keystroke (Save and Ctrl+S get the value that is on the screen). The binding has a
/// <see cref="NumberConverter"/> of its own.
/// </summary>
public sealed class NumberBinding : Binding
{
    public NumberBinding() => Setup();
    public NumberBinding(string path) : base(path) => Setup();

    /// <summary>The format of a value that the operator did not type a moment ago, for example G7 for a calculated value.</summary>
    public string Format
    {
        get => ((NumberConverter)Converter).Format;
        set => ((NumberConverter)Converter).Format = value;
    }

    private void Setup()
    {
        UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged;
        Converter = new NumberConverter();
    }
}

/// <summary>True if the bound value is not null. It disables the editor forms when no item is selected.</summary>
public sealed class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not null;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null → Visible, all other values → Collapsed: it shows an empty-state hint while no item is selected.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null → Collapsed, all other values → Visible: the editor form that goes with the hint above.</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>0 (or null) → Visible, all other counts → Collapsed: the "nothing here yet" line below an empty list.</summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null || (value is int n && n == 0) ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>All counts but 0 → Visible, 0 (or null) → Collapsed: a heading that shows only above a list that is not empty.</summary>
public sealed class NonZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int n && n != 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Shows a frequency in Hz as MHz with three decimals. It uses a decimal point, independently of the region ("634.800").</summary>
public sealed class HzToMhzTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double hz ? (hz / 1e6).ToString("F3", CultureInfo.InvariantCulture) : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A string that is not empty → Visible, empty or null → Collapsed: a hint line that is there only if it has text to show.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && s.Length > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → Collapsed, false → Visible: the opposite of BooleanToVisibilityConverter.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The UI thread, if there is one (roadmap T-3): the code posts or invokes work through the dispatcher
/// of the application. If there is no application (the app-layer tests, a script), the work runs on the
/// thread of the caller. The runs use this and not Application.Current.Dispatcher, which is null there.
/// </summary>
public static class UiThread
{
    public static void Post(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) action();
        else dispatcher.BeginInvoke(action);
    }

    public static Task InvokeAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null) return dispatcher.InvokeAsync(action).Task;
        action();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Opens a file, a folder or a program through the Windows shell. If it cannot, it tells the operator
/// why (roadmap A-3): a report in an archived folder, an association that is missing, a path on a share
/// that is down. Without this, an exception from a click handler would show the crash dialog.
/// </summary>
public static class Shell
{
    /// <summary>True if the target opened. If not, the method told the operator why.</summary>
    public static bool Open(string target, string what, string? arguments = null, string? workingDirectory = null)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true };
            if (arguments is not null) start.Arguments = arguments;
            if (workingDirectory is not null) start.WorkingDirectory = workingDirectory;
            System.Diagnostics.Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException or
                                       InvalidOperationException or PlatformNotSupportedException)
        {
            Dialogs.Show($"Could not open {what}:\n{target}\n\n{ex.Message}", "Caffeinated EMC — Open",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>
    /// Puts text on the clipboard. If a different program holds the clipboard open (a remote-desktop
    /// session, a clipboard manager), WPF throws. That gives a message, not a crash.
    /// </summary>
    public static bool Copy(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Dialogs.Show($"Could not copy. A different program holds the clipboard.\n\n{ex.Message}", "Caffeinated EMC — Copy",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return false;
        }
    }
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>A command that gets its CommandParameter: one command for a menu of items.</summary>
public sealed class ParamCommand : ICommand
{
    private readonly Action<object?> _execute;
    public ParamCommand(Action<object?> execute) => _execute = execute;
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _execute(parameter);
    public event EventHandler? CanExecuteChanged { add { } remove { } }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => _execute();

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}
