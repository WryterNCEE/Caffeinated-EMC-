using System.Collections.ObjectModel;
using System.Windows;
using Caffeinated.Core;

namespace Caffeinated.App;

/// <summary>
/// What is tested, for whom, against what, and how it was set up (roadmap R-9, S-12). IEC 61000-4-3
/// clause 10 and ISO 11452-1 6.1 / 6.5 ask the report for these details. The operator edits them before a run.
/// </summary>
public partial class TestDetailsWindow : Window
{
    private readonly ObservableCollection<string> _photos;

    private TestDetailsWindow(RunDetails d)
    {
        InitializeComponent();
        Job.Text = d.JobReference;
        Eut.Text = d.Eut;
        Serial.Text = d.EutSerial;
        Mode.Text = d.OperatingMode;
        Supply.Text = d.Supply;
        Criterion.Text = d.PerformanceCriterion;
        Level.Text = d.PerformanceLevel;
        Chamber.Text = d.Chamber;
        Ae.Text = d.AssociatedEquipment;
        Monitoring.Text = d.Monitoring;
        Placement.Text = d.Placement;
        Conditions.Text = d.SpecialConditions;
        Deviations.Text = d.Deviations;
        _photos = new ObservableCollection<string>(d.SetupPhotos);
        Photos.ItemsSource = _photos;
        Loaded += (_, _) => (d.HasEut ? Job : Eut).Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void AddPhotos_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Setup photos — the cabling and the equipment positions",
            Filter = "Pictures (*.jpg;*.jpeg;*.png;*.bmp;*.gif)|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files (*.*)|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var f in dialog.FileNames)
            if (!_photos.Contains(f, StringComparer.OrdinalIgnoreCase)) _photos.Add(f);
    }

    private void RemovePhoto_Click(object sender, RoutedEventArgs e)
    {
        if (Photos.SelectedItem is string selected) _photos.Remove(selected);
    }

    /// <summary>Edits <paramref name="details"/> in place; true if the operator pressed OK.</summary>
    public static bool Edit(Window owner, RunDetails details)
    {
        var dialog = new TestDetailsWindow(details) { Owner = owner };
        if (dialog.ShowDialog() != true) return false;
        details.JobReference = dialog.Job.Text.Trim();
        details.Eut = dialog.Eut.Text.Trim();
        details.EutSerial = dialog.Serial.Text.Trim();
        details.OperatingMode = dialog.Mode.Text.Trim();
        details.Supply = dialog.Supply.Text.Trim();
        details.PerformanceCriterion = dialog.Criterion.Text.Trim();
        details.PerformanceLevel = dialog.Level.Text.Trim();
        details.Chamber = dialog.Chamber.Text.Trim();
        details.AssociatedEquipment = dialog.Ae.Text.Trim();
        details.Monitoring = dialog.Monitoring.Text.Trim();
        details.Placement = dialog.Placement.Text.Trim();
        details.SpecialConditions = dialog.Conditions.Text.Trim();
        details.Deviations = dialog.Deviations.Text.Trim();
        details.SetupPhotos = dialog._photos.ToList();
        return true;
    }
}
