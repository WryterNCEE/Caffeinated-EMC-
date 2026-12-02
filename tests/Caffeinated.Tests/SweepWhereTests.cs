using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>Where in the sweep: the facts that the radiated Now panel and picture use, and the stages that the runner reports.</summary>
public class SweepWhereTests
{
    [Fact]
    public void The_layout_knows_its_bands_positions_and_where_a_point_sits()
    {
        var world = new TestWorld();
        world.Template.Positions = new List<string> { "Face 1 / V", "Face 2 / V" };
        world.Template.Segments[0].Polarisations = BandPolarisations.Both;
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        var layout = SweepLayout.Of(plan);

        var band = Assert.Single(layout.Bands);
        Assert.Equal("seg-80-100M", band.Name);
        Assert.Equal(80e6, band.StartHz);
        Assert.Equal(100e6, band.StopHz, 0);
        Assert.Equal(new[] { "Face 1 / V", "Face 2 / V" }, layout.Positions);
        Assert.Equal("AM 80 % 1 kHz", layout.Signal);
        var perPosition = plan.Points.Count / 2;

        var first = layout.At(1, PlaybackStage.Verifying);
        Assert.Equal((0, 2, 1, perPosition), (first.PositionIndex, first.PositionCount, first.InPosition, first.PerPosition));
        Assert.Contains("Face 1 / V (1 of 2)", first.Describe());
        Assert.Contains("point 1 of", first.Describe());
        Assert.Contains("80 MHz", first.Describe());
        Assert.StartsWith("next: 8", first.NextText);
        Assert.Contains("compares forward power", first.StageText);
        Assert.Equal(0, first.RunFraction);

        // the last point of the first position: the program will ask the operator for the next position
        var lastOfV = layout.At(perPosition, PlaybackStage.Done);
        Assert.Equal("Face 2 / V", lastOfV.NextPosition);
        Assert.True(lastOfV.NextNeedsOperator);
        Assert.Contains("next: Face 2 / V", lastOfV.NextText);
        Assert.Equal(perPosition / (double)plan.Points.Count, lastOfV.RunFraction, 6);

        var last = layout.At(plan.Points.Count, PlaybackStage.Done);
        Assert.Null(last.NextHz);
        Assert.Equal("last point of the sweep", last.NextText);
        Assert.Equal(1.0, last.RunFraction);

        var dwelling = layout.At(3, PlaybackStage.Dwelling, EutVerdict.Ok, driveDbm: 5.9, dwellFraction: 0.5);
        Assert.Contains("dwell · AM 80 % 1 kHz · drive 5.90 dBm", dwelling.StageText);
    }

    [Fact]
    public async Task The_runner_reports_the_stages_of_every_point_in_order()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var stages = new List<(int Index, PlaybackStage Stage)>();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(maxReflectedW: 20),
            new PlaybackOptions { Where = new SyncProgress<PlaybackWhere>(w => stages.Add((w.Index, w.Stage))) });
        var session = await runner.RunAsync(plan, new TestSession());
        Assert.Equal("completed", session.Outcome);

        // the first point: the operator's prompt, then setting, RF on and verified, the dwell, the judging
        var first = stages.Where(s => s.Index == 1).Select(s => s.Stage).ToList();
        Assert.Equal(new[] { PlaybackStage.Prompt, PlaybackStage.Setting, PlaybackStage.Verifying, PlaybackStage.Dwelling, PlaybackStage.Judging }, first);
        // the runner reported the dwell and the judging for every point, and it reported nothing out of order
        Assert.Equal(plan.Points.Count, stages.Count(s => s.Stage == PlaybackStage.Dwelling));
        Assert.Equal(plan.Points.Count, stages.Count(s => s.Stage == PlaybackStage.Judging));
        Assert.Equal(stages.Select(s => s.Index).ToList(), stages.Select(s => s.Index).OrderBy(i => i).ToList());
        // a prompt only where a position or band starts
        Assert.Single(stages, s => s.Stage == PlaybackStage.Prompt);
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }
}
