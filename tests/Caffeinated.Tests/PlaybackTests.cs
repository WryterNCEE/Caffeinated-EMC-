using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>End-to-end: a full simulated 61000-4-3 playback run on the virtual bench.</summary>
public class PlaybackTests
{
    [Fact]
    public async Task Full_virtual_playback_passes_every_point_and_leaves_rf_off()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var prompts = 0;
        var progressReports = 0;
        var sinkEvents = 0;

        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20),
            new PlaybackOptions
            {
                OperatorPrompt = _ => { prompts++; return Task.CompletedTask; },
                Progress = new SyncProgress<PlaybackProgress>(_ => progressReports++),
                EventSink = _ => sinkEvents++
            });

        var session = await runner.RunAsync(plan, new TestSession
        {
            TemplateId = world.Template.Id,
            StationId = world.Setup.StationId,
            Operator = "test"
        });

        Assert.Equal("completed", session.Outcome);
        Assert.Equal(plan.Points.Count, session.Points.Count);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        Assert.Equal(1, prompts); // one position, one segment → one prompt
        Assert.False(world.Bench.RfOn); // RF is always off at the end
        Assert.Equal(2, session.InstrumentManifest.Count);
        Assert.Contains(session.Events, e => e.Type == "run.start");
        Assert.Contains(session.Events, e => e.Type == "run.end");
        Assert.Contains(session.Events, e => e.Type == "rf.off");
        Assert.Equal(world.Setup.ContentHash(), session.SetupHash);
        Assert.NotEqual("", session.SoftwareVersion);
        // §12.1 regression: in the past, sessions had the stamp of the .NET default ("1.0.0") because only
        // Caffeinated.App had version properties — Directory.Build.props corrects all assemblies. The test
        // compares with the props file itself, thus it stays correct when the real version is 1.0.0 (T-2).
        Assert.StartsWith(RepoVersion() + "+", session.SoftwareVersion);
        Assert.Equal(plan.Points.Count, progressReports);   // one live report for each point
        Assert.Equal(session.Events.Count, sinkEvents);     // every event streamed
    }

    /// <summary>Synchronous IProgress for tests (Progress&lt;T&gt; posts to a sync context).</summary>
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }

    [Fact]
    public async Task Operator_marks_land_with_frequency_context_and_never_alter_verdicts()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        PlaybackRunner runner = null!;
        runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20),
            new PlaybackOptions
            {
                Progress = new SyncProgress<PlaybackProgress>(p =>
                {
                    if (p.Index == 2) runner.Mark("display flicker");
                    if (p.Index == 3) runner.Mark(""); // an empty note gets the default text
                })
            });

        var session = await runner.RunAsync(plan, new TestSession());

        var marks = session.Events.Where(e => e.Type == "eut.observation").ToList();
        Assert.Equal(2, marks.Count);
        Assert.Contains("display flicker", marks[0].Detail);
        Assert.Contains("MHz", marks[0].Detail); // stamped with the frequency in effect
        Assert.Contains("EUT event observed", marks[1].Detail);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict)); // observations only
    }

    [Fact]
    public async Task Generator_errors_are_polled_per_point_and_logged()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        PlaybackRunner runner = null!;
        runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20),
            new PlaybackOptions
            {
                Progress = new SyncProgress<PlaybackProgress>(p =>
                {
                    // the typical error of the bench SML03, which occurs during the run
                    if (p.Index == 2) world.Bench.InjectError("gen", "110,\"Output unleveled; OPU3\"");
                })
            });

        var session = await runner.RunAsync(plan, new TestSession());

        var genErrors = session.Events.Where(e => e.Type == "gen.error").ToList();
        var err = Assert.Single(genErrors);
        Assert.Contains("Output unleveled", err.Detail);
        Assert.Contains("MHz", err.Detail); // the point that showed it
        Assert.Equal("completed", session.Outcome); // logged as evidence, not a halt
    }

    [Fact]
    public async Task Watchdog_trip_halts_run_and_kills_rf()
    {
        var world = new TestWorld();
        world.Bench.ReflectedFraction = 0.5; // the antenna fell off: very large reflection
        var plan = world.BuildPlan();

        // the state of RF at the moment when the run wrote the trip to the record
        bool? rfWhenTripRecorded = null;
        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 10),
            new PlaybackOptions { EventSink = e => { if (e.Type == "watchdog.RfOff") rfWhenTripRecorded ??= world.Bench.RfOn; } });

        var session = await runner.RunAsync(plan, new TestSession());

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.False(world.Bench.RfOn);
        Assert.Contains(session.Events, e => e.Type == "watchdog.RfOff");
        Assert.False(rfWhenTripRecorded);        // RF off first: a journal write can wait for the disk
        var trip = session.Events.FindIndex(e => e.Type == "watchdog.RfOff");
        Assert.Equal("rf.off", session.Events[trip + 1].Type);   // the record: the trip, then the result of the cut
        Assert.True(session.Points.Count < plan.Points.Count);
        Assert.Equal(PointVerdict.Inconclusive, session.Points[^1].Verdict);
    }

    [Fact]
    public async Task Plan_with_errors_refuses_to_run()
    {
        var world = new TestWorld(ampMaxForwardW: 200); // the AM peak is more than the amp rating
        var plan = world.BuildPlan();

        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunAsync(plan, new TestSession()));
        Assert.False(world.Bench.RfOn); // the run never keyed RF
    }

    [Fact]
    public async Task Session_round_trips_through_the_json_store()
    {
        var world = new TestWorld();
        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));
        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-tests", Guid.NewGuid().ToString("n"));
        var path = Path.Combine(dir, $"{session.Id}.session.json");
        try
        {
            JsonStore.Save(path, session);
            Assert.Equal(TestSession.CurrentSchema, JsonStore.PeekSchema(path));

            var loaded = JsonStore.Load<TestSession>(path);
            Assert.Equal(session.Points.Count, loaded.Points.Count);
            Assert.Equal(session.Outcome, loaded.Outcome);
            Assert.Equal(session.SoftwareVersion, loaded.SoftwareVersion);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>InformationalVersion as Directory.Build.props sets it. The search goes up from the test binaries.</summary>
    private static string RepoVersion()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var props = Path.Combine(dir.FullName, "Directory.Build.props");
            if (!File.Exists(props)) continue;
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(props), "<InformationalVersion>([^<]+)</InformationalVersion>");
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        throw new InvalidOperationException("Directory.Build.props not found above the test binaries");
    }
}
