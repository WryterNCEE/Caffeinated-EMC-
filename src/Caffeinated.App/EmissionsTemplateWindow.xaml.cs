using System.Windows;
using System.Windows.Input;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>The emissions template editor (see <see cref="EmissionsTemplateEditorViewModel"/>).</summary>
public partial class EmissionsTemplateWindow : Window
{
    private readonly EmissionsTemplateEditorViewModel _vm;
    private EmissionsTemplate? _result;

    private EmissionsTemplateWindow(EmissionsTemplateEditorViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Title = $"Caffeinated EMC — Emissions template · {vm.Name}{(vm.Context.Length > 0 ? $" ({vm.Context})" : "")}";
        // Esc, the X or Cancel with unsaved edits: ask before the work is lost
        Closing += (_, e) =>
        {
            if (DialogResult == true || !_vm.IsDirty) return;
            if (Dialogs.Show(this, "Discard the changes to this template?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save_Click(this, new RoutedEventArgs()); e.Handled = true; }
        };
    }

    /// <summary>The edited template, or null if the operator cancelled.</summary>
    public static EmissionsTemplate? Edit(Window? owner, EmissionsTemplateEditorViewModel vm)
    {
        var w = new EmissionsTemplateWindow(vm) { Owner = owner };
        return w.ShowDialog() == true ? w._result : null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanSave) return;
        if (_vm.PlanProblems.Count > 0 &&
            Dialogs.Show(this, "A run refuses this template in its present condition:\n\n• " + string.Join("\n• ", _vm.PlanProblems.Take(12)) +
                               (_vm.PlanProblems.Count > 12 ? $"\n• … and {_vm.PlanProblems.Count - 12} more" : "") +
                               "\n\nSave it now (to complete it later, or after you import the tables)?", Title,
                         MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _result = _vm.Edited();
        DialogResult = true;
    }
}
