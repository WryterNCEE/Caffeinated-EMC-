// rackmap - EMS test rack hardware mapper
//
// Discovers and identifies instruments on the EMC32 controller PC:
//   1. Enumerates all VISA resources (GPIB/TCPIP/USB/serial) via visa32.dll
//   2. Sends identification queries (*IDN? / ID?) to each - QUERY ONLY,
//      no instrument state is changed, RF output is never touched
//   3. Brute-force scans GPIB addresses 1-30 for devices VISA enumeration missed
//   4. Checks for a LUMILOOP LSProbe TCP server (SCPI over TCP/IP)
//   5. Compares findings against the expected rack inventory and writes a report
//
// Requires: .NET Framework 4.0+, and a VISA installation (NI-VISA or R&S VISA -
// already present on any PC running EMC32). Runs on 32- and 64-bit Windows.
//
// DO NOT run while EMC32 is mid-test: both programs share the GPIB bus.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace RackMap
{
    static class Visa
    {
        // visa32.dll resolves to the matching 32/64-bit VISA library on both
        // process bitnesses (IVI shared components install it in System32 and SysWOW64)
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viOpenDefaultRM(out uint sesn);
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viFindRsrc(uint sesn, string expr, out uint findList, out uint retCnt, StringBuilder desc);
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viFindNext(uint findList, StringBuilder desc);
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viOpen(uint sesn, string rsrcName, uint accessMode, uint openTimeout, out uint vi);
        [DllImport("visa32.dll")]
        public static extern int viClose(uint vi);
        [DllImport("visa32.dll")]
        public static extern int viSetAttribute(uint vi, uint attr, uint attrValue);
        [DllImport("visa32.dll")]
        public static extern int viWrite(uint vi, byte[] buf, uint count, out uint retCount);
        [DllImport("visa32.dll")]
        public static extern int viRead(uint vi, byte[] buf, uint count, out uint retCount);
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viStatusDesc(uint sesn, int status, StringBuilder desc);

        public const uint VI_ATTR_TMO_VALUE = 0x3FFF001A;
    }

    class Found
    {
        public string Resource;
        public string Idn;          // null = no response
        public string Error;        // null = ok
        public string Match;        // friendly name from the known-device table
        public bool FromBruteScan;
    }

    class KnownDevice
    {
        public string[] Keys;       // uppercase substrings matched against IDN
        public string Name;
        public string Role;
        public KnownDevice(string name, string role, params string[] keys)
        {
            Name = name; Role = role; Keys = keys;
        }
    }

    static class Program
    {
        static StringBuilder _report = new StringBuilder();
        static uint _rm;
        static bool _visaOk;

        // Instruments rackmap recognises by their *IDN? reply: the R&S EMS rack Caffeinated EMC was built on.
        // Anything else is listed as unrecognised - add it here to have it named.
        static readonly List<KnownDevice> Known = new List<KnownDevice>
        {
            new KnownDevice("R&S SML03",  "Signal generator 9 kHz-3.3 GHz - main RF source",              "SML"),
            new KnownDevice("R&S SMR20",  "Microwave signal generator 10 MHz-20 GHz",                     "SMR"),
            new KnownDevice("R&S NRVD",   "Dual-channel power meter - forward/reflected leveling",        "NRVD"),
            new KnownDevice("R&S TS-RSP/TS-USM", "RF switch panel - signal path routing",                 "TS-USM", "USM", "TS-RSP", "RSP"),
            new KnownDevice("AR 150W1000M3", "Power amp 150 W, 80-1000 MHz (radiated 80 MHz-1 GHz)",      "150W1000"),
            new KnownDevice("AR 30S1G3M3",   "Power amp 30 W, 0.8-3 GHz (radiated 1-3 GHz)",              "30S1G3"),
            new KnownDevice("AR 25A250AM2",  "Power amp 25 W, 10 kHz-250 MHz (conducted)",       "25A250"),
            new KnownDevice("Amplifier Research (unspecified)", "AR amplifier - identify model manually", "AMPLIFIER RESEARCH", "AMP RESEARCH"),
            new KnownDevice("LUMILOOP LSProbe", "Laser-powered E-field probe (via LSProbe TCP server)",   "LUMILOOP", "LSPROBE"),
            new KnownDevice("Rohde & Schwarz (unlisted)", "R&S instrument rackmap does not know - identify it", "ROHDE"),
        };

        static void Main(string[] args)
        {
            // ---- defaults ----
            string lsprobeHost = "localhost";
            int lsprobePort = 10000;       // LUMILOOP default; the TCP Server window shows the actual port
            bool doLsprobe = true;
            bool doBruteScan = true;
            int gpibBoard = 0;
            int timeoutMs = 2000;
            string outPath = null;

            // ---- args ----
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--no-scan") doBruteScan = false;
                else if (a == "--no-lsprobe") doLsprobe = false;
                else if (a == "--lsprobe" && i + 1 < args.Length)
                {
                    string[] hp = args[++i].Split(':');
                    lsprobeHost = hp[0];
                    if (hp.Length > 1) lsprobePort = int.Parse(hp[1]);
                }
                else if (a == "--board" && i + 1 < args.Length) gpibBoard = int.Parse(args[++i]);
                else if (a == "--timeout" && i + 1 < args.Length) timeoutMs = int.Parse(args[++i]);
                else if (a == "--out" && i + 1 < args.Length) outPath = args[++i];
                else if (a == "--help" || a == "-h" || a == "/?")
                {
                    PrintUsage();
                    return;
                }
                else
                {
                    Console.WriteLine("Unknown argument: " + args[i]);
                    PrintUsage();
                    return;
                }
            }

            if (outPath == null)
                outPath = "rackmap_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";

            Log("=====================================================================");
            Log(" rackmap - EMS test rack hardware mapper");
            Log("=====================================================================");
            Log(" Started : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Log(" Machine : " + Environment.MachineName + "  (" + Environment.OSVersion + ")");
            Log(" Process : " + (IntPtr.Size == 8 ? "64-bit" : "32-bit"));
            Log("");
            Log(" NOTE: identification queries only (*IDN? / ID?). No instrument");
            Log(" settings are changed and RF output is never enabled.");
            Log(" Do NOT run while EMC32 has a test in progress (shared GPIB bus).");
            Log("");

            var found = new List<Found>();
            var serial = new List<string>();

            // ================= 1. VISA presence =================
            Log("--- [1/5] VISA library ---------------------------------------------");
            try
            {
                int st = Visa.viOpenDefaultRM(out _rm);
                if (st < 0)
                {
                    Log(" [FAIL] viOpenDefaultRM returned " + StatusText(st));
                }
                else
                {
                    _visaOk = true;
                    Log(" [ OK ] visa32.dll loaded, default resource manager open.");
                }
            }
            catch (DllNotFoundException)
            {
                Log(" [FAIL] visa32.dll not found on this PC.");
                Log("        Install NI-VISA or R&S VISA, or run this on the EMC32");
                Log("        controller PC (VISA is already there - EMC32 needs it).");
            }
            catch (Exception ex)
            {
                Log(" [FAIL] VISA init: " + ex.Message);
            }
            Log("");

            // ================= 2. VISA enumeration =================
            Log("--- [2/5] VISA resource enumeration --------------------------------");
            if (_visaOk)
            {
                var resources = EnumerateResources();
                if (resources.Count == 0)
                    Log(" [ -- ] VISA reports no resources. GPIB adapter present and on?");
                foreach (string res in resources)
                {
                    if (res.StartsWith("ASRL", StringComparison.OrdinalIgnoreCase))
                    {
                        // COM ports: list but don't query - unknown baud/framing, and a
                        // blind *IDN? can confuse whatever is attached (AR amps on RS-232
                        // would need their documented serial settings first)
                        serial.Add(res);
                        Log(" [ -- ] " + res + "  (serial port - listed, not queried)");
                        continue;
                    }
                    var f = Identify(res, timeoutMs, false);
                    found.Add(f);
                    LogFound(f);
                }
            }
            else
            {
                Log(" [SKIP] no VISA.");
            }
            Log("");

            // ================= 3. GPIB brute scan =================
            Log("--- [3/5] GPIB address scan (board " + gpibBoard + ", addresses 1-30) ----------------");
            if (_visaOk && doBruteScan)
            {
                int extra = 0;
                for (int addr = 1; addr <= 30; addr++)
                {
                    string res = "GPIB" + gpibBoard + "::" + addr + "::INSTR";
                    if (found.Exists(delegate(Found x) { return x.Resource.Equals(res, StringComparison.OrdinalIgnoreCase); }))
                        continue;
                    var f = Identify(res, 800, true);
                    if (f.Idn != null)
                    {
                        found.Add(f);
                        LogFound(f);
                        extra++;
                    }
                }
                Log(" [ OK ] scan complete, " + extra + " additional responder(s).");
            }
            else
            {
                Log(" [SKIP] " + (_visaOk ? "disabled via --no-scan." : "no VISA."));
            }
            Log("");

            // ================= 4. LSProbe TCP server =================
            Log("--- [4/5] LUMILOOP LSProbe TCP server (" + lsprobeHost + ":" + lsprobePort + ") ------------");
            if (doLsprobe)
            {
                string idn, err;
                if (TryLsprobe(lsprobeHost, lsprobePort, out idn, out err))
                {
                    Log(" [ OK ] LSProbe server responded: " + idn);
                    found.Add(new Found { Resource = "TCPIP " + lsprobeHost + ":" + lsprobePort, Idn = idn, Match = MatchName(idn) });
                }
                else
                {
                    Log(" [ -- ] " + err);
                    Log("        (Expected while the LUMILOOP system is out of service.");
                    Log("        When it returns: start the LSProbe TCP Server first; the");
                    Log("        server window shows the port - pass --lsprobe host:port.)");
                }
            }
            else
            {
                Log(" [SKIP] disabled via --no-lsprobe.");
            }
            Log("");

            // ================= 5. Inventory comparison =================
            Log("--- [5/5] Expected rack inventory vs. found -------------------------");
            var matchedNames = new List<string>();
            foreach (var f in found)
                if (f.Match != null && !matchedNames.Contains(f.Match)) matchedNames.Add(f.Match);

            string[] expected = { "R&S SML03", "R&S SMR20", "R&S NRVD", "R&S TS-RSP/TS-USM" };
            foreach (string name in expected)
            {
                bool hit = matchedNames.Contains(name);
                Log(" [" + (hit ? " OK " : "MISS") + "] " + name);
            }
            Log("");
            Log(" Notes on expected misses:");
            Log("  - AR amps: 150W1000M3 / 30S1G3M3 are remote-capable but may be on");
            Log("    RS-232 or not cabled to the bus; 25A250AM2 is manual-only.");
            Log("  - A MISS for an R&S box while EMC32 can drive it usually means a");
            Log("    different board index (try --board 1) or the instrument is off.");
            Log("");

            // ================= summary =================
            int identified = 0;
            foreach (var f in found) if (f.Idn != null) identified++;
            Log("=====================================================================");
            Log(" Summary: " + identified + " instrument(s) answered identification, "
                + serial.Count + " serial port(s) listed.");
            foreach (var f in found)
                if (f.Idn != null)
                    Log("   " + Pad(f.Resource, 28) + " -> " + (f.Match ?? "UNRECOGNIZED - not in rackmap's list (Known in Program.cs)"));
            Log("=====================================================================");

            if (_visaOk) Visa.viClose(_rm);

            try
            {
                File.WriteAllText(outPath, _report.ToString());
                Console.WriteLine();
                Console.WriteLine("Report written to: " + Path.GetFullPath(outPath));
            }
            catch (Exception ex)
            {
                Console.WriteLine("Could not write report file: " + ex.Message);
            }
        }

        // ---------- helpers ----------

        static List<string> EnumerateResources()
        {
            var list = new List<string>();
            uint findList, count;
            var desc = new StringBuilder(1024);
            int st = Visa.viFindRsrc(_rm, "?*INSTR", out findList, out count, desc);
            if (st < 0)
            {
                Log(" [ -- ] viFindRsrc: " + StatusText(st) + " (no resources found)");
                return list;
            }
            list.Add(desc.ToString());
            for (uint i = 1; i < count; i++)
            {
                desc.Length = 0;
                if (Visa.viFindNext(findList, desc) < 0) break;
                list.Add(desc.ToString());
            }
            Visa.viClose(findList);
            Log(" [ OK ] VISA reports " + count + " resource(s).");
            return list;
        }

        static Found Identify(string resource, int timeoutMs, bool brute)
        {
            var f = new Found { Resource = resource, FromBruteScan = brute };
            uint vi;
            int st = Visa.viOpen(_rm, resource, 0, 2000, out vi);
            if (st < 0)
            {
                f.Error = "open failed: " + StatusText(st);
                return f;
            }
            try
            {
                Visa.viSetAttribute(vi, Visa.VI_ATTR_TMO_VALUE, (uint)timeoutMs);
                string idn = Query(vi, "*IDN?\n");
                if (idn == null)
                    idn = Query(vi, "ID?\n");   // older Amplifier Research remote protocol
                if (idn != null)
                {
                    f.Idn = idn;
                    f.Match = MatchName(idn);
                }
                else
                {
                    f.Error = "no response to *IDN? / ID?";
                }
            }
            finally
            {
                Visa.viClose(vi);
            }
            return f;
        }

        static string Query(uint vi, string cmd)
        {
            byte[] tx = Encoding.ASCII.GetBytes(cmd);
            uint n;
            if (Visa.viWrite(vi, tx, (uint)tx.Length, out n) < 0) return null;
            byte[] rx = new byte[1024];
            int st = Visa.viRead(vi, rx, (uint)rx.Length, out n);
            if (st < 0 || n == 0) return null;
            string s = Encoding.ASCII.GetString(rx, 0, (int)n).Trim('\r', '\n', ' ', '\0');
            return s.Length > 0 ? s : null;
        }

        static string MatchName(string idn)
        {
            string u = idn.ToUpperInvariant();
            foreach (var k in Known)
                foreach (string key in k.Keys)
                    if (u.Contains(key)) return k.Name;
            return null;
        }

        static bool TryLsprobe(string host, int port, out string idn, out string error)
        {
            idn = null; error = null;
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(3000) || !client.Connected)
                    {
                        error = "no LSProbe TCP server at " + host + ":" + port + " (connect timeout/refused).";
                        return false;
                    }
                    client.EndConnect(ar);
                    var stream = client.GetStream();
                    stream.ReadTimeout = 2500;
                    byte[] tx = Encoding.ASCII.GetBytes("*IDN?\n");
                    stream.Write(tx, 0, tx.Length);
                    byte[] rx = new byte[512];
                    int n = stream.Read(rx, 0, rx.Length);
                    if (n <= 0) { error = "connected but no reply to *IDN?."; return false; }
                    idn = Encoding.ASCII.GetString(rx, 0, n).Trim('\r', '\n', ' ');
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "LSProbe check failed: " + ex.Message;
                return false;
            }
        }

        static string StatusText(int status)
        {
            var sb = new StringBuilder(256);
            try
            {
                if (_visaOk && Visa.viStatusDesc(_rm, status, sb) >= 0 && sb.Length > 0)
                    return sb.ToString() + " (0x" + status.ToString("X8") + ")";
            }
            catch { }
            return "0x" + status.ToString("X8");
        }

        static void LogFound(Found f)
        {
            if (f.Idn != null)
            {
                Log(" [ OK ] " + Pad(f.Resource, 28) + (f.FromBruteScan ? " (via scan)" : ""));
                Log("        IDN  : " + f.Idn);
                Log("        Match: " + (f.Match != null ? f.Match + " - " + RoleOf(f.Match) : "UNRECOGNIZED - not in rackmap's list (Known in Program.cs)"));
            }
            else
            {
                Log(" [ -- ] " + Pad(f.Resource, 28) + " " + f.Error);
            }
        }

        static string RoleOf(string name)
        {
            foreach (var k in Known) if (k.Name == name) return k.Role;
            return "";
        }

        static string Pad(string s, int w)
        {
            return s.Length >= w ? s : s + new string(' ', w - s.Length);
        }

        static void Log(string line)
        {
            Console.WriteLine(line);
            _report.AppendLine(line);
        }

        static void PrintUsage()
        {
            Console.WriteLine("rackmap - EMS test rack hardware mapper (query-only)");
            Console.WriteLine();
            Console.WriteLine("  rackmap.exe [options]");
            Console.WriteLine();
            Console.WriteLine("  --lsprobe host[:port]  LSProbe TCP server location (default localhost:10000)");
            Console.WriteLine("  --no-lsprobe           skip the LSProbe TCP check");
            Console.WriteLine("  --no-scan              skip the GPIB address 1-30 brute scan");
            Console.WriteLine("  --board N              GPIB board index for the scan (default 0)");
            Console.WriteLine("  --timeout ms           identification query timeout (default 2000)");
            Console.WriteLine("  --out file             report path (default rackmap_<timestamp>.txt)");
        }
    }
}
