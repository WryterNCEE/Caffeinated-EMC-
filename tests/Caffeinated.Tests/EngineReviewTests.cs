using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap T-4: the engine behaviours that the reviews asked a test to pin, and that no test pinned at that time —
/// the latch of the watchdog, where CAFFEINATED_DATA points the data folder, and an instrument that rejects a
/// command during a run. (Cancellation, a stale pulse, target 0, a 0 W cal point, the schema refusal
/// and the saturation check that goes through a combination have their own tests.)
/// </summary>
public class EngineReviewTests
{
    [Fact]
    public void A_watchdog_trip_latches_until_a_person_resets_it()
    {
        var trips = new List<TripLevel>();
        var dog = new Watchdog(maxReflectedW: 10, maxForwardW: 100);
        dog.Tripped += (level, _) => trips.Add(level);

        dog.Feed(forwardW: 50, reflectedW: 12);                  // more than the reflected limit
        Assert.Equal(TripLevel.RfOff, dog.State);
        var reason = dog.TripReason;

        // good readings after that change nothing: the trip stays, with its reason, and is reported one time
        dog.Feed(forwardW: 50, reflectedW: 1);
        dog.FeedAgainstExpectation(50, 1, expectedForwardW: 50);
        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Equal(reason, dog.TripReason);
        Assert.Equal(new[] { TripLevel.RfOff }, trips);

        // only an acknowledgement with a name clears it — and then it watches again
        dog.Reset("kramer");
        Assert.Equal(TripLevel.None, dog.State);
        Assert.Equal("reset by kramer", dog.TripReason);
        dog.Feed(forwardW: 150, reflectedW: 1);                  // more than the forward rating
        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Equal(2, trips.Count);
    }

    [Fact]
    public async Task An_instrument_that_rejects_a_command_mid_run_ends_it_as_a_record_with_RF_off()
    {
        var world = new TestWorld();
        var meter = new RejectingMeter(world.NewMeter(), rejectAt: 3);
        var session = await new PlaybackRunner(world.NewGenerator(), meter, world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("instrument-rejected", session.Outcome);     // its own outcome, not a generic error
        Assert.Contains(session.Events, e => e.Type == "run.error" && e.Detail.Contains("-113") && e.Detail.Contains("MHz"));
        Assert.Single(session.Points);                            // the point before it is kept
        Assert.Contains(session.Events, e => e.Type == "rf.off.verified");
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task An_area_calibrated_position_by_position_carries_every_saturation_check_into_the_combined_table()
    {
        // five positions, as the IEC minimum area: the runner calibrates each position with the saturation
        // check, the probe sees slightly less field at each position (FieldKPerSqrtW), and then they are combined
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        var positions = new List<CalTable>();
        foreach (var (k, i) in new[] { 0.90, 0.85, 0.80, 0.78, 0.75 }.Select((k, i) => (k, i)))
        {
            world.Bench.FieldKPerSqrtW = k;
            var result = await new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15)
                .RunAsync(freqs, 18.0, UniformFieldNaming.PositionTableName("UFA", i + 1), "probe");
            Assert.True(result.Complete, string.Join("; ", result.Issues));
            Assert.Empty(result.SaturationFailures);                    // the simulated amplifier is linear here
            Assert.All(result.Table.Points, p => Assert.NotNull(p.SaturationDropDb));
            positions.Add(result.Table);
        }

        var combined = UniformFieldCombiner.Combine(positions, 18.0, "UFA", UniformityRule.Iec61000_4_3(5));

        Assert.All(combined.Rows, r => Assert.True(r.IsUniform));       // 0.9 to 0.75 is 1.6 dB: every point is inside
        Assert.All(combined.Rows, r => Assert.Equal("UFA · P05", r.ChosenPosition)); // the weakest position sets the power
        Assert.NotNull(combined.Table.SaturationCheck);
        Assert.All(combined.Table.Points, p => Assert.NotNull(p.SaturationDropDb)); // the check of the chosen position itself
        Assert.Empty(combined.Table.SaturationFailures());
        Assert.False(world.Bench.RfOn);
    }

    private sealed class RejectingMeter : IPowerMeter
    {
        private readonly IPowerMeter _inner;
        private readonly int _rejectAt;
        private int _reads;
        public RejectingMeter(IPowerMeter inner, int rejectAt) { _inner = inner; _rejectAt = rejectAt; }
        public void Connect() => _inner.Connect();
        public string Identify() => _inner.Identify();
        public void VerifyUnitAtRest(int channel) => _inner.VerifyUnitAtRest(channel);
        public double ReadChannelW(int channel) =>
            channel == 1 && ++_reads == _rejectAt ? throw new ScpiException("-113,\"Undefined header\"") : _inner.ReadChannelW(channel);
        public void Dispose() => _inner.Dispose();
    }
}

/// <summary>CAFFEINATED_DATA is process-wide: these tests set it, so they run alone.</summary>
[Collection(EnvironmentCollection.Name)]
public class DataFolderResolutionTests
{
    [Fact]
    public void CAFFEINATED_DATA_names_the_data_folder_and_without_it_CaffeinatedData_sits_beside_the_exe()
    {
        var saved = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");
        var appBase = Path.Combine(Path.GetTempPath(), "caffeinated-app-base-" + Guid.NewGuid().ToString("N"));
        var shared = Path.Combine(Path.GetTempPath(), "caffeinated-shared-data-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", shared);          // for example, a share that every version uses
            Assert.Equal(shared, CaffeinatedDataLayout.Resolve(appBase).Root);

            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", "   ");   // blank is not a folder
            Assert.Equal(Path.Combine(appBase, "CaffeinatedData"), CaffeinatedDataLayout.Resolve(appBase).Root);

            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);
            Assert.Equal(Path.Combine(appBase, "CaffeinatedData"), CaffeinatedDataLayout.Resolve(appBase).Root);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", saved);
            foreach (var d in new[] { appBase, shared }) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
    }

    // roadmap A-2: an install folder that this account cannot write to sends the data to the per-user folder, with the reason
    [Fact]
    public void A_read_only_install_folder_falls_back_to_the_per_user_folder_and_says_why()
    {
        var saved = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");
        var temp = Path.Combine(Path.GetTempPath(), "caffeinated-a2-" + Guid.NewGuid().ToString("N"));
        var local = Path.Combine(temp, "LocalAppData");
        try
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);
            Directory.CreateDirectory(temp);
            // a real unwritable "install folder": a path through a file, where nothing can be created
            var blocker = Path.Combine(temp, "not-a-folder");
            File.WriteAllText(blocker, "");
            var appBase = Path.Combine(blocker, "CaffeinatedEMC-1.0.0");

            var data = CaffeinatedDataLayout.Resolve(appBase, local, CaffeinatedDataLayout.CanWrite);
            Assert.Equal(DataOrigin.LocalAppData, data.Origin);
            Assert.Equal(Path.Combine(local, "CaffeinatedEMC", "CaffeinatedData"), data.Root);
            Assert.True(Directory.Exists(data.Results));
            Assert.Contains("cannot write", data.FallbackReason);
            Assert.Contains(appBase, data.FallbackReason);
            Assert.False(data.FallbackHidesData);

            // a writable install folder keeps the portable default, and nothing stays after the write test
            var writable = Path.Combine(temp, "CaffeinatedEMC-portable");
            var beside = CaffeinatedDataLayout.Resolve(writable, local, CaffeinatedDataLayout.CanWrite);
            Assert.Equal(DataOrigin.BesideApp, beside.Origin);
            Assert.Null(beside.FallbackReason);
            Assert.DoesNotContain(Directory.EnumerateFiles(writable), f => Path.GetFileName(f).StartsWith(".caffeinated-write-test"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", saved);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    [Fact]
    public void Lab_data_beside_the_exe_that_cannot_be_written_is_flagged_and_CAFFEINATED_DATA_is_never_swapped()
    {
        var saved = Environment.GetEnvironmentVariable("CAFFEINATED_DATA");
        var temp = Path.Combine(Path.GetTempPath(), "caffeinated-a2-" + Guid.NewGuid().ToString("N"));
        var appBase = Path.Combine(temp, "CaffeinatedEMC-1.0.0");
        var local = Path.Combine(temp, "LocalAppData");
        try
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", null);
            var besideData = new CaffeinatedDataLayout(Path.Combine(appBase, "CaffeinatedData"));
            File.WriteAllText(Path.Combine(besideData.Devices, "gen.device.json"), "{}");
            bool NothingWritable(string _) => false;

            var data = CaffeinatedDataLayout.Resolve(appBase, local, NothingWritable);
            Assert.Equal(DataOrigin.LocalAppData, data.Origin);
            Assert.True(data.FallbackHidesData);                       // said at every start, not only one time
            Assert.Contains("contains lab data", data.FallbackReason);

            // a folder that the lab named is used as named: an unwritable folder fails visibly later, and it is not replaced
            var shared = Path.Combine(temp, "shared");
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", shared);
            var named = CaffeinatedDataLayout.Resolve(appBase, local, NothingWritable);
            Assert.Equal(DataOrigin.Environment, named.Origin);
            Assert.Equal(shared, named.Root);
            Assert.Null(named.FallbackReason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAFFEINATED_DATA", saved);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public class EnvironmentCollection
{
    public const string Name = "process environment";
}
