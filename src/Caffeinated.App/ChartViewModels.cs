using System.IO;
using Caffeinated.Data;

namespace Caffeinated.App;

/// <summary>A metric selection as the picker of a chart shows it.</summary>
public sealed record MetricOption(ChartMetric Metric, string Label)
{
    public static readonly IReadOnlyList<MetricOption> All = new[]
    {
        new MetricOption(ChartMetric.ForwardW, "Forward power (W)"),
        new MetricOption(ChartMetric.ReflectedW, "Reflected power (W)"),
        new MetricOption(ChartMetric.SetLevelDbm, "Generator level (dBm)"),
        new MetricOption(ChartMetric.DeltaDb, "Deviation from cal (dB)"),
        new MetricOption(ChartMetric.FieldVm, "Field strength (V/m) — probe witness"),
        new MetricOption(ChartMetric.FieldDeltaDb, "Field vs target (dB) — probe witness"),
        new MetricOption(ChartMetric.GainDb, "Chain gain (dB) — gain survey")
    };
}

/// <summary>One configurable chart in the Test Run charts pane.</summary>
public sealed class ChartViewModel : ObservableObject
{
    private readonly Action<ChartViewModel> _remove;
    private readonly Action _layoutChanged;

    public IReadOnlyList<MetricOption> Options => MetricOption.All;
    public RelayCommand RemoveCommand { get; }

    public ChartViewModel(ChartMetric metric, bool showExpected,
        Action<ChartViewModel> remove, Action layoutChanged, Func<bool> canRemove)
    {
        _selectedOption = MetricOption.All.First(o => o.Metric == metric);
        _showExpected = showExpected;
        _remove = remove;
        _layoutChanged = layoutChanged;
        RemoveCommand = new RelayCommand(() => _remove(this), canRemove);
    }

    private MetricOption _selectedOption;
    public MetricOption SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (value is null || value == _selectedOption) return;
            Set(ref _selectedOption, value);
            Raise(nameof(Metric)); Raise(nameof(HasExpected));
            _layoutChanged();
        }
    }

    public ChartMetric Metric => SelectedOption.Metric;

    /// <summary>ForwardW (cal expectation), DeltaDb (0 dB line), FieldVm (the target level) and
    /// FieldDeltaDb (0 dB line) have a reference overlay.</summary>
    public bool HasExpected => Metric is ChartMetric.ForwardW or ChartMetric.DeltaDb
                                      or ChartMetric.FieldVm or ChartMetric.FieldDeltaDb;

    private bool _showExpected;
    public bool ShowExpected
    {
        get => _showExpected;
        set { Set(ref _showExpected, value); _layoutChanged(); }
    }
}

/// <summary>
/// Persisted UI arrangement (CaffeinatedData/ui.charts.json). The file started with charts only and
/// now contains the full workspace layout; new fields are additions only, so old files continue to load.
/// </summary>
public sealed class ChartLayoutFile
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public List<ChartDef> Charts { get; set; } = new();

    // pane visibility (View menu) — by default all panes are visible
    public bool ShowExplorer { get; set; } = true;
    public bool ShowPoints { get; set; } = true;
    public bool ShowEventLog { get; set; } = true;

    /// <summary>The unit that the FIELD readout shows. It is for display only: the record is always V/m.
    /// V/m is the default because the standards use that unit.</summary>
    public Caffeinated.Core.FieldUnit FieldUnit { get; set; } = Caffeinated.Core.FieldUnit.VoltsPerMeter;

    public sealed class ChartDef
    {
        public ChartMetric Metric { get; set; } = ChartMetric.ForwardW;
        public bool ShowExpected { get; set; } = true;
    }

    public static string PathIn(CaffeinatedDataLayout data) => Path.Combine(data.Root, "ui.charts.json");
}
