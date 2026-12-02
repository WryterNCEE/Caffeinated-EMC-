using System.Windows;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>The switch unit's paths and relay map, saved to its device profile.</summary>
public partial class SwitchPathWindow : Window
{
    private readonly MainViewModel _owner;
    private readonly SwitchPathEditorViewModel _vm;

    /// <param name="selectPath">The name of the path that the window shows first; null with createNew starts a new path.</param>
    public SwitchPathWindow(MainViewModel owner, DeviceProfile unit, string? selectPath, bool createNew)
    {
        InitializeComponent();
        _owner = owner;
        _vm = new SwitchPathEditorViewModel(unit);
        DataContext = _vm;
        if (selectPath is not null)
            _vm.Selected = _vm.Paths.FirstOrDefault(p => p.Name.Equals(selectPath, StringComparison.OrdinalIgnoreCase)) ?? _vm.Selected;
        else if (createNew) _vm.NewPathCommand.Execute(null);
    }

    /// <summary>The path that was selected when the operator pressed Save — a clicked link gets this path.</summary>
    public string? ChosenPath { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var problem = _vm.Validate();
        if (problem.Length > 0) { ErrorText.Text = problem; return; }
        _vm.Unit.SwitchMap = _vm.Map;
        _owner.SaveDevice(_vm.Unit);
        ChosenPath = _vm.Selected?.Name;
        DialogResult = true;
    }
}
