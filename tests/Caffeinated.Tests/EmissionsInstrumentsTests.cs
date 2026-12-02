using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

/// <summary>How the program names what a bus scan found for the emissions chamber: the MXE, and the tower and turntable of the Sunol channels.</summary>
public class EmissionsInstrumentsTests
{
    private static ScanHit Hit(string uri, string? idn) => new(uri, idn, idn is null ? "listener present, no identity reply" : "identified", idn is null ? "" : "*IDN?");

    [Fact]
    public void TDKs_addresses_name_the_tower_and_turntable_and_the_first_MXE_is_the_receiver()
    {
        var hits = new[]
        {
            Hit("visa://GPIB0::9::INSTR", "SC,99V,0,02"),
            Hit("visa://GPIB0::18::INSTR", "Keysight Technologies,N9038A,MY12345678,A.26.08"),
            Hit("visa://TCPIP0::10.0.0.5::inst0::INSTR", "Agilent Technologies,N9038A,MY12345678,A.26.08"),
            Hit("visa://GPIB0::22::INSTR", "SC,99V,0,02"),
            Hit("visa://GPIB0::5::INSTR", "Rohde&Schwarz,SML03,1090.3000k03/101234,2.10"),
            Hit("visa://GPIB0::15::INSTR", null),
        };
        var asked = new List<string>();
        var c = EmissionsInstruments.Suggest(hits, h => { asked.Add(h.TransportUri); return null; });

        Assert.Equal(EmissionsRole.Turntable, c[0].Suggested);
        // the same receiver on GPIB and on the LAN: one is suggested, the LAN VXI-11 address
        Assert.Equal(EmissionsRole.None, c[1].Suggested);
        Assert.Equal("Keysight MXE EMI receiver", c[1].What);
        Assert.Equal(EmissionsRole.Receiver, c[2].Suggested);
        Assert.Equal(EmissionsRole.Tower, c[3].Suggested);
        Assert.Equal(EmissionsRole.None, c[4].Suggested);
        Assert.Equal("not part of the emissions set-up", c[4].What);
        Assert.Contains("no identity reply", c[5].What);
        Assert.Empty(asked); // TDK's addresses said which channel: no P? was necessary
    }

    [Fact]
    public void Elsewhere_a_Sunol_channel_is_the_tower_when_it_answers_P_and_a_turntable_when_it_does_not()
    {
        var bench = new VirtualBench();
        Assert.True(EmissionsInstruments.AnswersPolarization("virtual://sc99v-tower", bench));
        Assert.False(EmissionsInstruments.AnswersPolarization("virtual://sc99v-turntable", bench));
        Assert.Equal(0, bench.Sc99v.Turntable.Esr & 32); // the command error that P? caused on the turntable was read and thus cleared

        var hits = BusScanner.ScanUris(new[] { "virtual://mxe", "virtual://sc99v-tower", "virtual://sc99v-turntable" }, bench);
        var c = EmissionsInstruments.Suggest(hits, h => EmissionsInstruments.AnswersPolarization(h.TransportUri, bench));
        Assert.Equal(new[] { EmissionsRole.Receiver, EmissionsRole.Tower, EmissionsRole.Turntable }, c.Select(x => x.Suggested));
        // the scan only asked: *IDN?, P? and *ESR?
        Assert.All(bench.GetInstrument("sc99v-tower").CommandLog, cmd => Assert.Contains(cmd, new[] { "*IDN?", "P?", "*ESR?" }));
    }

    [Fact]
    public void A_Sunol_channels_identity_letter_says_what_it_drives_before_any_address_or_question()
    {
        // the lab's controller, 2026-10-21: "SC,110V,A,06" on the turntable (GPIB 9), "SC,110V,L,09" on both masts (22 and
        // 30) — and the mast at 30 did not answer P? at all. With the old rule, that would make it a turntable.
        var hits = new[]
        {
            Hit("visa://GPIB0::30::INSTR", "SC,110V,L,09"),
            Hit("visa://GPIB0::9::INSTR", "SC,110V,A,06"),
            Hit("visa://GPIB0::22::INSTR", "SC,110V,L,09"),
            Hit("visa://GPIB0::7::INSTR", "SC,104V,0,02"), // the example of the manual: no letter, so P? decides
        };
        var asked = new List<string>();
        var c = EmissionsInstruments.Suggest(hits, h => { asked.Add(h.TransportUri); return true; });
        Assert.Equal(new[] { EmissionsRole.Tower, EmissionsRole.Turntable, EmissionsRole.Tower, EmissionsRole.Tower }, c.Select(x => x.Suggested));
        Assert.Contains("identity says L", c[0].What);
        Assert.Contains("identity says A", c[1].What);
        Assert.Contains("answers P?", c[3].What);
        Assert.Equal(new[] { "visa://GPIB0::7::INSTR" }, asked); // because of the letter, the others did not get the question
        Assert.Equal(EmissionsRole.None, EmissionsInstruments.SunolKind("SC,99V,0,SIM"));
        Assert.Equal(EmissionsRole.Turntable, EmissionsInstruments.SunolKind("sc,110v,a,06"));
        Assert.Equal(EmissionsRole.None, EmissionsInstruments.SunolKind("Keysight,N9038A,MY1,A.26"));
    }

    [Fact]
    public void An_MXE_known_by_name_but_not_answering_is_said_and_HiSLIP_comes_after_VXI11()
    {
        var hits = new[]
        {
            new ScanHit("visa://TCPIP0::K-N9038A-00083.local::hislip0::INSTR", null, "open failed: viOpen(…) failed"),
            Hit("visa://TCPIP0::10.0.0.5::hislip0::INSTR", "Keysight Technologies,N9038A,MY1,A.26.08"),
            Hit("visa://TCPIP0::10.0.0.5::inst0::INSTR", "Keysight Technologies,N9038A,MY1,A.26.08"),
        };
        var c = EmissionsInstruments.Suggest(hits, _ => null);
        Assert.StartsWith("the MXE by its network name. It does not answer at this time", c[0].What);
        Assert.Equal(new[] { EmissionsRole.None, EmissionsRole.None, EmissionsRole.Receiver }, c.Select(x => x.Suggested));
    }

    [Theory]
    [InlineData("visa://GPIB0::22::INSTR", 22)]
    [InlineData("visa://GPIB1::9::INSTR", 9)]
    [InlineData("visa://TCPIP0::10.0.0.5::inst0::INSTR", null)]
    public void The_GPIB_address_is_read_from_the_resource(string uri, int? expected) =>
        Assert.Equal(expected, EmissionsInstruments.GpibAddress(uri));
}
