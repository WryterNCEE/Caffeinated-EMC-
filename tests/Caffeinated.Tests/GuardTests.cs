using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Tests;

/// <summary>
/// The guard layer of the drivers against instrument behaviours that the lab found on
/// the real bench: rejected queries that leave stale readable values,
/// stale error queues at connect, and profile safety ceilings.
/// </summary>
public class GuardTests
{
    [Fact]
    public void Rejected_channel_dialect_throws_instead_of_returning_stale_value()
    {
        var world = new TestWorld();
        world.MeterProfile.Quirks.Remove("meterCh2Read"); // go back to the default MEAS2? — the trap
        using var meter = world.NewMeter();
        meter.Connect();

        world.Bench.GetInstrument("gen").Handle("OUTP ON");
        _ = meter.ReadChannelW(1); // leaves a stale LastReply, as on the real NRVD

        var ex = Assert.Throws<ScpiException>(() => meter.ReadChannelW(2));
        Assert.Contains("-114", ex.Message);
    }

    [Fact]
    public void Configured_channel_dialect_reads_reflected_power()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        using var meter = world.NewMeter();
        gen.Connect();
        meter.Connect();

        gen.SetLevelDbm(world.GenLevelDbm);
        gen.SetRf(true);

        var fwd = meter.ReadChannelW(1);
        var refl = meter.ReadChannelW(2); // quirk: SENS2:DATA?

        Assert.Equal(world.TargetForwardW, fwd, 2);
        Assert.Equal(fwd * world.Bench.ReflectedFraction, refl, 4);
    }

    [Fact]
    public void Stale_errors_are_drained_at_connect_not_blamed_on_later_queries()
    {
        var world = new TestWorld();
        world.Bench.InjectError("gen", "110,\"Output unleveled; OPU3\"");
        world.Bench.InjectError("gen", "-350,\"Queue overflow\"");

        using var gen = world.NewGenerator();
        gen.Connect(); // profile quirk drainErrorQueueOnConnect=true

        // If the stale queue stayed after connect, this guarded query would throw.
        var reply = gen.GuardedQuery("FREQ?");
        Assert.False(string.IsNullOrWhiteSpace(reply));
    }

    [Fact]
    public void Drive_above_profile_ceiling_is_refused_before_reaching_hardware()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();

        Assert.Throws<SafetyException>(() => gen.SetLevelDbm(16)); // the ceiling is 15 dBm
    }

    [Fact]
    public void Unknown_transport_scheme_is_rejected()
    {
        Assert.Throws<TransportException>(() => TransportFactory.Create("bogus://x"));
        Assert.Throws<TransportException>(() => TransportFactory.Create("no-scheme"));
    }
}
