using System.Text;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.Emc32Import;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// An imported hardware setup should know its route when it arrives. EMC32 keeps the two halves in
/// its Device List: the named paths of the switch unit in relay vocabulary, and the path that is
/// necessary for each signal-path device. The fixtures are written manually in the shape of the real
/// files (UTF-16, tab separated, U+007F field terminators) — no vendor file is in this repo.
/// </summary>
public class SwitchRouteImportTests
{
    private const string Del = "";

    private static string Write(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        return path;
    }

    private static string Fixture()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-route-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        Write(dir, "Radiated 80M-3G.HardwareSetup", string.Join("\r\n",
            "[Config Global]", "SubrangeCount= 2", "",
            "[Subrange 1]", "StartFrequency=80.000000000E+6", "StopFrequency=1.0000000000E+9",
            "Generator=GEN", "Amplifier=AMP-LOW", "Transducer=ANT",
            "GenAmpPath=GEN-AMPLOW", "AmpTrdPath=AMPLOW-ANT", "FwdPwrMtr=METER A",
            "AmpFwdPath=AMPLOW-METER A", "AmpRevPath=<none>", "",
            "[Subrange 2]", "StartFrequency=1.0000000000E+9", "StopFrequency=3.0000000000E+9",
            "Generator=GEN", "Amplifier=AMP-HIGH", "Transducer=ANT",
            "GenAmpPath=GEN-AMPHIGH", "AmpTrdPath=AMPHIGH-ANT", "AmpFwdPath=AMPHIGH-METER A", ""));

        Write(dir, "EMC32.DeviceList", string.Join("\r\n",
            "[Device 4]", "Name=PANEL", "DeviceType=TS-RSP", "Interface=GPIB0", "Address=4", "Status=Physical", "",
            "[GEN-AMPLOW]", $"SignalPath SwitchPath=PANEL\tSRC-LOW{Del}", "",
            "[AMPLOW-ANT]", $"SignalPath SwitchPath=PANEL\tLOW-ANT{Del}", "",
            "[AMPLOW-METER A]", $"SignalPath SwitchPath=PANEL\tCPL-LOW-A{Del}", "",
            "[GEN-AMPHIGH]", $"SignalPath SwitchPath=PANEL\tSRC-HIGH{Del}", "",
            "[AMPHIGH-ANT]", $"SignalPath SwitchPath=PANEL\tHIGH-ANT{Del}", "",
            "[AMPHIGH-METER A]", $"SignalPath SwitchPath=PANEL\tNOT-DEFINED{Del}", "",
            "[PANEL]", "DeviceType= 3", "NumberOfPaths= 5",
            "PathName1=SRC-LOW", "PathCmd1=K1_NC K2_NO", "BoardType1= 1",
            "PathName2=LOW-ANT", "PathCmd2=K11_1 K12_1 K13_1", "BoardType2= 1",
            "PathName3=CPL-LOW-A", "PathCmd3=K3_NC K4_NO", "BoardType3= 1",
            "PathName4=SRC-HIGH", "PathCmd4=K2_NC", "BoardType4= 1",
            "PathName5=HIGH-ANT", "PathCmd5=K12_2 K13_1", "BoardType5= 1", ""));
        return dir;
    }

    [Fact]
    public void Each_band_arrives_routed_in_the_order_the_vendor_software_switches()
    {
        var dir = Fixture();
        try
        {
            var result = Emc32Importer.ImportFolder(dir);

            var panel = Assert.Single(result.Devices);
            Assert.Equal(DeviceClass.SwitchUnit, panel.Class);
            Assert.Equal("visa://GPIB0::4::INSTR?termchar=lf", panel.TransportUri); // the panel answers without EOI
            Assert.Equal(5, panel.SwitchMap!.Paths.Count);
            Assert.Equal("NO", panel.SwitchMap.Paths.Single(p => p.Name == "SRC-LOW").States["K2"]);

            var low = result.Setups.Single(s => s.Name.Contains("80-1000"));
            Assert.Equal(panel.Id, low.SwitchUnitProfileId);
            Assert.Equal(new[] { "SRC-LOW", "CPL-LOW-A", "LOW-ANT" }, low.SwitchPaths); // source, meter, then antenna

            var high = result.Setups.Single(s => s.Name.Contains("1000-3000"));
            Assert.Equal(new[] { "SRC-HIGH", "HIGH-ANT" }, high.SwitchPaths);          // the importer does NOT invent the undefined path
            Assert.Contains(result.Log, l => l.Contains("NOT-DEFINED") && l.Contains("not wired"));
            Assert.Contains(result.Log, l => l.Contains("APPLY ITS DEVICE PACK"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_pack_adds_the_wire_format_to_an_imported_panel_and_the_route_then_composes_to_the_captured_bytes()
    {
        var dir = Fixture();
        try
        {
            var result = Emc32Importer.ImportFolder(dir);
            var panel = result.Devices.Single();
            var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
            var pack = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP");

            var report = pack.ApplyTo(panel);

            Assert.Contains("kept 5 imported path(s)", report.SwitchMapApplied);
            Assert.Equal("WD{data}{reg}10", panel.SwitchMap!.CommandTemplate);
            Assert.Equal(5, panel.SwitchMap.Paths.Count);

            var low = result.Setups.Single(s => s.Name.Contains("80-1000"));
            var afterInit = panel.SwitchMap.InitCommands.Select(panel.SwitchMap.TryParse).Where(p => p is not null)
                .ToDictionary(p => p!.Value.Register, p => p!.Value.Value, StringComparer.OrdinalIgnoreCase);
            var route = SwitchRouteComposer.Compose(panel.SwitchMap, low.SwitchPaths, afterInit, runStart: true);
            Assert.Empty(route.Errors);
            Assert.Equal(new[] { "WD009210", "WD009310", "WD009410", "WD029510", "WD0A9510" }, route.Commands);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Re_importing_refreshes_the_paths_of_a_panel_profile_and_touches_nothing_else()
    {
        var dir = Fixture();
        var store = Path.Combine(Path.GetTempPath(), "caffeinated-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var data = new CaffeinatedDataLayout(store);

            // the profile of the bench: a different Id, a verified relay map, a quirk that the bench set
            var bench = new DeviceProfile
            {
                Id = "bench-made-id", Name = "PANEL", Class = DeviceClass.SwitchUnit, Mode = DeviceMode.Physical,
                TransportUri = "visa://GPIB0::4::INSTR?termchar=lf", Quirks = { ["expectIdn"] = "IEC-TTL-INTERFACE" },
                SwitchMap = new SwitchUnitMap
                {
                    CommandTemplate = "WD{data}{reg}10",
                    Relays = { new SwitchRelay { Name = "K2", Register = "95", Bit = 1, Verified = true } },
                    Paths = { SwitchPath.Parse("SRC-LOW", "K2_NC") } // stale: EMC32 now says K1_NC K2_NO
                }
            };
            JsonStore.Save(Path.Combine(data.Devices, "PANEL.device.json"), bench);

            var result = Emc32Importer.ImportFolder(dir);
            var audit = new AuditLog(data);
            result.SaveTo(data, audit);

            // every file that the import wrote is in the audit log, the refreshed profile with its hash from before (R-2)
            var lines = audit.Read();
            Assert.Contains(lines, e => e.Action == "device.saved" && e.Subject == "PANEL" && e.Before != "-" && e.Detail == "named switch paths refreshed from EMC32");
            Assert.Equal(result.Setups.Count, lines.Count(e => e.Action is "setup.created" or "setup.saved"));
            Assert.Contains(lines, e => e.Action == "emc32.imported");

            var saved = JsonStore.Load<DeviceProfile>(Path.Combine(data.Devices, "PANEL.device.json"));
            Assert.Equal("bench-made-id", saved.Id);
            Assert.Equal("IEC-TTL-INTERFACE", saved.Quirks["expectIdn"]);
            Assert.True(saved.SwitchMap!.Relays.Single().Verified);
            Assert.Equal("NO", saved.SwitchMap.Paths.Single(p => p.Name == "SRC-LOW").States["K2"]); // refreshed
            Assert.Equal(5, saved.SwitchMap.Paths.Count);

            // and the setups point at the profile that is really there
            var low = JsonStore.Load<HardwareSetup>(Directory.GetFiles(data.HardwareSetups, "*80-1000*").Single());
            Assert.Equal("bench-made-id", low.SwitchUnitProfileId);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            if (Directory.Exists(store)) Directory.Delete(store, recursive: true);
        }
    }
}
