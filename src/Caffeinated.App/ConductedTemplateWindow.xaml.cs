using System.Windows;
using System.Windows.Input;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>The conducted-emissions template editor (see <see cref="ConductedTemplateEditorViewModel"/>).</summary>
public partial class ConductedTemplateWindow : Window
{
    private readonly ConductedTemplateEditorViewModel _vm;
    private ConductedTemplate? _result;

    private ConductedTemplateWindow(ConductedTemplateEditorViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Title = $"Caffeinated EMC — Conducted emissions template · {vm.Name}{(vm.Context.Length > 0 ? $" ({vm.Context})" : "")}";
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
    public static ConductedTemplate? Edit(Window? owner, ConductedTemplateEditorViewModel vm)
    {
        var w = new ConductedTemplateWindow(vm) { Owner = owner };
        return w.ShowDialog() == true ? w._result : null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanSave) return;
        if (_vm.PlanProblems.Count > 0 &&
            Dialogs.Show(this, "A run will refuse this template in its present condition:\n\n• " + string.Join("\n• ", _vm.PlanProblems.Take(12)) +
                               (_vm.PlanProblems.Count > 12 ? $"\n• … and {_vm.PlanProblems.Count - 12} more" : "") +
                               "\n\nSave it with these problems (to complete it later, or after you import the tables)?", Title,
                         MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _result = _vm.Edited();
        DialogResult = true;
    }
}
