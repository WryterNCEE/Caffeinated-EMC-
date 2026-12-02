using System.Collections.ObjectModel;
using System.IO;
using Caffeinated.Engine;

namespace Caffeinated.App;

/// <summary>One checklist row in the assistant, with an action that goes to the step.</summary>
public sealed class GuideRowViewModel : ObservableObject
{
    private readonly GuideViewModel _owner;
    public GuideStep Step { get; }

    public GuideRowViewModel(GuideStep step, GuideViewModel owner)
    {
        Step = step;
        _owner = owner;
        GoCommand = new RelayCommand(() => _owner.Navigate(step.Id));
    }

    public string Title => Step.Title;
    public string Detail => Step.Detail;
    public bool Actionable => Step.Actionable;
    /// <summary>The step as a glyph kind: done, the step to do now, or not at this time.</summary>
    public string Marker => Step.Done ? "Check" : Step.Actionable ? "Play" : "Circle";
    public RelayCommand GoCommand { get; }
}

/// <summary>
/// The Caffeinated EMC Guide: a deterministic getting-started assistant that knows the state (not
/// a chatbot: it reads the real data state and never makes an estimate). It shows the current next
/// step and a full checklist. The operator can dismiss it, and the program keeps its visibility.
/// </summary>
public sealed class GuideViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    /// <summary>The window sets this to send the "Go" actions to their targets (a change of tab, a dialog).</summary>
    public Action<GuideStepId>? OnNavigate { get; set; }

    public ObservableCollection<GuideRowViewModel> Steps { get; } = new();

    public GuideViewModel(MainViewModel owner)
    {
        _owner = owner;
        _visible = LoadVisible();
        _folded = File.Exists(FoldedPath);
        DismissCommand = new RelayCommand(() => Visible = false);
        // the card is on top of the Sweep Points table and the Save buttons. While the bus is busy, the
        // operator looks at those, not at this card
        owner.Run.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RunViewModel.IsRunning)) Raise(nameof(ShowCard)); };
        owner.Calibrate.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CalibrateViewModel.IsRunning)) Raise(nameof(ShowCard)); };
        Refresh();
    }

    private bool _visible;
    public bool Visible
    {
        get => _visible;
        set { Set(ref _visible, value); SaveVisible(value); Raise(nameof(ShowCard)); }
    }

    /// <summary>Visible, and nothing is running: a run or a calibration hides the card but does not dismiss it.</summary>
    public bool ShowCard => _visible && !_owner.BusBusy;

    private string _headline = "";
    public string Headline { get => _headline; private set => Set(ref _headline, value); }

    private string _subhead = "";
    public string Subhead { get => _subhead; private set => Set(ref _subhead, value); }

    public bool AllDone { get; private set; }

    public RelayCommand DismissCommand { get; }

    // on the editor tabs the card is above their Save bar with its steps folded (A-5): before, it covered Save
    private bool _onEditorTab;
    public bool OnEditorTab
    {
        get => _onEditorTab;
        set { if (Set(ref _onEditorTab, value)) { _stepsOpened = false; Raise(nameof(ShowSteps)); Raise(nameof(StepsToggleText)); Raise(nameof(StepsToggleGlyph)); Raise(nameof(ShowStepsToggle)); } }
    }

    // folded to its headline: the operator continues to see the next step, and the card does not cover the Sweep
    // Points table and the Event Log below it. The program keeps this between starts (a marker file adjacent to
    // the marker file for "dismissed")
    private bool _folded;
    public bool Folded
    {
        get => _folded;
        set
        {
            if (!Set(ref _folded, value)) return;
            try { if (value) File.WriteAllText(FoldedPath, "folded"); else if (File.Exists(FoldedPath)) File.Delete(FoldedPath); }
            catch { /* a read-only data folder must not cause a failure of the UI */ }
            Raise(nameof(ShowBody)); Raise(nameof(ShowSteps)); Raise(nameof(ShowStepsToggle)); Raise(nameof(FoldGlyph)); Raise(nameof(FoldToolTip));
        }
    }

    public bool ShowBody => !_folded;
    public bool ShowStepsToggle => _onEditorTab && !_folded;
    public string FoldGlyph => _folded ? "ChevronUp" : "ChevronDown";
    public string FoldToolTip => _folded ? "Open the guide: the detail of the step and the checklist" : "Fold the guide to its headline (then it does not cover the tables below it)";
    public RelayCommand FoldCommand => new(() => Folded = !Folded);
    private string FoldedPath => Path.Combine(_owner.Data.Root, "ui.guide-folded");

    private bool _stepsOpened;
    public bool ShowSteps => !_folded && (!_onEditorTab || _stepsOpened);
    public string StepsToggleText => _stepsOpened ? "Fold the steps" : "Show the steps";
    public string StepsToggleGlyph => _stepsOpened ? "ChevronUp" : "ChevronDown";
    public RelayCommand ToggleStepsCommand => new(() => { _stepsOpened = !_stepsOpened; Raise(nameof(ShowSteps)); Raise(nameof(StepsToggleText)); Raise(nameof(StepsToggleGlyph)); });

    public void Navigate(GuideStepId id) => OnNavigate?.Invoke(id);

    /// <summary>Show the guide again (Help → Getting Started) and calculate the state again.</summary>
    public void Show() { Refresh(); Visible = true; }

    /// <summary>Calculate the checklist again from the current data. Call this after each change of state.</summary>
    public void Refresh()
    {
        // a radiated record: an emissions rehearsal (Results\Emissions) is not "Run a test" of this guide
        var emissionsRoot = Path.GetFullPath(Caffeinated.Data.EmissionsRecords.Root(_owner.Data));
        var conductedRoot = Path.GetFullPath(Caffeinated.Data.ConductedRecords.Root(_owner.Data));
        var hasSessions = Directory.Exists(_owner.Data.Results) &&
            (Directory.EnumerateDirectories(_owner.Data.Results).Any(d => !Path.GetFullPath(d).Equals(emissionsRoot, StringComparison.OrdinalIgnoreCase)
                                                                        && !Path.GetFullPath(d).Equals(conductedRoot, StringComparison.OrdinalIgnoreCase)) ||
             Directory.EnumerateFiles(_owner.Data.Results, "*.session.json").Any());

        var steps = GettingStarted.Analyze(
            _owner.Devices, _owner.Setups, _owner.Cals, _owner.Templates,
            _owner.CorrectionLookup(), hasSessions);

        Steps.Clear();
        foreach (var s in steps) Steps.Add(new GuideRowViewModel(s, this));

        var next = steps.FirstOrDefault(s => s.Actionable);
        AllDone = next is null;
        Raise(nameof(AllDone));
        if (next is null)
        {
            Headline = "You are ready.";
            Subhead = "Each step is done. Select a template on Test Run and start the run. You can open this guide again at any time from Help → Getting Started.";
        }
        else
        {
            var doneCount = steps.Count(s => s.Done);
            Headline = $"Next: {next.Title.ToLowerInvariant()}";
            Subhead = $"Step {doneCount + 1} of {steps.Count}. {next.Detail}";
        }
    }

    private string VisiblePath => Path.Combine(_owner.Data.Root, "ui.guide");

    private bool LoadVisible()
    {
        // hidden only if the operator dismissed it on purpose (the marker file is there)
        return !File.Exists(VisiblePath);
    }

    private void SaveVisible(bool visible)
    {
        try
        {
            if (visible) { if (File.Exists(VisiblePath)) File.Delete(VisiblePath); }
            else File.WriteAllText(VisiblePath, "dismissed");
        }
        catch { /* a read-only data folder must not cause a failure of the UI */ }
    }
}
