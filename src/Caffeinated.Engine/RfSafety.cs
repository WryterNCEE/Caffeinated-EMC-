using Caffeinated.Drivers;

namespace Caffeinated.Engine;

/// <summary>The RF-off rules that the exit paths of every runner share.</summary>
public static class RfSafety
{
    /// <summary>The log gets this event when the software cannot confirm the RF state now.</summary>
    public const string StateUnknownEvent = "rf.state.unknown";

    /// <summary>
    /// The level at which the generator stays when no test is active. RF off alone is not sufficient:
    /// the SML03 continues to show the last planned level, and a hand on its front-panel RF key gets
    /// that level. Bench, 2026-09-22: the operator read the parked −23.5 dBm as "still outputting".
    /// With the level parked at the floor, the same key gets −60 dBm into a 56 dB chain. That is nothing.
    /// </summary>
    public const double ParkLevelDbm = -60.0;

    internal const string FrontPanel =
        "Switch RF off at the generator front panel (or put the amplifier in standby) before approaching the test setup.";

    /// <summary>
    /// RF off on an exit path, READ BACK: an OUTP OFF that the program only wrote proves nothing. (A
    /// blocked parser accepts the bytes and ignores them.) If the generator does not confirm it,
    /// say so in words that an operator can act on: the software cannot confirm the RF state now,
    /// but the front panel can. Then park the level and log the contents of the error queue.
    /// </summary>
    public static void OffOrEscalate(IGenerator generator, Action<string, string> log, string context)
    {
        try
        {
            generator.SetRf(false);
        }
        catch (Exception ex)
        {
            log("rf.off.failed", ex.Message);
            log(StateUnknownEvent, "RF OFF could not be sent — the generator did not answer. " + FrontPanel);
            return; // a generator that does not accept RF OFF will also not accept a level
        }

        bool? on;
        try
        {
            on = generator.QueryRfOn();
            if (on == true)
            {
                // the generator accepted the command and ignored it: send it one more time, then believe the answer
                generator.SetRf(false);
                on = generator.QueryRfOn();
            }
        }
        catch (Exception ex)
        {
            log("rf.off", context);
            log("rf.off.unverified", $"RF OFF was sent, but the generator did not answer OUTP?: {ex.Message}");
            log(StateUnknownEvent, "RF OFF could not be confirmed. " + FrontPanel);
            return;
        }
        if (on == true)
        {
            log("rf.off.failed", "the generator still reports RF ON (OUTP? = 1) after two RF OFF commands");
            log(StateUnknownEvent, "The generator reports RF still ON. " + FrontPanel);
            return;
        }
        log("rf.off", context);
        log(on == false ? "rf.off.verified" : "rf.off.unverified",
            on == false ? "OUTP? = 0" : "this generator cannot be asked for its RF state; RF OFF was sent");
        // RF is off. Now park the level, so that the instrument is harmless and not only muted.
        try
        {
            generator.SetLevelDbm(ParkLevelDbm);
            log("rf.parked", $"generator level parked at {ParkLevelDbm:0} dBm");
        }
        catch (Exception ex)
        {
            log("rf.park.failed", $"RF is off, but the level could not be parked at {ParkLevelDbm:0} dBm: {ex.Message}");
        }
        // each error that the generator reported on the exit path is evidence, not noise
        try
        {
            foreach (var err in generator.DrainErrors())
                log("gen.error", $"at {context}: {err}");
        }
        catch { /* a queue that the program cannot read changes nothing about the RF state */ }
    }

    /// <summary>
    /// RF off AT the watchdog trip, not at the next loop pass. A trip only stops the run. Between
    /// the trip and the top of the loop a run continues to sample monitors, drain queues and write
    /// the journal. On a slow bus that is seconds of RF at more than the limit. And RF goes off
    /// before the program writes anything, the trip itself included: the journal flushes each line
    /// to the disk, and a disk can make it wait. The record then has the trip, and after it the
    /// result of the cut.
    /// </summary>
    public static void CutOnTrip(IGenerator generator, Action<string, string> log, TripLevel level, string reason)
    {
        string type, detail;
        try
        {
            generator.SetRf(false);
            (type, detail) = ("rf.off", "watchdog trip — RF switched off at the trip");
        }
        catch (Exception ex)
        {
            (type, detail) = ("rf.off.failed", $"at the watchdog trip: {ex.Message}");
        }
        log($"watchdog.{level}", reason);
        log(type, detail);
    }

    /// <summary>
    /// RF off and PROVEN off, for a relay move (<see cref="ISwitchUnit.Connect"/>,
    /// <see cref="ISwitchUnit.SetPaths"/>). A generator that the program cannot query gets an
    /// asserted proof with the reason. The reason goes into the log adjacent to the route.
    /// </summary>
    public static RfOffProof ProveOff(IGenerator generator, string whenNotQueryable)
    {
        generator.SetRf(false);
        return generator is ScpiInstrument scpi
            ? RfOffProof.FromGenerator(scpi)
            : RfOffProof.AssertedByCaller(whenNotQueryable);
    }
}
