// chaincheck v3 - read-only leveling-chain rehearsal
//
// Exercises the three instrument classes at the heart of the radiated-immunity
// leveling loop, without changing any instrument state:
//   1. Generator  (R&S SML03,  GPIB0::30) - identity + current state queries
//   2. Power meter (R&S NRVD,  GPIB0::20) - identity + live channel A/B readings
//   3. Field probe (ETS HI-6005, COM2)    - serial link check + candidate queries
//
// v2 changes (from the 2026-07-06 bench run):
//   - Error queues are drained and labeled at instrument open, so pre-existing
//     errors (e.g. the SML03's stale "Output unleveled") aren't blamed on us.
//   - Meter read-dialect discovery is now PER CHANNEL and a candidate only
//     wins if it returns a number AND queues no error. (The NRVD accepted
//     MEAS1? but rejected MEAS2? with -114 while still leaving a stale value
//     readable - v1 trusted those CH2 numbers; v2 catches this.)
//   - Probe serial: DTR/RTS asserted by default (fiber modems are often
//     powered/gated by handshake lines), and an automatic 9600-baud retry
//     runs if the probe is silent at the configured rate.
//
// Read-only policy: every command sent ends in '?' (a query) or is a documented
// harmless data request. No settings are written, RF output is never enabled,
// no *RST, no relay switching. READ-class queries and the bare MEASn? (the read
// Caffeinated EMC itself uses) trigger a measurement acquisition but change no instrument
// configuration. A MEASure query that NAMES a function - MEAS:VOLT?, MEAS:POW? -
// is CONFigure + READ: it sets the channel's function and unit. On the bench NRVD
// those flipped channel B from dBm to W (chaincheck transcript, 2026-09-21), so
// they are no longer sent: a tool called read-only must leave the meter as it
// found it. SYST:ERR? drains touch only the error queue.
//
// DO NOT run while EMC32 has a test in progress (shared GPIB bus + COM port).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ChainCheck
{
    static class Visa
    {
        [DllImport("visa32.dll", CharSet = CharSet.Ansi)]
        public static extern int viOpenDefaultRM(out uint sesn);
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

        public const uint VI_ATTR_TMO_VALUE = 0x3FFF001A;
    }

    static class Program
    {
        static StringBuilder _report = new StringBuilder();
        static uint _rm;
        static bool _visaOk;
        static int _timeoutMs = 2000;

        static void Main(string[] args)
        {
            // ---- defaults: the addresses of the R&S EMS rack chaincheck was written on; --gen, --meter
            //      and --probe give yours (rackmap lists what is on your bus) ----
            string genRes = "GPIB0::30::INSTR";      // SML03
            string meterRes = "GPIB0::20::INSTR";    // NRVD
            string probePort = "COM2";               // HI-6005
            int probeBaud = 19200;                   // HI-6005 per ETS docs (older probes: 9600)
            bool probeBaudExplicit = false;
            string probeFormat = "7O1";              // ETS/Holaday-era framing
            string probeCmd = null;
            bool probeListenOnly = false;
            bool probeDtr = true, probeRts = true;
            bool doGen = true, doMeter = true, doProbe = true;
            int samples = 5;
            int intervalMs = 500;
            string outPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--gen" && i + 1 < args.Length) genRes = args[++i];
                else if (a == "--meter" && i + 1 < args.Length) meterRes = args[++i];
                else if (a == "--probe" && i + 1 < args.Length) probePort = args[++i];
                else if (a == "--probe-baud" && i + 1 < args.Length) { probeBaud = int.Parse(args[++i]); probeBaudExplicit = true; }
                else if (a == "--probe-format" && i + 1 < args.Length) probeFormat = args[++i];
                else if (a == "--probe-cmd" && i + 1 < args.Length) probeCmd = args[++i];
                else if (a == "--probe-listen-only") probeListenOnly = true;
                else if (a == "--probe-no-dtr") probeDtr = false;
                else if (a == "--probe-no-rts") probeRts = false;
                else if (a == "--no-gen") doGen = false;
                else if (a == "--no-meter") doMeter = false;
                else if (a == "--no-probe") doProbe = false;
                else if (a == "--samples" && i + 1 < args.Length) samples = int.Parse(args[++i]);
                else if (a == "--interval" && i + 1 < args.Length) intervalMs = int.Parse(args[++i]);
                else if (a == "--timeout" && i + 1 < args.Length) _timeoutMs = int.Parse(args[++i]);
                else if (a == "--out" && i + 1 < args.Length) outPath = args[++i];
                else if (a == "--help" || a == "-h" || a == "/?") { PrintUsage(); return; }
                else { Console.WriteLine("Unknown argument: " + args[i]); PrintUsage(); return; }
            }

            if (outPath == null)
                outPath = "chaincheck_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";

            Log("=====================================================================");
            Log(" chaincheck v3 - read-only leveling-chain rehearsal");
            Log("=====================================================================");
            Log(" Started : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Log(" Machine : " + Environment.MachineName);
            Log("");
            Log(" READ-ONLY: queries only; no settings written, RF never enabled.");
            Log(" Do NOT run while EMC32 has a test in progress.");
            Log("");

            bool genOk = false, meterOk = false, probeOk = false;
            string dialectA = null, dialectB = null;

            if (doGen || doMeter)
            {
                try
                {
                    int st = Visa.viOpenDefaultRM(out _rm);
                    _visaOk = st >= 0;
                    if (!_visaOk) Log(" [FAIL] VISA resource manager: status 0x" + st.ToString("X8"));
                }
                catch (Exception ex)
                {
                    Log(" [FAIL] visa32.dll unavailable: " + ex.Message);
                    Log("        Generator and meter sections will be skipped.");
                }
                Log("");
            }

            // ================= 1. Generator =================
            Log("--- [1/4] Generator (" + genRes + ") --------------------------------");
            if (doGen && _visaOk)
            {
                uint vi;
                if (OpenInstr(genRes, out vi))
                {
                    try
                    {
                        string idn = Query(vi, "*IDN?");
                        Log("  *IDN?     -> " + (idn ?? "(no reply)"));
                        if (idn != null)
                        {
                            genOk = true;
                            PreDrain(vi);
                            string[] stateQueries = { "FREQ?", "POW?", "OUTP?", "AM:STAT?" };
                            string[] labels = { "Frequency (Hz)", "Level (dBm)", "RF output on", "AM mod on" };
                            for (int q = 0; q < stateQueries.Length; q++)
                            {
                                string r = Query(vi, stateQueries[q]);
                                Log("  " + Pad(stateQueries[q], 10) + "-> " + (r ?? "(no reply)") +
                                    (r != null ? "   [" + labels[q] + "]" : ""));
                            }
                            List<string> post = DrainList(vi);
                            foreach (string e in post) Log("  (queued by our queries) " + e);
                        }
                    }
                    finally { Visa.viClose(vi); }
                }
            }
            else Log(" [SKIP] " + (doGen ? "no VISA." : "disabled."));
            Log("");

            // ================= 2. Power meter =================
            Log("--- [2/4] Power meter (" + meterRes + ") ----------------------------");
            if (doMeter && _visaOk)
            {
                uint vi;
                if (OpenInstr(meterRes, out vi))
                {
                    try
                    {
                        string idn = Query(vi, "*IDN?");
                        Log("  *IDN?     -> " + (idn ?? "(no reply)"));
                        if (idn != null)
                        {
                            PreDrain(vi);
                            // Channel A: MEAS1? proven on the bench 2026-07-06.
                            string[] candidatesA = { "MEAS{ch}?", "SENS{ch}:DATA?", "FETC{ch}?", "READ{ch}?" };
                            // Channel B: numeric suffixes >1 are rejected (-114) on this NRVD, but
                            // channel-list syntax parsed - MEAS:POW? (@2) failed only at the sensor-
                            // capability check (12,"Not available with this sensor"), and the front
                            // panel shows mV: channel B likely carries a VOLTAGE-type NRV-Z sensor.
                            // FETCh/READ only: a MEASure query that names a function is CONF+READ per
                            // SCPI and DID reconfigure this channel (dBm -> W, 2026-09-21). None is sent.
                            string[] candidatesB = { "FETC? (@{ch})", "READ? (@{ch})", "SENS{ch}:DATA?" };
                            Log("  Channel A dialect discovery:");
                            dialectA = DiscoverDialect(vi, candidatesA, "1");
                            Log("  Channel B dialect discovery (voltage-sensor hypothesis, FETCh-first):");
                            dialectB = DiscoverDialect(vi, candidatesB, "2");
                            Log("  Channel A: " + (dialectA ?? "NOT FOUND") + "   Channel B: " + (dialectB ?? "NOT FOUND"));

                            if (dialectA != null || dialectB != null)
                            {
                                meterOk = dialectA != null;
                                Log("");
                                Log("  Live sampling: " + samples + " x @ " + intervalMs + " ms");
                                for (int s = 0; s < samples; s++)
                                {
                                    string c1 = dialectA != null ? Query(vi, dialectA.Replace("{ch}", "1")) : "n/a";
                                    string c2 = dialectB != null ? Query(vi, dialectB.Replace("{ch}", "2")) : "n/a";
                                    Log("   t+" + (s * intervalMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)
                                        + "s   CH1: " + Pad(c1 ?? "(none)", 14) + " CH2: " + (c2 ?? "(none)"));
                                    if (s < samples - 1) Thread.Sleep(intervalMs);
                                }
                            }
                            if (dialectB == null)
                            {
                                Log("  [ -- ] Channel B read syntax not found - all candidates rejected.");
                                Log("         Trust only CH1 values. Next options: NRVD manual (paper copy");
                                Log("         in the lab?), or capture EMC32's NRVD traffic during a cal.");
                            }
                            List<string> post = DrainList(vi);
                            foreach (string e in post) Log("  (queued by sampling) " + e);
                        }
                    }
                    finally { Visa.viClose(vi); }
                }
            }
            else Log(" [SKIP] " + (doMeter ? "no VISA." : "disabled."));
            Log("");

            // ================= 3. Field probe =================
            Log("--- [3/4] Field probe (HI-6005 on " + probePort + ") ------------------------");
            if (doProbe)
            {
                probeOk = TryProbe(probePort, probeBaud, probeFormat, probeCmd, probeListenOnly, probeDtr, probeRts);
                if (!probeOk && !probeBaudExplicit && probeBaud != 9600)
                {
                    Log("  Silent at " + probeBaud + " - automatic retry at 9600 " + probeFormat + "...");
                    probeOk = TryProbe(probePort, 9600, probeFormat, probeCmd, probeListenOnly, probeDtr, probeRts);
                }
                if (!probeOk)
                {
                    Log("  [ -- ] No response at any rate. Checklist: is the probe/fiber-modem");
                    Log("         powered? (LUMILOOP outage may extend to shared probe power.)");
                    Log("         Definitive protocol: ETS manual H-600089 (paper copy?), or a");
                    Log("         serial port monitor while EMC32 reads the probe once.");
                }
            }
            else Log(" [SKIP] disabled.");
            Log("");

            // ================= 4. Summary =================
            Log("--- [4/4] Chain readiness -------------------------------------------");
            Log("  Generator responds to state queries : " + (genOk ? "YES" : "no"));
            Log("  Meter CH1 live numeric readings     : " + (dialectA != null ? "YES (" + dialectA + ")" : "no"));
            Log("  Meter CH2 live numeric readings     : " + (dialectB != null ? "YES (" + dialectB + ")" : "no - syntax unknown"));
            Log("  Field probe serial link             : " + (probeOk ? "YES" : "no / inconclusive"));
            Log("");
            Log("  Untested by design: TS-RSP @ GPIB0::4 (no safe query protocol known),");
            Log("  amplifier interface @ GPIB0::29 (need AR manuals), SMR20 (address TBD).");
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

        // ---------- dialect discovery ----------

        // A candidate wins only if it returns a numeric reply AND queues no error.
        // (Some instruments leave a stale value readable after rejecting a query -
        // the NRVD does exactly this - so the reply alone proves nothing.)
        static string DiscoverDialect(uint vi, string[] candidates, string ch)
        {
            foreach (string cand in candidates)
            {
                string cmd = cand.Replace("{ch}", ch);
                string r = Query(vi, cmd);
                List<string> errs = DrainList(vi);
                if (IsNumericish(r) && errs.Count == 0)
                {
                    Log("    " + Pad(cmd, 18) + "-> " + r + "   [OK]");
                    return cand;
                }
                if (errs.Count > 0)
                    Log("    " + Pad(cmd, 18) + "-> " + (r ?? "(no reply)") + "   [REJECTED: " + errs[0] + "]");
                else
                    Log("    " + Pad(cmd, 18) + "-> " + (r ?? "(no reply)"));
            }
            return null;
        }

        // ---------- probe ----------

        static bool TryProbe(string port, int baud, string format, string customCmd, bool listenOnly, bool dtr, bool rts)
        {
            SerialPort sp = null;
            try
            {
                sp = new SerialPort(port, baud);
                ApplyFormat(sp, format);
                sp.DtrEnable = dtr;
                sp.RtsEnable = rts;
                sp.ReadTimeout = 1500;
                sp.WriteTimeout = 1000;
                sp.NewLine = "\r";
                sp.Open();
                Log("  [ OK ] " + port + " opened (" + baud + " " + format + ", DTR " + (dtr ? "on" : "off")
                    + ", RTS " + (rts ? "on" : "off") + ").");

                Log("  Listening 2 s for streaming data...");
                string streamed = Listen(sp, 2000);
                if (streamed.Length > 0)
                    Log("  [ OK ] Unsolicited data received: " + Preview(streamed));
                else
                    Log("  [ -- ] Silent (normal for polled probes).");

                if (listenOnly)
                {
                    Log("  [SKIP] queries disabled (--probe-listen-only).");
                    return streamed.Length > 0;
                }

                string[] cands = customCmd != null ? new string[] { customCmd }
                                                   : new string[] { "D", "S", "B", "T" };
                bool answered = false;
                foreach (string c in cands)
                {
                    sp.DiscardInBuffer();
                    sp.Write(c + "\r");
                    string reply = Listen(sp, 1500);
                    Log("  '" + c + "'" + new string(' ', Math.Max(1, 8 - c.Length)) + "-> " +
                        (reply.Length > 0 ? Preview(reply) : "(no reply)"));
                    if (reply.Length > 0) answered = true;
                }
                return answered || streamed.Length > 0;
            }
            catch (Exception ex)
            {
                Log("  [FAIL] " + ex.Message);
                return false;
            }
            finally
            {
                if (sp != null && sp.IsOpen) sp.Close();
            }
        }

        static void ApplyFormat(SerialPort sp, string fmt)
        {
            if (fmt.Length != 3) throw new ArgumentException("format must look like 7O1 / 8N1");
            sp.DataBits = int.Parse(fmt.Substring(0, 1));
            switch (char.ToUpperInvariant(fmt[1]))
            {
                case 'N': sp.Parity = Parity.None; break;
                case 'E': sp.Parity = Parity.Even; break;
                case 'O': sp.Parity = Parity.Odd; break;
                default: throw new ArgumentException("parity must be N/E/O");
            }
            sp.StopBits = fmt[2] == '2' ? StopBits.Two : StopBits.One;
        }

        static string Listen(SerialPort sp, int ms)
        {
            var sb = new StringBuilder();
            DateTime end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end)
            {
                try
                {
                    if (sp.BytesToRead > 0)
                        sb.Append(sp.ReadExisting());
                    else
                        Thread.Sleep(50);
                }
                catch (TimeoutException) { break; }
            }
            return sb.ToString().Trim('\r', '\n', ' ', '\0');
        }

        static string Preview(string s)
        {
            s = s.Replace("\r", "<CR>").Replace("\n", "<LF>");
            return s.Length <= 80 ? s : s.Substring(0, 80) + "...";
        }

        // ---------- VISA helpers ----------

        static bool OpenInstr(string resource, out uint vi)
        {
            int st = Visa.viOpen(_rm, resource, 0, 2000, out vi);
            if (st < 0)
            {
                Log("  [FAIL] open " + resource + ": status 0x" + st.ToString("X8"));
                return false;
            }
            Visa.viSetAttribute(vi, Visa.VI_ATTR_TMO_VALUE, (uint)_timeoutMs);
            return true;
        }

        static string Query(uint vi, string cmd)
        {
            byte[] tx = Encoding.ASCII.GetBytes(cmd + "\n");
            uint n;
            if (Visa.viWrite(vi, tx, (uint)tx.Length, out n) < 0) return null;
            byte[] rx = new byte[1024];
            int st = Visa.viRead(vi, rx, (uint)rx.Length, out n);
            if (st < 0 || n == 0) return null;
            string s = Encoding.ASCII.GetString(rx, 0, (int)n).Trim('\r', '\n', ' ', '\0');
            return s.Length > 0 ? s : null;
        }

        static void PreDrain(uint vi)
        {
            List<string> errs = DrainList(vi);
            foreach (string e in errs) Log("  (pre-existing error queue) " + e);
            if (errs.Count > 0)
                Log("  (drained - errors above predate this tool's queries)");
        }

        static List<string> DrainList(uint vi)
        {
            var list = new List<string>();
            for (int i = 0; i < 10; i++)
            {
                string e = Query(vi, "SYST:ERR?");
                if (e == null || e.StartsWith("0,") || e.StartsWith("+0,") || e.StartsWith("0 ")) break;
                list.Add(e);
            }
            return list;
        }

        static bool IsNumericish(string s)
        {
            if (s == null) return false;
            string[] toks = s.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string tok = toks.Length > 0 ? toks[0] : s;
            double d;
            return double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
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
            Console.WriteLine("chaincheck v3 - read-only leveling-chain rehearsal (SML03 + NRVD + HI-6005)");
            Console.WriteLine();
            Console.WriteLine("  chaincheck.exe [options]");
            Console.WriteLine();
            Console.WriteLine("  --gen RES            generator resource   (default GPIB0::30::INSTR)");
            Console.WriteLine("  --meter RES          power meter resource (default GPIB0::20::INSTR)");
            Console.WriteLine("  --probe PORT         field probe COM port (default COM2)");
            Console.WriteLine("  --probe-baud N       probe baud rate      (default 19200 + auto-retry 9600)");
            Console.WriteLine("  --probe-format FMT   e.g. 7O1 (default), 8N1");
            Console.WriteLine("  --probe-cmd X        send only this probe query instead of candidates");
            Console.WriteLine("  --probe-listen-only  open + listen, send nothing");
            Console.WriteLine("  --probe-no-dtr / --probe-no-rts   don't assert handshake lines");
            Console.WriteLine("  --no-gen / --no-meter / --no-probe   skip a section");
            Console.WriteLine("  --samples N          meter samples        (default 5)");
            Console.WriteLine("  --interval ms        sample spacing       (default 500)");
            Console.WriteLine("  --timeout ms         GPIB query timeout   (default 2000)");
            Console.WriteLine("  --out FILE           report path          (default chaincheck_<ts>.txt)");
        }
    }
}

